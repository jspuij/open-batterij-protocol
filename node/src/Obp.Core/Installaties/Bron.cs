using Obp.Core.Records;
using Obp.Core.Records.V1;

namespace Obp.Core.Installaties;

/// <summary>Een versie van een document op het knooppunt (beschrijving of registratie).</summary>
/// <param name="Nummer">Volgnummer binnen de installatie (1, 2, …).</param>
/// <param name="GeldigVanafS">Kwartiergrens (Unix-s) vanaf wanneer deze versie geldt.</param>
/// <param name="AangemaaktMs">Moment van aanmaken (klok van het knooppunt).</param>
public sealed record DocumentVersie<T>(int Nummer, byte[] Hash, T Inhoud, long GeldigVanafS, long AangemaaktMs);

/// <summary>Alles wat de combinator over één installatie moet weten.</summary>
/// <param name="GekoppeldOpMs">Per apparaat het moment van koppelen (klok van het knooppunt).</param>
public sealed record InstallatieGegevens(
    string Id,
    IReadOnlyList<DocumentVersie<InstallatieBeschrijving>> Beschrijvingen,
    IReadOnlyList<DocumentVersie<RegistratieBlok>> Registraties,
    IReadOnlyList<string> Apparaten,
    IReadOnlyDictionary<string, long>? GekoppeldOpMs = null)
{
    /// <summary>
    /// Apparaten waarvan de koppeling op <paramref name="tMs"/> (Unix-ms) al bestond. Zonder koppeltijden: alle apparaten.
    /// </summary>
    public IReadOnlyList<string> ApparatenOp(long tMs) =>
        GekoppeldOpMs is null ? Apparaten : Apparaten.Where(a => GekoppeldOpMs.TryGetValue(a, out var t) && t <= tMs).ToList();

    /// <summary>De geldende versie op kwartier <paramref name="ps"/>: hoogste <c>geldig_vanaf ≤ ps</c>, dan het hoogste nummer.</summary>
    public static DocumentVersie<T>? Op<T>(IEnumerable<DocumentVersie<T>> versies, long ps) =>
        versies.Where(v => v.GeldigVanafS <= ps).OrderByDescending(v => v.GeldigVanafS).ThenByDescending(v => v.Nummer).FirstOrDefault();

    public DocumentVersie<InstallatieBeschrijving>? BeschrijvingOp(long ps) => Op(Beschrijvingen, ps);

    public DocumentVersie<RegistratieBlok>? RegistratieOp(long ps) => Op(Registraties, ps);

    /// <summary>
    /// Het device_id voor de plaatshouder van de impliciete beschrijving (ontwerp tijdstempels §7.4): het enige v0-apparaat
    /// (<c>obp-…</c>) met een koppeling van vóór of op <paramref name="versieAangemaaktMs"/>; null bij geen of meer dan één.
    /// Koppelingen veranderen nooit, dus het antwoord ook niet.
    /// </summary>
    public string? ImplicietApparaat(long versieAangemaaktMs)
    {
        var v0 = ApparatenOp(versieAangemaaktMs).Where(RecordCodec.IsValidDeviceId).ToList();
        return v0.Count == 1 ? v0[0] : null;
    }

    /// <summary>Eerste kwartier met een beschrijving, of null.</summary>
    public long? Begin => Beschrijvingen.Count == 0 ? null : Beschrijvingen.Min(v => v.GeldigVanafS);
}

/// <summary>Een opgeslagen kwartierrecord (v0 of v1) met zijn ontvangsttijd.</summary>
/// <param name="Ongeldig">v1-record met een inhoudsfout (<c>opgeslagen-ongeldig</c>).</param>
public sealed record BronRecord(
    string DeviceId,
    uint Epoch,
    ulong Seq,
    long PeriodStart,
    long OntvangenMs,
    bool Ongeldig,
    string? Detail,
    ObpRecord? V0,
    RecordV1? V1);

/// <summary>Een opgeslagen gat-record.</summary>
public sealed record BronGat(string DeviceId, uint Epoch, ulong Seq, GapKind Soort, uint? GatEpoch, ulong Van, ulong Tot, long OntvangenMs);

/// <summary>Waar de combinator zijn records vandaan haalt (het knooppunt, of een leverancier met dezelfde ketens).</summary>
public interface IRecordBron
{
    /// <summary>Kwartierrecords (v0 en v1, ook ongeldige) van een apparaat met <c>period_start</c> in [<paramref name="vanS"/>, <paramref name="totS"/>].</summary>
    IReadOnlyList<BronRecord> Kwartieren(string deviceId, long vanS, long totS);

    /// <summary>Alle gat-records van een apparaat.</summary>
    IReadOnlyList<BronGat> Gaten(string deviceId);

    /// <summary>Opgeslagen seqs (elke soort) van een epoch in [<paramref name="van"/>, <paramref name="tot"/>], met ontvangsttijd.</summary>
    IReadOnlyList<(ulong Seq, long OntvangenMs)> Seqs(string deviceId, uint epoch, ulong van, ulong tot);

    /// <summary>Een apparaatbeschrijving op hash, met de ontvangsttijd van het <c>d</c>-record; null als onbekend.</summary>
    (DeviceDescription Beschrijving, long OntvangenMs)? Beschrijving(byte[] hash);
}
