using Obp.Core.Cbor;

namespace Obp.Core.Records.V1;

/// <summary>
/// De bevroren envelop (sleutels 0–5), gelijk voor alle recordversies vanaf v1. Ook bij een onbekende versie of soort
/// wordt alleen dit deel gelezen en gecontroleerd.
/// </summary>
public sealed record Envelope(ulong Versie, string Soort, string DeviceId, uint Epoch, ulong Seq, byte[] PrevHash);

/// <summary>Breuk <c>[teller, noemer]</c>; CBOR bevat nergens floats.</summary>
public sealed record Fraction(long Numerator, ulong Denominator);

/// <summary>Serienummer met rol, bijvoorbeeld <c>{rol: "omvormer", serie: "…"}</c>.</summary>
public sealed record SerialEntry(string Role, string Serial);

public sealed record DeviceInfo
{
    public required string Brand { get; init; }
    public required string Model { get; init; }
    public string? Hardware { get; init; }
    public required string Firmware { get; init; }
    public string? Serial { get; init; }
}

public sealed record SourceInfo
{
    /// <summary>Bijvoorbeeld <c>dsmr5</c>, <c>dsmr4</c>, <c>emucs</c>, <c>modbus:&lt;kaart&gt;</c>, <c>envoy-local</c>. Open lijst.</summary>
    public required string Type { get; init; }

    public IReadOnlyList<SerialEntry> Serials { get; init; } = [];
    public string? MeterId { get; init; }
    public string? Label { get; init; }
}

/// <summary>Integratiemethode van een kanaal van soort <c>teller-geintegreerd</c>.</summary>
public sealed record IntegrationMethod
{
    public string? Name { get; init; }
    public ulong? GapMaxS { get; init; }
    public ulong? DeadZoneW { get; init; }
}

/// <summary>Kanaalbeschrijving (ontwerp §3). Onbekende waarden in de open lijsten zijn toegestaan.</summary>
public sealed record ChannelInfo
{
    public required ulong Source { get; init; }
    public required string Quantity { get; init; }
    public string? Direction { get; init; }
    public string? MeasuringPoint { get; init; }
    public ulong Instance { get; init; }
    public required string Unit { get; init; }
    public long Exponent { get; init; }
    public Fraction? Factor { get; init; }
    public ulong? Resolution { get; init; }
    public required string Kind { get; init; }
    public string? Reset { get; init; }
    public ulong? Wrap { get; init; }
    public ulong? IntervalMs { get; init; }
    public ulong? DelayS { get; init; }
    public ulong? RefreshS { get; init; }
    public string? TimeKind { get; init; }
    public ulong? SourceClockUncertaintyS { get; init; }
    public IntegrationMethod? Method { get; init; }
    public string? Label { get; init; }
}

/// <summary>Inhoud van een <c>d</c>-record (apparaatbeschrijving).</summary>
public sealed record DeviceDescription
{
    public required DeviceInfo Device { get; init; }
    public required IReadOnlyDictionary<ulong, SourceInfo> Sources { get; init; }
    public required IReadOnlyDictionary<ulong, ChannelInfo> Channels { get; init; }
    public ulong? CreatedMs { get; init; }
}

/// <summary>Grensmonster <c>[t_ms, waarde]</c>, of <c>[t_ms, laag, hoog]</c> bij een geïntegreerde teller.</summary>
public sealed record BoundarySample(ulong TimeMs, long Value, long? High = null);

/// <summary>Aflezing <c>[t_ms, waarde]</c> van een bron met vertraging.</summary>
public sealed record SourceReading(ulong TimeMs, long Value);

/// <summary>Waarde van één kanaal in één kwartier.</summary>
public sealed record ChannelQuarter
{
    public long? End { get; init; }
    public required string Status { get; init; }
    public required ulong Samples { get; init; }
    public ulong? Failed { get; init; }
    public long? Min { get; init; }
    public long? Max { get; init; }
    public IReadOnlyList<BoundarySample>? BoundarySamples { get; init; }
    public IReadOnlyList<SourceReading>? Readings { get; init; }
}

/// <summary>Klokmeting: <c>klok</c> − knooppunt op <c>tijdstip</c>, met onzekerheid (ontwerp §5).</summary>
public sealed record ClockMeasurement(string Clock, ulong TimeMs, long OffsetMs, ulong UncertaintyMs);

/// <summary>SNTP-stap: de wandklok is op <c>tijdstip</c> met <c>stap</c> ms verzet.</summary>
public sealed record ClockStep(ulong TimeMs, long StepMs);

public sealed record ClockInfo
{
    public required string TimeSource { get; init; }
    public IReadOnlyList<ClockMeasurement> Measurements { get; init; } = [];
    public IReadOnlyList<ClockStep> SntpSteps { get; init; } = [];
}

/// <summary>Inhoud van een v1-<c>q</c>-record.</summary>
public sealed record QuarterV1
{
    public required ulong PeriodStart { get; init; }
    public required byte[] DescriptionHash { get; init; }
    public required IReadOnlyDictionary<ulong, ChannelQuarter> Channels { get; init; }
    public IReadOnlyDictionary<ulong, byte[]> Blocks { get; init; } = new Dictionary<ulong, byte[]>();
    public IReadOnlyDictionary<ulong, IReadOnlyList<SerialEntry>>? Serials { get; init; }
    public required ClockInfo Clock { get; init; }
}

/// <summary>Inhoud van een v1-<c>gap</c>-record (zoals v0).</summary>
public sealed record GapV1(GapKind Kind, uint? GapEpoch, ulong From, ulong To, string Reason);

/// <summary>Een record volgens contract v1. Precies één van <see cref="Description"/>, <see cref="Quarter"/>, <see cref="Gap"/> is gezet.</summary>
public sealed record RecordV1
{
    public required string DeviceId { get; init; }
    public required uint Epoch { get; init; }
    public required ulong Seq { get; init; }
    public required byte[] PrevHash { get; init; }
    public byte[]? PrevEpochHash { get; init; }
    public DeviceDescription? Description { get; init; }
    public QuarterV1? Quarter { get; init; }
    public GapV1? Gap { get; init; }

    /// <summary>Vrije velden van leveranciers (sleutel 63, tekstsleutels). Wordt gelezen maar niet geïnterpreteerd.</summary>
    public IReadOnlyDictionary<string, CborNode>? Vendor { get; init; }

    public string Soort => Description is not null ? "d" : Quarter is not null ? "q" : "gap";
}
