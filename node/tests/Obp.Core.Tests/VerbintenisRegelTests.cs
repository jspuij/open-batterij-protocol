using Obp.Core.Installaties;
using Obp.Core.Stempels;

namespace Obp.Core.Tests;

/// <summary>
/// De verbintenisregel (ontwerp tijdstempels §6.3, §7) op een nep-<see cref="IVerbintenisBron"/>: tijdig op de seconde,
/// accuracy en <c>ACCURACY_ONBEKEND</c>, één primaire dienst te laat, <c>V</c> uit het kopblad, beginkwartier, cutoff,
/// Envoy-record van q + 3 en de versieregels.
/// </summary>
public sealed class VerbintenisRegelTests
{
    private const long T0 = 1798761600; // 2027-01-01 00:00Z
    private const long Q = 900;
    private const string Dev = "esp32:0123456789ab";

    private sealed class NepBron : IVerbintenisBron
    {
        public List<EersteToken> Eerste { get; } = [];
        public List<PrimairUitKop> Kop { get; } = [];
        public Dictionary<ulong, List<Verbinding>> Records { get; } = [];
        public Dictionary<(string, int), List<Verbinding>> Versies { get; } = [];

        public IReadOnlyList<EersteToken> EersteGeslaagde => Eerste;
        public IReadOnlyList<PrimairUitKop> Primair => Kop;

        public IReadOnlyList<Verbinding> Record(string deviceId, uint epoch, ulong seq, long totMs) =>
            Records.TryGetValue(seq, out var l) ? l.Where(v => v.VerbintenisMs <= totMs).ToList() : [];

        public IReadOnlyList<Verbinding> Versie(string installatieId, string versiesoort, int versie, long totMs) =>
            Versies.TryGetValue((versiesoort, versie), out var l) ? l.Where(v => v.VerbintenisMs <= totMs).ToList() : [];
    }

    /// <summary>Bron met <c>S₁</c> = stempel 1 op T0 + 150 s (regel vanaf T0 + 1 kwartier) en primair {a, b}.</summary>
    private static NepBron Bron()
    {
        var b = new NepBron();
        b.Eerste.Add(new EersteToken(1, (T0 + 150) * 1000, (T0 + 151) * 1000));
        b.Eerste.Add(new EersteToken(1, (T0 + 160) * 1000, (T0 + 161) * 1000));
        b.Kop.Add(new PrimairUitKop(1, T0, (T0 + 150) * 1000, ["a", "b"]));
        return b;
    }

    private static long Ms(long s) => s * 1000;

    [Fact]
    public void Regel_begint_op_de_kwartiergrens_na_de_vroegste_gentime_van_S1_en_pas_na_ontvangst()
    {
        var r = new VerbintenisRegel(Bron());
        Assert.Equal(T0 + Q, r.RegelBeginS);
        Assert.False(r.Geldt(T0, Ms(T0 + Q + 1500)));            // kwartier waarin S₁ viel: oude regel
        Assert.True(r.Geldt(T0 + Q, Ms(T0 + 2 * Q + 1500)));
        Assert.False(r.Geldt(T0 + Q, Ms(T0 + 150)));             // cutoff vóór ontvangst van elk token van S₁
        Assert.True(r.Geldt(T0 + 10 * Q, Ms(T0 + 151)));          // eenmaal aan, met een token ≤ cutoff

        // Precies op de grens: g = T0 + 900 s → het kwartier dat op T0 + 900 begint valt er al onder.
        var b = new NepBron();
        b.Eerste.Add(new EersteToken(1, Ms(T0 + Q), Ms(T0 + Q)));
        Assert.Equal(T0 + Q, new VerbintenisRegel(b).RegelBeginS);
    }

    [Fact]
    public void Record_is_tijdig_tot_en_met_q_einde_plus_105_minuten_en_een_milliseconde_later_niet()
    {
        var ps = T0 + 4 * Q;
        var grens = Ms(ps + Q + 105 * 60);
        Assert.Equal(grens, VerbintenisRegel.GrensMs(ps));
        var b = Bron();
        b.Records[10] = [new("a", 5, grens, 0), new("b", 5, grens, 0)];
        b.Records[11] = [new("a", 5, grens, 0), new("b", 5, grens + 1, 0)];
        var r = new VerbintenisRegel(b);
        var uit = r.Verbonden(Dev, 1, 10, ps, long.MaxValue);
        Assert.Equal(new VerbondenUit(5, grens), uit!["a"]);
        Assert.Null(r.Verbonden(Dev, 1, 11, ps, long.MaxValue)); // één primaire dienst één ms te laat
    }

    [Fact]
    public void Verbintenistijd_is_gentime_plus_accuracy_en_zonder_accuracy_60_seconden()
    {
        // genTime 0,4 ms na een hele ms wordt naar boven afgerond (TokenControle.GenTimeMsNaarBoven); hier op ms-niveau.
        Assert.Equal(1_000_500, StempelConstanten.VerbintenisMs(1_000_000, 500_000));
        Assert.Equal(1_000_001, StempelConstanten.VerbintenisMs(1_000_000, 1)); // 1 µs telt als hele ms
        Assert.Equal(1_060_000, StempelConstanten.VerbintenisMs(1_000_000, null));

        // Op de seconde: genTime precies 60 s vóór de grens is zonder accuracy nog net tijdig, 1 ms later niet.
        var ps = T0 + 4 * Q;
        var grens = VerbintenisRegel.GrensMs(ps);
        var b = Bron();
        b.Records[1] = [new("a", 5, StempelConstanten.VerbintenisMs(grens - 60_000, null), 0), new("b", 5, grens, 0)];
        b.Records[2] = [new("a", 5, StempelConstanten.VerbintenisMs(grens - 59_999, null), 0), new("b", 5, grens, 0)];
        b.Records[3] = [new("a", 5, StempelConstanten.VerbintenisMs(grens - 1, 1_000), 0), new("b", 5, grens, 0)];
        b.Records[4] = [new("a", 5, StempelConstanten.VerbintenisMs(grens - 1, 1_001), 0), new("b", 5, grens, 0)];
        var r = new VerbintenisRegel(b);
        Assert.NotNull(r.Verbonden(Dev, 1, 1, ps, long.MaxValue));
        Assert.Null(r.Verbonden(Dev, 1, 2, ps, long.MaxValue));
        Assert.NotNull(r.Verbonden(Dev, 1, 3, ps, long.MaxValue));
        Assert.Null(r.Verbonden(Dev, 1, 4, ps, long.MaxValue));
    }

    [Fact]
    public void Vroegste_verbinding_per_dienst_telt_en_tokens_na_de_cutoff_niet()
    {
        var ps = T0 + 4 * Q;
        var cutoff = Ms(ps + Q + 1500);
        var b = Bron();
        b.Records[1] =
        [
            new("a", 7, Ms(ps + Q + 3000), cutoff + 1),   // later binnen dan de cutoff: telt niet
            new("a", 8, Ms(ps + Q + 4000), cutoff),
            new("b", 6, Ms(ps + Q + 200), Ms(ps + Q + 200)),
            new("b", 7, Ms(ps + Q + 300), Ms(ps + Q + 300)),
        ];
        var uit = new VerbintenisRegel(b).Verbonden(Dev, 1, 1, ps, cutoff)!;
        Assert.Equal(new VerbondenUit(8, Ms(ps + Q + 4000)), uit["a"]);
        Assert.Equal(new VerbondenUit(6, Ms(ps + Q + 200)), uit["b"]);
        Assert.Null(new VerbintenisRegel(b).Verbonden(Dev, 1, 1, ps, cutoff - 1)); // dan heeft a niets
    }

    [Fact]
    public void Envoy_record_van_q_plus_3_is_met_een_normale_en_een_ingehaalde_stempel_tijdig()
    {
        // Envoy-aflezingen voor q staan in records tot q + 3; dat record bestaat pas op q_einde + 45 min. Met de stempel
        // 2,5 min later is het ruim tijdig; ook als die stempel mislukt en pas de volgende (15 min later) het dekt.
        var ps = T0 + 4 * Q;
        var qEinde = ps + Q;
        var b = Bron();
        b.Records[3] = [new("a", 9, Ms(qEinde + 45 * 60 + 150), 0), new("b", 9, Ms(qEinde + 45 * 60 + 150), 0)];
        b.Records[4] = [new("a", 10, Ms(qEinde + 60 * 60 + 150), 0), new("b", 10, Ms(qEinde + 60 * 60 + 150), 0)];
        var r = new VerbintenisRegel(b);
        Assert.NotNull(r.Verbonden(Dev, 1, 3, ps, long.MaxValue));
        Assert.NotNull(r.Verbonden(Dev, 1, 4, ps, long.MaxValue));
    }

    [Fact]
    public void V_komt_uit_het_kopblad_van_de_laatste_stempel_tot_q_einde()
    {
        var b = Bron();
        b.Kop.Add(new PrimairUitKop(9, T0 + 8 * Q, Ms(T0 + 8 * Q + 150), ["a", "c"]));
        var r = new VerbintenisRegel(b);
        Assert.Equal(["a", "b"], r.V(T0 + 6 * Q, long.MaxValue));
        Assert.Equal(["a", "c"], r.V(T0 + 7 * Q, long.MaxValue));   // kwartier ≤ q_einde
        Assert.Equal(["a", "b"], r.V(T0 + 7 * Q, Ms(T0 + 8 * Q)));  // nog niet gebouwd op de cutoff
        Assert.Equal(["a", "b"], r.V(T0 - 10 * Q, long.MaxValue));  // vóór de eerste stempel: die van de eerste

        // Na de wissel moet c het record dekken; b telt niet meer.
        b.Records[1] = [new("a", 9, Ms(T0 + 8 * Q + 150), 0), new("b", 9, Ms(T0 + 8 * Q + 150), 0)];
        Assert.Null(r.Verbonden(Dev, 1, 1, T0 + 7 * Q, long.MaxValue));
        b.Records[1].Add(new("c", 9, Ms(T0 + 8 * Q + 160), 0));
        Assert.Equal(["a", "c"], r.Verbonden(Dev, 1, 1, T0 + 7 * Q, long.MaxValue)!.Keys);
    }

    private static readonly byte[] H = new byte[32];

    private static DocumentVersie<string> Versie(int nr, long vanaf) => new(nr, H, "v" + nr, vanaf, 0);

    [Fact]
    public void Versie_geldt_pas_als_ze_voor_het_begin_van_het_kwartier_verbonden_is()
    {
        var b = Bron();
        var v1 = Versie(1, T0);
        var v2 = Versie(2, T0 + 4 * Q);
        b.Versies[(VersieBlad.Beschrijving, 1)] = [new("a", 1, Ms(T0 + 150), Ms(T0 + 151)), new("b", 1, Ms(T0 + 160), Ms(T0 + 161))]; // in S₁
        // v2: a op tijd, b pas na het begin van kwartier 4 (verbintenistijd), daarna ook ontvangst na het begin van 5.
        b.Versies[(VersieBlad.Beschrijving, 2)] = [new("a", 4, Ms(T0 + 3 * Q), Ms(T0 + 3 * Q)), new("b", 4, Ms(T0 + 4 * Q + 1), Ms(T0 + 5 * Q + 1))];
        var r = new VerbintenisRegel(b);
        var versies = new[] { v1, v2 };
        string? Op(long ps) => r.Op("huis", VersieBlad.Beschrijving, versies, ps, long.MaxValue)?.Inhoud;
        Assert.Equal("v1", Op(T0 + Q));      // overgangsregel: v1 zat in S₁
        Assert.Equal("v1", Op(T0 + 4 * Q));  // v2 nog niet verbonden vóór kwartier 4
        Assert.Equal("v1", Op(T0 + 5 * Q));  // genTime + accuracy wel vóór 5, maar ontvangen ná het begin van 5
        Assert.Equal("v2", Op(T0 + 6 * Q));
        Assert.Equal(T0 + 6 * Q, r.GeldigVanafEff("huis", VersieBlad.Beschrijving, 2, v2.GeldigVanafS, Ms(T0 + 10 * Q)));
        Assert.Equal(T0, r.GeldigVanafEff("huis", VersieBlad.Beschrijving, 1, v1.GeldigVanafS, Ms(T0 + 10 * Q)));
    }

    [Fact]
    public void Oudere_versie_die_later_verbonden_raakt_haalt_een_nieuwere_niet_in()
    {
        var b = Bron();
        var v2 = Versie(2, T0 + 4 * Q);
        var v3 = Versie(3, T0 + 6 * Q);
        b.Versies[(VersieBlad.Beschrijving, 3)] = [new("a", 5, Ms(T0 + 5 * Q), Ms(T0 + 5 * Q)), new("b", 5, Ms(T0 + 5 * Q), Ms(T0 + 5 * Q))];
        b.Versies[(VersieBlad.Beschrijving, 2)] = [new("a", 7, Ms(T0 + 7 * Q), Ms(T0 + 7 * Q)), new("b", 7, Ms(T0 + 7 * Q), Ms(T0 + 7 * Q))];
        var r = new VerbintenisRegel(b);
        var versies = new[] { v2, v3 };
        string? Op(long ps) => r.Op("huis", VersieBlad.Beschrijving, versies, ps, long.MaxValue)?.Inhoud;
        Assert.Null(Op(T0 + 5 * Q));         // niets verbonden met geldig_vanaf ≤ q_begin
        Assert.Equal("v3", Op(T0 + 6 * Q));
        Assert.Equal("v3", Op(T0 + 8 * Q));  // v2 is nu ook verbonden, maar v3 heeft de hoogste geldig_vanaf
        Assert.Null(r.GeldigVanafEff("huis", VersieBlad.Beschrijving, 9, T0 + 20 * Q, Ms(T0 + 10 * Q))); // nooit verbonden
    }

    [Fact]
    public void Gelijke_geldig_vanaf_kiest_de_hoogste_versie()
    {
        var b = Bron();
        b.Versies[(VersieBlad.Registratie, 1)] = [new("a", 1, Ms(T0), Ms(T0)), new("b", 1, Ms(T0), Ms(T0))];
        b.Versies[(VersieBlad.Registratie, 2)] = [new("a", 1, Ms(T0), Ms(T0)), new("b", 1, Ms(T0), Ms(T0))];
        var r = new VerbintenisRegel(b);
        Assert.Equal("v2", r.Op("huis", VersieBlad.Registratie, [Versie(1, T0 + 2 * Q), Versie(2, T0 + 2 * Q)], T0 + 3 * Q, long.MaxValue)!.Inhoud);
    }
}
