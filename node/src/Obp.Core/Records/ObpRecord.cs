using Obp.Core.Cbor;

namespace Obp.Core.Records;

public enum RecordKind
{
    Quarter,
    Gap,
}

public enum GapKind
{
    Seq,
    Time,
}

public sealed record ChannelValue(long EndWh, string Status, ulong Samples);

public sealed record EnvoyReading(long ReadMs, long WhLifetime);

/// <summary>Kwartier- of gat-record volgens contract v0 (planversie 2).</summary>
public sealed record ObpRecord
{
    public uint Version { get; init; }
    public required RecordKind Kind { get; init; }
    public required string DeviceId { get; init; }
    public required uint Epoch { get; init; }
    public required ulong Seq { get; init; }
    public required byte[] PrevHash { get; init; }
    public ulong? PeriodStart { get; init; }
    public required string TimeSource { get; init; }
    public required string Firmware { get; init; }
    public byte[]? PrevEpochHash { get; init; }

    public IReadOnlyDictionary<string, ChannelValue>? Channels { get; init; }
    public IReadOnlyDictionary<string, long[]?>? Minutes { get; init; }
    public IReadOnlyList<EnvoyReading>? Envoy { get; init; }
    public IReadOnlyDictionary<string, byte[]>? Blocks { get; init; }
    public IReadOnlyDictionary<string, string>? Serials { get; init; }

    /// <summary>Gereserveerde sleutels 15–19 (M2), ongewijzigd bewaard.</summary>
    public IReadOnlyDictionary<ulong, CborNode>? Reserved { get; init; }

    public GapKind? GapKind { get; init; }
    public uint? GapEpoch { get; init; }
    public ulong? GapFrom { get; init; }
    public ulong? GapTo { get; init; }
    public string? GapReason { get; init; }
}
