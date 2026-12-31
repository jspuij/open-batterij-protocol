namespace Obp.Core.Rekenen;

/// <summary>
/// Parameters van de v0-rekenregels (ontwerp v1 §8.6; v0 §6.1). Getrouwe kopie van <c>Params</c> in
/// <c>homeassistant/custom_components/obp/correctie.py</c>; SoC als fractie 0..1.
/// </summary>
public sealed record V0Params(
    decimal CapaciteitWh = 48000m,
    decimal SocReserve = 0.12m,
    decimal POntlaadMaxW = 9450m,
    decimal PLaadMaxW = 9450m,
    decimal PNetMaxW = 17250m,
    decimal DcFactor = 1.1m,
    decimal ScanS = 60m,
    decimal StapWh = 100m,
    decimal FMaand = 1.10m)
{
    /// <summary>ε_max = stap + P_ontlaad_max × scan / 3600.</summary>
    public decimal EpsWh => StapWh + POntlaadMaxW * ScanS / 3600m;

    public decimal MaxNetWh => PNetMaxW * (900m + ScanS) / 3600m + 10m;

    public decimal PBatMaxW => Math.Max(POntlaadMaxW, PLaadMaxW);

    public decimal MaxBatWh => PBatMaxW * DcFactor * (900m + ScanS) / 3600m + StapWh;

    /// <summary>Vervalstap: P_ontlaad_max × dc_factor × 0,25 h.</summary>
    public decimal VervalWh => POntlaadMaxW * DcFactor * 900m / 3600m;
}

/// <summary>Gemeten grootheden van één v0-kwartier (Wh; null = ontbreekt).</summary>
public sealed record V0Invoer(
    long Ts,
    decimal? Afname,
    decimal? Terug,
    decimal? Geladen,
    decimal? Ontladen,
    decimal? SocMin,
    decimal PvMax,
    bool Nacht,
    string? Reden = null);

/// <summary>Uitkomst van één v0-kwartier.</summary>
public sealed record V0Resultaat(
    long Ts,
    bool Geldig,
    string? Reden,
    decimal Netlading,
    decimal NaarNet,
    decimal Huisdeel,
    decimal Eps,
    decimal Correctie,
    decimal G,
    decimal NlMaand,
    decimal BnMaand,
    bool Nacht,
    bool Proef = false);

/// <summary>Toestand tussen v0-kwartieren.</summary>
public sealed record V0Toestand(decimal G = 0m, bool CapNaOngeldig = false, decimal VorigHuis = 0m);

/// <summary>Totalen van de v0-regels.</summary>
public sealed record V0Totaal(
    decimal Correctie, decimal Nacht, decimal Dag, decimal Netlading, decimal NaarNet, decimal NlMaand, decimal BnMaand,
    int Ongeldig, int Kwartieren, bool Proef, decimal Maandmethode);

/// <summary>
/// De v0-pot met één accu, met ε en de begrenzing door het vorige huisdeel (§8.6). Getrouwe port van
/// <c>stap</c>, <c>bereken</c>, <c>totaal</c> en <c>pv_grens</c> uit <c>correctie.py</c>.
/// </summary>
public static class V0Correctie
{
    private static string? OngeldigReden(V0Invoer q, V0Params p)
    {
        if (!string.IsNullOrEmpty(q.Reden))
        {
            // Zoals in Python: een lege reden telt als geen reden.
            return q.Reden;
        }

        if (q.Afname is not { } a || q.Terug is not { } t || q.Geladen is not { } c || q.Ontladen is not { } d || q.SocMin is not { } s)
        {
            return "ontbreekt";
        }

        if (Math.Min(Math.Min(a, t), Math.Min(c, d)) < 0)
        {
            return "teller-terug";
        }

        if (Math.Max(a, t) > p.MaxNetWh || Math.Max(c, d) > p.MaxBatWh)
        {
            return "te-groot";
        }

        return s is < 0m or > 1m ? "soc" : null;
    }

    /// <summary>Eén kwartier.</summary>
    public static (V0Resultaat Resultaat, V0Toestand Toestand) Stap(V0Invoer q, V0Toestand t, V0Params p)
    {
        var reden = OngeldigReden(q, p);
        if (reden is not null)
        {
            var gv = Math.Max(0m, t.G - p.VervalWh);
            // Onbekend wat er in het ongeldige kwartier naar het huis ging: volgende kwartier de volle ε.
            return (new V0Resultaat(q.Ts, false, reden, 0, 0, 0, 0, 0, gv, 0, 0, q.Nacht), new V0Toestand(gv, true, p.EpsWh));
        }

        decimal afname = q.Afname!.Value, terug = q.Terug!.Value, geladen = q.Geladen!.Value, ontladen = q.Ontladen!.Value;
        var cap = Math.Max(0m, q.SocMin!.Value - p.SocReserve) * p.CapaciteitWh;
        var pv = q.PvMax;
        var g = t.CapNaOngeldig ? Math.Min(t.G, cap) : t.G;
        var netlading = Math.Min(afname, Math.Max(0m, geladen - pv));
        var naarNet = Math.Min(ontladen, Math.Max(0m, terug - pv));
        var eps = Math.Min(naarNet, Math.Min(p.EpsWh, t.VorigHuis));
        naarNet -= eps;
        var huisdeel = ontladen - naarNet;
        g = Math.Max(0m, g - huisdeel);
        var correctie = Math.Min(naarNet, g);
        g -= correctie;
        g = Math.Min(g + netlading, cap);
        return (new V0Resultaat(q.Ts, true, null, netlading, naarNet, huisdeel, eps, correctie, g,
                Math.Min(afname, geladen), Math.Min(terug, ontladen), q.Nacht),
            new V0Toestand(g, false, huisdeel));
    }

    /// <summary>
    /// Kwartieren in volgorde. Bij het eerste kwartier met <c>ts ≥ echtVanaf</c> begint G opnieuw op 0 (proefreeks
    /// daarvoor), maar alleen als de begintoestand nog van vóór <paramref name="echtVanaf"/> is.
    /// <paramref name="vorigeTs"/> is de ts van het kwartier waar <paramref name="t"/> bij hoort (null = verse start);
    /// zo reset een incrementele aanroep met een meegenomen toestand niet opnieuw (gelijk aan <c>bereken</c> in
    /// <c>correctie.py</c>).
    /// </summary>
    public static (IReadOnlyList<V0Resultaat> Resultaten, IReadOnlyList<V0Toestand> Toestanden) Bereken(
        IEnumerable<V0Invoer> invoer, V0Toestand t, V0Params p, long echtVanaf, long? vorigeTs = null)
    {
        var uit = new List<V0Resultaat>();
        var toestanden = new List<V0Toestand>();
        var vorige = vorigeTs;
        foreach (var q in invoer.OrderBy(x => x.Ts))
        {
            if (q.Ts >= echtVanaf && (vorige is null || vorige < echtVanaf))
            {
                t = new V0Toestand();
            }

            vorige = q.Ts;
            (var r, t) = Stap(q, t, p);
            uit.Add(r with { Proef = q.Ts < echtVanaf });
            toestanden.Add(t);
        }

        return (uit, toestanden);
    }

    /// <summary>Optellen; met <paramref name="maandVan"/> wordt de maandmethode per kalendermaand berekend.</summary>
    public static V0Totaal Totaal(IReadOnlyList<V0Resultaat> res, V0Params p, Func<long, string>? maandVan = null)
    {
        decimal corr = 0, nacht = 0, dag = 0, nl = 0, nn = 0, nlm = 0, bnm = 0;
        int ongeldig = 0;
        var proef = false;
        var perMaand = new Dictionary<string, (decimal Nl, decimal Bn)>();
        foreach (var r in res)
        {
            proef |= r.Proef;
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
            nn += r.NaarNet;
            nlm += r.NlMaand;
            bnm += r.BnMaand;
            if (maandVan is not null)
            {
                var k = maandVan(r.Ts);
                var v = perMaand.GetValueOrDefault(k);
                perMaand[k] = (v.Nl + r.NlMaand, v.Bn + r.BnMaand);
            }
        }

        var methode = perMaand.Count == 0
            ? Math.Min(nlm, p.FMaand * bnm)
            : perMaand.Values.Sum(x => Math.Min(x.Nl, p.FMaand * x.Bn));
        return new V0Totaal(corr, nacht, dag, nl, nn, nlm, bnm, ongeldig, res.Count, proef, methode);
    }

    /// <summary>AC-PV-bovengrens uit twee kwartierstanden (v0 §6.2; <c>pv_grens</c>).</summary>
    public static (decimal Wh, string Bron) PvGrens(decimal? standVoor, decimal? standNa, bool nacht, bool zonOp, decimal nominaalWh)
    {
        if (nacht)
        {
            return (0m, "nacht");
        }

        if (standVoor is not { } v || standNa is not { } n)
        {
            return (nominaalWh, "nominaal");
        }

        if (n < v)
        {
            return (nominaalWh, "terugloop");
        }

        return zonOp && n == v ? (nominaalWh, "stilstand") : (n - v, "teller");
    }
}
