namespace Obp.Core.Rekenen;

/// <summary>Registratiegegevens van één accu (geverifieerd door de leverancier; ontwerp v1 §6).</summary>
/// <param name="ReservePct">SoC-reserve in procentpunt.</param>
/// <param name="ResSocPct">Resolutie van het SoC-kanaal in procentpunt.</param>
/// <param name="POntlaadW">AC-ontlaadvermogen (vervalregel, plausibiliteit).</param>
/// <param name="PLaadW">Laadvermogen (plausibiliteit).</param>
/// <param name="Eta">η: bijschrijving (AC → pot). DC: 1.</param>
/// <param name="EtaD">η_d: SoC-cap (opgeslagen → AC). DC: 1.</param>
public sealed record AccuRegistratie(
    Koppeling Koppeling,
    decimal CapaciteitWh,
    decimal ReservePct,
    decimal ResSocPct,
    decimal POntlaadW,
    decimal PLaadW,
    decimal Eta = 1m,
    decimal EtaD = 1m)
{
    /// <summary>Factor van de vervalregel: 1,1 bij DC-tellers, 1,0 bij AC-tellers (§8.5).</summary>
    public decimal Factor() => Koppeling == Koppeling.Dc ? 1.1m : 1.0m;

    /// <summary><c>cap = η_d × max(0, soc_min − res_soc − reserve) × capaciteit</c>.</summary>
    public decimal Cap(decimal socMinPct) => EtaD * Math.Max(0m, socMinPct - ResSocPct - ReservePct) / 100m * CapaciteitWh;
}

/// <summary>Eén PV-veld uit de registratie.</summary>
public sealed record PvVeldRegistratie(Koppeling Koppeling, decimal NominaalW);

/// <summary>De registratie van een installatie, voor zover de rekenregels haar nodig hebben.</summary>
/// <param name="PNetMaxW">Aansluitwaarde voor de plausibiliteit van afname/teruglevering (null = geen controle).</param>
/// <param name="KlokMaxMs"><c>klok_max</c>.</param>
/// <param name="FMaand">Factor van de maandmethode (alleen ter vergelijking).</param>
public sealed record InstallatieRegistratie(
    IReadOnlyList<AccuRegistratie> Accus,
    IReadOnlyList<PvVeldRegistratie> PvVelden,
    decimal? PNetMaxW = null,
    decimal KlokMaxMs = Klokmodel.KlokMaxMs,
    decimal FMaand = 1.10m);

/// <summary>Eén accu in één kwartier: laad- en ontlaadteller en de laagste SoC (procent) in het kwartier.</summary>
public sealed record AccuKwartier(TellerKwartier Laden, TellerKwartier Ontladen, decimal? SocMinPct);

/// <summary>Aflezingen van een AC-PV-kanaal met vertraging (Envoy).</summary>
public sealed record PvAcKwartier(IReadOnlyList<Monster> Aflezingen, long VertragingMs, decimal Resolutie, KlokSchatting Klok);

/// <summary>Eén PV-veld in één kwartier: <see cref="Dc"/> voor een DC-veld, <see cref="Ac"/> voor een AC-veld.
/// Een veld zonder kanaal krijgt null in <see cref="KwartierInvoer.Pv"/>.</summary>
public sealed record PvKwartier(TellerKwartier? Dc = null, PvAcKwartier? Ac = null);

/// <summary>
/// Invoer van één gecombineerd kwartier (uitvoer van de combinator, ontwerp v1 §7).
/// </summary>
/// <param name="PeriodStartMs">Begin van het kwartier, UTC (meterklok), ms.</param>
/// <param name="Maand">Kalendermaand voor de maandmethode (bv. "2027-01"); door de aanroeper bepaald.</param>
/// <param name="Accus">Eén per accu in de registratie, in dezelfde volgorde.</param>
/// <param name="Pv">Eén per PV-veld in de registratie; null = veld zonder kanaal.</param>
/// <param name="KlokOnzekerheidMs">Grootste klokonzekerheid u van een apparaat met een kritieke rol.</param>
/// <param name="KnmiInstralingNul">KNMI-instraling ≈ 0 (maakt het kwartier nacht; optioneel).</param>
/// <param name="NieuweEpoch">Een apparaat met een accurol begon een nieuwe epoch: M_i opnieuw zetten.</param>
/// <param name="Reden">Al ongeldig volgens de combinator (gat, config, conflict, schema, rol niet ok, …).</param>
public sealed record KwartierInvoer(
    long PeriodStartMs,
    string Maand,
    TellerKwartier Afname,
    TellerKwartier Teruglevering,
    IReadOnlyList<AccuKwartier> Accus,
    IReadOnlyList<PvKwartier?> Pv,
    decimal KlokOnzekerheidMs = 0m,
    bool KnmiInstralingNul = false,
    bool NieuweEpoch = false,
    string? Reden = null);

/// <summary>Pot en telescopische afvoerstand van één accu. <see cref="M"/> null = opnieuw zetten bij de volgende geldige grens.</summary>
public sealed record AccuToestand(decimal G, decimal? M);

/// <summary>Toestand tussen kwartieren.</summary>
public sealed record PotToestand(IReadOnlyList<AccuToestand> Accus, bool CapNaOngeldig)
{
    /// <summary>Begin: alle potten leeg, M nog te zetten.</summary>
    public static PotToestand Begin(int accus) => new(Enumerable.Repeat(new AccuToestand(0m, null), accus).ToList(), false);
}

/// <summary>Uitkomst per accu.</summary>
/// <param name="C">ΔC_i.laag.</param>
/// <param name="D">ΔD_i.laag.</param>
/// <param name="H">ΔD_i.afvoer (telescopisch).</param>
/// <param name="Cap">cap_i met de SoC van dit kwartier.</param>
/// <param name="Deel">Afgevoerd huisdeel.</param>
/// <param name="Netlading">Toegedeelde netlading (vóór η).</param>
/// <param name="G">G_i na het kwartier.</param>
/// <param name="M">M_i na het kwartier.</param>
public sealed record AccuUitkomst(
    decimal C, decimal D, decimal H, decimal Cap, decimal Deel, decimal Correctie, decimal Netlading, decimal G, decimal? M);

/// <summary>Uitkomst van één kwartier: alle termen, per accu, geldigheid en reden.</summary>
public sealed record KwartierUitkomst(
    long PeriodStartMs,
    string Maand,
    bool Nacht,
    bool Geldig,
    string? Reden,
    decimal Pv,
    IReadOnlyList<string> PvBronnen,
    decimal Afname,
    decimal Terug,
    decimal NaarNet,
    decimal Huisdeel,
    decimal Overdracht,
    decimal Netlading,
    decimal Correctie,
    decimal NlMaand,
    decimal BnMaand,
    IReadOnlyList<AccuUitkomst> Accus);

/// <summary>Totalen over een reeks kwartieren.</summary>
public sealed record PotTotaal(
    decimal Correctie,
    decimal Nacht,
    decimal Dag,
    decimal Netlading,
    decimal NaarNet,
    int Kwartieren,
    int Ongeldig,
    decimal Maandmethode,
    IReadOnlyDictionary<string, decimal> MaandmethodePerMaand);

/// <summary>
/// De pot per accu van ontwerp v1 §8.2–8.5.
/// </summary>
public static class Pot
{
    /// <summary>Grootste aantal accu's (de slechtste-gevalverdeling probeert alle deelverzamelingen).</summary>
    public const int MaxAccus = 16;

    /// <summary>Kwartieren in volgorde verwerken.</summary>
    public static (IReadOnlyList<KwartierUitkomst> Uitkomsten, PotToestand Toestand) Bereken(
        InstallatieRegistratie reg, PotToestand toestand, IEnumerable<KwartierInvoer> kwartieren)
    {
        var uit = new List<KwartierUitkomst>();
        foreach (var q in kwartieren.OrderBy(x => x.PeriodStartMs))
        {
            (var r, toestand) = Stap(reg, toestand, q);
            uit.Add(r);
        }

        return (uit, toestand);
    }

    /// <summary>Eén kwartier.</summary>
    public static (KwartierUitkomst Uitkomst, PotToestand Toestand) Stap(InstallatieRegistratie reg, PotToestand toestand, KwartierInvoer q)
    {
        var n = reg.Accus.Count;
        if (n > MaxAccus)
        {
            throw new ArgumentException($"meer dan {MaxAccus} accu's", nameof(reg));
        }

        if (toestand.Accus.Count != n)
        {
            throw new ArgumentException("toestand past niet bij de registratie", nameof(toestand));
        }

        var nacht = Nacht.IsNacht(q.PeriodStartMs, q.KnmiInstralingNul);
        var reden = Reden(reg, q, nacht);
        if (reden is not null)
        {
            return Ongeldig(reg, toestand, q, nacht, reden);
        }

        // PV
        decimal pv = 0;
        var pvBronnen = new List<string>();
        if (nacht)
        {
            pvBronnen.AddRange(reg.PvVelden.Select(_ => "nacht"));
        }
        else
        {
            var zonOp = Nacht.ZonOp(q.PeriodStartMs);
            for (var j = 0; j < reg.PvVelden.Count; j++)
            {
                var veld = reg.PvVelden[j];
                var k = q.Pv[j];
                if (veld.Koppeling == Koppeling.Dc && k?.Dc is { } dc)
                {
                    pv += dc.Hoog();
                    pvBronnen.Add("teller");
                }
                else if (veld.Koppeling == Koppeling.Ac && k?.Ac is { } ac)
                {
                    var (wh, bron) = PvGrens.Ac(ac.Aflezingen, q.PeriodStartMs, q.PeriodStartMs + Getallen.KwartierMs,
                        ac.VertragingMs, ac.Klok, ac.Resolutie, veld.NominaalW, zonOp);
                    pv += wh;
                    pvBronnen.Add(bron);
                }
                else
                {
                    pv += PvGrens.Nominaal(veld.NominaalW);
                    pvBronnen.Add("geen-kanaal");
                }
            }
        }

        var afname = q.Afname.Laag();
        var terug = q.Teruglevering.Laag();
        var g = new decimal[n];
        var m = new decimal[n];
        var c = new decimal[n];
        var d = new decimal[n];
        var h = new decimal[n];
        var cap = new decimal[n];
        var afgekapt = new bool[n];
        for (var i = 0; i < n; i++)
        {
            var a = q.Accus[i];
            cap[i] = reg.Accus[i].Cap(a.SocMinPct!.Value);
            // Stap 1: cap na ongeldig.
            g[i] = toestand.CapNaOngeldig ? Math.Min(toestand.Accus[i].G, cap[i]) : toestand.Accus[i].G;
            afgekapt[i] = g[i] < toestand.Accus[i].G;
            c[i] = a.Laden.Laag();
            d[i] = a.Ontladen.Laag();
            // Telescopische afvoer (§8.1): M_i opnieuw zetten op S_lo van de eerste geldige grens. Het kader is dat
            // van de bovengrens inclusief onbekende resetenergie (Stand.HiAbs / LoAbs).
            var mi = q.NieuweEpoch ? null : toestand.Accus[i].M;
            var mStart = mi ?? a.Ontladen.Begin!.LoAbs;
            h[i] = Math.Max(0m, a.Ontladen.Eind!.HiAbs - mStart);
            m[i] = Math.Max(mStart, a.Ontladen.Eind.HiAbs);
        }

        var naarNet = Math.Min(d.Sum(), Math.Max(0m, terug - pv));
        // ΣH ≥ ΣD ≥ naar_net zolang M_i ≤ S_hi(b₀); de max(0, ·) vangt de rest af.
        var huisdeel = Math.Max(0m, h.Sum() - naarNet);
        var overdracht = n > 1 ? huisdeel : 0m;
        var netlading = Math.Min(afname, Math.Max(0m, c.Sum() - pv - overdracht));

        // Stap 2: huisdeel afvoeren in het slechtste geval.
        var deel = VerdeelHuisdeel(g, d, h, huisdeel, naarNet);
        for (var i = 0; i < n; i++)
        {
            afgekapt[i] |= deel[i] > g[i];
            g[i] = Math.Max(0m, g[i] - deel[i]);
        }

        // Stap 3: correctie, eerst bij de kleinste G_i.
        var corr = new decimal[n];
        var rest = naarNet;
        foreach (var i in Enumerable.Range(0, n).OrderBy(i => g[i]).ThenBy(i => i))
        {
            corr[i] = Math.Min(rest, Math.Min(d[i], g[i]));
            rest -= corr[i];
            g[i] -= corr[i];
        }

        // Stap 4: netlading naar rato van C_i bijschrijven, met η_i, begrensd door cap_i.
        var nl = new decimal[n];
        var somC = c.Sum();
        for (var i = 0; i < n; i++)
        {
            nl[i] = netlading == 0 || c[i] == 0 ? 0m
                : c[i] == somC ? netlading
                : Getallen.OmlaagMilli(netlading * c[i] / somC);
            var bij = g[i] + reg.Accus[i].Eta * nl[i];
            afgekapt[i] |= bij > cap[i];
            g[i] = Math.Min(bij, cap[i]);

            // Werd G_i afgekapt (op 0 in stap 2, of op cap_i in stap 1 of 4), dan is een deel van de afvoer tot nu toe
            // niet echt van de pot gegaan. M_i gaat dan terug naar S_lo(b₁), zodat die mogelijke ontlading later
            // opnieuw kan worden afgevoerd (review K3, bevinding 2).
            if (afgekapt[i])
            {
                m[i] = Math.Min(m[i], q.Accus[i].Ontladen.Eind!.LoAbs);
            }
        }

        var accus = Enumerable.Range(0, n)
            .Select(i => new AccuUitkomst(c[i], d[i], h[i], cap[i], deel[i], corr[i], nl[i], g[i], m[i]))
            .ToList();
        var uitkomst = new KwartierUitkomst(q.PeriodStartMs, q.Maand, nacht, true, null, pv, pvBronnen, afname, terug, naarNet,
            huisdeel, overdracht, netlading, corr.Sum(), Math.Min(afname, somC), Math.Min(terug, d.Sum()), accus);
        var nieuw = new PotToestand(Enumerable.Range(0, n).Select(i => new AccuToestand(g[i], m[i])).ToList(), false);
        return (uitkomst, nieuw);
    }

    /// <summary>
    /// Stap 2: verdeel <paramref name="huisdeel"/> over de accu's, per accu ten hoogste H_i, zó dat de correctie van
    /// dit kwartier zo klein mogelijk wordt; de rest gaat naar de grootste G_i eerst (ontwerp §8.2).
    /// <para>
    /// Het ontwerp schrijft "te beginnen bij de grootste G_i" voor. Dat is niet altijd het slechtste geval: een grote pot
    /// van een accu die niet naar het net ontlaadt (D_i = 0) afvoeren, verlaagt de correctie niet, terwijl afvoeren bij
    /// een accu die wél naar het net ontlaadt dat wel doet. De correctie is <c>min(naar_net, Σ min(D_i, G_i − x_i)⁺)</c>.
    /// Accu i verlaagt die pas na <c>w_i = max(0, G_i − D_i)</c> afvoer, en dan met ten hoogste
    /// <c>min(D_i, G_i, H_i − w_i)</c>. De bibliotheek probeert alle deelverzamelingen van "geactiveerde" accu's (n ≤ 16)
    /// en kiest de grootste verlaging; bij gelijkspel en bij naar_net = 0 is de uitkomst die van het ontwerp.
    /// </para>
    /// </summary>
    public static decimal[] VerdeelHuisdeel(decimal[] g, decimal[] d, decimal[] h, decimal huisdeel, decimal naarNet)
    {
        var n = g.Length;
        var x = new decimal[n];
        var grootsteEerst = Enumerable.Range(0, n).OrderByDescending(i => g[i]).ThenBy(i => i).ToArray();
        if (naarNet > 0 && n > 1)
        {
            var w = new decimal[n];
            var k = new decimal[n];
            for (var i = 0; i < n; i++)
            {
                w[i] = Math.Max(0m, g[i] - d[i]);
                k[i] = Math.Max(0m, Math.Min(Math.Min(d[i], g[i]), h[i] - w[i]));
            }

            // Voorkeur bij gelijkspel: de verzameling die de grootste-G-eerst-volgorde zelf zou kiezen (geen afwijking
            // van het ontwerp zonder winst). Daarom eerst die verlaging bepalen.
            var besteMasker = -1;
            var besteR = Verlaging(OntwerpVerdeling(grootsteEerst, h, huisdeel), g, d);
            for (var masker = 1; masker < 1 << n; masker++)
            {
                decimal kosten = 0, ruimte = 0;
                var kan = true;
                for (var i = 0; i < n && kan; i++)
                {
                    if ((masker & (1 << i)) == 0)
                    {
                        continue;
                    }

                    kan = w[i] <= h[i] && k[i] > 0;
                    kosten += w[i];
                    ruimte += k[i];
                }

                if (!kan || kosten > huisdeel)
                {
                    continue;
                }

                var r = Math.Min(huisdeel - kosten, ruimte);
                if (r > besteR)
                {
                    besteR = r;
                    besteMasker = masker;
                }
            }

            if (besteMasker >= 0)
            {
                var rest = huisdeel;
                foreach (var i in grootsteEerst.Where(i => (besteMasker & (1 << i)) != 0))
                {
                    x[i] = w[i];
                    rest -= w[i];
                }

                foreach (var i in grootsteEerst.Where(i => (besteMasker & (1 << i)) != 0))
                {
                    var y = Math.Min(rest, k[i]);
                    x[i] += y;
                    rest -= y;
                }

                foreach (var i in grootsteEerst)
                {
                    var y = Math.Min(rest, h[i] - x[i]);
                    x[i] += y;
                    rest -= y;
                }

                return x;
            }
        }

        return OntwerpVerdeling(grootsteEerst, h, huisdeel);
    }

    private static decimal[] OntwerpVerdeling(int[] grootsteEerst, decimal[] h, decimal huisdeel)
    {
        var x = new decimal[h.Length];
        var rest = huisdeel;
        foreach (var i in grootsteEerst)
        {
            x[i] = Math.Min(rest, h[i]);
            rest -= x[i];
        }

        return x;
    }

    /// <summary>Hoeveel Σ min(D_i, G_i) daalt door afvoer x.</summary>
    private static decimal Verlaging(decimal[] x, decimal[] g, decimal[] d)
    {
        decimal r = 0;
        for (var i = 0; i < g.Length; i++)
        {
            r += Math.Min(d[i], g[i]) - Math.Min(d[i], Math.Max(0m, g[i] - x[i]));
        }

        return r;
    }

    private static string? Reden(InstallatieRegistratie reg, KwartierInvoer q, bool nacht)
    {
        if (q.Reden is not null)
        {
            return q.Reden;
        }

        if (q.Accus.Count != reg.Accus.Count || q.Pv.Count != reg.PvVelden.Count)
        {
            return "config";
        }

        if (q.KlokOnzekerheidMs > reg.KlokMaxMs)
        {
            return "klok";
        }

        var fout = q.Afname.Fout() ?? q.Teruglevering.Fout();
        for (var i = 0; fout is null && i < q.Accus.Count; i++)
        {
            fout = q.Accus[i].Laden.Fout() ?? q.Accus[i].Ontladen.Fout() ?? (q.Accus[i].SocMinPct is null ? "ontbreekt" : null);
        }

        if (!nacht)
        {
            // Overdag zijn alle PV-velden kritiek; een veld zonder kanaal krijgt de nominale grens.
            for (var j = 0; fout is null && j < reg.PvVelden.Count; j++)
            {
                if (reg.PvVelden[j].Koppeling == Koppeling.Dc && q.Pv[j]?.Dc is { } dc)
                {
                    fout = dc.Fout();
                }
                else if (reg.PvVelden[j].Koppeling == Koppeling.Ac && q.Pv[j]?.Ac is { } ac && !ac.Klok.BinnenTolerantie(reg.KlokMaxMs))
                {
                    fout = "klok";
                }
            }
        }

        if (fout is not null)
        {
            return fout;
        }

        foreach (var a in q.Accus)
        {
            if (a.SocMinPct is < 0m or > 100m)
            {
                return "soc";
            }
        }

        if (reg.PNetMaxW is { } pNet && Math.Max(q.Afname.Laag(), q.Teruglevering.Laag()) > pNet / 4m)
        {
            return "te-groot";
        }

        for (var i = 0; i < q.Accus.Count; i++)
        {
            var r = reg.Accus[i];
            if (q.Accus[i].Laden.Laag() > r.PLaadW * r.Factor() / 4m || q.Accus[i].Ontladen.Laag() > r.POntlaadW * r.Factor() / 4m)
            {
                return "te-groot";
            }
        }

        return null;
    }

    /// <summary>Ongeldig kwartier: geen correctie, vervalregel (§8.5), M_i opnieuw zetten, daarna cap na ongeldig.</summary>
    private static (KwartierUitkomst, PotToestand) Ongeldig(
        InstallatieRegistratie reg, PotToestand t, KwartierInvoer q, bool nacht, string reden)
    {
        var n = reg.Accus.Count;
        var accus = new List<AccuUitkomst>(n);
        var nieuw = new List<AccuToestand>(n);
        for (var i = 0; i < n; i++)
        {
            var r = reg.Accus[i];
            var g = Math.Max(0m, t.Accus[i].G - r.POntlaadW * r.Factor() / 4m);
            accus.Add(new AccuUitkomst(0, 0, 0, 0, 0, 0, 0, g, null));
            nieuw.Add(new AccuToestand(g, null));
        }

        return (new KwartierUitkomst(q.PeriodStartMs, q.Maand, nacht, false, reden, 0, [], 0, 0, 0, 0, 0, 0, 0, 0, 0, accus),
            new PotToestand(nieuw, true));
    }

    /// <summary>Totalen; de maandmethode per kalendermaand: Σ_maand min(Σnl, f × Σbn).</summary>
    public static PotTotaal Totaal(IReadOnlyList<KwartierUitkomst> uitkomsten, decimal fMaand = 1.10m)
    {
        decimal corr = 0, nacht = 0, dag = 0, nl = 0, bn = 0;
        var ongeldig = 0;
        var perMaand = new SortedDictionary<string, (decimal Nl, decimal Bn)>(StringComparer.Ordinal);
        foreach (var r in uitkomsten)
        {
            if (!r.Geldig)
            {
                ongeldig++;
                continue;
            }

            corr += r.Correctie;
            if (r.Nacht)
            {
                nacht += r.Correctie;
            }
            else
            {
                dag += r.Correctie;
            }

            nl += r.Netlading;
            bn += r.NaarNet;
            var mnd = perMaand.GetValueOrDefault(r.Maand);
            perMaand[r.Maand] = (mnd.Nl + r.NlMaand, mnd.Bn + r.BnMaand);
        }

        var methode = perMaand.ToDictionary(x => x.Key, x => Math.Min(x.Value.Nl, fMaand * x.Value.Bn), StringComparer.Ordinal);
        return new PotTotaal(corr, nacht, dag, nl, bn, uitkomsten.Count, ongeldig, methode.Values.Sum(),
            new SortedDictionary<string, decimal>(methode, StringComparer.Ordinal));
    }
}
