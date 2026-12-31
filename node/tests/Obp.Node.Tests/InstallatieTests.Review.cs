using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Records.V1;
using Obp.Core.Rekenen;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>Bevindingen uit de review van fase K2: elke test faalt zonder de bijbehorende fix.</summary>
public sealed partial class InstallatieTests
{
    // ================================================================================================ v0-hulp

    /// <summary>Keten van één v0-apparaat met kloppende prev_hash.</summary>
    private sealed class V0Keten(string dev = V0Dev, uint epoch = 7)
    {
        private ulong _seq;
        private byte[] _prev = [];

        public byte[] Q(long ps, IReadOnlyDictionary<string, ChannelValue> kanalen)
        {
            var b = RecordCodec.Encode(new ObpRecord
            {
                Kind = RecordKind.Quarter, DeviceId = dev, Epoch = epoch, Seq = ++_seq, PrevHash = _prev, PeriodStart = (ulong)ps,
                TimeSource = "ntp", Firmware = "obp-fw 0.1.3", Channels = kanalen, Envoy = [],
                Blocks = new Dictionary<string, byte[]>(), Serials = new Dictionary<string, string>(),
            });
            _prev = SHA256.HashData(b);
            return b;
        }
    }

    private static Dictionary<string, ChannelValue> V0K(long a, long t, long c, long d, long soc, string pvAc = "ok", string import = "ok") => new()
    {
        ["p1_import"] = new(a, import, 60), ["p1_export"] = new(t, "ok", 60), ["bat_charge_dc"] = new(c, "ok", 60),
        ["bat_discharge_dc"] = new(d, "ok", 60), ["soc"] = new(soc, "ok", 60), ["pv_dc"] = new(700, "ok", 60), ["pv_ac"] = new(0, pvAc, 15),
    };

    /// <summary>Installatie "v0" met het v0-apparaat, de impliciete beschrijving en de v0-registratie vanaf <paramref name="begin"/>.</summary>
    private void V0Installatie(long begin)
    {
        Klok(begin - 3600);
        _store.NieuweInstallatie("v0");
        _store.Koppel("v0", V0Dev);
        _store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, begin);
        _store.NieuweRegistratie("v0", V0Registratie, begin);
    }

    private List<KwartierUit> LeesV0(long van, long tot) => _dienst.Kwartieren("v0", van, tot)!.Kwartieren.ToList();

    // ================================================================================================ B1: monotone termijn

    [Fact]
    public void Nachtkwartier_na_een_voorlopig_dagkwartier_is_niet_eerder_definitief()
    {
        // Laatste dagkwartier D (termijn eind + 70 min, Envoy) en eerste nachtkwartier N1 (eind + 25 min).
        var n1 = T0 + 12 * 3600;
        while (!Nacht.IsNacht(n1 * 1000)) n1 += Q;
        var d0 = n1 - Q;
        var begin = d0 - 2 * Q;
        V0Installatie(begin);
        var keten = new V0Keten();
        long a = 1000, c = 1000;
        var recs = new Dictionary<long, byte[]>();
        for (var ps = begin - Q; ps <= n1; ps += Q)
        {
            if (ps >= begin && ps <= d0)
            {
                a += 1500;
                c += 1500;
            }

            recs[ps] = keten.Q(ps, V0K(a, 5000, c, 1000, 70));
        }

        foreach (var (ps, r) in recs.Where(x => x.Key != d0)) Lever(V0Dev, r, ps + Q + 60); // D komt laat

        // Na de eigen termijn van N1 maar vóór die van D: N1 rust op de voorlopige toestand van D, dus voorlopig.
        var t1 = n1 + Q + 1600;
        Klok(t1);
        var eerst = LeesV0(begin, n1 + Q).Single(x => x.PeriodStart == n1);
        Assert.Equal("voorlopig", eerst.Status);
        Assert.Equal(d0 + Q + 4200, eerst.DefinitiefOp);
        Assert.Empty(_dienst.BewaardeJson("v0", d0, n1 + Q));

        // D komt binnen zijn termijn alsnog: N1 verandert, en wordt pas daarna definitief.
        Lever(V0Dev, recs[d0], t1 + 60);
        Klok(d0 + Q + 4200 + 10);
        var later = LeesV0(begin, n1 + Q);
        var l = later.Single(x => x.PeriodStart == n1);
        Assert.True(later.Single(x => x.PeriodStart == d0).Geldig);
        Assert.Equal(("definitief", d0 + Q + 4200), (l.Status, l.DefinitiefOp));
        Assert.NotEqual(eerst.Resultaat!.Accus[0].G, l.Resultaat!.Accus[0].G);
    }

    // ================================================================================================ B2: geen exceptie

    public static TheoryData<int, string, long?, ulong> OnbruikbareSchalen => new()
    {
        { 12, "kWh", 1_000_000_000_000_000, 1 }, // 10^12 × 1 000 × 10^15: overloop in Schaal
        { 9, "kWh", null, 1_000_000_000_000_000 }, // schaal 10^12 × resolutie 10^18: overloop in Eigenschappen
    };

    [Theory]
    [MemberData(nameof(OnbruikbareSchalen))]
    public void Onbruikbare_schaal_maakt_het_kanaal_config_zonder_exceptie(int exponent, string eenheid, long? factor, ulong resolutie)
    {
        Installatie();
        var p = new Apparaat(P1, 11);
        var inv = new Apparaat(Inv, 21);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        var ib = InvBeschrijving();
        var ch = new Dictionary<ulong, ChannelInfo>(ib.Channels)
        {
            [1] = ib.Channels[1] with { Exponent = exponent, Unit = eenheid, Factor = factor is { } f ? new Fraction(f, 1) : null, Resolution = resolutie },
        };
        Lever(Inv, inv.D(ib with { Channels = ch }), T0 - 3000);
        for (var i = -1; i < 4; i++)
        {
            // Vóór kwartier 2 een goede d: daarna rekent de installatie gewoon door.
            if (i == 2) Lever(Inv, inv.D(InvBeschrijving()), T0 + 2 * Q + 70);
            Lever(P1, P1Q(p, i), T0 + (i + 1) * Q + 60);
            Lever(Inv, InvQ(inv, i), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + 4 * Q + 1600);
        var k = Lees(T0, T0 + 4 * Q);
        Assert.Equal(4, k.Count);
        Assert.Equal((false, "config"), (k[0].Geldig, k[0].Reden));
        Assert.Contains(k[0].Rollen, r => r.Rol == "accu.0.laden" && r.Status == "config");
        Assert.All(k, x => Assert.Equal("definitief", x.Status));
        Assert.True(k[3].Geldig, k[3].Reden);
    }

    /// <summary>Een bron die bij <see cref="Gaten"/> een fout gooit: zo komt een onverwachte exceptie midden in het combineren.</summary>
    private sealed class KapotteBron(IRecordBron b) : IRecordBron
    {
        public IReadOnlyList<BronRecord> Kwartieren(string deviceId, long vanS, long totS) => b.Kwartieren(deviceId, vanS, totS);
        public IReadOnlyList<BronGat> Gaten(string deviceId) => throw new InvalidOperationException("kapot");
        public IReadOnlyList<(ulong Seq, long OntvangenMs)> Seqs(string deviceId, uint epoch, ulong van, ulong tot) => b.Seqs(deviceId, epoch, van, tot);
        public (DeviceDescription Beschrijving, long OntvangenMs)? Beschrijving(byte[] hash) => b.Beschrijving(hash);
    }

    [Fact]
    public void Interne_fout_maakt_het_kwartier_ongeldig_met_verval_en_de_volgende_rekenen_door()
    {
        Installatie();
        Levering(4, overslaan: new HashSet<(string, int)> { (Inv, 2) });
        var nu = (T0 + 4 * Q + 1600) * 1000;
        var meldingen = new List<string>();
        var comb = new Combinator(_store.Installatie("huis")!, new KapotteBron(_store.Bron()), waarschuwing: meldingen.Add);
        var toestand = CombinatorToestand.Begin;
        var k = new List<KwartierUit>();
        for (var i = 0; i < 4; i++)
        {
            (var uit, toestand) = comb.Kwartier(T0 + i * Q, toestand, nu);
            k.Add(uit);
        }

        Assert.Equal([true, true], k.Take(2).Select(x => x.Geldig));
        // Kwartier 2 mist het omvormerrecord; Gedekt() vraagt de gaten op en dat gooit: ongeldig met reden intern.
        Assert.Equal(("definitief", false, "intern"), (k[2].Status, k[2].Geldig, k[2].Reden));
        Assert.Contains(k[2].Details, d => d.StartsWith("intern: InvalidOperationException", StringComparison.Ordinal));
        // Vervalregel zoals bij elk ongeldig kwartier: 2 397 − 5 000 × 1,1 / 4 = 1 022.
        Assert.Equal((1022m, 0m), (k[2].Resultaat!.Accus[0].G, k[2].Resultaat!.Correctie));
        Assert.Single(meldingen);
        // Kwartier 3 rekent gewoon (ongeldig door de ontbrekende begingrens, niet door een fout).
        Assert.NotEqual("intern", k[3].Reden);
        Assert.NotNull(k[3].Resultaat);
    }

    // ================================================================================================ I1: v0 soc_min

    [Fact]
    public void V0_soc_min_is_een_ondergrens_uit_begin_eind_en_tellers()
    {
        // 70 % → 70 % met 1 000 Wh ontladen en 1 000 Wh geladen (capaciteit 10 000): de SoC kan tot 60 % zijn gezakt.
        Assert.Equal(0.59m, Combinator.V0SocMin(70, 70, 1000, 1000, 10000, 1));
        // Alleen ontladen: het eind is de laagste; de ondergrens uit het begin ligt lager maar het eind is bekend.
        Assert.Equal(0.59m, Combinator.V0SocMin(70, 60, 0, 1000, 10000, 1));
        // De strengste van beide ondergrenzen telt: 70 − 10 = 60 % uit het begin, 65 − 2 = 63 % uit het eind → 63 − 1.
        Assert.Equal(0.62m, Combinator.V0SocMin(70, 65, 200, 1000, 10000, 1));
        // Onbekende resolutie: één procentpunt. Nooit onder 0.
        Assert.Equal(0.49m, Combinator.V0SocMin(50, 50, 0, 0, 10000, 0));
        Assert.Equal(0m, Combinator.V0SocMin(5, 5, 9000, 9000, 10000, 1));

        V0Installatie(T0);
        var keten = new V0Keten();
        Lever(V0Dev, keten.Q(T0 - Q, V0K(10000, 5000, 2000, 1000, 30)), T0 + 60);
        Lever(V0Dev, keten.Q(T0, V0K(11000, 5000, 3000, 2000, 30)), T0 + Q + 60);
        Klok(T0 + Q + 1600);
        var k = LeesV0(T0, T0 + Q).Single();
        Assert.True(k.Geldig, k.Reden);
        // soc_min = max(0,30 − 0,10, 0,30 − 0,10) − 0,01 = 0,19 → cap = (0,19 − 0,10) × 10 000 = 900 < netlading 1 000.
        Assert.Equal(19m, k.Rollen.Single(r => r.Rol == "accu.0.soc").SocMin);
        Assert.Equal(900m, k.Resultaat!.Accus[0].G);
    }

    // ================================================================================================ I2: koppeling met tijd

    [Fact]
    public void Later_gekoppeld_apparaat_verandert_eerdere_v0_kwartieren_niet()
    {
        V0Installatie(T0);
        var keten = new V0Keten();
        for (var i = -1; i < 5; i++)
        {
            if (i == 4)
            {
                // Vandaag erbij: een v1-apparaat en (per vergissing) een tweede v0-apparaat.
                Klok(T0 + 4 * Q + 100);
                _store.Koppel("v0", P1);
                _store.Koppel("v0", "obp-00000000000c");
            }

            Lever(V0Dev, keten.Q(T0 + i * Q, V0Kanalen(i + 1)), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + 5 * Q + 1600);
        var k = LeesV0(T0, T0 + 5 * Q);
        Assert.All(k.Take(4), x => Assert.True(x.Geldig, x.Reden));
        // Vanaf de koppeling zijn er twee v0-apparaten: config.
        Assert.Equal((false, "config"), (k[4].Geldig, k[4].Reden));
    }

    // ================================================================================================ I3: deterministische termijn

    private static DeviceDescription P1MetVerversing(ulong verversingS)
    {
        var b = P1Beschrijving();
        return b with { Channels = new Dictionary<ulong, ChannelInfo>(b.Channels) { [1] = b.Channels[1] with { RefreshS = verversingS } } };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Te_laat_record_verlengt_de_termijn_niet(bool dVroeg)
    {
        Installatie();
        var (p, inv) = Levering(1);
        // Een d met een lange verversing: op tijd (vóór kwartier 1) of pas met het te late record.
        if (dVroeg) Lever(P1, p.D(P1MetVerversing(3600)), T0 + Q + 70);
        Lever(Inv, InvQ(inv, 1), T0 + 2 * Q + 60);
        // Na de termijn (eind + 25 min) levert het P1-apparaat het record van kwartier 1, dat naar die d verwijst.
        if (!dVroeg) Lever(P1, p.D(P1MetVerversing(3600)), T0 + 2 * Q + 1600);
        Lever(P1, P1Q(p, 1), T0 + 2 * Q + 1610);
        Klok(T0 + 2 * Q + 1700);
        var k = Lees(T0 + Q, T0 + 2 * Q).Single();
        Assert.Equal(("definitief", false, "ontbreekt", T0 + 2 * Q + 1500), (k.Status, k.Geldig, k.Reden, k.DefinitiefOp));
    }

    [Fact]
    public void Termijn_volgt_vertraging_en_verversing_van_de_kritieke_kanalen()
    {
        // M12: verversing 900 s op de netafname → ⌈900/900⌉ × 900 + 900 + 600 = 2 400 s na het einde.
        Installatie();
        var p = new Apparaat(P1, 11);
        var inv = new Apparaat(Inv, 21);
        Lever(P1, p.D(P1MetVerversing(900)), T0 - 3000);
        Lever(Inv, inv.D(InvBeschrijving()), T0 - 3000);
        for (var i = -1; i < 1; i++)
        {
            Lever(P1, P1Q(p, i), T0 + (i + 1) * Q + 60);
            Lever(Inv, InvQ(inv, i), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + Q + 1600);
        var k = Lees(T0, T0 + Q).Single();
        Assert.Equal(("voorlopig", true, T0 + Q + 2400), (k.Status, k.Geldig, k.DefinitiefOp));
        Klok(T0 + Q + 2405);
        Assert.Equal("definitief", Lees(T0, T0 + Q).Single().Status);
    }

    [Fact]
    public void Record_na_de_termijn_telt_ook_bij_de_eerste_berekening_niet()
    {
        // M4: de cutoff is min(nu, termijn), ook als het kwartier pas na de late aanlevering voor het eerst wordt berekend.
        Installatie();
        Levering(3, overslaan: new HashSet<(string, int)> { (Inv, 2) });
        Lever(Inv, _achter[(Inv, 2)], T0 + 3 * Q + 1600);
        Klok(T0 + 3 * Q + 1700);
        var k = Lees(T0 + 2 * Q, T0 + 3 * Q).Single();
        Assert.Equal(("definitief", false, "ontbreekt"), (k.Status, k.Geldig, k.Reden));
    }

    // ================================================================================================ I4: geldig gaat voor ongeldig

    [Fact]
    public void Geldig_record_gaat_voor_een_ongeldig_record_met_dezelfde_period_start()
    {
        Installatie();
        var (p, inv) = Levering(1);
        // Kwartier 1 van het P1-apparaat: eerst een opgeslagen-ongeldig record (typefout in de klok), daarna het goede.
        var kapot = CborTree.Write(Met((CMap)CborTree.Read(P1Q(p, 1)), RecordCodecV1.K.Klok, new CText("ntp")));
        p.Na(kapot);
        Klok(T0 + 2 * Q + 50);
        Assert.Equal(StoreOutcome.OpgeslagenOngeldig, Assert.IsType<StoreOutcome.Stored>(_store.Store(P1, kapot)).Marker);
        Lever(P1, P1Q(p, 1), T0 + 2 * Q + 60);
        Lever(Inv, InvQ(inv, 1), T0 + 2 * Q + 60);
        Klok(T0 + 2 * Q + 1600);
        var k = Lees(T0 + Q, T0 + 2 * Q).Single();
        Assert.True(k.Geldig, k.Reden);
        Assert.Equal(5UL, k.Rollen.Single(r => r.Rol == "net.afname").Herkomst!.Seq);
    }

    // ================================================================================================ I5: overlevende mutanten

    [Fact]
    public void Gat_gaat_voor_ontbreekt()
    {
        // M2: het P1-apparaat ontbreekt (nog), de omvormer meldt een gat: reden gat, en er wordt alleen op P1 gewacht.
        Installatie();
        Levering(2, overslaan: new HashSet<(string, int)> { (Inv, 1), (P1, 1) });
        var g = RecordCodecV1.Encode(new RecordV1
        {
            DeviceId = Inv, Epoch = 22, Seq = 1, PrevHash = [],
            Gap = new GapV1(GapKind.Time, null, (ulong)(T0 + Q), (ulong)(T0 + 2 * Q - 1), "stroomuitval"),
        });
        Lever(Inv, g, T0 + 2 * Q + 120);
        Klok(T0 + 2 * Q + 300);
        var k = Lees(T0 + Q, T0 + 2 * Q).Single();
        Assert.Equal(("voorlopig", false, "gat"), (k.Status, k.Geldig, k.Reden));
        Assert.Equal([P1], k.WachtOp);
    }

    [Fact]
    public void Verouderde_tellertoestand_wordt_niet_hergebruikt()
    {
        // M25: van kwartier 2 tot 3 heeft het PV-veld geen kanaal (geen kritieke wijziging 's nachts). In kwartier 3 komt
        // de begingrens uit het record van kwartier 2, niet uit de toestand van kwartier 1.
        long[] pv = [700, 800, 900, 1000, 1100, 1200, 1300, 1400];
        Installatie();
        _store.NieuweBeschrijving("huis", Beschrijving() with { Pv = [new PvRol(0, Koppeling.Dc, null)] }, T0 + 2 * Q);
        _store.NieuweBeschrijving("huis", Beschrijving(), T0 + 3 * Q);
        var p = new Apparaat(P1, 11);
        var inv = new Apparaat(Inv, 21);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(Inv, inv.D(InvBeschrijving()), T0 - 3000);
        for (var i = -1; i < 4; i++)
        {
            Lever(P1, P1Q(p, i), T0 + (i + 1) * Q + 60);
            Lever(Inv, InvQ(inv, i, pv: pv), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + 4 * Q + 1600);
        var k = Lees(T0, T0 + 4 * Q);
        Assert.DoesNotContain(k[2].Rollen, r => r.Rol == "pv.0");
        Assert.Equal(new StandUit(1000, 1001), k[3].Rollen.Single(r => r.Rol == "pv.0").Begin);
    }

    [Fact]
    public void V0_pv_is_overdag_kritiek()
    {
        // M5: overdag maakt een pv_ac-status die niet ok is het kwartier ongeldig.
        var begin = T0 + 12 * 3600;
        Assert.False(Nacht.IsNacht(begin * 1000));
        V0Installatie(begin);
        var keten = new V0Keten();
        Lever(V0Dev, keten.Q(begin - Q, V0K(10000, 5000, 2000, 1000, 60)), begin + 60);
        Lever(V0Dev, keten.Q(begin, V0K(10100, 5000, 2100, 1000, 60)), begin + Q + 60);
        Lever(V0Dev, keten.Q(begin + Q, V0K(10200, 5000, 2200, 1000, 60, pvAc: "token-verlopen")), begin + 2 * Q + 60);
        Klok(begin + 2 * Q + 4200 + 10);
        var k = LeesV0(begin, begin + 2 * Q);
        Assert.All(k, x => Assert.Equal("definitief", x.Status));
        Assert.True(k[0].Geldig, k[0].Reden);
        Assert.Equal((false, "auth"), (k[1].Geldig, k[1].Reden));
    }

    [Fact]
    public void V0_vorig_record_met_een_onbruikbare_status_geeft_geen_delta()
    {
        // M21: in kwartier 0 meldt p1_import token-verlopen; de eindstand daarvan is geen begin voor kwartier 1.
        V0Installatie(T0);
        var keten = new V0Keten();
        for (var i = -1; i < 2; i++)
        {
            Lever(V0Dev, keten.Q(T0 + i * Q, V0Kanalen(i + 1, i == 0 ? "token-verlopen" : "ok")), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + 2 * Q + 1600);
        var k = LeesV0(T0, T0 + 2 * Q);
        Assert.Equal((false, "auth"), (k[0].Geldig, k[0].Reden));
        Assert.Equal((false, "ontbreekt"), (k[1].Geldig, k[1].Reden));
        Assert.Equal("ontbreekt (vorig kwartier)", k[1].Rollen.Single(r => r.Rol == "net.afname").Reden);
    }

    [Fact]
    public void Nieuwe_epoch_zet_de_telescopische_afvoer_opnieuw()
    {
        // M15: na een herstart (epoch 22) begint M opnieuw op S_lo van de begingrens: H = 1 301 − 1 000 = 301 (zonder: 300).
        Installatie();
        var (p, _) = Levering(2);
        var nieuw = new Apparaat(Inv, 22);
        Lever(Inv, nieuw.D(InvBeschrijving()), T0 + 2 * Q + 70);
        Lever(P1, P1Q(p, 2), T0 + 3 * Q + 60);
        Lever(Inv, InvQ(nieuw, 2), T0 + 3 * Q + 60);
        Klok(T0 + 3 * Q + 1600);
        var k = Lees(T0, T0 + 3 * Q);
        Assert.True(k[2].Geldig, k[2].Reden);
        Assert.Equal((1001m, 301m), (k[1].Resultaat!.Accus[0].M!.Value, k[2].Resultaat!.Accus[0].H!.Value));
    }

    // ================================================================================================ klein

    [Fact]
    public void Achterstand_van_meer_dan_een_batch_wordt_helemaal_bewaard()
    {
        V0Installatie(T0);
        var keten = new V0Keten();
        const int n = InstallatieDienst.BatchGrootte + 100;
        for (var i = -1; i < n; i++)
        {
            Lever(V0Dev, keten.Q(T0 + i * Q, V0K(10000 + 10 * (i + 1), 5000, 2000, 1000, 60)), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + n * Q + 4300);
        var k = LeesV0(T0 + (n - 10) * Q, T0 + n * Q);
        Assert.Equal(10, k.Count);
        Assert.Equal(n, _dienst.BewaardeJson("v0", T0, T0 + n * Q).Count);
        Assert.All(k, x => Assert.Equal("definitief", x.Status));
    }

    [Fact]
    public async Task Registratie_met_te_grote_getallen_is_een_400()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("huis");
        string Json(string capaciteit, string vanaf = "null") =>
            $$"""{"aansluitwaarde_w": 17250, "geldig_vanaf": {{vanaf}}, "accus": [{"koppeling": "dc", "capaciteit_wh": {{capaciteit}}, "reserve_pct": 10, "res_soc_pct": 1, "p_ontlaad_w": 5000, "p_laad_w": 5000}], "pv": []}""";
        foreach (var (cap, vanaf, fout) in new[]
                 {
                     ("1e400", "null", "te groot of te nauwkeurig"), ("2000000", "null", "capaciteit_wh"), ("1e28", "null", "capaciteit_wh"),
                     ("10000.1234567", "null", "decimalen"), ("10000", "1e30", "geldig_vanaf"), ("10000", "1798761600.5", "geldig_vanaf"),
                 })
        {
            var e = Assert.Throws<BeheerException>(() => _dienst.RegistratieUitJson("huis", JsonDocument.Parse(Json(cap, vanaf)).RootElement));
            Assert.Equal(400, e.Status);
            Assert.Contains(fout, e.Message, StringComparison.Ordinal);
        }

        using var beheer = Client(_beheer);
        var r = await beheer.PostAsync("/v1/installaties/huis/registraties", new StringContent(Json("1e400"), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var b = await beheer.PostAsync("/v1/installaties/huis/beschrijvingen",
            new StringContent("{\"impliciet_v0\": true, \"geldig_vanaf\": 1e300}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, b.StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await beheer.PostAsync("/v1/installaties/huis/registraties", new StringContent(Json("1000000"), Encoding.UTF8, "application/json"))).StatusCode);
    }
}
