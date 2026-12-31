using Obp.Core.Rekenen;

namespace Obp.Core.Tests;

/// <summary>
/// De gevallen van <c>testvectors/v1/correctie.json</c> (ontwerp v1 §13). Elk geval rekent met de bibliotheek en
/// controleert de uitkomst tegen getallen die hieronder met de hand zijn uitgerekend; pas daarna gaat het naar het
/// vectorbestand. Energie in Wh, SoC in procent, tijden in ms (UTC).
/// </summary>
internal static class RekenenVectoren
{
    // 2027-01-01 00:00 UTC: winternacht. 11:00 UTC: winterdag. 23:00 UTC: lokale middernacht (CET).
    internal const long Jan1 = 1798761600000;
    internal const long Jan1Dag = 1798801200000;
    internal const long Jan1Middernacht = 1798844400000;

    // 2027-06-21 10:00 UTC: zomerdag.
    internal const long Jun21Dag = 1813572000000;
    internal const long Q = Getallen.KwartierMs;

    internal static TellerKwartier Ex(decimal begin, decimal eind) => TellerKwartier.Exact(begin, eind);

    internal static TellerKwartier Iv(decimal bLo, decimal bHi, decimal eLo, decimal eHi) => new(new Stand(bLo, bHi), new Stand(eLo, eHi));

    internal static AccuKwartier Stil(decimal stand = 0, decimal soc = 60) => new(Ex(stand, stand), Ex(stand, stand), soc);

    /// <summary>DC-accu: 10 kWh, reserve 10 %, SoC-resolutie 1 %, 5 kW. cap(60 %) = (60 − 1 − 10)/100 × 10 000 = 4 900.</summary>
    internal static readonly AccuRegistratie Dc10 = new(Koppeling.Dc, 10000m, 10m, 1m, 5000m, 5000m);

    /// <summary>AC-accu van een onbekend merk (terugval η 0,85, η_d 0,92): 5 kWh, reserve 10 %, res 1 %, 2,4 kW.
    /// cap(60 %) = 0,92 × (60 − 1 − 10)/100 × 5 000 = 0,92 × 2 450 = 2 254.</summary>
    internal static AccuRegistratie Ac5()
    {
        var r = EtaTabel.Standaard.Voor(Koppeling.Ac, "onbekend-merk", "x");
        Assert.Equal((0.85m, 0.92m), (r.Eta, r.EtaD));
        return new AccuRegistratie(Koppeling.Ac, 5000m, 10m, 1m, 2400m, 2400m, r.Eta, r.EtaD);
    }

    internal static KwartierInvoer Kw(long t, TellerKwartier afname, TellerKwartier terug, AccuKwartier[] accus,
        PvKwartier?[]? pv = null, string? reden = null, decimal klokU = 0) =>
        new(t, Maand(t), afname, terug, accus, pv ?? [], klokU, false, false, reden);

    internal static string Maand(long t) => DateTimeOffset.FromUnixTimeMilliseconds(t).ToString("yyyy-MM");

    internal sealed record PotGeval(
        string Naam, string Toelichting, InstallatieRegistratie Installatie, PotToestand Start,
        IReadOnlyList<KwartierInvoer> Kwartieren, IReadOnlyList<KwartierUitkomst> Uit, PotTotaal Totaal);

    private static PotGeval Pot(string naam, string toelichting, InstallatieRegistratie reg, PotToestand start,
        IReadOnlyList<KwartierInvoer> kw, Action<IReadOnlyList<KwartierUitkomst>, PotTotaal> controle)
    {
        var (uit, _) = Rekenen.Pot.Bereken(reg, start, kw);
        var tot = Rekenen.Pot.Totaal(uit, reg.FMaand);
        for (var i = 0; i < kw.Count; i++)
        {
            if (kw[i].Reden is null && kw[i].KlokOnzekerheidMs <= reg.KlokMaxMs)
            {
                Assert.True(uit[i].Geldig, $"{naam} kwartier {i}: {uit[i].Reden}");
            }
        }

        controle(uit, tot);
        return new PotGeval(naam, toelichting, reg, start, kw, uit, tot);
    }

    private static PotToestand Start(params (decimal G, decimal? M)[] a) =>
        new(a.Select(x => new AccuToestand(x.G, x.M)).ToList(), false);

    private static void G(KwartierUitkomst r, params decimal[] g) => Assert.Equal(g, r.Accus.Select(a => a.G).ToArray());

    // ------------------------------------------------------------------------------------------------ pot

    internal static IEnumerable<PotGeval> PotGevallen()
    {
        yield return TweeApparaten();
        yield return VechtendeAccus();
        yield return NetladingZExportH();
        yield return AcStandby();
        yield return ZonderPv();
        yield return DagtellerPot();
        yield return StilstaandeTeller();
        yield return Envoy();
        yield return VervalNaOngeldig();
        yield return SlechtsteGevalAfvoer();
        yield return GelijkAanV0();
        yield return RuimteBegrensdDoorHuis();
        yield return NetladingNaarRatoOmlaag();
    }

    /// <summary>Grensmonsters van de ontlaadteller op apparaat X (klok 1 500 ms voor op de meter, u = 400 ms, resolutie 10).</summary>
    internal static readonly KanaalEigenschappen XOntladen = new(VertragingMs: 0, Resolutie: 10m);

    internal static readonly KlokSchatting XKlok = new(1500m, 400m);

    internal static IReadOnlyList<Monster> XMonsters(long b, decimal basis) =>
    [
        new(b - 2000, basis - 10), new(b + 500, basis), new(b + 1000, basis), new(b + 1800, basis + 10), new(b + 2500, basis + 20),
    ];

    private static PotGeval TweeApparaten()
    {
        // b₀' = b₀ + 1 500. S_lo(b₀) = laatste monster met t ≤ b₀ + 1 500 − 400 = b₀ + 1 100 → (b₀+1000, 1 000).
        // S_hi(b₀) = eerste monster met t ≥ b₀ + 1 500 + 400 = b₀ + 1 900 → (b₀+2500, 1 020) + 10 = 1 030.
        // b₁ (basis 1 500): S_lo = 1 500, S_hi = 1 530.
        var b0 = Jan1;
        var b1 = Jan1 + Q;
        var (s0, t0) = StandInterval.Grens(TellerToestand.Leeg, XOntladen, b0, XKlok, XMonsters(b0, 1000));
        var (s1, _) = StandInterval.Grens(t0, XOntladen, b1, XKlok, XMonsters(b1, 1500));
        Assert.Equal(new Stand(1000m, 1030m), s0.Stand);
        Assert.Equal(new Stand(1500m, 1530m), s1.Stand);
        // Zonder klokcorrectie (afwijking 0, u 0) zou S_lo(b₀) = 990 (b₀−2000) en S_hi(b₀) = 1 000 + 10 zijn: een ander venster.
        var (z0, _) = StandInterval.Grens(TellerToestand.Leeg, XOntladen, b0, KlokSchatting.Nul, XMonsters(b0, 1000));
        Assert.Equal(new Stand(990m, 1010m), z0.Stand);

        var ontladen = TellerKwartier.Uit(s0, s1);
        var reg = new InstallatieRegistratie([Dc10], []);
        var kw = new[]
        {
            // Het P1-apparaat heeft geen klokterm; X wel: u = 400 ≤ klok_max.
            Kw(b0, Ex(0, 0), Ex(0, 470), [new AccuKwartier(Ex(0, 0), ontladen, 60)], klokU: 400),
            // Zelfde kwartier, maar met u = 2 500 > 2 000: ongeldig (klok).
            Kw(b1, Ex(0, 0), Ex(470, 940), [new AccuKwartier(Ex(0, 0), Ex(1530, 2000), 60)], klokU: 2500),
        };
        return Pot("twee apparaten met klokafwijking",
            "P1-apparaat (net, geen klokterm) en apparaat X met de accu (afwijking 1 500 ms bekend, onzekerheid 400 ms). " +
            "De grensmonsters van X worden op b + afwijking geëvalueerd en met u verbreed. Daarna een kwartier met u = 2 500 ms > klok_max.",
            reg, Start((2000, null)), kw, (u, tot) =>
            {
                // D = max(0, 1 500 − 1 030) = 470. M = S_lo(b₀) = 1 000 → H = 1 530 − 1 000 = 530.
                // naar_net = min(470, max(0, 470 − 0)) = 470; huisdeel = 530 − 470 = 60.
                // G = 2 000 − 60 = 1 940; correctie = min(470, 1 940) = 470; G = 1 470.
                var a = u[0].Accus[0];
                Assert.Equal((470m, 530m, 470m, 60m, 470m), (a.D, a.H, u[0].NaarNet, u[0].Huisdeel, u[0].Correctie));
                G(u[0], 1470m);
                // Ongeldig: G = 1 470 − 5 000 × 1,1 / 4 = 1 470 − 1 375 = 95.
                Assert.Equal((false, "klok"), (u[1].Geldig, u[1].Reden));
                G(u[1], 95m);
                Assert.Equal(470m, tot.Correctie);
            });
    }

    private static PotGeval VechtendeAccus()
    {
        var reg = new InstallatieRegistratie([Dc10, Dc10], []);
        var kw = new[]
        {
            // A ontlaadt 1 200 naar B; het huis neemt 1 200 uit het net.
            Kw(Jan1, Ex(10000, 11200), Ex(20000, 20000),
                [new AccuKwartier(Ex(7000, 7000), Ex(1000, 2200), 60), new AccuKwartier(Ex(400, 1600), Ex(500, 500), 60)]),
            // B levert 1 200 terug.
            Kw(Jan1 + Q, Ex(11200, 11200), Ex(20000, 21200),
                [new AccuKwartier(Ex(7000, 7000), Ex(2200, 2200), 60), new AccuKwartier(Ex(1600, 1600), Ex(500, 1700), 60)]),
        };
        return Pot("vechtende accu's",
            "Twee DC-accu's. Accu A (pot 3 000) ontlaadt 1 200 in accu B terwijl het huis 1 200 uit het net haalt; daarna levert B " +
            "1 200 terug. Zonder de overdrachtsterm zou de afname van het huis als netlading van B tellen (1 200) en B daarna " +
            "1 200 correctie geven. De pot verhuist niet mee met de overdracht: conservatief 0.",
            reg, Start((3000, 1000), (0, 500)), kw, (u, tot) =>
            {
                // Q1: C = [0, 1 200], D = [1 200, 0], H = [2 200 − 1 000, 0] = [1 200, 0]. pv = 0 (nacht, geen velden).
                // naar_net = min(1 200, max(0, 0 − 0)) = 0; huisdeel = 1 200; overdracht = 1 200 (twee accu's).
                // netlading = min(1 200, max(0, 1 200 − 0 − 1 200)) = 0 (zonder overdracht: 1 200).
                // Stap 2 (naar_net = 0: grootste G eerst): A krijgt min(1 200, H_A 1 200) → G_A = 1 800.
                Assert.Equal((0m, 1200m, 1200m, 0m), (u[0].NaarNet, u[0].Huisdeel, u[0].Overdracht, u[0].Netlading));
                G(u[0], 1800m, 0m);
                // Q2: D = [0, 1 200], H = [0, 1 700 − 500] = [0, 1 200]; naar_net = min(1 200, 1 200) = 1 200; huisdeel = 0.
                // Correctie: kleinste G eerst: B min(1 200, min(1 200, 0)) = 0; A min(1 200, min(0, 1 800)) = 0.
                Assert.Equal((1200m, 0m, 0m), (u[1].NaarNet, u[1].Huisdeel, u[1].Correctie));
                G(u[1], 1800m, 0m);
                Assert.Equal(0m, tot.Correctie);
            });
    }

    private static PotGeval NetladingZExportH()
    {
        var reg = new InstallatieRegistratie([Ac5(), Dc10], [new PvVeldRegistratie(Koppeling.Dc, 5000m)]);
        var kw = new[]
        {
            // Nacht: Z laadt 600 uit het net.
            Kw(Jan1, Ex(0, 600), Ex(0, 0), [new AccuKwartier(Ex(0, 600), Ex(0, 0), 60), Stil(100)], [new PvKwartier(Dc: Ex(0, 0))]),
            // Dag: H levert 1 100 terug (DC-PV 100 in het kwartier), Z staat stil.
            Kw(Jan1Dag, Ex(600, 600), Ex(0, 1100), [new AccuKwartier(Ex(600, 600), Ex(0, 0), 60), new AccuKwartier(Ex(100, 100), Ex(100, 1200), 60)],
                [new PvKwartier(Dc: Ex(0, 100))]),
        };
        return Pot("netlading in Z, PV-export uit H",
            "AC-accu Z (onbekend merk: η 0,85, η_d 0,92) laadt 's nachts 600 uit het net. Overdag levert hybride H (DC, met " +
            "DC-PV) 1 100 terug terwijl Z stilstaat. Pot per accu: geen correctie. Een gedeelde pot zou 510 − 100 = 410 geven.",
            reg, Start((0, null), (0, null)), kw, (u, tot) =>
            {
                Assert.True(u[0].Nacht);
                Assert.False(u[1].Nacht);
                // Q1: netlading = min(600, max(0, 600 − 0 − 0)) = 600 (huisdeel 0 → overdracht 0). Alles naar Z (C_Z = ΣC).
                // G_Z = min(0 + 0,85 × 600, cap 2 254) = 510.
                Assert.Equal(600m, u[0].Netlading);
                G(u[0], 510m, 0m);
                // Q2: pv = Δpv.hoog = 100. naar_net = min(1 100, max(0, 1 100 − 100)) = 1 000; huisdeel = 1 100 − 1 000 = 100.
                // Stap 2: Z heeft H_Z = 0; H heeft G_H = 0 (k_H = 0), dus de ontwerpvolgorde: H krijgt 100 → G_H = 0.
                // Stap 3: correctie_Z ≤ min(D_Z = 0, 510) = 0; correctie_H ≤ min(1 100, 0) = 0.
                Assert.Equal((100m, 1000m, 100m, 0m), (u[1].Pv, u[1].NaarNet, u[1].Huisdeel, u[1].Correctie));
                G(u[1], 510m, 0m);
                Assert.Equal(0m, tot.Correctie);
            });
    }

    private static PotGeval AcStandby()
    {
        var reg = new InstallatieRegistratie([Ac5()], []);
        var kw = new[]
        {
            Kw(Jan1, Ex(0, 600), Ex(0, 0), [new AccuKwartier(Ex(0, 600), Ex(0, 0), 60)]),
            // Standby: de laadteller loopt 20 Wh op, het huis neemt 150.
            Kw(Jan1 + Q, Ex(600, 750), Ex(0, 0), [new AccuKwartier(Ex(600, 620), Ex(0, 0), 60)]),
            Kw(Jan1 + 2 * Q, Ex(750, 900), Ex(0, 0), [new AccuKwartier(Ex(620, 640), Ex(0, 0), 60)]),
            // Ontladen: 550 uit de accu, 500 naar het net.
            Kw(Jan1 + 3 * Q, Ex(900, 900), Ex(0, 500), [new AccuKwartier(Ex(640, 640), Ex(0, 550), 30)]),
        };
        return Pot("AC-accu met standby en η",
            "AC-gekoppelde accu (η 0,85 op de bijschrijving, η_d 0,92 op de cap). Standby-verbruik op de laadteller telt als " +
            "netlading maar alleen met η; V14 (apart) verlaagt η als de gemeten ΣD/ΣC lager is.",
            reg, Start((0, null)), kw, (u, tot) =>
            {
                // Q1: netlading 600 → G = 0,85 × 600 = 510.  Q2/Q3: netlading = min(150, 20) = 20 → G += 17 → 527, 544.
                G(u[0], 510m);
                G(u[1], 527m);
                G(u[2], 544m);
                // Q4: naar_net = min(550, 500) = 500; huisdeel = 550 − 500 = 50; G = 544 − 50 = 494; correctie = min(500, 494) = 494.
                // cap(30 %) = 0,92 × (30 − 1 − 10)/100 × 5 000 = 874; G = 0.
                Assert.Equal((500m, 50m, 494m, 874m), (u[3].NaarNet, u[3].Huisdeel, u[3].Correctie, u[3].Accus[0].Cap));
                G(u[3], 0m);
                // Σnetlading = 640; Σcorrectie 494 = 0,85 × 640 − 50 ≤ η × Σnetlading.
                Assert.Equal((640m, 494m), (tot.Netlading, tot.Correctie));
            });
    }

    private static PotGeval ZonderPv()
    {
        var zonder = new InstallatieRegistratie([Dc10], []);
        var kw = new[] { Kw(Jun21Dag, Ex(0, 0), Ex(0, 800), [new AccuKwartier(Ex(0, 0), Ex(3000, 3800), 60)]) };
        return Pot("installatie zonder PV",
            "Overdag, zonder PV-velden in de registratie: pv = 0, dus de teruglevering uit de accu telt volledig. " +
            "(Met een AC-veld zonder kanaal van 3 800 W zou pv = 950 zijn en de correctie 0; zie de unittest.)",
            zonder, Start((2000, null)), kw, (u, tot) =>
            {
                // Dag. pv = 0. M = S_lo(b₀) = 3 000 → H = 800 = D. naar_net = min(800, 800) = 800; huisdeel = 0.
                // correctie = min(800, 2 000) = 800 → G = 1 200.
                Assert.False(u[0].Nacht);
                Assert.Equal((0m, 800m, 0m, 800m), (u[0].Pv, u[0].NaarNet, u[0].Huisdeel, u[0].Correctie));
                G(u[0], 1200m);
                Assert.Equal(800m, tot.Dag);
            });
    }

    /// <summary>Dagteller (ontladen) van een Growatt: vertraging 60 s, resolutie 100, reset om middernacht, max 6 000 W.</summary>
    internal static readonly KanaalEigenschappen Dagteller = new(60_000, 100m, null, ResetSoort.Periodiek, 6000m);

    internal static IReadOnlyList<(long B, IReadOnlyList<Monster> Monsters)> DagtellerGrenzen() =>
    [
        (Jan1Middernacht - Q, [new(Jan1Middernacht - Q - 65_000, 6600), new(Jan1Middernacht - Q - 5_000, 6700),
            new(Jan1Middernacht - Q + 55_000, 6700), new(Jan1Middernacht - Q + 65_000, 6800)]),
        (Jan1Middernacht, [new(Jan1Middernacht - 65_000, 7300), new(Jan1Middernacht - 5_000, 7400),
            new(Jan1Middernacht + 55_000, 0), new(Jan1Middernacht + 65_000, 100)]),
        (Jan1Middernacht + Q, [new(Jan1Middernacht + Q - 65_000, 1100), new(Jan1Middernacht + Q - 5_000, 1200),
            new(Jan1Middernacht + Q + 55_000, 1200), new(Jan1Middernacht + Q + 65_000, 1300)]),
    ];

    internal static IReadOnlyList<GrensUitkomst> DagtellerStanden()
    {
        var s = StandInterval.Reeks(Dagteller, DagtellerGrenzen().Select(g => (g.B, KlokSchatting.Nul, g.Monsters)));
        // b₋₁: S_lo = laatste t ≤ b → 6 700; S_hi = eerste t ≥ b + 60 s → 6 800 + 100 = 6 900.
        Assert.Equal(new Stand(6700m, 6900m), s[0].Stand);
        // b (middernacht): reset tussen b−5 s (7 400) en b+55 s (0). Eén basis: basis += 7 400 (laatste stand vóór de
        // reset). Onbekend wat er tussen b−5 s en b+55 s nog bij kwam: δ = (hoog − laag = 0) + resolutie 100
        // + 6 000 W × 60 s = 100 → δ = 200, alleen in de bovengrens van een kwartier waarin de reset ligt.
        // S_lo = 7 400 (b−5 s, segment vóór de reset, Δ_lo = 0); S_hi = 7 400 + 100 (b+65 s) + 100 = 7 600, Δ_hi = 200.
        Assert.Equal(new Stand(7400m, 7600m, 0m, 200m), s[1].Stand);
        // b₊₁: S_lo = 7 400 + 1 200 = 8 600; S_hi = 7 400 + 1 300 + 100 = 8 800; beide monsters na de reset: Δ = 200.
        // Binnen één segment valt δ weg; vroeger stapelde δ zich in de bovengrens op (review K3, bevinding 1).
        Assert.Equal(new Stand(8600m, 8800m, 200m, 200m), s[2].Stand);
        return s;
    }

    private static PotGeval DagtellerPot()
    {
        var s = DagtellerStanden();
        var reg = new InstallatieRegistratie([Dc10], []);
        var kw = new[]
        {
            Kw(Jan1Middernacht - Q, Ex(0, 0), Ex(0, 0), [new AccuKwartier(Ex(0, 0), TellerKwartier.Uit(s[0], s[1]), 60)]),
            Kw(Jan1Middernacht, Ex(0, 0), Ex(0, 800), [new AccuKwartier(Ex(0, 0), TellerKwartier.Uit(s[1], s[2]), 60)]),
        };
        return Pot("dagteller met reset",
            "Ontlaadteller die om middernacht naar 0 springt (reset in het grensvenster). De standen lopen door; de onbekende " +
            "energie rond de reset (δ = resolutie + max vermogen × gat) telt alleen in de bovengrens van het kwartier waarin de reset ligt.",
            reg, Start((3000, null)), kw, (u, tot) =>
            {
                // Q1: D = max(0, 7 400 − 6 900) = 500; M = S_lo(b₋₁) = 6 700 → H = 7 800 − 6 700 = 1 100; geen teruglevering.
                // huisdeel = 1 100 → G = 3 000 − 1 100 = 1 900.
                Assert.Equal((500m, 1100m), (u[0].Accus[0].D, u[0].Accus[0].H));
                G(u[0], 1900m);
                // (Q1 met de δ: S_hi(b) + Δ_hi = 7 600 + 200 = 7 800, dus H blijft 1 100.)
                // Q2: D = max(0, S_lo(b₊₁) − S_hi(b)) = 8 600 − 7 600 = 1 000 (δ hoort niet in de ondergrens: de echte
                // stand op b ligt hoogstens 200 boven het kader, en de echte stand op b₊₁ ook, dus de 7 600 telt zonder δ).
                // H = (8 800 + 200) − M 7 800 = 1 200. naar_net = min(1 000, 800) = 800; huisdeel = 400.
                // G = 1 900 − 400 = 1 500; correctie 800; G = 700.
                Assert.Equal((1000m, 1200m, 800m, 400m, 800m), (u[1].Accus[0].D, u[1].Accus[0].H, u[1].NaarNet, u[1].Huisdeel, u[1].Correctie));
                G(u[1], 700m);
            });
    }

    private static PotGeval StilstaandeTeller()
    {
        var reg = new InstallatieRegistratie([Dc10], []);
        // Elke grens: S_lo = 5 000, S_hi = 5 000 + resolutie 100 = 5 100 (de teller staat stil op 5 000).
        var stil = new TellerKwartier(new Stand(5000, 5100), new Stand(5000, 5100));
        var kw = Enumerable.Range(0, 48)
            .Select(i => Kw(Jan1 + i * Q, Ex(0, 0), Ex(0, 0), [new AccuKwartier(Ex(0, 0), stil, 60)]))
            .ToList();
        return Pot("stilstaande teller over 12 uur",
            "Een ontlaadteller staat 12 uur stil (48 kwartieren) met een interval van één resolutie. Telescopische afvoer: " +
            "alleen het eerste kwartier voert één resolutie af; per kwartier optellen van Δ.hoog zou 48 × 100 = 4 800 afvoeren.",
            reg, Start((3000, null)), kw, (u, tot) =>
            {
                // Q1: M = S_lo(b₀) = 5 000 → H = 5 100 − 5 000 = 100; M = 5 100; G = 2 900.
                // Q2..Q48: H = max(0, 5 100 − 5 100) = 0; D = max(0, 5 000 − 5 100) = 0.
                Assert.Equal(100m, u.Sum(x => x.Accus[0].H));
                Assert.All(u, x => Assert.Equal(0m, x.Accus[0].D));
                G(u[^1], 2900m);
            });
    }

    /// <summary>Envoy-aflezingen rond kwartier [b₀, b₁] = 2027-06-21 10:00–10:15 UTC.</summary>
    internal static IReadOnlyList<Monster> EnvoyAflezingen() =>
    [
        new(Jun21Dag - 299_000, 12000), new(Jun21Dag + 600, 12050), new(Jun21Dag + 600_600, 12400),
        new(Jun21Dag + Q + 1_201_000, 13800), new(Jun21Dag + Q + 1_501_000, 13900),
    ];

    internal static readonly KlokSchatting EnvoyKlok = new(1000m, 500m);

    private static PotGeval Envoy()
    {
        var reg = new InstallatieRegistratie([Dc10 with { PLaadW = 10000m }], [new PvVeldRegistratie(Koppeling.Ac, 3800m)]);
        var kw = new[]
        {
            Kw(Jun21Dag, Ex(0, 1000), Ex(0, 0), [new AccuKwartier(Ex(0, 2500), Ex(0, 0), 60)],
                [new PvKwartier(Ac: new PvAcKwartier(EnvoyAflezingen(), 1_200_000, 1m, EnvoyKlok))], klokU: 500),
        };
        return Pot("Envoy-kwartier",
            "AC-PV via een Envoy (vertraging L = 1 200 s, klok 1 000 ms voor, u = 500 ms, resolutie 1 Wh). De bovengrens " +
            "gebruikt de aflezing vóór b₀' − u en de eerste ná b₁' + L + u. Het kwartier is definitief 4 200 s na het einde " +
            "(zie termijn).",
            reg, Start((0, null)), kw, (u, tot) =>
            {
                // t_j: laatste ≤ b₀ + 1 000 − 500 = b₀ + 500 → (b₀ − 299 s, 12 000); (b₀ + 600) valt erbuiten.
                // t_k: eerste ≥ b₁ + 1 000 + 1 200 000 + 500 = b₁ + 1 201 500 → (b₁ + 1 501 s, 13 900).
                // pv = 13 900 + 1 − 12 000 = 1 901. netlading = min(1 000, max(0, 2 500 − 1 901)) = 599. G = 599.
                Assert.Equal((1901m, "teller", 599m), (u[0].Pv, u[0].PvBronnen[0], u[0].Netlading));
                G(u[0], 599m);
            });
    }

    private static PotGeval VervalNaOngeldig()
    {
        var reg = new InstallatieRegistratie([Dc10, Ac5() with { POntlaadW = 2000m }], []);
        var kw = new[]
        {
            Kw(Jan1, Ex(0, 0), Ex(0, 0), [Stil(1000), Stil(0)], reden: "gat"),
            Kw(Jan1 + Q, Ex(0, 0), Ex(0, 400),
                [new AccuKwartier(Ex(0, 0), Iv(1300, 1400, 1800, 1900), 20), new AccuKwartier(Ex(0, 0), Ex(300, 300), 30)]),
        };
        return Pot("verval na ongeldig kwartier",
            "Een gat: vervalregel per accu (DC × 1,1, AC × 1,0), M_i opnieuw zetten, daarna cap na ongeldig met de SoC van het " +
            "volgende geldige kwartier. Het eerste geldige kwartier voert af vanaf S_lo(b₀).",
            reg, Start((3000, 1000), (1200, 0)), kw, (u, tot) =>
            {
                // Ongeldig: A = 3 000 − 5 000 × 1,1 / 4 = 3 000 − 1 375 = 1 625; B = 1 200 − 2 000 × 1,0 / 4 = 700.
                Assert.Equal((false, "gat"), (u[0].Geldig, u[0].Reden));
                G(u[0], 1625m, 700m);
                // Cap na ongeldig: cap_A(20 %) = (20 − 1 − 10)/100 × 10 000 = 900 → A = 900;
                // cap_B(30 %) = 0,92 × 19/100 × 5 000 = 874 → B = 700.
                // A: M = S_lo(b₀) = 1 300 → H = 1 900 − 1 300 = 600; D = max(0, 1 800 − 1 400) = 400.
                // naar_net = min(400, 400) = 400; huisdeel = 600 − 400 = 200.
                // Stap 2: w_A = 900 − 400 = 500 > huisdeel, B heeft H = 0: ontwerpvolgorde, A krijgt 200 → A = 700.
                // Stap 3: B (700) eerst: min(400, min(0, 700)) = 0; A: min(400, min(400, 700)) = 400 → A = 300.
                Assert.Equal((900m, 874m), (u[1].Accus[0].Cap, u[1].Accus[1].Cap));
                Assert.Equal((600m, 400m, 200m, 400m), (u[1].Accus[0].H, u[1].Accus[0].D, u[1].Huisdeel, u[1].Correctie));
                G(u[1], 300m, 700m);
                // Stap 1 kapte A af (1 625 → 900): M_A gaat terug naar S_lo(b₁) = 1 800 in plaats van 1 900 (review K3,
                // bevinding 2), zodat de mogelijke ontlading tussen 1 800 en 1 900 later nog kan worden afgevoerd.
                Assert.Equal(1800m, u[1].Accus[0].M);
            });
    }

    private static PotGeval SlechtsteGevalAfvoer()
    {
        var reg = new InstallatieRegistratie([Dc10, Dc10], []);
        var kw = new[]
        {
            Kw(Jan1, Ex(0, 0), Ex(0, 600),
                [new AccuKwartier(Ex(0, 0), Iv(2000, 2300, 2200, 2500), 60), new AccuKwartier(Ex(0, 0), Ex(0, 600), 60)]),
        };
        return Pot("slechtste-geval-afvoer bij twee accu's",
            "Accu A (pot 1 000) ontlaadde tussen 0 en 500 (interval), accu B (pot 600) precies 600; 600 ging naar het net. " +
            "De volgorde 'grootste G eerst' uit het ontwerp zou het huisdeel bij A afvoeren en 600 correctie geven. In het " +
            "slechtste geval ging het huisdeel uit B: correctie 100. De bibliotheek neemt het slechtste geval.",
            reg, Start((1000, 2000), (600, 0)), kw, (u, tot) =>
            {
                // D = [max(0, 2 200 − 2 300), 600] = [0, 600]; H = [2 500 − 2 000, 600] = [500, 600].
                // naar_net = min(600, 600) = 600; huisdeel = 1 100 − 600 = 500.
                // Ontwerpvolgorde: A − 500 = 500 → correctie = min(600, min(0, 500) + min(600, 600)) = 600.
                // Slechtste geval: {B}: w_B = max(0, 600 − 600) = 0, k_B = 600 → verlaging min(500, 600) = 500 > 0.
                // B = 600 − 500 = 100; correctie: B (100) eerst: min(600, min(600, 100)) = 100; A: min(0, …) = 0.
                Assert.Equal((600m, 500m), (u[0].NaarNet, u[0].Huisdeel));
                Assert.Equal(new[] { 0m, 500m }, u[0].Accus.Select(a => a.Deel).ToArray());
                Assert.Equal(100m, u[0].Correctie);
                G(u[0], 1000m, 0m);
            });
    }

    /// <summary>Het eerste v0-scenario ("nacht laden, export, huis, export na huis") zonder ε.</summary>
    internal static readonly (decimal A, decimal T, decimal C, decimal D, decimal Soc)[] V0Reeks =
    [
        (2000, 0, 1900, 0, 50), (2000, 0, 1900, 0, 52), (0, 1500, 0, 1700, 45), (0, 0, 0, 500, 44), (0, 1000, 0, 1200, 42),
    ];

    private static PotGeval GelijkAanV0()
    {
        var reg = new InstallatieRegistratie([new AccuRegistratie(Koppeling.Dc, 48000m, 12m, 0m, 9450m, 9450m)], []);
        decimal a = 0, t = 0, c = 0, d = 0;
        var kw = new List<KwartierInvoer>();
        var v0 = new List<V0Invoer>();
        for (var i = 0; i < V0Reeks.Length; i++)
        {
            var x = V0Reeks[i];
            kw.Add(Kw(Jan1 + i * Q, Ex(a, a + x.A), Ex(t, t + x.T), [new AccuKwartier(Ex(c, c + x.C), Ex(d, d + x.D), x.Soc)]));
            v0.Add(new V0Invoer(Jan1 / 1000 + i * 900, x.A, x.T, x.C, x.D, x.Soc / 100m, 0m, true));
            a += x.A;
            t += x.T;
            c += x.C;
            d += x.D;
        }

        return Pot("één DC-accu gelijk aan v0",
            "Eén DC-accu, η = η_d = 1, res_soc 0, gedegenereerde intervallen (S_lo = S_hi): precies v0 §6.1 (zonder de ε " +
            "van de v0-implementatie). Invoer = het eerste v0-scenario.",
            reg, Start((0, null)), kw, (u, tot) =>
            {
                // G: 1 900; 3 800; (huis 200 → 3 600, correctie 1 500) 2 100; (huis 500) 1 600;
                // Q5 zonder ε: naar_net = 1 000, huisdeel 200 → 1 400, correctie 1 000 → 400 (v0 met ε: 742,5).
                Assert.Equal(new[] { 1900m, 3800m, 2100m, 1600m, 400m }, u.Select(x => x.Accus[0].G).ToArray());
                Assert.Equal(new[] { 0m, 0m, 1500m, 0m, 1000m }, u.Select(x => x.Correctie).ToArray());
                // Zelfde als de v0-port met ε = 0 (stap 0, scan 0).
                var (r0, _) = V0Correctie.Bereken(v0, new V0Toestand(), new V0Params(StapWh: 0, ScanS: 0), 0);
                Assert.Equal(r0.Select(x => (x.G, x.Correctie, x.Netlading, x.NaarNet, x.Huisdeel)),
                    u.Select(x => (x.Accus[0].G, x.Correctie, x.Netlading, x.NaarNet, x.Huisdeel)));
                // Maandmethode: Σnl = 3 800, Σbn = 1 500 + 1 000 = 2 500 → min(3 800, 1,1 × 2 500) = 2 750.
                Assert.Equal(2750m, tot.Maandmethode);
            });
    }

    private static PotGeval RuimteBegrensdDoorHuis()
    {
        var reg = new InstallatieRegistratie([Dc10, Dc10], []);
        var kw = new[]
        {
            Kw(Jan1, Ex(0, 0), Ex(0, 600),
                [new AccuKwartier(Ex(0, 0), Iv(0, 700, 700, 700), 60), new AccuKwartier(Ex(0, 0), Iv(0, 100, 700, 700), 60)]),
        };
        return Pot("slechtste geval begrensd door H − w",
            "Twee DC-accu's: A (pot 2 000) ontlaadde tussen 0 en 700 (interval), B (pot 1 000) tussen 600 en 700; 600 ging " +
            "naar het net. In het slechtste geval komt het huisdeel eerst uit B, maar B kan niet meer huisdeel dragen dan " +
            "H_B: de ruimte k_B = H_B − w_B (300) is kleiner dan min(D_B, G_B) (600).",
            reg, Start((2000, null), (1000, null)), kw, (u, tot) =>
            {
                // D = [max(0, 700 − 700), max(0, 700 − 100)] = [0, 600]; H = [700 − 0, 700 − 0] = [700, 700].
                // naar_net = min(600, 600) = 600; huisdeel = 1 400 − 600 = 800.
                // w = [max(0, 2 000 − 0), max(0, 1 000 − 600)] = [2 000, 400]; k_A = 0;
                // k_B = max(0, min(600, 1 000, 700 − 400)) = 300 (met min(D, G) alleen: 600).
                // Ontwerpvolgorde (A eerst: 700, dan B 100) verlaagt niets. {A} kan niet (w_A > H_A). {B}: kosten 400 ≤ 800,
                // verlaging min(800 − 400, 300) = 300. B krijgt 400 + 300 = 700 = H_B, de rest 100 gaat naar A.
                // G = [1 900, 300]; correctie: B (300) eerst: min(600, 600, 300) = 300; A: D_A = 0.
                // (Zonder de term H − w: B 800 > H_B, G_B = 200, correctie 200.)
                Assert.Equal((600m, 800m), (u[0].NaarNet, u[0].Huisdeel));
                Assert.Equal(new[] { 100m, 700m }, u[0].Accus.Select(a => a.Deel).ToArray());
                Assert.Equal(300m, u[0].Correctie);
                G(u[0], 1900m, 0m);
            });
    }

    private static PotGeval NetladingNaarRatoOmlaag()
    {
        var reg = new InstallatieRegistratie([Dc10, Dc10], [new PvVeldRegistratie(Koppeling.Dc, 5000m)]);
        var kw = new[]
        {
            Kw(Jan1Dag, Ex(0, 300), Ex(0, 0), [new AccuKwartier(Ex(0, 100), Ex(0, 0), 60), new AccuKwartier(Ex(0, 200), Ex(0, 0), 60)],
                [new PvKwartier(Dc: Ex(0, 200))]),
        };
        return Pot("netlading naar rato, naar beneden afgerond",
            "Overdag: 300 uit het net, 200 DC-PV; A laadt 100, B 200. De netlading 100 wordt naar rato van de lading verdeeld " +
            "(1 : 2) en per accu naar beneden afgerond op 0,001 Wh, zodat de som nooit boven de netlading uitkomt.",
            reg, Start((0, null), (0, null)), kw, (u, tot) =>
            {
                // pv = 200; huisdeel = 0 → overdracht 0; netlading = min(300, max(0, 300 − 200 − 0)) = 100.
                // A: ⌊100 × 100 / 300⌋₀,₀₀₁ = 33,333; B: ⌊100 × 200 / 300⌋₀,₀₀₁ = 66,666 (afgerond: 66,667). Som 99,999.
                Assert.Equal((200m, 100m, 0m), (u[0].Pv, u[0].Netlading, u[0].Correctie));
                Assert.Equal(new[] { 33.333m, 66.666m }, u[0].Accus.Select(a => a.Netlading).ToArray());
                G(u[0], 33.333m, 66.666m);
                Assert.Equal(0m, tot.Maandmethode);
            });
    }
}
