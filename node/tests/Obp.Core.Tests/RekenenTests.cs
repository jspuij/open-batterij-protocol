using Obp.Core.Rekenen;
using static Obp.Core.Tests.RekenenVectoren;

namespace Obp.Core.Tests;

/// <summary>Losse regels en eigenschappen van de v1-rekenregels (naast de vectoren).</summary>
public class RekenenTests
{
    private static long Ms(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------------------------ nacht

    [Fact]
    public void Max_hoogte_op_zonnemiddag_in_december_is_90_min_breedte_plus_declinatie()
    {
        // 21-12-2027 11:35 Z: zonnemiddag ligt ergens in het vak (11:29–11:45 Z); hoogste punt is de zuidrand:
        // h = 90 − 50,75 − 23,44 = 15,81°.
        Assert.InRange(Nacht.MaxHoogte(Ms("2027-12-21T11:35:00Z")), 15.71, 15.91);
    }

    [Fact]
    public void Max_hoogte_op_zonnemiddernacht_in_juni_is_breedte_plus_declinatie_min_90()
    {
        // 21-06-2027 23:40 Z: zonnemiddernacht ligt in het vak (23:33–23:49 Z); hoogste punt is de noordrand:
        // h = 53,55 + 23,44 − 90 = −13,01°.
        Assert.InRange(Nacht.MaxHoogte(Ms("2027-06-21T23:40:00Z")), -13.11, -12.91);
    }

    [Fact]
    public void Max_hoogte_is_minstens_de_hoogte_op_elk_punt_van_het_vak()
    {
        var rnd = new Random(3);
        for (var n = 0; n < 2000; n++)
        {
            var t = Ms("2027-01-01T00:00:00Z") + (long)(rnd.NextDouble() * 365 * 86_400_000L);
            var max = Nacht.MaxHoogte(t);
            for (var k = 0; k < 10; k++)
            {
                var phi = Nacht.BreedteMin + rnd.NextDouble() * (Nacht.BreedteMax - Nacht.BreedteMin);
                var lam = Nacht.LengteMin + rnd.NextDouble() * (Nacht.LengteMax - Nacht.LengteMin);
                Assert.True(Nacht.Hoogte(t, phi, lam) <= max + 1e-9, $"{t} {phi} {lam}");
            }

            // Het maximum wordt ook echt gehaald (binnen 0,01°) op een raster van het vak.
            var raster = double.NegativeInfinity;
            for (var phi = Nacht.BreedteMin; phi <= Nacht.BreedteMax + 1e-9; phi += 0.05)
            {
                for (var lam = Nacht.LengteMin; lam <= Nacht.LengteMax + 1e-9; lam += 0.05)
                {
                    raster = Math.Max(raster, Nacht.Hoogte(t, phi, lam));
                }
            }

            Assert.True(max - raster < 0.05, $"{t}: max {max}, raster {raster}");
        }
    }

    [Fact]
    public void Nacht_vraagt_begin_midden_en_eind()
    {
        // Ochtendschemering 20-03-2027: zoek het eerste kwartier dat geen nacht is. Dat komt door het eind van het
        // kwartier (het lichtste moment), terwijl het begin nog onder de drempel ligt.
        var t = Ms("2027-03-20T04:00:00Z");
        while (Nacht.IsNacht(t))
        {
            t += Getallen.KwartierMs;
        }

        Assert.True(Nacht.MaxHoogte(t + Getallen.KwartierMs) >= Nacht.DrempelGraden - Nacht.MargeGraden);
        Assert.True(Nacht.MaxHoogte(t) < Nacht.DrempelGraden - Nacht.MargeGraden);
        Assert.InRange(t, Ms("2027-03-20T04:30:00Z"), Ms("2027-03-20T05:30:00Z"));
    }

    // ------------------------------------------------------------------------------------ standen

    [Fact]
    public void Overlappende_vensters_hergebruiken_de_waarde_uit_het_vorige_venster()
    {
        // Monster elke 10 min: het eerste monster na b₀ is ook het laatste vóór b₁.
        var k = new KanaalEigenschappen(Wrap: 1000m);
        var b0 = Jan1;
        var b1 = Jan1 + Q;
        var (s0, t0) = StandInterval.Grens(TellerToestand.Leeg, k, b0, KlokSchatting.Nul, [new(b0 - 600_000, 990), new(b0 + 300_000, 5)]);
        var (s1, _) = StandInterval.Grens(t0, k, b1, KlokSchatting.Nul, [new(b0 + 300_000, 5), new(b1 + 300_000, 20)]);
        // b₀: omslag 990 → 5: S_lo = 990, S_hi = 1 005. b₁: (b₀+300 s) houdt 1 005; S_hi = 1 020.
        Assert.Equal(new Stand(990m, 1005m), s0.Stand);
        Assert.Equal(new Stand(1005m, 1020m), s1.Stand);
        // Een monster dat het vorige venster tegenspreekt: ongeldige grens ("monsters"), geen uitzondering (review K3).
        var (fout, tf) = StandInterval.Grens(t0, k, b1, KlokSchatting.Nul, [new(b0 + 100_000, 3), new(b1 + 300_000, 20)]);
        Assert.Equal(new GrensUitkomst(null, "monsters"), fout);
        Assert.Same(TellerToestand.Leeg, tf);
    }

    [Fact]
    public void Ongeldige_klok_geeft_geen_stand()
    {
        var (s, t) = StandInterval.Grens(TellerToestand.Leeg, new KanaalEigenschappen(), Jan1, KlokSchatting.Onbekend, [new(Jan1, 1)]);
        Assert.Equal("klok", s.Reden);
        Assert.Same(TellerToestand.Leeg, t);
    }

    // ------------------------------------------------------------------------------------ pot: losse regels

    private static readonly InstallatieRegistratie EenDc = new([Dc10], []);

    [Fact]
    public void Veld_zonder_kanaal_geeft_overdag_nominaal_en_s_nachts_nul()
    {
        var reg = new InstallatieRegistratie([Dc10], [new PvVeldRegistratie(Koppeling.Ac, 3800m)]);
        var dag = Kw(Jun21Dag, Ex(0, 0), Ex(0, 800), [new AccuKwartier(Ex(0, 0), Ex(3000, 3800), 60)], [null]);
        var (r, _) = Pot.Stap(reg, new PotToestand([new AccuToestand(2000, null)], false), dag);
        // pv = 3 800 / 4 = 950 → naar_net = min(800, max(0, 800 − 950)) = 0; huisdeel = 800; G = 1 200; correctie 0.
        Assert.Equal((950m, "geen-kanaal", 0m, 800m, 0m), (r.Pv, r.PvBronnen[0], r.NaarNet, r.Huisdeel, r.Correctie));
        Assert.Equal(1200m, r.Accus[0].G);

        var nacht = dag with { PeriodStartMs = Jan1, Maand = "2027-01" };
        var (n, _) = Pot.Stap(reg, new PotToestand([new AccuToestand(2000, null)], false), nacht);
        Assert.Equal((0m, "nacht", 800m), (n.Pv, n.PvBronnen[0], n.Correctie));
    }

    [Fact]
    public void Kapot_pv_kanaal_maakt_alleen_overdag_ongeldig()
    {
        var reg = new InstallatieRegistratie([Dc10], [new PvVeldRegistratie(Koppeling.Dc, 5000m)]);
        var kapot = new PvKwartier(Dc: new TellerKwartier(null, null, "timeout"));
        var dag = Kw(Jun21Dag, Ex(0, 0), Ex(0, 0), [Stil()], [kapot]);
        Assert.Equal("timeout", Pot.Stap(reg, PotToestand.Begin(1), dag).Uitkomst.Reden);
        Assert.True(Pot.Stap(reg, PotToestand.Begin(1), dag with { PeriodStartMs = Jan1 }).Uitkomst.Geldig);
        // KNMI-instraling 0 maakt een kwartier met de zon boven de horizon níet nacht (review K3, bevinding 4).
        Assert.Equal("timeout", Pot.Stap(reg, PotToestand.Begin(1), dag with { KnmiInstralingNul = true }).Uitkomst.Reden);
    }

    [Theory]
    [InlineData("ontbreekt")]
    [InlineData("soc")]
    [InlineData("te-groot-net")]
    [InlineData("te-groot-accu")]
    [InlineData("config")]
    [InlineData("reset")]
    public void Ongeldige_kwartieren(string geval)
    {
        var reg = EenDc with { PNetMaxW = 17250m };
        var q = Kw(Jan1, Ex(0, 0), Ex(0, 0), [Stil()]);
        (q, var reden) = geval switch
        {
            "ontbreekt" => (q with { Afname = new TellerKwartier(new Stand(0, 0), null) }, "ontbreekt"),
            "soc" => (q with { Accus = [Stil(soc: 101)] }, "soc"),
            // 17 250 / 4 = 4 312,5
            "te-groot-net" => (q with { Afname = Ex(0, 4313) }, "te-groot"),
            // 5 000 × 1,1 / 4 = 1 375
            "te-groot-accu" => (q with { Accus = [new AccuKwartier(Ex(0, 0), Ex(0, 1376), 60)] }, "te-groot"),
            "config" => (q with { Accus = [Stil(), Stil()] }, "config"),
            _ => (q with { Accus = [new AccuKwartier(Ex(0, 0), TellerKwartier.Uit(new GrensUitkomst(new Stand(0, 0)),
                new GrensUitkomst(new Stand(5, 5), null, true)), 60)] }, "reset"),
        };
        var (r, t) = Pot.Stap(reg, new PotToestand([new AccuToestand(2000, 7)], false), q);
        Assert.Equal((false, reden), (r.Geldig, r.Reden));
        Assert.Equal(new AccuToestand(625m, null), t.Accus[0]);
        Assert.True(t.CapNaOngeldig);
        Assert.True(Pot.Stap(reg, PotToestand.Begin(1), Kw(Jan1, Ex(0, 4312.5m), Ex(0, 0), [new AccuKwartier(Ex(0, 0), Ex(0, 1375), 60)])).Uitkomst.Geldig);
    }

    [Fact]
    public void Nieuwe_epoch_zet_M_opnieuw()
    {
        var q = Kw(Jan1, Ex(0, 0), Ex(0, 0), [new AccuKwartier(Ex(0, 0), new TellerKwartier(new Stand(100, 150), new Stand(100, 150)), 60)]);
        var start = new PotToestand([new AccuToestand(1000, 150)], false);
        Assert.Equal(0m, Pot.Stap(EenDc, start, q).Uitkomst.Accus[0].H);
        // M = S_lo(b₀) = 100 → H = 150 − 100 = 50.
        Assert.Equal(50m, Pot.Stap(EenDc, start, q with { NieuweEpoch = true }).Uitkomst.Accus[0].H);
    }

    [Fact]
    public void Netlading_naar_rato_wordt_naar_beneden_afgerond()
    {
        var reg = new InstallatieRegistratie([Dc10, Dc10, Dc10], []);
        var q = Kw(Jan1, Ex(0, 1000), Ex(0, 0),
            [new AccuKwartier(Ex(0, 100), Ex(0, 0), 60), new AccuKwartier(Ex(0, 100), Ex(0, 0), 60), new AccuKwartier(Ex(0, 100), Ex(0, 0), 60)]);
        var (r, _) = Pot.Stap(reg, PotToestand.Begin(3), q);
        // netlading = min(1 000, 300) = 300; elk 300 × 100/300 = 100 (exact).
        Assert.All(r.Accus, a => Assert.Equal(100m, a.Netlading));
        var q2 = q with { Afname = Ex(0, 100) };
        // netlading = 100; elk 100/3 = 33,333… → 33,333; samen 99,999 ≤ 100.
        var (r2, _) = Pot.Stap(reg, PotToestand.Begin(3), q2);
        Assert.All(r2.Accus, a => Assert.Equal(33.333m, a.Netlading));
    }

    [Fact]
    public void Maandmethode_per_kalendermaand()
    {
        var reg = EenDc;
        var kw = new[]
        {
            Kw(Ms("2027-01-31T23:00:00Z"), Ex(0, 1000), Ex(0, 0), [new AccuKwartier(Ex(0, 1000), Ex(0, 0), 60)]),
            Kw(Ms("2027-02-01T00:00:00Z"), Ex(1000, 1000), Ex(0, 1000), [new AccuKwartier(Ex(1000, 1000), Ex(0, 1000), 60)]),
        };
        var (uit, _) = Pot.Bereken(reg, PotToestand.Begin(1), kw);
        var tot = Pot.Totaal(uit);
        // januari: min(1 000, 1,1 × 0) = 0; februari: min(0, 1,1 × 1 000) = 0. Correctie: 1 000 (pot loopt door).
        Assert.Equal(0m, tot.Maandmethode);
        Assert.Equal(1000m, tot.Correctie);
        Assert.Equal(["2027-01", "2027-02"], tot.MaandmethodePerMaand.Keys);
    }

    // ------------------------------------------------------------------------------------ eigenschappen

    [Fact]
    public void Een_dc_accu_met_gedegenereerde_intervallen_is_v0_zonder_eps()
    {
        var rnd = new Random(11);
        var reg = new InstallatieRegistratie([new AccuRegistratie(Koppeling.Dc, 48000m, 12m, 0m, 9450m, 9450m)],
            [new PvVeldRegistratie(Koppeling.Dc, 6000m)], 17250m);
        var p0 = new V0Params(StapWh: 0, ScanS: 0);
        for (var reeks = 0; reeks < 100; reeks++)
        {
            var t1 = PotToestand.Begin(1);
            var t0 = new V0Toestand();
            decimal a = 0, t = 0, c = 0, d = 0, pv = 0;
            var start = Ms("2027-03-20T00:00:00Z") + reeks * 86_400_000L;
            for (var i = 0; i < 96; i++)
            {
                var ts = start + i * Q;
                decimal R(int max) => rnd.Next(3) == 0 ? 0 : rnd.Next(max);
                decimal da = R(4000), dt = R(4000), dc = R(2500), dd = R(2500), dpv = R(1500);
                var soc = rnd.Next(0, 101);
                var reden = rnd.Next(40) == 0 ? "gat" : null;
                var q = Kw(ts, Ex(a, a + da), Ex(t, t + dt), [new AccuKwartier(Ex(c, c + dc), Ex(d, d + dd), soc)],
                    [new PvKwartier(Dc: Ex(pv, pv + dpv))], reden);
                (var r1, t1) = Pot.Stap(reg, t1, q);
                var nacht = Nacht.IsNacht(ts);
                (var r0, t0) = V0Correctie.Stap(new V0Invoer(ts / 1000, da, dt, dc, dd, soc / 100m, nacht ? 0 : dpv, nacht, reden), t0, p0);
                Assert.Equal((r0.Geldig, r0.Correctie, r0.G, r0.Netlading, r0.NaarNet, r0.Huisdeel),
                    (r1.Geldig, r1.Correctie, r1.Accus[0].G, r1.Netlading, r1.NaarNet, r1.Huisdeel));
                a += da;
                t += dt;
                c += dc;
                d += dd;
                pv += dpv;
            }
        }
    }

    [Fact]
    public void Invarianten_met_meerdere_accus_en_intervallen()
    {
        var rnd = new Random(5);
        var reg = new InstallatieRegistratie([Dc10, Ac5(), Dc10 with { CapaciteitWh = 5000m }],
            [new PvVeldRegistratie(Koppeling.Dc, 5000m), new PvVeldRegistratie(Koppeling.Ac, 3000m)]);
        for (var reeks = 0; reeks < 60; reeks++)
        {
            var toestand = PotToestand.Begin(3);
            var standen = new decimal[3, 2];
            var somCorr = new decimal[3];
            var somBij = new decimal[3];
            decimal pv = 0;
            var start = Ms("2027-05-01T00:00:00Z") + reeks * 86_400_000L;
            for (var i = 0; i < 96; i++)
            {
                var ts = start + i * Q;
                TellerKwartier Teller(ref decimal s, int max)
                {
                    var delta = rnd.Next(2) == 0 ? 0 : rnd.Next(max);
                    var marge = rnd.Next(3) * 50;
                    var tk = Iv(s, s + marge, s + delta, s + delta + marge);
                    s += delta;
                    return tk;
                }

                var accus = new AccuKwartier[3];
                for (var j = 0; j < 3; j++)
                {
                    var l = standen[j, 0];
                    var o = standen[j, 1];
                    accus[j] = new AccuKwartier(Teller(ref l, 550), Teller(ref o, 550), rnd.Next(0, 101));
                    standen[j, 0] = l;
                    standen[j, 1] = o;
                }

                decimal a = 0, t = 0;
                var q = Kw(ts, Teller(ref a, 3000), Teller(ref t, 3000), accus,
                    [new PvKwartier(Dc: Teller(ref pv, 800)), null], rnd.Next(30) == 0 ? "gat" : null);
                var g0 = toestand.Accus.Select(x => x.G).ToArray();
                (var r, toestand) = Pot.Stap(reg, toestand, q);
                if (!r.Geldig)
                {
                    continue;
                }

                Assert.InRange(r.Correctie, 0m, r.NaarNet);
                Assert.True(r.NaarNet <= r.Accus.Sum(x => x.D));
                Assert.True(r.Netlading <= r.Afname);
                Assert.True(r.Accus.Sum(x => x.Netlading) <= r.Netlading);
                for (var j = 0; j < 3; j++)
                {
                    var x = r.Accus[j];
                    Assert.InRange(x.G, 0m, x.Cap);
                    Assert.True(x.Correctie <= x.D && x.Deel <= x.H);
                    somCorr[j] += x.Correctie;
                    somBij[j] += reg.Accus[j].Eta * x.Netlading;
                    // Nooit meer uit de pot dan erin zat plus wat erbij kwam (ook zonder cap na ongeldig).
                    Assert.True(x.Correctie <= g0[j]);
                }
            }

            for (var j = 0; j < 3; j++)
            {
                Assert.True(somCorr[j] <= somBij[j], $"accu {j}: Σcorrectie {somCorr[j]} > Ση·netlading {somBij[j]}");
            }
        }
    }

    [Fact]
    public void Slechtste_geval_afvoer_geeft_nooit_meer_correctie_dan_de_ontwerpvolgorde()
    {
        var rnd = new Random(9);
        for (var n = 0; n < 20000; n++)
        {
            var k = rnd.Next(1, 5);
            var g = Enumerable.Range(0, k).Select(_ => (decimal)rnd.Next(0, 3000)).ToArray();
            var d = Enumerable.Range(0, k).Select(_ => (decimal)(rnd.Next(2) == 0 ? 0 : rnd.Next(0, 1500))).ToArray();
            var h = d.Select(x => x + rnd.Next(0, 800)).ToArray();
            var naarNet = (decimal)rnd.Next(0, (int)d.Sum() + 1);
            var huisdeel = h.Sum() - naarNet;
            var x = Pot.VerdeelHuisdeel(g, d, h, huisdeel, naarNet);
            Assert.Equal(huisdeel, x.Sum());
            Assert.All(Enumerable.Range(0, k), i => Assert.InRange(x[i], 0m, h[i]));

            // Ontwerpvolgorde: grootste G eerst.
            var ontwerp = new decimal[k];
            var rest = huisdeel;
            foreach (var i in Enumerable.Range(0, k).OrderByDescending(i => g[i]).ThenBy(i => i))
            {
                ontwerp[i] = Math.Min(rest, h[i]);
                rest -= ontwerp[i];
            }

            decimal Corr(decimal[] y) => Math.Min(naarNet, Enumerable.Range(0, k).Sum(i => Math.Min(d[i], Math.Max(0, g[i] - y[i]))));
            Assert.True(Corr(x) <= Corr(ontwerp));
            if (k == 1 || naarNet == 0)
            {
                Assert.Equal(ontwerp, x);
            }

            // En geen enkele andere verdeling in stappen van 100 geeft minder (brute kracht voor twee accu's).
            if (k == 2 && huisdeel <= 3000)
            {
                for (decimal a = Math.Max(0, huisdeel - h[1]); a <= Math.Min(h[0], huisdeel); a += 1)
                {
                    Assert.True(Corr(x) <= Corr([a, huisdeel - a]), $"{string.Join(",", g)} | {string.Join(",", d)} | {string.Join(",", h)} | {naarNet}");
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------ η-tabel

    [Fact]
    public void Eta_tabel_laadt_en_controleert_waarden()
    {
        var t = EtaTabel.Standaard;
        Assert.Equal("2026-12-31.2", t.Versie);
        Assert.Contains(t.Regels, r => r.Merk == "growatt" && r.Eta is null);
        // Merk met een regel zonder getallen: de terugval, met de regel als bron.
        Assert.Equal(new Rendement(0.85m, 0.92m, "growatt/* (2026-12-31.2)"), t.Voor(Koppeling.Ac, "Growatt", "x"));
        Assert.Throws<FormatException>(() => EtaTabel.Lees(
            """{"versie":"x","terugval":{"eta":1.2,"eta_d":0.9},"merken":[]}"""));
    }

    // ------------------------------------------------------------------------------------ review K3 (fase K2)

    [Fact]
    public void Reset_delta_valt_weg_binnen_een_segment()
    {
        // Dagteller (vertraging 60 s, resolutie 100, max 6 000 W) met een reset in het venster van middernacht. Het
        // kwartier daarna (b₊₁ → b₊₂) ligt helemaal na de reset: δ = 200 mag de ondergrens niet verlagen.
        var g = DagtellerGrenzen().Select(x => (x.B, KlokSchatting.Nul, x.Monsters)).ToList();
        var b2 = Jan1Middernacht + 2 * Q;
        g.Add((b2, KlokSchatting.Nul, [new(b2 - 65_000, 2100), new(b2 - 5_000, 2200), new(b2 + 55_000, 2200), new(b2 + 65_000, 2300)]));
        var s = StandInterval.Reeks(Dagteller, g);
        var q = TellerKwartier.Uit(s[2], s[3]);
        // S_hi(b₊₁) = 7 400 + 1 300 + 100 = 8 800; S_lo(b₊₂) = 7 400 + 2 200 = 9 600 → Δ.laag = 800 (vroeger 600).
        Assert.Equal(800m, q.Laag());
        // Δ.hoog = (7 400 + 2 300 + 100 + 200) − (8 600 + 200) = 1 200: δ valt weg.
        Assert.Equal(1200m, q.Hoog());
        // Het kwartier mét de reset (b → b₊₁) telt δ wel in de bovengrens: (8 800 + 200) − (7 400 + 0) = 1 600.
        Assert.Equal(1600m, TellerKwartier.Uit(s[1], s[2]).Hoog());
    }

    [Fact]
    public void Monsters_met_hoog_onder_laag_of_onmogelijke_waarden_geven_een_ongeldige_grens()
    {
        var (a, ta) = StandInterval.Grens(TellerToestand.Leeg, new KanaalEigenschappen(), Jan1, KlokSchatting.Nul,
            [new(Jan1 - 1000, 10, 5), new(Jan1 + 1000, 20)]);
        Assert.Equal(new GrensUitkomst(null, "monsters"), a);
        Assert.Same(TellerToestand.Leeg, ta);
        var (b, _) = StandInterval.Grens(TellerToestand.Leeg, new KanaalEigenschappen(Wrap: decimal.MaxValue), Jan1, KlokSchatting.Nul,
            [new(Jan1 - 1000, decimal.MaxValue / 2), new(Jan1, 1), new(Jan1 + 1000, 2)]);
        Assert.Equal("monsters", b.Reden);
    }

    [Fact]
    public void Afgekapte_pot_zet_M_terug_zodat_afvoer_niet_verloren_gaat()
    {
        // Voorbeeld uit de review: stand [100, 110] in q1 met G = 0, daarna D_hi 150 / D_lo 140 en naar_net 30.
        var reg = new InstallatieRegistratie([Dc10], []);
        var q1 = Kw(Jan1, Ex(0, 0), Ex(0, 0), [new AccuKwartier(Ex(0, 0), new TellerKwartier(new Stand(100, 110), new Stand(100, 110)), 60)]);
        var q2 = Kw(Jan1 + Q, Ex(0, 0), Ex(0, 30), [new AccuKwartier(Ex(0, 0), new TellerKwartier(new Stand(100, 110), new Stand(140, 150)), 60)]);
        var (u, _) = Pot.Bereken(reg, PotToestand.Begin(1), [q1, q2]);
        // q1: H = 110 − 100 = 10, maar G = 0: die afvoer ging niet van de pot → M terug naar S_lo(b₁) = 100.
        Assert.Equal((10m, 100m), (u[0].Accus[0].H, u[0].Accus[0].M!.Value));
        // q2: D = 140 − 110 = 30 = naar_net; H = 150 − 100 = 50 → huisdeel 20 (zonder terugzetten: 10).
        Assert.Equal((30m, 50m, 20m), (u[1].Accus[0].D, u[1].Accus[0].H, u[1].Huisdeel));

        // Niet afgekapt (G groot genoeg): M blijft op S_hi, de stilstaande teller voert niets extra af.
        var (v, _) = Pot.Bereken(reg, new PotToestand([new AccuToestand(1000, null)], false), [q1, q2]);
        Assert.Equal((110m, 40m, 10m), (v[0].Accus[0].M!.Value, v[1].Accus[0].H, v[1].Huisdeel));
    }

    [Fact]
    public void Cap_bij_het_bijschrijven_zet_M_ook_terug()
    {
        // Stap 4 kapt G af op cap (soc 12 % → cap = (12 − 1 − 10) % × 10 000 = 100): ook dan gaat M terug naar S_lo(b₁),
        // zoals bij afkappen in stap 1 en 2 (review K2, mutant M19).
        var reg = new InstallatieRegistratie([Dc10], []);
        var q = Kw(Jan1, Ex(0, 500), Ex(0, 0), [new AccuKwartier(Ex(0, 500), new TellerKwartier(new Stand(100, 110), new Stand(100, 110)), 12)]);
        var (u, t) = Pot.Stap(reg, new PotToestand([new AccuToestand(100, 110)], false), q);
        Assert.Equal((0m, 500m, 100m), (u.Accus[0].H, u.Netlading, u.Accus[0].G));
        Assert.Equal(100m, u.Accus[0].M!.Value);
        Assert.Equal(100m, t.Accus[0].M!.Value);
    }

    [Fact]
    public void Knmi_maakt_alleen_nacht_als_de_zon_overal_onder_de_horizon_staat()
    {
        var schemer = 0;
        for (var t = Jan1; t < Jan1 + 96 * Q; t += Q)
        {
            var max = new[] { 0L, Q / 2, Q }.Max(o => Nacht.MaxHoogte(t + o));
            if (max >= 0)
            {
                Assert.False(Nacht.IsNacht(t, knmiInstralingNul: true));
            }
            else if (!Nacht.IsNacht(t))
            {
                // Burgerlijke schemering: zon tussen −6° en 0°. Hier mag KNMI het kwartier nacht maken.
                Assert.True(Nacht.IsNacht(t, knmiInstralingNul: true));
                schemer++;
            }
        }

        Assert.True(schemer > 0);
    }

    [Fact]
    public void Zon_op_kijkt_naar_begin_midden_en_eind()
    {
        // Rond zonsopkomst: een kwartier waarvan het midden nog onder de horizon ligt maar het eind erboven.
        var gevonden = false;
        for (var t = Jan1; t < Jan1 + 96 * Q; t += Q)
        {
            if (Nacht.MaxHoogte(t + Q / 2) <= 0 && Nacht.MaxHoogte(t + Q) > 0)
            {
                Assert.True(Nacht.ZonOp(t));
                gevonden = true;
            }
        }

        Assert.True(gevonden);
    }

    [Fact]
    public void V0_lege_reden_telt_als_geen_reden()
    {
        var p = new V0Params();
        var q = new V0Invoer(0, 0, 0, 0, 0, 0.5m, 0, true, "");
        Assert.True(V0Correctie.Stap(q, new V0Toestand(), p).Resultaat.Geldig);
    }

    [Fact]
    public void V0_proefreeks_reset_op_eerste_kwartier_vanaf_echt_vanaf_en_niet_opnieuw()
    {
        var p = new V0Params();
        // Netlading 1 000 per kwartier bij SoC 50 %: G groeit.
        V0Invoer Q(long ts) => new(ts, 1000, 0, 1000, 0, 0.5m, 0, true);
        // Kwartier 900 (echt_vanaf) ontbreekt: de reset gebeurt op 1 800, het eerste kwartier ≥ echt_vanaf.
        var (r, _) = V0Correctie.Bereken([Q(0), Q(1800)], new V0Toestand(), p, 900);
        Assert.Equal((1000m, true), (r[0].G, r[0].Proef));
        Assert.Equal((1000m, false), (r[1].G, r[1].Proef));
        // Incrementeel verder met de toestand van kwartier 1 800: geen nieuwe reset.
        var (r2, _) = V0Correctie.Bereken([Q(2700)], new V0Toestand(1000m), p, 900, vorigeTs: 1800);
        Assert.Equal(2000m, r2[0].G);
        // Toestand van vóór echt_vanaf: wel reset.
        var (r3, _) = V0Correctie.Bereken([Q(2700)], new V0Toestand(1000m), p, 900, vorigeTs: 0);
        Assert.Equal(1000m, r3[0].G);
    }
}
