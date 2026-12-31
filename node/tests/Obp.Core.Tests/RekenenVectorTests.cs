using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Obp.Core.Rekenen;
using static Obp.Core.Tests.RekenenVectoren;

namespace Obp.Core.Tests;

/// <summary>
/// Schrijft en controleert <c>testvectors/v1/correctie.json</c>. Normaal moet het bestand overeenkomen met wat de code nu
/// maakt; met OBP_WRITE_VECTORS=1 wordt het opnieuw geschreven. Elke uitkomst is vóór het schrijven met de hand
/// gecontroleerd (<see cref="RekenenVectoren"/>).
/// </summary>
public class RekenenVectorTests
{
    private sealed class DecimaalNormaal : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(Getallen.Normaal(value).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Monsters als <c>[t_ms, waarde]</c> (of <c>[t_ms, laag, hoog]</c> bij een geïntegreerde teller), zoals in het protocol.</summary>
    private sealed class MonsterAlsLijst : JsonConverter<Monster>
    {
        public override Monster Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var a = JsonSerializer.Deserialize<decimal[]>(ref reader, options)!;
            return a.Length == 2 ? new Monster((long)a[0], a[1]) : new Monster((long)a[0], a[1], a[2]);
        }

        public override void Write(Utf8JsonWriter writer, Monster value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.TMs);
            writer.WriteRawValue(Getallen.Normaal(value.Laag).ToString(CultureInfo.InvariantCulture));
            if (value.Hoog != value.Laag)
            {
                writer.WriteRawValue(Getallen.Normaal(value.Hoog).ToString(CultureInfo.InvariantCulture));
            }

            writer.WriteEndArray();
        }
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new DecimaalNormaal(), new MonsterAlsLijst(), new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    private static object Klok()
    {
        // Apparaat − knooppunt: (0 ms: 1 200 ± 30), (600 000 ms: 1 260 ± 20). Op t = 300 000:
        //   geïnterpoleerd 1 230. Intervallen: 1 200 ± (30 + 0,0001 × 300 000 = 60) = [1 140, 1 260];
        //   1 260 ± (20 + 30 = 50) = [1 210, 1 310]. Doorsnede [1 210, 1 260] → u = max(1 230 − 1 210, 1 260 − 1 230) = 30.
        // Meter − knooppunt: (0: −300 ± 1 000) → op 300 000: −300 ± 1 030.
        // X tegenover meter: 1 230 − (−300) = 1 530, u = 30 + 1 030 = 1 060 (≤ klok_max 2 000).
        KlokMeting[] x = [new(0, 1200, 30), new(600_000, 1260, 20)];
        KlokMeting[] meter = [new(0, -300, 1000)];
        var sx = Klokmodel.Schat(x, 300_000);
        var sm = Klokmodel.Schat(meter, 300_000);
        var tot = Klokmodel.TegenoverMeter(sx, sm);
        Assert.Equal(new KlokSchatting(1230m, 30m), sx);
        Assert.Equal(new KlokSchatting(-300m, 1030m), sm);
        Assert.Equal(new KlokSchatting(1530m, 1060m), tot);
        Assert.True(tot.BinnenTolerantie(Klokmodel.KlokMaxMs));

        // Drift boven 100 ppm: (0: 0 ± 10) en (100 000: 100 ± 10): 100 ms in 100 s = 1 000 ppm → lege doorsnede.
        KlokMeting[] snel = [new(0, 0, 10), new(100_000, 100, 10)];
        Assert.False(Klokmodel.Schat(snel, 50_000).Geldig);
        // Na een SNTP-stap (segment 1) telt een meting uit segment 0 niet: onbekend.
        Assert.False(Klokmodel.Schat(x, 300_000, segment: 1).Geldig);
        // Ver na de laatste meting: 1 260 ± (20 + 0,0001 × 20 400 000 = 2 040) = 2 060 > klok_max.
        var laat = Klokmodel.Schat(x, 21_000_000);
        Assert.Equal(new KlokSchatting(1260m, 2060m), laat);
        Assert.False(laat.BinnenTolerantie(Klokmodel.KlokMaxMs));

        return new object[]
        {
            new { naam = "twee apparaten", apparaat_min_knooppunt = x, meter_min_knooppunt = meter, t_ms = 300_000L, segment = 0,
                apparaat = sx, meter = sm, tegenover_meter = tot },
            new { naam = "drift boven 100 ppm", apparaat_min_knooppunt = snel, t_ms = 50_000L, segment = 0, apparaat = KlokSchatting.Onbekend },
            new { naam = "ander segment", apparaat_min_knooppunt = x, t_ms = 300_000L, segment = 1, apparaat = KlokSchatting.Onbekend },
            new { naam = "lang na de laatste meting", apparaat_min_knooppunt = x, t_ms = 21_000_000L, segment = 0, apparaat = laat },
        };
    }

    private static object Standen()
    {
        var lijst = new List<object>();

        // 1. Klokafwijking toegepast (zie RekenenVectoren.TweeApparaten).
        var b0 = Jan1;
        lijst.Add(Reeks("apparaat met klokafwijking 1 500 ± 400 ms", XOntladen, [(b0, XKlok, XMonsters(b0, 1000)), (b0 + Q, XKlok, XMonsters(b0 + Q, 1500))],
            [new Stand(1000, 1030), new Stand(1500, 1530)]));
        lijst.Add(Reeks("zelfde monsters zonder klokcorrectie", XOntladen, [(b0, KlokSchatting.Nul, XMonsters(b0, 1000))], [new Stand(990, 1010)]));

        // 2. Dagteller met reset in het grensvenster (zie RekenenVectoren.DagtellerStanden).
        lijst.Add(Reeks("dagteller met reset om middernacht", Dagteller,
            DagtellerGrenzen().Select(g => (g.B, KlokSchatting.Nul, g.Monsters)).ToList(),
            [new Stand(6700, 6900), new Stand(7400, 7600, 0, 200), new Stand(8600, 8800, 200, 200)]));

        // 3. Dagreset tussen twee vensters: het kwartier ervoor is niet te bepalen (onderbroken), het volgende wel.
        //    b₀: S_lo = 7 400, S_hi = 7 500 + 100 = 7 600. b₁: monsters 300/400 < 7 500 → onderbroken; basis += 7 500.
        //    S_lo(b₁) = 7 500 + 300 = 7 800; S_hi(b₁) = 7 500 + 400 + 100 = 8 000.
        var b = Jan1Middernacht;
        var tussen = Reeks("dagreset tussen de vensters", Dagteller with { MaxVermogenW = null },
        [
            (b - Q, KlokSchatting.Nul, [new(b - Q - 5_000, 7400), new(b - Q + 65_000, 7500)]),
            (b, KlokSchatting.Nul, [new(b - 5_000, 300), new(b + 65_000, 400)]),
        ], [new Stand(7400, 7600), new Stand(7800, 8000)], onderbrokenBij: 1);
        lijst.Add(tussen);

        // 4. Reset binnen een venster zonder bekend maximumvermogen: niet te overbruggen → reden "reset".
        var (zonderP, _) = StandInterval.Grens(TellerToestand.Leeg, Dagteller with { MaxVermogenW = null }, b, KlokSchatting.Nul,
            DagtellerGrenzen()[1].Monsters);
        Assert.Equal(new GrensUitkomst(null, "reset"), zonderP);
        lijst.Add(new { naam = "reset zonder maximumvermogen", kanaal = Dagteller with { MaxVermogenW = null },
            grenzen = new[] { new { b_ms = b, klok = KlokSchatting.Nul, monsters = DagtellerGrenzen()[1].Monsters, verwacht = zonderP } } });

        // 5. Omslaande teller (wrap 65 536, resolutie 1): 65 530 → 4 → 10.
        //    S_lo(b) = 65 530 (b − 1 s); S_hi(b) = eerste t ≥ b → 65 536 + 4 (b + 1 s) + 1 = 65 541.
        var wrap = new KanaalEigenschappen(0, 1m, 65536m);
        lijst.Add(Reeks("omslaande teller", wrap,
            [(b, KlokSchatting.Nul, [new(b - 1_000, 65530), new(b + 1_000, 4), new(b + 2_000, 10)])], [new Stand(65530, 65541)]));

        // 6. Geïntegreerde teller (laagste/hoogste stand van het apparaat), vertraging 0, resolutie 0:
        //    S_lo(b) = laag van (b − 1 s) = 1 000; S_hi(b) = hoog van (b + 1 s) = 1 012.
        lijst.Add(Reeks("geïntegreerde teller", new KanaalEigenschappen(),
            [(b, KlokSchatting.Nul, [new(b - 1_000, 1000, 1004), new(b + 1_000, 1003, 1012)])], [new Stand(1000, 1012)]));

        // 7. Teller zonder reset die terugloopt: ongeldig (teller-terug). Geen monster na b + vertraging: ontbreekt.
        var (terug, _) = StandInterval.Grens(TellerToestand.Leeg, new KanaalEigenschappen(), b, KlokSchatting.Nul,
            [new(b - 1_000, 500), new(b + 1_000, 400)]);
        Assert.Equal("teller-terug", terug.Reden);
        var (ontbreekt, _) = StandInterval.Grens(TellerToestand.Leeg, new KanaalEigenschappen(60_000), b, KlokSchatting.Nul,
            [new(b - 1_000, 500), new(b + 30_000, 500)]);
        Assert.Equal("ontbreekt", ontbreekt.Reden);
        lijst.Add(new { naam = "teller loopt terug", kanaal = new KanaalEigenschappen(), grenzen = new[] {
            new { b_ms = b, klok = KlokSchatting.Nul, monsters = new Monster[] { new(b - 1_000, 500), new(b + 1_000, 400) }, verwacht = terug } } });
        lijst.Add(new { naam = "geen monster na b + vertraging", kanaal = new KanaalEigenschappen(60_000), grenzen = new[] {
            new { b_ms = b, klok = KlokSchatting.Nul, monsters = new Monster[] { new(b - 1_000, 500), new(b + 30_000, 500) }, verwacht = ontbreekt } } });
        return lijst;
    }

    private static object Reeks(string naam, KanaalEigenschappen kanaal,
        IReadOnlyList<(long B, KlokSchatting Klok, IReadOnlyList<Monster> Monsters)> grenzen, Stand[] verwacht, int onderbrokenBij = -1)
    {
        var uit = StandInterval.Reeks(kanaal, grenzen);
        for (var i = 0; i < verwacht.Length; i++)
        {
            Assert.Equal(new GrensUitkomst(verwacht[i], null, i == onderbrokenBij), uit[i]);
        }

        return new
        {
            naam,
            kanaal,
            grenzen = grenzen.Select((g, i) => new { b_ms = g.B, klok = g.Klok, monsters = g.Monsters, verwacht = uit[i] }),
        };
    }

    private static object NachtVectoren()
    {
        // Met de hand: sin h = sin φ sin δ + cos φ cos δ cos H (δ = −23,44° op 21 december, +23,44° op 21 juni).
        //  2027-12-21 17:00 Z: zonnemiddag op 3,35° O ≈ 11:45 Z → H ≈ 78,75°; op 50,75° N:
        //    0,7744 × −0,3978 + 0,6328 × 0,9175 × 0,1951 = −0,195 → h ≈ −11,2°: nacht.
        //  2027-12-21 16:00 Z: H ≈ 63,75° → −0,308 + 0,5806 × 0,4423 = −0,051 → h ≈ −2,9°: geen nacht.
        //  2027-06-21 23:30 Z: rond zonnemiddernacht; hoogste punt 53,55° N: h = φ + δ − 90 ≈ −13°: nacht.
        //  2027-06-21 20:00 Z: zon rond de horizon in het westen: geen nacht.
        //  2027-03-20 04:30 Z: δ ≈ 0; op 7,25° O H ≈ −103° aan het eind van het kwartier; 53,55° N: 0,594 × −0,225 → −7,7°: nacht.
        //  2027-03-20 05:30 Z: h ≈ −1° : geen nacht.  KNMI-instraling 0 maakt 16:00 Z wél nacht.
        (string Iso, bool Knmi, bool Nacht)[] gevallen =
        [
            ("2027-12-21T17:00:00Z", false, true), ("2027-12-21T16:00:00Z", false, false), ("2027-06-21T23:30:00Z", false, true),
            ("2027-06-21T20:00:00Z", false, false), ("2027-03-20T04:30:00Z", false, true), ("2027-03-20T05:30:00Z", false, false),
            ("2027-12-21T16:00:00Z", true, true), ("2027-01-01T00:00:00Z", false, true), ("2027-01-01T11:00:00Z", false, false),
        ];
        return gevallen.Select(g =>
        {
            var t = DateTimeOffset.Parse(g.Iso, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
            Assert.True(Nacht.IsNacht(t, g.Knmi) == g.Nacht, g.Iso);
            return new { period_start_ms = t, utc = g.Iso, knmi_instraling_nul = g.Knmi, nacht = g.Nacht };
        }).ToList();
    }

    private static object PvAc()
    {
        var a = EnvoyAflezingen();
        var b0 = Jun21Dag;
        var b1 = Jun21Dag + Q;
        var gevallen = new List<object>();

        void Geval(string naam, IReadOnlyList<Monster> afl, KlokSchatting klok, bool zonOp, decimal wh, string bron)
        {
            var r = PvGrens.Ac(afl, b0, b1, 1_200_000, klok, 1m, 3800m, zonOp);
            Assert.Equal((wh, bron), r);
            gevallen.Add(new { naam, aflezingen = afl, b0_ms = b0, b1_ms = b1, vertraging_ms = 1_200_000L, klok, resolutie = 1m,
                nominaal_w = 3800m, zon_op = zonOp, wh = r.Wh, bron = r.Bron });
        }

        // Met klok (1 000 ± 500): 13 900 + 1 − 12 000 = 1 901 (zie het pot-geval Envoy).
        Geval("envoy met klokafwijking", a, EnvoyKlok, true, 1901m, "teller");
        // Zonder klokterm: t_j = laatste ≤ b₀ → 12 000; t_k = eerste ≥ b₁ + 1 200 s → (b₁ + 1 201 s, 13 800): 13 800 + 1 − 12 000 = 1 801.
        Geval("envoy zonder klokterm", a, KlokSchatting.Nul, true, 1801m, "teller");
        // Gelijke stand terwijl de zon op is: nominaal 3 800 / 4 = 950.
        Geval("stilstand", a.Select(x => x with { Laag = 12000, Hoog = 12000 }).ToList(), KlokSchatting.Nul, true, 950m, "stilstand");
        // Gelijke stand in de schemering (zon nergens op): 0 + resolutie 1.
        Geval("gelijk in de schemering", a.Select(x => x with { Laag = 12000, Hoog = 12000 }).ToList(), KlokSchatting.Nul, false, 1m, "teller");
        // Geen aflezing na b₁ + L + u: nominaal.
        Geval("geen latere aflezing", a.Take(3).ToList(), KlokSchatting.Nul, true, 950m, "nominaal");
        // Teruglopende stand (firmware-update): nominaal.
        Geval("terugloop", [new(b0 - 1_000, 12000), new(b1 + 1_300_000, 100)], KlokSchatting.Nul, true, 950m, "terugloop");
        return gevallen;
    }

    private static object TermijnVectoren()
    {
        // Envoy: ⌈(1 200 + 900)/900⌉ = 3 → 2 700 + 900 + 600 = 4 200 s (70 min). Alleen directe kanalen: 0 + 900 + 600 = 1 500 s.
        // Bron met 48 h vertraging: 173 700 + 1 500 → begrensd op 48 h = 172 800 s.
        (long V, long R)[][] gevallen = [[(1200, 900), (60, 0)], [(0, 0)], [(172_800, 900)]];
        long[] verwacht = [4200, 1500, 172_800];
        return gevallen.Select((g, i) =>
        {
            Assert.Equal(verwacht[i], Termijn.DefinitiefNaS(g));
            return new { kanalen = g.Select(x => new { vertraging_s = x.V, verversing_s = x.R }), definitief_na_s = verwacht[i] };
        }).ToList();
    }

    private static object RendementVectoren()
    {
        // V14: ΣD 8 000, ΣC 10 000, ΔSoC +2 % (res 1 %), 5 kWh, η_d 0,92: ΔE = (2 − 1)/100 × 5 000 × 0,92 = 46 →
        //   (8 000 + 46)/10 000 = 0,8046 → 0,804. Daling −2 %: ΔE = −(2 + 1)/100 × 5 000 = −150 → 0,785.
        Assert.Equal(0.804m, EtaTabel.V14(8000, 10000, 2, 1, 5000, 0.92m));
        Assert.Equal(0.785m, EtaTabel.V14(8000, 10000, -2, 1, 5000, 0.92m));
        Assert.Null(EtaTabel.V14(0, 0, 0, 1, 5000, 0.92m));
        var tab = EtaTabel.Standaard;
        var onbekend = tab.Voor(Koppeling.Ac, "onbekend-merk", null);
        var v14 = tab.Voor(Koppeling.Ac, "onbekend-merk", null, 0.804m);
        var hoger = tab.Voor(Koppeling.Ac, "onbekend-merk", null, 0.95m);
        var tesla = tab.Voor(Koppeling.Ac, "Tesla", "Powerwall-2");
        var dc = tab.Voor(Koppeling.Dc, "Tesla", "Powerwall-2");
        Assert.Equal((0.85m, 0.92m), (onbekend.Eta, onbekend.EtaD));
        Assert.Equal(0.804m, v14.Eta);
        Assert.Equal(0.85m, hoger.Eta); // V14 verhoogt nooit
        Assert.Equal((0.85m, 0.92m), (tesla.Eta, tesla.EtaD)); // nog niet nagelezen: terugval (review K3)
        Assert.Equal((1m, 1m), (dc.Eta, dc.EtaD));
        return new
        {
            eta_tabel = tab.Versie,
            v14 = new object[]
            {
                new { som_ontladen_wh = 8000m, som_geladen_wh = 10000m, delta_soc_pct = 2m, res_soc_pct = 1m, capaciteit_wh = 5000m, eta_d = 0.92m, gemeten = 0.804m },
                new { som_ontladen_wh = 8000m, som_geladen_wh = 10000m, delta_soc_pct = -2m, res_soc_pct = 1m, capaciteit_wh = 5000m, eta_d = 0.92m, gemeten = 0.785m },
            },
            opzoeken = new object[]
            {
                new { koppeling = "ac", merk = "onbekend-merk", model = (string?)null, gemeten_eta = (decimal?)null, eta = 0.85m, eta_d = 0.92m },
                new { koppeling = "ac", merk = "onbekend-merk", model = (string?)null, gemeten_eta = (decimal?)0.804m, eta = 0.804m, eta_d = 0.92m },
                new { koppeling = "ac", merk = "onbekend-merk", model = (string?)null, gemeten_eta = (decimal?)0.95m, eta = 0.85m, eta_d = 0.92m },
                new { koppeling = "dc", merk = "tesla", model = (string?)"powerwall-2", gemeten_eta = (decimal?)null, eta = 1m, eta_d = 1m },
            },
        };
    }

    internal static string Bouw()
    {
        var doc = new
        {
            _toelichting = "Testvectoren voor de rekenregels van OBP v1 (ontwerp v1 §5, §8, §13). Gegenereerd door " +
                           "node/tests/Obp.Core.Tests/RekenenVectorTests.cs; elke uitkomst is daar met de hand nagerekend. " +
                           "Energie in Wh, SoC in procent, tijden in ms (UTC). Zie README.md.",
            bibliotheek = Getallen.Versie,
            eta_tabel = EtaTabel.Standaard.Versie,
            klok = Klok(),
            standen = Standen(),
            nacht = NachtVectoren(),
            pv_ac = PvAc(),
            termijn = TermijnVectoren(),
            rendement = RendementVectoren(),
            pot = PotGevallen().Select(p => new
            {
                naam = p.Naam,
                toelichting = p.Toelichting,
                installatie = p.Installatie,
                start = p.Start,
                kwartieren = p.Kwartieren.Select((k, i) => new { @in = k, uit = p.Uit[i] }),
                totaal = p.Totaal,
            }).ToList(),
        };
        return JsonSerializer.Serialize(doc, Json) + "\n";
    }

    [Fact]
    public void Vectoren_zijn_actueel()
    {
        var pad = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "v1", "correctie.json");
        var json = Bouw();
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pad)!);
            File.WriteAllText(pad, json);
        }

        Assert.Equal(json, File.ReadAllText(pad));
    }

    [Fact]
    public void Vectoren_lezen_terug_en_geven_dezelfde_uitkomst()
    {
        // Rondgang: de pot-invoer uit het bestand opnieuw doorrekenen moet dezelfde uitkomst geven.
        var pad = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "v1", "correctie.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(pad));
        foreach (var p in doc.RootElement.GetProperty("pot").EnumerateArray())
        {
            var reg = p.GetProperty("installatie").Deserialize<InstallatieRegistratie>(Json)!;
            var start = p.GetProperty("start").Deserialize<PotToestand>(Json)!;
            var kw = p.GetProperty("kwartieren").EnumerateArray().Select(k => k.GetProperty("in").Deserialize<KwartierInvoer>(Json)!).ToList();
            var (uit, _) = Pot.Bereken(reg, start, kw);
            var verwacht = p.GetProperty("kwartieren").EnumerateArray().Select(k => k.GetProperty("uit").GetRawText());
            Assert.Equal(verwacht.Select(Normaliseer), uit.Select(u => Normaliseer(JsonSerializer.Serialize(u, Json))));
        }

        static string Normaliseer(string s) => JsonSerializer.Serialize(JsonDocument.Parse(s).RootElement);
    }
}
