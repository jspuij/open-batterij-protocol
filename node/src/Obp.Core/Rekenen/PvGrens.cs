namespace Obp.Core.Rekenen;

/// <summary>Bovengrenzen voor PV-opwek per veld (ontwerp v1 §8.2, v0 §6.2).</summary>
public static class PvGrens
{
    /// <summary>Veld zonder kanaal, of zonder bruikbare stand: nominaal × 0,25 h.</summary>
    public static decimal Nominaal(decimal nominaalW) => nominaalW / 4m;

    /// <summary>
    /// AC-bovengrens van één veld uit aflezingen met vertraging L (Envoy):
    /// <code>
    /// t_j = laatste aflezing met t ≤ b₀' − u          b' = b + afwijking (klok van het apparaat)
    /// t_k = eerste aflezing met t ≥ b₁' + L + u
    /// grens = C(t_k) + resolutie − C(t_j)
    /// </code>
    /// Nominaal bij een ontbrekende aflezing of klok (<c>nominaal</c>), een teruglopende stand (<c>terugloop</c>) of een
    /// gelijke stand terwijl de zon ergens in Nederland op is (<c>stilstand</c>).
    /// </summary>
    public static (decimal Wh, string Bron) Ac(IReadOnlyList<Monster> aflezingen, long b0Ms, long b1Ms, long vertragingMs,
        KlokSchatting klok, decimal resolutie, decimal nominaalW, bool zonOp)
    {
        var nominaal = Nominaal(nominaalW);
        if (!klok.Geldig)
        {
            return (nominaal, "nominaal");
        }

        var a = aflezingen.OrderBy(x => x.TMs).ToList();
        var voor = a.LastOrDefault(x => x.TMs <= b0Ms + klok.AfwijkingMs - klok.OnzekerheidMs);
        var na = a.FirstOrDefault(x => x.TMs >= b1Ms + klok.AfwijkingMs + vertragingMs + klok.OnzekerheidMs);
        if (voor is null || na is null)
        {
            return (nominaal, "nominaal");
        }

        if (na.Hoog < voor.Laag)
        {
            return (nominaal, "terugloop");
        }

        if (zonOp && na.Hoog == voor.Laag)
        {
            return (nominaal, "stilstand");
        }

        return (na.Hoog + resolutie - voor.Laag, "teller");
    }
}

/// <summary>Definitieve termijn van een gecombineerd kwartier (ontwerp v1 §7.3).</summary>
public static class Termijn
{
    /// <summary>Uiterste termijn: 48 h na het einde van het kwartier.</summary>
    public const long MaxS = 48 * 3600;

    /// <summary>
    /// Seconden na het einde van het kwartier waarop het definitief wordt:
    /// <c>⌈(vertraging + verversing)/900⌉ × 900 + 900 + 600</c>, het maximum over de kritieke kanalen, ten hoogste 48 h.
    /// Zonder kanalen met vertraging: 1 500 s (25 min).
    /// </summary>
    public static long DefinitiefNaS(IEnumerable<(long VertragingS, long VerversingS)> kritiekeKanalen)
    {
        long max = 0;
        foreach (var (v, r) in kritiekeKanalen)
        {
            max = Math.Max(max, (v + r + 899) / 900 * 900);
        }

        return Math.Min(max + 900 + 600, MaxS);
    }
}
