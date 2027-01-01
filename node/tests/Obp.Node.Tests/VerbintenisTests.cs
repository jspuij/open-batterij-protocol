using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Stempels;
using Obp.Node.Storage;
using Obp.Tests.Gedeeld;
using static Obp.Node.Tests.InstallatieTests;

namespace Obp.Node.Tests;

/// <summary>
/// Stap 6 van de bouwvolgorde (ontwerp tijdstempels §6.3, §7) op het knooppunt: de verbintenisregel uit de
/// stempeltabellen, de combinator met reden <c>onverbonden</c> en versie 1.1.0, en de aanvaardingsregels van versies.
/// Stempels worden met de hand gebouwd (zoals de achtergronddienst dat doet) en getekend door de test-TSA.
/// </summary>
public sealed class VerbintenisTests : IDisposable
{
    private readonly List<Omgeving> _omgevingen = [];

    public void Dispose()
    {
        foreach (var o in _omgevingen) o.Dispose();
        SqliteConnection.ClearAllPools();
    }

    private Omgeving Nieuw()
    {
        var o = new Omgeving();
        _omgevingen.Add(o);
        return o;
    }

    /// <summary>Een knooppunt met de installatie "huis" (P1 en omvormer) en twee primaire test-TSA's a en b.</summary>
    internal sealed class Omgeving : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("obp-verb-").FullName;
        public readonly FakeTimeProvider Clock = new(DateTimeOffset.FromUnixTimeSeconds(T0 - 3600));
        public readonly RecordStore Store;
        public readonly InstallatieDienst Dienst;
        public readonly TestTsa A, B;

        public Omgeving()
        {
            Store = new RecordStore(Dir, Clock);
            Dienst = new InstallatieDienst(Store);
            A = new TestTsa(TestPki.Gedeeld("A"), () => Clock.GetUtcNow());
            B = new TestTsa(TestPki.Gedeeld("B"), () => Clock.GetUtcNow(), "1.3.6.1.4.1.99999.2"); // eigen policy: andere TSTInfo dan A
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Dir, recursive: true);
        }

        public void Klok(long s) => Clock.SetUtcNow(DateTimeOffset.FromUnixTimeSeconds(s));

        public void Installatie()
        {
            Klok(T0 - 3600);
            Store.NieuweInstallatie("huis");
            Store.Koppel("huis", P1);
            Store.Koppel("huis", Inv);
            Store.NieuweBeschrijving("huis", Beschrijving(), T0);
            Store.NieuweRegistratie("huis", Registratie, T0);
        }

        public void Lever(string dev, byte[] r, long opS)
        {
            Klok(opS);
            Assert.IsType<StoreOutcome.Stored>(Store.Store(dev, r));
        }

        /// <summary>Bouwt de stempel voor <c>q_einde</c> = <paramref name="kwartier"/> op <paramref name="opS"/>, met tokens van de genoemde diensten.</summary>
        public StempelInfo? Stempel(long kwartier, long opS, params string[] diensten)
        {
            Klok(opS);
            var s = Store.BouwStempel(kwartier, ["a", "b"]);
            if (s is null) return null;
            foreach (var d in diensten) Token(s, d);
            return s;
        }

        public void Token(StempelInfo s, string dienst, TsaGedrag? gedrag = null)
        {
            var tsa = dienst == "a" ? A : B;
            var token = tsa.Token(s.Wortel, null, gedrag ?? TsaGedrag.Goed);
            var g = TokenControle.Controleer(token, s.Wortel, tsa.Pki.Root).Gegevens!;
            Store.BewaarToken(s.Volgnummer, dienst, "primair", "http://" + dienst, g, Clock.GetUtcNow().ToUnixTimeMilliseconds(), "geldig");
        }

        /// <summary>
        /// Beschrijvingen vooraf, dan kwartier −1 … n−1 van beide apparaten een minuut na het einde; op kwartiereinde k + 150 s
        /// een stempel als <paramref name="stempel"/>(k) waar is, met tokens tenzij <paramref name="zonderTokens"/>(k); daarna
        /// <paramref name="na"/>(k).
        /// </summary>
        public void Levering(int n, Func<int, bool> stempel, Func<int, bool>? zonderTokens = null, Action<int>? na = null)
        {
            var p = new Apparaat(P1, 11);
            var inv = new Apparaat(Inv, 21);
            Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
            Lever(Inv, inv.D(InvBeschrijving()), T0 - 3000);
            for (var i = -1; i < n; i++)
            {
                var op = T0 + (i + 1) * Q + 60;
                Lever(P1, P1Q(p, i), op);
                Lever(Inv, InvQ(inv, i), op);
                var k = i + 1;
                if (stempel(k)) Stempel(T0 + k * Q, T0 + k * Q + 150, zonderTokens?.Invoke(k) == true ? [] : ["a", "b"]);
                na?.Invoke(k);
            }
        }

        public List<KwartierUit> Lees(long van, long tot) => Dienst.Kwartieren("huis", van, tot)!.Kwartieren.ToList();
    }

    // ================================================================================================ combinator

    [Fact]
    public void Kwartieren_voor_de_eerste_geslaagde_stempel_blijven_byte_voor_byte_gelijk()
    {
        var zonder = Nieuw();
        zonder.Installatie();
        zonder.Levering(7, _ => false);
        var met = Nieuw();
        met.Installatie();
        met.Levering(7, k => k >= 2); // S₁ op T0 + 2 kwartier + 150 s → regel vanaf kwartier 3

        zonder.Klok(T0 + 7 * Q + 7200);
        met.Klok(T0 + 7 * Q + 7200);
        Assert.Equal(7, zonder.Lees(T0, T0 + 7 * Q).Count);
        var k = met.Lees(T0, T0 + 7 * Q);
        Assert.Equal(7, k.Count);
        var a = zonder.Dienst.BewaardeJson("huis", T0, T0 + 7 * Q);
        var b = met.Dienst.BewaardeJson("huis", T0, T0 + 7 * Q);
        Assert.Equal(a.Take(3), b.Take(3));
        Assert.All(a, j => Assert.DoesNotContain("verbintenisregel", j, StringComparison.Ordinal));
        Assert.All(a, j => Assert.DoesNotContain("verbonden", j, StringComparison.Ordinal));
        Assert.All(k.Take(3), x => Assert.Equal((Combinator.Versie, (bool?)null), (x.Combinator, x.Verbintenisregel)));

        // Onder de regel: zelfde rekenuitkomst, combinatorversie omhoog, en per rol de verbintenis van het record.
        var oud = zonder.Lees(T0, T0 + 7 * Q);
        for (var i = 3; i < 7; i++)
        {
            Assert.Equal(("definitief", true, Combinator.VersieMetVerbintenis, (bool?)true), (k[i].Status, k[i].Geldig, k[i].Combinator, k[i].Verbintenisregel));
            Assert.Equal(oud[i].Resultaat!.Correctie, k[i].Resultaat!.Correctie);
            Assert.All(k[i].Rollen.Where(r => r.Herkomst is not null), r => Assert.Equal(["a", "b"], r.Herkomst!.Verbonden!.Keys));
        }

        var ontladen = k[3].Rollen.Single(r => r.Rol == "accu.0.ontladen").Herkomst!;
        var s = met.Store.Stempels(0, long.MaxValue).Single(x => x.Kwartier == T0 + 4 * Q); // dekt het record van kwartier 3
        Assert.Equal(s.Volgnummer, ontladen.Verbonden!["a"].Stempel);
        Assert.Contains("\"verbintenisregel\":true", b[3], StringComparison.Ordinal);
        Assert.Contains("\"verbonden\":{\"a\":{\"stempel\":", b[3], StringComparison.Ordinal);
    }

    [Fact]
    public void Mislukte_stempel_wordt_binnen_de_termijn_ingehaald_door_de_volgende_stempel()
    {
        var o = Nieuw();
        o.Installatie();
        KwartierUit? v = null;
        o.Levering(7, k => k >= 2, k => k == 5, k =>
        {
            // Zolang de termijn loopt, is kwartier 4 voorlopig: het record is binnen maar niet verbonden.
            if (k != 5) return;
            o.Klok(T0 + 5 * Q + 600);
            v = o.Lees(T0 + 4 * Q, T0 + 5 * Q).Single();
        }); // de stempel voor het einde van kwartier 4 krijgt geen token
        Assert.Equal(("voorlopig", false, "onverbonden"), (v!.Status, v.Geldig, v.Reden));

        // De volgende stempel (q_einde + 17,5 min) dekt het record van kwartier 4 via zijn nieuwe top, vóór de definitieve
        // termijn (q_einde + 25 min): kwartier 4 telt.
        o.Klok(T0 + 7 * Q + 7200);
        var k = o.Lees(T0, T0 + 7 * Q);
        Assert.All(k, x => Assert.Equal(("definitief", true), (x.Status, x.Geldig)));
        var s6 = o.Store.Stempels(0, long.MaxValue).Single(x => x.Kwartier == T0 + 6 * Q);
        Assert.Contains(k[4].Rollen, r => r.Herkomst?.Seq == 7 && r.Herkomst.Verbonden!["b"].Stempel == s6.Volgnummer);
    }

    [Fact]
    public void Twee_mislukte_stempels_maken_het_kwartier_onverbonden()
    {
        var o = Nieuw();
        o.Installatie();
        o.Levering(7, k => k >= 2, k => k is 5 or 6);
        o.Klok(T0 + 7 * Q + 7200);
        var k = o.Lees(T0, T0 + 7 * Q);
        Assert.True(k[3].Geldig);
        Assert.Equal(("definitief", false, "onverbonden"), (k[4].Status, k[4].Geldig, k[4].Reden));
        Assert.Contains(k[4].Details, d => d.Contains("onverbonden", StringComparison.Ordinal));
        // Zoals bij een echt ontbrekend record mist kwartier 5 dan zijn begingrens (de tellertoestand van kwartier 4 is
        // leeg); kwartier 6 is weer geldig, met de records gedekt door de stempel van q_einde 7.
        Assert.Equal((false, "ontbreekt"), (k[5].Geldig, k[5].Reden));
        Assert.All(k[5].Rollen.Where(r => r.Rol.StartsWith("net.", StringComparison.Ordinal)), r => Assert.Null(r.Begin));
        Assert.Equal(("definitief", true), (k[6].Status, k[6].Geldig));
    }

    [Fact]
    public void Een_primaire_dienst_te_laat_maakt_het_kwartier_onverbonden()
    {
        var o = Nieuw();
        o.Installatie();
        var laat = new List<StempelInfo>();
        // Stempels 5 en 6: a meteen, b pas na de definitieve termijn van kwartier 4.
        o.Levering(7, k => k is >= 2 and not (5 or 6), na: k =>
        {
            if (k is 5 or 6) laat.Add(o.Stempel(T0 + k * Q, T0 + k * Q + 150, "a")!);
        });
        o.Klok(T0 + 7 * Q + 700);
        foreach (var s in laat) o.Token(s, "b");
        o.Klok(T0 + 7 * Q + 7200);
        var k = o.Lees(T0, T0 + 7 * Q);
        Assert.Equal((false, "onverbonden"), (k[4].Geldig, k[4].Reden));
        Assert.Equal((false, "ontbreekt"), (k[5].Geldig, k[5].Reden)); // begingrens uit kwartier 4 ontbreekt
        Assert.True(k[6].Geldig);
    }

    [Fact]
    public void Uitzetten_na_aanzetten_maakt_volgende_kwartieren_onverbonden()
    {
        var o = Nieuw();
        o.Installatie();
        o.Levering(7, k => k is >= 2 and <= 4); // daarna geen stempels meer
        o.Klok(T0 + 7 * Q + 7200);
        var k = o.Lees(T0, T0 + 7 * Q);
        Assert.All(k.Take(4), x => Assert.True(x.Geldig));
        Assert.All(k.Skip(4), x => Assert.Equal(("definitief", false, "onverbonden", (bool?)true), (x.Status, x.Geldig, x.Reden, x.Verbintenisregel)));
    }

    [Fact]
    public void Impliciete_v0_beschrijving_onder_de_regel_gebruikt_het_apparaat_uit_de_versie()
    {
        var o = Nieuw();
        o.Klok(T0 - 3600);
        o.Store.NieuweInstallatie("v0");
        o.Store.Koppel("v0", V0Dev);
        o.Klok(T0 - 3500);
        o.Store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, T0);
        o.Store.NieuweRegistratie("v0", V0Registratie, T0);
        var prev = Array.Empty<byte>();
        for (var i = -1; i < 5; i++)
        {
            var r = V0Q(7, (ulong)(i + 2), prev, T0 + i * Q, V0Kanalen(i + 1));
            o.Lever(V0Dev, r, T0 + (i + 1) * Q + 60);
            prev = SHA256.HashData(r);
            if (i + 1 >= 1) o.Stempel(T0 + (i + 1) * Q, T0 + (i + 1) * Q + 150, "a", "b");
        }

        // Een tweede v0-apparaat koppelen verandert niets aan de vastgelegde versie (onder de regel).
        o.Klok(T0 + 5 * Q + 200);
        o.Store.Koppel("v0", "obp-0000000000ff");
        o.Klok(T0 + 5 * Q + 7200);
        var k = new InstallatieDienst(o.Store).Kwartieren("v0", T0, T0 + 5 * Q)!.Kwartieren;
        Assert.Equal(5, k.Count);
        Assert.All(k, x => Assert.Equal(("v0", "definitief"), (x.Rekenwijze, x.Status)));
        Assert.All(k.Take(2), x => Assert.Equal(Combinator.Versie, x.Combinator));
        Assert.All(k.Skip(2), x => Assert.Equal((Combinator.VersieMetVerbintenis, true), (x.Combinator, x.Geldig)));
        Assert.All(k.Skip(2), x => Assert.Contains(x.Rollen, r => r.Herkomst?.Verbonden?.Count == 2));
    }

    // ================================================================================================ dekking in de opslag

    [Fact]
    public void Dekking_via_een_latere_top_en_niet_over_een_gat_in_de_keten()
    {
        var o = Nieuw();
        var p = new Apparaat(P1, 11);
        var r = new List<byte[]> { p.D(P1Beschrijving()) };
        for (var i = 0; i < 5; i++) r.Add(P1Q(p, i)); // seq 1 (d), 2 … 6 voor kwartier 0 … 4
        const long B = T0 + 6 * Q; // alles na het einde van de kwartieren
        o.Lever(P1, r[0], B);
        o.Lever(P1, r[1], B + 60);
        o.Lever(P1, r[2], B + 70);
        o.Lever(P1, r[4], B + 80); // seq 4 ontbreekt nog: toppen 3 en 5
        var s1 = o.Stempel(B + Q, B + Q + 150, "a", "b")!;
        Assert.Equal([3UL, 5UL], o.Store.Bladen(s1.Volgnummer).Where(b => b.Soort == "keten").Select(b => ((KetenBlad)Blad.Decode(b.Blad)).Seq).Order());

        var bron = o.Store.VerbintenisBron()!;
        Assert.Equal(2, bron.Record(P1, 11, 2, long.MaxValue).Count);  // alleen via top 3: de keten naar top 5 heeft een gat
        Assert.Equal(2, bron.Record(P1, 11, 5, long.MaxValue).Count);
        Assert.Empty(bron.Record(P1, 11, 4, long.MaxValue));

        // seq 4 komt na de stempel: top 5 was al gedekt, dus geen nieuw blad, maar de keten 4 → 5 sluit nu en eindigt in
        // de hash uit het blad: 4 is gedekt door stempel 1, beschikbaar vanaf de ontvangst van 4.
        o.Lever(P1, r[3], B + Q + 200);
        Assert.Null(o.Stempel(B + 2 * Q, B + 2 * Q + 150, "a", "b"));
        var l4 = o.Store.VerbintenisBron()!.Record(P1, 11, 4, long.MaxValue);
        Assert.Equal([s1.Volgnummer, s1.Volgnummer], l4.Select(x => x.Stempel));
        Assert.All(l4, x => Assert.Equal((B + Q + 200) * 1000, x.BeschikbaarMs));
        Assert.Equal(4, o.Store.VerbintenisBron()!.Record(P1, 11, 2, long.MaxValue).Count); // nu via top 3 en top 5

        o.Lever(P1, r[5], B + 2 * Q + 200); // seq 6: nieuwe top
        var s3 = o.Stempel(B + 3 * Q, B + 3 * Q + 150, "a", "b")!;
        Assert.Equal([6UL], o.Store.Bladen(s3.Volgnummer).Where(b => b.Soort == "keten").Select(b => ((KetenBlad)Blad.Decode(b.Blad)).Seq));
        var l = o.Store.VerbintenisBron()!.Record(P1, 11, 4, long.MaxValue);
        Assert.Equal(4, l.Count);
        Assert.All(l.Where(x => x.Stempel == s3.Volgnummer), x => Assert.Equal((B + 3 * Q + 150) * 1000, x.BeschikbaarMs));
        // totMs begrenst op genTime + accuracy (0,5 s): alleen stempel 1 telt dan.
        Assert.Equal([s1.Volgnummer], o.Store.VerbintenisBron()!.Record(P1, 11, 4, (B + 3 * Q + 150) * 1000).Select(x => x.Stempel).Distinct());
    }

    [Fact]
    public void Zonder_geslaagde_stempel_is_er_geen_verbintenisbron()
    {
        var o = Nieuw();
        var p = new Apparaat(P1, 11);
        o.Lever(P1, p.D(P1Beschrijving()), T0);
        Assert.Null(o.Store.VerbintenisBron());
        var s = o.Stempel(T0 + Q, T0 + 150)!; // stempel zonder token
        Assert.Null(o.Store.VerbintenisBron());
        o.Token(s, "a");
        var b = o.Store.VerbintenisBron()!;
        Assert.Equal([s.Volgnummer], b.EersteGeslaagde.Select(t => t.Stempel));
        Assert.Equal(["a", "b"], b.Primair.Single().Primair);
    }

    // ================================================================================================ versies

    [Fact]
    public void Review_B5_installatie_na_S1_begint_pas_bij_het_eerste_kwartier_met_een_verbonden_beschrijving()
    {
        var o = Nieuw();
        o.Installatie();
        o.Levering(5, k => k >= 1);
        var waarschuwingen = new List<string>();
        var dienst = new InstallatieDienst(o.Store, new LijstLogger(waarschuwingen));
        o.Klok(T0 + 6 * Q);
        o.Store.NieuweInstallatie("nieuw");
        o.Store.Koppel("nieuw", V0Dev);
        o.Store.NieuweBeschrijving("nieuw", ImplicieteV0.Beschrijving, null); // geldig_vanaf T0 + 8Q, nog niet verbonden

        // Nooit verbonden: geen kwartieren (vroeger: elk kwartier definitief 'intern', met een waarschuwing per kwartier).
        o.Klok(T0 + 20 * Q);
        Assert.Empty(dienst.Kwartieren("nieuw", T0 + 8 * Q, T0 + 20 * Q)!.Kwartieren);
        Assert.Empty(waarschuwingen);

        // Verbonden door de stempel van q_einde T0 + 20Q: de installatie begint op het eerste kwartier daarna.
        o.Stempel(T0 + 20 * Q, T0 + 20 * Q + 150, "a", "b");
        o.Klok(T0 + 30 * Q);
        var k = dienst.Kwartieren("nieuw", T0 + 8 * Q, T0 + 28 * Q)!.Kwartieren;
        Assert.Equal(T0 + 21 * Q, k[0].PeriodStart);
        Assert.DoesNotContain(k, x => x.Reden == "intern");
        Assert.Empty(waarschuwingen);
    }

    private sealed class LijstLogger(List<string> lijst) : Microsoft.Extensions.Logging.ILogger<InstallatieDienst>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning) lijst.Add(formatter(state, exception));
        }
    }

    [Fact]
    public void Aanvaarding_met_stempels_vraagt_een_half_uur_na_de_volgende_kwartiergrens()
    {
        var o = Nieuw();
        o.Klok(T0 - 3600);
        o.Store.NieuweInstallatie("huis");
        o.Store.Koppel("huis", P1);
        o.Store.Koppel("huis", Inv);
        o.Klok(T0 + 300); // 00:05
        Assert.Equal(T0 + 2 * Q, o.Store.VroegsteGeldigVanaf()); // zonder stempels: aanmaken + 1 kwartier → 00:30
        o.Store.StempelsAan = true;
        Assert.Equal(T0 + 3 * Q, o.Store.VroegsteGeldigVanaf()); // 00:15 + 30 min = 00:45
        var e = Assert.Throws<BeheerException>(() => o.Store.NieuweRegistratie("huis", Registratie, T0 + 2 * Q));
        Assert.Equal(400, e.Status);
        o.Store.NieuweRegistratie("huis", Registratie, T0 + 3 * Q);
        o.Klok(T0 + Q); // precies op een grens: die grens zelf
        Assert.Equal(T0 + 3 * Q, o.Store.VroegsteGeldigVanaf());
    }

    [Fact]
    public void Impliciete_beschrijving_vraagt_met_stempels_precies_een_v0_apparaat_en_legt_het_vast()
    {
        var o = Nieuw();
        o.Klok(T0 - 3600);
        o.Store.NieuweInstallatie("v0");
        o.Store.StempelsAan = true;
        var e = Assert.Throws<BeheerException>(() => o.Store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, null));
        Assert.Equal(409, e.Status);
        o.Klok(T0 - 3100);
        o.Store.Koppel("v0", V0Dev);
        o.Klok(T0 - 3000);
        o.Store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, null);
        o.Klok(T0 - 2900);
        o.Store.Koppel("v0", "obp-0000000000ff");
        Assert.Equal(409, Assert.Throws<BeheerException>(() => o.Store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, null)).Status);

        // Het versieblad legt het v0-apparaat vast dat er bij het aanmaken van de versie was.
        o.Lever(V0Dev, V0Q(7, 1, [], T0 - 3600, V0Kanalen(0)), T0 - 2000);
        var s = o.Stempel(T0, T0 + 150, "a", "b")!;
        var versie = o.Store.Bladen(s.Volgnummer).Select(b => Blad.Decode(b.Blad)).OfType<VersieBlad>().Single();
        Assert.Equal((VersieBlad.Beschrijving, V0Dev), (versie.Versiesoort, versie.DeviceId));
    }

    [Fact]
    public void Lees_api_toont_verbintenis_en_geldig_vanaf_eff_alleen_met_stempels()
    {
        var o = Nieuw();
        o.Installatie();
        var opties = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var zonder = JsonSerializer.Serialize(o.Dienst.Detail("huis"), opties);
        Assert.Contains("\"verbintenis\":null", zonder, StringComparison.Ordinal);
        Assert.DoesNotContain("geldig_vanaf_eff", zonder, StringComparison.Ordinal);

        // S₁ bevat beide versies (overgangsregel); een nieuwe registratie daarna wordt verbonden door de volgende stempel.
        var p = new Apparaat(P1, 11);
        o.Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        var s1 = o.Stempel(T0, T0 + 150, "a", "b")!;
        o.Klok(T0 + 200);
        var nieuw = o.Store.NieuweRegistratie("huis", Registratie with { AansluitwaardeW = 11000 }, null);
        Assert.Equal(T0 + 3 * Q, nieuw.GeldigVanaf);
        o.Klok(T0 + 300);
        var tussen = o.Dienst.Detail("huis")!;
        Assert.Equal(new Effectief(null), tussen.Registraties[1].GeldigVanafEff); // nog niet verbonden

        var s2 = o.Stempel(T0 + Q, T0 + Q + 150, "a", "b")!;
        var d = o.Dienst.Detail("huis")!;
        Assert.Equal(s1.Volgnummer, d.Beschrijvingen[0].Verbintenis!["a"].Stempel);
        Assert.Equal(new Effectief(T0), d.Beschrijvingen[0].GeldigVanafEff);
        Assert.Equal(s2.Volgnummer, d.Registraties[1].Verbintenis!["b"].Stempel);
        Assert.Equal(new Effectief(T0 + 3 * Q), d.Registraties[1].GeldigVanafEff);
        var json = JsonSerializer.Serialize(d, opties);
        Assert.Contains("\"geldig_vanaf_eff\":null", JsonSerializer.Serialize(tussen, opties), StringComparison.Ordinal);
        Assert.Contains($"\"geldig_vanaf_eff\":{T0 + 3 * Q}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Versie_die_na_het_begin_van_het_kwartier_verbonden_raakt_gaat_later_in()
    {
        var o = Nieuw();
        o.Installatie();
        var p = new Apparaat(P1, 11);
        o.Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        o.Stempel(T0, T0 + 150, "a", "b");
        o.Klok(T0 + 200);
        o.Store.NieuweRegistratie("huis", Registratie with { AansluitwaardeW = 11000 }, T0 + 3 * Q);
        // De stempels van 00:15 en 00:30 mislukken; pas die van 00:45 (na het begin van kwartier 3) verbindt de versie.
        o.Stempel(T0 + Q, T0 + Q + 150);
        o.Stempel(T0 + 2 * Q, T0 + 2 * Q + 150);
        var s = o.Stempel(T0 + 3 * Q, T0 + 3 * Q + 150, "a", "b")!;
        Assert.Contains(o.Store.Bladen(s.Volgnummer), b => b.Soort == "versie");
        var d = o.Dienst.Detail("huis")!;
        Assert.Equal(new Effectief(T0 + 4 * Q), d.Registraties[1].GeldigVanafEff);
    }
}
