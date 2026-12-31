namespace Obp.Core.Rekenen;

/// <summary>
/// Eén klokmeting (ontwerp v1 §5): op tijdstip <see cref="TMs"/> (knooppunttijd, ms) was de afwijking
/// <see cref="AfwijkingMs"/> (bijvoorbeeld apparaat − knooppunt of meter − knooppunt) met onzekerheid
/// <see cref="OnzekerheidMs"/> (halve rondreistijd). <see cref="Segment"/> telt de SNTP-stappen: metingen uit
/// verschillende segmenten worden nooit gecombineerd.
/// </summary>
public sealed record KlokMeting(long TMs, decimal AfwijkingMs, decimal OnzekerheidMs, int Segment = 0);

/// <summary>Afwijking en onzekerheid van een klok op één tijdstip. Niet <see cref="Geldig"/> = geen bruikbare meting.</summary>
public sealed record KlokSchatting(decimal AfwijkingMs, decimal OnzekerheidMs, bool Geldig = true)
{
    /// <summary>Geen klokterm (één apparaat, of het P1-apparaat zelf: het knipt op de meterklok).</summary>
    public static readonly KlokSchatting Nul = new(0m, 0m);

    /// <summary>Geen bruikbare meting: het kwartier wordt <c>klok</c>-ongeldig.</summary>
    public static readonly KlokSchatting Onbekend = new(0m, 0m, false);

    /// <summary>Binnen <c>klok_max</c> (standaard 2 s)?</summary>
    public bool BinnenTolerantie(decimal klokMaxMs) => Geldig && OnzekerheidMs <= klokMaxMs;
}

/// <summary>Klokmodel van ontwerp v1 §5.</summary>
public static class Klokmodel
{
    /// <summary>Grootste klokdrift: 100 ppm.</summary>
    public const decimal DriftMax = 0.0001m;

    /// <summary>Standaard <c>klok_max</c> in ms.</summary>
    public const decimal KlokMaxMs = 2000m;

    /// <summary>
    /// Afwijking op tijdstip <paramref name="tMs"/> uit de metingen van <paramref name="segment"/>.
    /// <para>Afwijking: lineair geïnterpoleerd tussen de omringende metingen; buiten de metingen de dichtstbijzijnde.</para>
    /// <para>Onzekerheid: elke meting <c>m</c> zegt dat de echte afwijking ligt in
    /// <c>a_m ± (onz_m + drift_max·|t − t_m|)</c>. De bibliotheek neemt de doorsnede van al die intervallen (ook van
    /// latere metingen) en als onzekerheid de grootste afstand van de geïnterpoleerde afwijking tot een rand van die
    /// doorsnede. Zo ligt de echte afwijking gegarandeerd binnen afwijking ± onzekerheid; de waarde is nooit groter dan
    /// twee keer het minimum uit het ontwerp en meestal kleiner. Lege doorsnede (drift boven 100 ppm) of geen meting
    /// in het segment: <see cref="KlokSchatting.Onbekend"/>.</para>
    /// </summary>
    public static KlokSchatting Schat(IReadOnlyList<KlokMeting> metingen, long tMs, int segment = 0)
    {
        var m = metingen.Where(x => x.Segment == segment).OrderBy(x => x.TMs).ToList();
        if (m.Count == 0)
        {
            return KlokSchatting.Onbekend;
        }

        var voor = m.LastOrDefault(x => x.TMs <= tMs);
        var na = m.FirstOrDefault(x => x.TMs >= tMs);
        decimal afw;
        if (voor is null)
        {
            afw = na!.AfwijkingMs;
        }
        else if (na is null || na.TMs == voor.TMs)
        {
            afw = voor.AfwijkingMs;
        }
        else
        {
            afw = voor.AfwijkingMs + (na.AfwijkingMs - voor.AfwijkingMs) * (tMs - voor.TMs) / (na.TMs - voor.TMs);
        }

        var lo = decimal.MinValue;
        var hi = decimal.MaxValue;
        foreach (var x in m)
        {
            if (x.OnzekerheidMs < 0)
            {
                throw new ArgumentException("negatieve onzekerheid", nameof(metingen));
            }

            var r = x.OnzekerheidMs + DriftMax * Math.Abs(tMs - x.TMs);
            lo = Math.Max(lo, x.AfwijkingMs - r);
            hi = Math.Min(hi, x.AfwijkingMs + r);
        }

        if (lo > hi)
        {
            return KlokSchatting.Onbekend;
        }

        return new KlokSchatting(afw, Math.Max(afw - lo, hi - afw));
    }

    /// <summary>
    /// Afwijking van apparaat X tegenover de meter: (X − knooppunt) − (meter − knooppunt); de onzekerheden tellen op.
    /// </summary>
    public static KlokSchatting TegenoverMeter(KlokSchatting apparaatMinKnooppunt, KlokSchatting meterMinKnooppunt) =>
        apparaatMinKnooppunt.Geldig && meterMinKnooppunt.Geldig
            ? new KlokSchatting(apparaatMinKnooppunt.AfwijkingMs - meterMinKnooppunt.AfwijkingMs,
                apparaatMinKnooppunt.OnzekerheidMs + meterMinKnooppunt.OnzekerheidMs)
            : KlokSchatting.Onbekend;
}
