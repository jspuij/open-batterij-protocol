namespace Obp.Core.Rekenen;

/// <summary>Resetgedrag van een teller (kanaalveld <c>reset</c>).</summary>
public enum ResetSoort
{
    Geen,
    Periodiek,
    Onbekend,
}

/// <summary>
/// Eén monster <c>[t_ms, waarde]</c> in de tijd van het apparaat. Gewone tellers: <see cref="Laag"/> = <see cref="Hoog"/>.
/// Geïntegreerde tellers (<c>teller-geintegreerd</c>) melden zelf een laagste en een hoogste stand.
/// Waarden zijn al geschaald naar Wh (eenheid, exponent, factor toegepast).
/// </summary>
public sealed record Monster(long TMs, decimal Laag, decimal Hoog)
{
    public Monster(long tMs, decimal waarde) : this(tMs, waarde, waarde)
    {
    }
}

/// <summary>Eigenschappen van een tellerkanaal die de stand-intervallen bepalen (ontwerp v1 §3).</summary>
/// <param name="VertragingMs">Hoe ver de gelezen waarde achterloopt op de werkelijkheid.</param>
/// <param name="Resolutie">Kleinste stap in Wh; komt bij <c>S_hi</c> bij.</param>
/// <param name="Wrap">Modulus voor omslaande tellers (null = geen). Ten hoogste één omslag per kwartier.</param>
/// <param name="Reset">Dagteller (<see cref="ResetSoort.Periodiek"/>) of niet.</param>
/// <param name="MaxVermogenW">Grootste vermogen op dit kanaal (registratie, met factor). Nodig om een dagreset binnen
/// een grensvenster te overbruggen: de energie tussen het laatste monster vóór en het eerste na de reset is
/// onbekend en telt voor de bovengrens als <c>MaxVermogenW × gat</c>.</param>
public sealed record KanaalEigenschappen(
    long VertragingMs = 0,
    decimal Resolutie = 0m,
    decimal? Wrap = null,
    ResetSoort Reset = ResetSoort.Geen,
    decimal? MaxVermogenW = null);

/// <summary>
/// Stand-interval op een grens: de werkelijke stand ligt in [<see cref="Lo"/>, <see cref="Hi"/>], plus een onbekend
/// deel uit eerdere dagresets binnen een grensvenster.
/// <para>Na een dagreset binnen een venster loopt de reeks door op één basis (de laatste stand vóór de reset). De
/// energie tussen het laatste monster vóór en het eerste na de reset is onbekend, ten hoogste δ (resolutie + max
/// vermogen × gat + hoog − laag van het monster vóór de reset). <see cref="DeltaLo"/> en <see cref="DeltaHi"/> zijn de
/// opgetelde δ's tot het resetsegment van het monster dat <see cref="Lo"/> respectievelijk <see cref="Hi"/> gaf. Voor
/// een kwartier telt alleen de δ van resets tússen b₀ en b₁ mee, en alleen in de bovengrens:
/// <c>Δ.hoog = (Hi(b₁) + DeltaHi(b₁)) − (Lo(b₀) + DeltaLo(b₀))</c>; <c>Δ.laag = Lo(b₁) − Hi(b₀)</c>. Binnen één
/// segment valt δ dus weg (review K3, bevinding 1).</para>
/// </summary>
public sealed record Stand(
    decimal Lo,
    decimal Hi,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    decimal DeltaLo = 0m,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    decimal DeltaHi = 0m)
{
    /// <summary>Ondergrens in het doorlopende kader van de bovengrens (voor de telescopische afvoer).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal LoAbs => Lo + DeltaLo;

    /// <summary>Bovengrens inclusief alle onbekende resetenergie tot dit punt.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal HiAbs => Hi + DeltaHi;
}

/// <summary>Een monster na wrap- en resetcorrectie, met de opgetelde δ van zijn resetsegment.</summary>
public sealed record OntvouwenMonster(long TMs, decimal Ruw, decimal Lo, decimal Hi, decimal Delta = 0m);

/// <summary>
/// Toestand van één teller tussen opeenvolgende grenzen: de opgetelde basis na omslagen en resets (één basis voor
/// onder- en bovengrens), de opgetelde onbekende resetenergie <see cref="Delta"/> en de monsters van het vorige
/// grensvenster. Begin met <see cref="Leeg"/>, en ook na een ontbrekende grens.
/// </summary>
public sealed record TellerToestand(decimal Basis, IReadOnlyList<OntvouwenMonster> Vorige, decimal Delta = 0m)
{
    public static readonly TellerToestand Leeg = new(0m, []);
}

/// <summary>
/// Uitkomst op één grens. <see cref="Stand"/> is null als er geen interval te maken is (<see cref="Reden"/>).
/// <see cref="Onderbroken"/>: tussen het vorige venster en dit venster liep een dagteller terug; het kwartier dat op
/// deze grens eindigt is dan niet te bepalen (<c>reset</c>), het volgende wel.
/// </summary>
public sealed record GrensUitkomst(Stand? Stand, string? Reden = null, bool Onderbroken = false);

/// <summary>Stand-intervallen uit grensmonsters (ontwerp v1 §8.1).</summary>
public static class StandInterval
{
    /// <summary>
    /// Stand-interval op grens <paramref name="bMs"/> (meterklok, ms) uit de grensmonsters van één kanaal.
    /// <code>
    /// b'      = b + afwijking (de monsters staan in de klok van het apparaat)
    /// S_lo(b) = laagste stand van het laatste monster met t ≤ b' − u
    /// S_hi(b) = hoogste stand van het eerste monster met t ≥ b' + u + vertraging,  + resolutie
    /// </code>
    /// Omslag (wrap) en dagreset worden eerst toegepast op de ruwe reeks, doorlopend vanaf het vorige venster.
    /// </summary>
    public static (GrensUitkomst Uitkomst, TellerToestand Toestand) Grens(
        TellerToestand toestand, KanaalEigenschappen kanaal, long bMs, KlokSchatting klok, IReadOnlyList<Monster> monsters)
    {
        if (!klok.Geldig)
        {
            return (new GrensUitkomst(null, "klok"), TellerToestand.Leeg);
        }

        if (monsters.Count == 0)
        {
            return (new GrensUitkomst(null, "ontbreekt"), TellerToestand.Leeg);
        }

        try
        {
            return GrensIntern(toestand, kanaal, bMs, klok, monsters);
        }
        catch (OverflowException)
        {
            // Onmogelijke tijden of waarden uit apparaatdata: de grens is onbruikbaar, het kwartier ongeldig.
            return (new GrensUitkomst(null, "monsters"), TellerToestand.Leeg);
        }
    }

    private static (GrensUitkomst Uitkomst, TellerToestand Toestand) GrensIntern(
        TellerToestand toestand, KanaalEigenschappen kanaal, long bMs, KlokSchatting klok, IReadOnlyList<Monster> monsters)
    {
        // Inconsistente apparaatdata (hoog < laag, monsters die het vorige venster tegenspreken) maakt de grens
        // ongeldig (reden "monsters") in plaats van een uitzondering te geven (review K3, bevinding 3).
        var ongeldig = (new GrensUitkomst(null, "monsters"), TellerToestand.Leeg);
        var basis = toestand.Basis;
        var delta = toestand.Delta;
        var vorigeT = toestand.Vorige.Count > 0 ? toestand.Vorige[^1].TMs : long.MinValue;
        OntvouwenMonster? vorig = toestand.Vorige.Count > 0 ? toestand.Vorige[^1] : null;
        Monster? vorigRuw = null;
        var onderbroken = false;
        var uit = new List<OntvouwenMonster>(monsters.Count);

        foreach (var s in monsters.OrderBy(x => x.TMs))
        {
            if (s.Hoog < s.Laag)
            {
                return ongeldig;
            }

            if (s.TMs <= vorigeT)
            {
                // Overlappende vensters: dit monster zat al in het vorige venster en heeft daar zijn waarde gekregen.
                var al = toestand.Vorige.FirstOrDefault(x => x.TMs == s.TMs && x.Ruw == s.Laag);
                if (al is null) return ongeldig;
                uit.Add(al);
                continue;
            }

            if (vorigRuw is not null && s.Laag < vorigRuw.Laag)
            {
                // Terugloop binnen het venster.
                if (kanaal.Wrap is { } m)
                {
                    basis += m;
                }
                else if (kanaal.Reset == ResetSoort.Periodiek && kanaal.MaxVermogenW is { } p)
                {
                    // Eén basis: de ondergrens loopt door vanaf de laatste stand vóór de reset. Wat er tussen dat monster
                    // en het eerste na de reset nog bij kwam, is onbekend en hoogstens δ; dat gaat apart mee.
                    basis += vorigRuw.Laag;
                    delta += vorigRuw.Hoog - vorigRuw.Laag + kanaal.Resolutie + Getallen.Wh(p, s.TMs - vorigRuw.TMs);
                }
                else
                {
                    return (new GrensUitkomst(null, kanaal.Reset == ResetSoort.Periodiek ? "reset" : "teller-terug"),
                        TellerToestand.Leeg);
                }
            }
            else if (vorigRuw is null && vorig is not null && s.Laag < vorig.Ruw)
            {
                // Terugloop tussen het vorige venster en dit venster.
                if (kanaal.Wrap is { } m)
                {
                    basis += m;
                }
                else if (kanaal.Reset == ResetSoort.Periodiek)
                {
                    // De stand vlak vóór de reset is onbekend: het kwartier tot deze grens is niet te bepalen,
                    // maar vanaf hier loopt de reeks door.
                    onderbroken = true;
                    basis += vorig.Ruw;
                }
                else
                {
                    return (new GrensUitkomst(null, "teller-terug"), TellerToestand.Leeg);
                }
            }

            uit.Add(new OntvouwenMonster(s.TMs, s.Laag, basis + s.Laag, basis + s.Hoog, delta));
            vorigRuw = s;
        }

        var nieuw = new TellerToestand(basis, uit, delta);
        var b = bMs + klok.AfwijkingMs;
        var lo = uit.LastOrDefault(x => x.TMs <= b - klok.OnzekerheidMs);
        var hi = uit.FirstOrDefault(x => x.TMs >= b + klok.OnzekerheidMs + kanaal.VertragingMs);
        if (lo is null || hi is null)
        {
            return (new GrensUitkomst(null, "ontbreekt", onderbroken), nieuw);
        }

        return (new GrensUitkomst(new Stand(lo.Lo, hi.Hi + kanaal.Resolutie, lo.Delta, hi.Delta), null, onderbroken), nieuw);
    }

    /// <summary>Stand-intervallen voor een reeks opeenvolgende grenzen van één kanaal.</summary>
    public static IReadOnlyList<GrensUitkomst> Reeks(
        KanaalEigenschappen kanaal, IEnumerable<(long BMs, KlokSchatting Klok, IReadOnlyList<Monster> Monsters)> grenzen)
    {
        var t = TellerToestand.Leeg;
        var uit = new List<GrensUitkomst>();
        foreach (var g in grenzen)
        {
            (var u, t) = Grens(t, kanaal, g.BMs, g.Klok, g.Monsters);
            uit.Add(u);
        }

        return uit;
    }
}

/// <summary>
/// Een teller over één kwartier [b₀, b₁]: de stand-intervallen op beide grenzen. Null of een <see cref="Reden"/> =
/// niet te bepalen.
/// </summary>
public sealed record TellerKwartier(Stand? Begin, Stand? Eind, string? Reden = null)
{
    /// <summary>Uit de grensuitkomsten van b₀ en b₁.</summary>
    public static TellerKwartier Uit(GrensUitkomst b0, GrensUitkomst b1) =>
        new(b0.Stand, b1.Stand, b0.Reden ?? b1.Reden ?? (b1.Onderbroken ? "reset" : null));

    /// <summary>Teller met bekende standen zonder onzekerheid (gedegenereerd interval).</summary>
    public static TellerKwartier Exact(decimal begin, decimal eind) => new(new Stand(begin, begin), new Stand(eind, eind));

    /// <summary>Reden waarom deze teller onbruikbaar is, of null.</summary>
    public string? Fout() => Reden ?? (Begin is null || Eind is null ? "ontbreekt" : null);

    /// <summary><c>Δ.laag = max(0, S_lo(b₁) − S_hi(b₀))</c>: ondergrens van de energie in het kwartier.</summary>
    public decimal Laag() => Math.Max(0m, Eind!.Lo - Begin!.Hi);

    /// <summary>
    /// <c>Δ.hoog = S_hi(b₁) − S_lo(b₀)</c>: bovengrens van de energie in het kwartier, plus de onbekende energie van
    /// dagresets tussen b₀ en b₁ (zie <see cref="Stand"/>).
    /// </summary>
    public decimal Hoog() => Math.Max(0m, Eind!.HiAbs - Begin!.LoAbs);
}
