using Obp.Core.Stempels;

namespace Obp.Core.Installaties;

/// <summary>
/// Eén geldig token van <see cref="Dienst"/> op een stempel die een record of versie dekt (ontwerp tijdstempels §6.1, §6.3).
/// </summary>
/// <param name="Stempel">Volgnummer van de stempel.</param>
/// <param name="VerbintenisMs"><c>genTime + accuracy</c> van het token (Unix-ms).</param>
/// <param name="BeschikbaarMs">
/// Vanaf wanneer deze dekking op het knooppunt na te rekenen was: het maximum van <c>ontvangen</c> van het token en de
/// ontvangsttijden van de records <c>seq + 1 … s</c> (bij een versie: alleen het token). Een leverancier zonder
/// ontvangstbeperking geeft 0.
/// </param>
public sealed record Verbinding(string Dienst, long Stempel, long VerbintenisMs, long BeschikbaarMs);

/// <summary>Een geldig token van de eerste geslaagde stempel <c>S₁</c> (§6.3).</summary>
public sealed record EersteToken(long Stempel, long GenTimeMs, long OntvangenMs);

/// <summary>De primaire diensten uit het kopblad van een stempel (§3.2): de lokale <c>V</c> (§6.3).</summary>
public sealed record PrimairUitKop(long Stempel, long KwartierEinde, long GebouwdOpMs, IReadOnlyList<string> Primair);

/// <summary>
/// Wat de combinator over tijdige verbintenis moet weten (§6.3). De combinator weet niets van TSA's: het knooppunt leidt dit
/// af uit de stempeltabellen, een leverancier uit zijn eigen verificatie.
/// </summary>
public interface IVerbintenisBron
{
    /// <summary>De geldige tokens van de eerste geslaagde stempel; leeg als er nooit een geslaagde stempel was.</summary>
    IReadOnlyList<EersteToken> EersteGeslaagde { get; }

    /// <summary>De primaire diensten per stempel, in volgorde van volgnummer (alleen de stempels waar de lijst wisselt volstaat).</summary>
    IReadOnlyList<PrimairUitKop> Primair { get; }

    /// <summary>Verbindingen van record (dev, epoch, seq) met <c>VerbintenisMs ≤ totMs</c>.</summary>
    IReadOnlyList<Verbinding> Record(string deviceId, uint epoch, ulong seq, long totMs);

    /// <summary>Verbindingen van een versie (<c>beschrijving</c> of <c>registratie</c>) met <c>VerbintenisMs ≤ totMs</c>.</summary>
    IReadOnlyList<Verbinding> Versie(string installatieId, string versiesoort, int versie, long totMs);
}

/// <summary>De verbintenis van één rol in een kwartier onder de regel: per dienst de stempel en de verbintenistijd.</summary>
public sealed record VerbondenUit(long Stempel, long Tijd);

/// <summary>
/// De verbintenisregel (§6.3, §7) als functie van een <see cref="IVerbintenisBron"/>. Deterministisch: alles hangt alleen
/// af van wat vóór de cutoff van het kwartier binnen was.
/// </summary>
public sealed class VerbintenisRegel(IVerbintenisBron bron)
{
    private const long Kw = 900;
    private readonly Dictionary<(string, uint, ulong), (string V, long VanafPs)> _tijdig = [];

    public IVerbintenisBron Bron { get; } = bron;

    /// <summary>Volgnummer van <c>S₁</c>, of null.</summary>
    public long? EersteStempel => Bron.EersteGeslaagde.Count == 0 ? null : Bron.EersteGeslaagde[0].Stempel;

    /// <summary>
    /// Geldt de regel voor kwartier <paramref name="ps"/> met cutoff <paramref name="cutoffMs"/>? Ja als er een geldig
    /// token van <c>S₁</c> is met <c>ontvangen ≤ cutoff</c> en <c>ps ≥ kwartiergrens↑(g)</c>, met <c>g</c> de vroegste
    /// genTime daarvan. Eenmaal aan, nooit meer uit (uitzetten stopt alleen nieuwe stempels).
    /// </summary>
    public bool Geldt(long ps, long cutoffMs)
    {
        long? g = null;
        foreach (var t in Bron.EersteGeslaagde)
        {
            if (t.OntvangenMs <= cutoffMs) g = g is { } x ? Math.Min(x, t.GenTimeMs) : t.GenTimeMs;
        }

        return g is { } gm && ps * 1000 >= KwartiergrensOp(gm);
    }

    /// <summary>Begin (Unix-ms) van het eerste kwartier dat op of na <paramref name="ms"/> begint.</summary>
    public static long KwartiergrensOp(long ms)
    {
        var q = Kw * 1000;
        return (ms + q - 1) / q * q;
    }

    /// <summary>
    /// De lokale <c>V</c> voor kwartier <paramref name="ps"/>: de primaire diensten uit het kopblad van de laatste stempel met
    /// kwartier ≤ <c>q_einde</c> (en gebouwd ≤ cutoff), anders van de eerste stempel.
    /// </summary>
    public IReadOnlyList<string> V(long ps, long cutoffMs)
    {
        var qEinde = ps + Kw;
        PrimairUitKop? gekozen = null;
        foreach (var p in Bron.Primair)
        {
            if (p.KwartierEinde <= qEinde && p.GebouwdOpMs <= cutoffMs) gekozen = p;
        }

        return (gekozen ?? Bron.Primair.FirstOrDefault())?.Primair ?? [];
    }

    /// <summary>Grens (Unix-ms) voor kwartier <paramref name="ps"/>: <c>q_einde + VERBINTENIS_TERMIJN + VERTRAGING_MAX</c>.</summary>
    public static long GrensMs(long ps) => (ps + Kw + StempelConstanten.GrensNaS) * 1000;

    /// <summary>
    /// Per dienst in <c>V</c> de vroegste verbinding van record <paramref name="r"/> voor kwartier <paramref name="ps"/>,
    /// of null als een dienst er geen tijdige heeft (§6.3: <c>max_D vt_D(r, q) ≤ q_einde + 105 min</c>).
    /// </summary>
    public IReadOnlyDictionary<string, VerbondenUit>? Verbonden(string dev, uint epoch, ulong seq, long ps, long cutoffMs)
    {
        var v = V(ps, cutoffMs);
        if (v.Count == 0) return null;
        var grens = GrensMs(ps);
        var lijst = Bron.Record(dev, epoch, seq, grens);
        var uit = new SortedDictionary<string, VerbondenUit>(StringComparer.Ordinal);
        foreach (var d in v)
        {
            var beste = lijst.Where(x => x.Dienst == d && x.BeschikbaarMs <= cutoffMs && x.VerbintenisMs <= grens)
                .OrderBy(x => x.VerbintenisMs).ThenBy(x => x.Stempel).FirstOrDefault();
            if (beste is null) return null;
            uit[d] = new VerbondenUit(beste.Stempel, beste.VerbintenisMs);
        }

        return uit;
    }

    /// <summary>
    /// Is record <paramref name="r"/> tijdig verbonden voor kwartier <paramref name="ps"/>? Een positieve uitkomst wordt
    /// onthouden: bij een later kwartier met dezelfde <c>V</c> (de cutoff loopt monotoon op) blijft hij waar.
    /// </summary>
    public bool Tijdig(BronRecord r, long ps, long cutoffMs)
    {
        var sleutel = (r.DeviceId, r.Epoch, r.Seq);
        var vSleutel = string.Join(",", V(ps, cutoffMs));
        if (_tijdig.TryGetValue(sleutel, out var t) && t.V == vSleutel && t.VanafPs <= ps) return true;
        var ok = Verbonden(r.DeviceId, r.Epoch, r.Seq, ps, cutoffMs) is not null;
        if (ok && (!_tijdig.TryGetValue(sleutel, out var oud) || oud.V != vSleutel || oud.VanafPs > ps)) _tijdig[sleutel] = (vSleutel, ps);
        return ok;
    }

    /// <summary>
    /// Is versie <paramref name="v"/> verbonden vóór kwartier <paramref name="ps"/> (§7.1)? Voor elke dienst in <c>V</c> een
    /// geldig token op een dekkende stempel met <c>genTime + accuracy ≤ q_begin</c> en <c>ontvangen ≤ q_begin</c>; of de
    /// versie zat in <c>S₁</c> (overgangsregel, §7.5).
    /// </summary>
    public bool VersieVerbonden(string inst, string soort, int versie, long ps, long cutoffMs)
    {
        var qBegin = ps * 1000;
        var lijst = Bron.Versie(inst, soort, versie, long.MaxValue);
        if (EersteStempel is { } s1 && lijst.Any(x => x.Stempel == s1)) return true;
        var v = V(ps, cutoffMs);
        return v.Count > 0 && v.All(d => lijst.Any(x => x.Dienst == d && x.VerbintenisMs <= qBegin && x.BeschikbaarMs <= qBegin));
    }

    /// <summary>
    /// De geldende versie voor <paramref name="ps"/> onder de regel (§7.1): van de versies die verbonden zijn vóór het
    /// kwartier die met de hoogste <c>geldig_vanaf ≤ q_begin</c>, bij gelijke <c>geldig_vanaf</c> de hoogste versie.
    /// </summary>
    public DocumentVersie<T>? Op<T>(string inst, string soort, IEnumerable<DocumentVersie<T>> versies, long ps, long cutoffMs) =>
        versies.Where(v => v.GeldigVanafS <= ps && VersieVerbonden(inst, soort, v.Nummer, ps, cutoffMs))
            .OrderByDescending(v => v.GeldigVanafS).ThenByDescending(v => v.Nummer).FirstOrDefault();

    /// <summary>Begin (Unix-s) van het eerste kwartier onder de regel, zonder cutoff (lees-API), of null.</summary>
    public long? RegelBeginS => Bron.EersteGeslaagde.Count == 0 ? null : KwartiergrensOp(Bron.EersteGeslaagde.Min(t => t.GenTimeMs)) / 1000;

    /// <summary>
    /// <c>geldig_vanaf_eff</c> van een versie (§7.2): het eerste kwartier waarin de versie volgens §7.1 ingaat, met de tokens
    /// die tot <paramref name="nuMs"/> binnen zijn; null als ze (nog) niet verbonden is. Een versie met <c>geldig_vanaf</c>
    /// vóór het begin van de regel, of een versie uit <c>S₁</c> (overgangsregel, §7.5), gaat in op haar <c>geldig_vanaf</c>.
    /// Dat een nieuwere versie haar daarna vervangt, staat hier niet in.
    /// </summary>
    public long? GeldigVanafEff(string inst, string soort, int versie, long geldigVanafS, long nuMs)
    {
        if (RegelBeginS is not { } begin || geldigVanafS < begin) return geldigVanafS;
        var lijst = Bron.Versie(inst, soort, versie, long.MaxValue);
        if (EersteStempel is { } s1 && lijst.Any(x => x.Stempel == s1)) return geldigVanafS;
        var v = V(nuMs / 1000 - nuMs / 1000 % Kw, nuMs);
        if (v.Count == 0) return null;
        long vroegst = 0;
        foreach (var d in v)
        {
            var eigen = lijst.Where(x => x.Dienst == d && x.BeschikbaarMs <= nuMs).Select(x => Math.Max(x.VerbintenisMs, x.BeschikbaarMs)).ToList();
            if (eigen.Count == 0) return null;
            vroegst = Math.Max(vroegst, eigen.Min());
        }

        return Math.Max(geldigVanafS, KwartiergrensOp(vroegst) / 1000);
    }

    /// <summary>De verbintenis van een versie per dienst (lees-API, §7.2): vroegste geldige token per dienst, of null.</summary>
    public IReadOnlyDictionary<string, VerbondenUit>? VersieVerbintenis(string inst, string soort, int versie)
    {
        var lijst = Bron.Versie(inst, soort, versie, long.MaxValue);
        if (lijst.Count == 0) return null;
        return lijst.GroupBy(x => x.Dienst).ToDictionary(g => g.Key, g =>
        {
            var b = g.OrderBy(x => x.VerbintenisMs).ThenBy(x => x.Stempel).First();
            return new VerbondenUit(b.Stempel, b.VerbintenisMs);
        });
    }
}

/// <summary>
/// Recordbron die voor één kwartier alleen de records laat zien die tijdig verbonden zijn (§6.3: een record dat binnen is
/// maar niet tijdig verbonden, telt als ontbrekend). Gaten, seqs en beschrijvingen komen ongefilterd uit de onderliggende bron.
/// </summary>
internal sealed class VerbondenBron(IRecordBron onder, VerbintenisRegel regel, long ps, long cutoffMs) : IRecordBron
{
    public IReadOnlyList<BronRecord> Kwartieren(string deviceId, long vanS, long totS) =>
        onder.Kwartieren(deviceId, vanS, totS).Where(r => r.OntvangenMs > cutoffMs || regel.Tijdig(r, ps, cutoffMs)).ToList();

    public IReadOnlyList<BronGat> Gaten(string deviceId) => onder.Gaten(deviceId);

    public IReadOnlyList<(ulong Seq, long OntvangenMs)> Seqs(string deviceId, uint epoch, ulong van, ulong tot) => onder.Seqs(deviceId, epoch, van, tot);

    public (Records.V1.DeviceDescription Beschrijving, long OntvangenMs)? Beschrijving(byte[] hash) => onder.Beschrijving(hash);
}
