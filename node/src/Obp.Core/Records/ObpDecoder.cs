using System.Security.Cryptography;
using Obp.Core.Cbor;
using Obp.Core.Records.V1;

namespace Obp.Core.Records;

public enum DecodeStatus
{
    /// <summary>Geldig record van een bekende versie en soort.</summary>
    Ok,

    /// <summary>v1: envelop klopt, inhoud niet (typefout op een bekende sleutel, …). Opslaan en bevestigen; ongeldig.</summary>
    Invalid,

    /// <summary>Onbekende hoofdversie (≥ 2) of onbekende soort: envelop klopt. Opslaan en bevestigen; later verwerken.</summary>
    Unknown,

    /// <summary>Definitief geweigerd (niet-canoniek, kapotte envelop, v0-schemafout).</summary>
    Rejected,
}

/// <summary>Resultaat van <see cref="ObpDecoder.Decode"/>. De hash is altijd SHA-256 over de invoerbytes.</summary>
public sealed record Decoded
{
    public required byte[] Hash { get; init; }
    public required DecodeStatus Status { get; init; }

    /// <summary>Envelop; null alleen bij <see cref="DecodeStatus.Rejected"/> als die niet te lezen was.</summary>
    public Envelope? Envelope { get; init; }

    /// <summary>Het v0-record (versie 0, geldig).</summary>
    public ObpRecord? V0 { get; init; }

    /// <summary>Het v1-record (versie 1, geldig).</summary>
    public RecordV1? V1 { get; init; }

    /// <summary>Begin van het kwartier bij een <c>q</c>-record (ook bij een ongeldig v1-kwartier als dat veld zelf klopt).</summary>
    public ulong? PeriodStart { get; init; }

    /// <summary>Verwezen meetblokken: bron (v0: naam, v1: id als tekst) → hash.</summary>
    public IReadOnlyDictionary<string, byte[]> Blocks { get; init; } = new Dictionary<string, byte[]>();

    public RejectReason? Reason { get; init; }
    public string? Detail { get; init; }

    public string? WireReason => Reason?.Wire();

    /// <summary>
    /// Opslagsoort: <c>q</c>, <c>gap</c>, <c>d</c>, of <c>onbekend</c>. Null bij een weigering.
    /// </summary>
    public string? Kind => Status switch
    {
        DecodeStatus.Rejected => null,
        DecodeStatus.Unknown => "onbekend",
        _ => Envelope!.Soort,
    };
}

/// <summary>
/// Decodeert records van elke versie. Versie 0 gaat ongewijzigd door <see cref="RecordDecoder"/> (contract v0, strikt);
/// versie 1 door <see cref="RecordCodecV1"/>; hogere versies alleen tot en met de bevroren envelop.
/// De CBOR-regels (deterministisch, toegestane typen, nesting) gelden voor alle versies.
/// </summary>
public static class ObpDecoder
{
    public static Decoded Decode(ReadOnlyMemory<byte> bytes)
    {
        var version = RecordDecoder.PeekVersion(bytes);
        if (version is null or 0) return FromV0(RecordDecoder.Decode(bytes));

        var hash = SHA256.HashData(bytes.Span);
        CborNode root;
        Envelope env;
        try
        {
            root = CborTree.Read(bytes);
            env = RecordCodecV1.ReadEnvelope(root);
        }
        catch (CborRejectException e)
        {
            return new Decoded { Hash = hash, Status = DecodeStatus.Rejected, Reason = e.Reason, Detail = e.Message };
        }

        if (env.Versie != RecordCodecV1.Version || !RecordCodecV1.KnownKinds.Contains(env.Soort))
        {
            return new Decoded
            {
                Hash = hash, Status = DecodeStatus.Unknown, Envelope = env,
                Detail = env.Versie != RecordCodecV1.Version ? $"recordversie {env.Versie} is onbekend" : $"soort '{env.Soort}' is onbekend",
            };
        }

        try
        {
            var r = RecordCodecV1.ParseBody(env, root);
            return new Decoded
            {
                Hash = hash, Status = DecodeStatus.Ok, Envelope = env, V1 = r, PeriodStart = r.Quarter?.PeriodStart,
                Blocks = BlockNames(r.Quarter?.Blocks),
            };
        }
        catch (InvalidContentException e)
        {
            var isQ = env.Soort == "q";
            return new Decoded
            {
                Hash = hash, Status = DecodeStatus.Invalid, Envelope = env, Detail = e.Message,
                PeriodStart = isQ ? RecordCodecV1.TryPeriodStart(root) : null,
                Blocks = isQ ? BlockNames(RecordCodecV1.TryBlocks(root)) : new Dictionary<string, byte[]>(),
            };
        }
    }

    private static Dictionary<string, byte[]> BlockNames(IReadOnlyDictionary<ulong, byte[]>? blocks) =>
        blocks?.ToDictionary(kv => kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), kv => kv.Value) ?? [];

    private static Decoded FromV0(DecodeResult d)
    {
        if (d.Record is not { } r)
        {
            return new Decoded { Hash = d.Hash, Status = DecodeStatus.Rejected, Reason = d.Reason, Detail = d.Detail };
        }

        return new Decoded
        {
            Hash = d.Hash,
            Status = DecodeStatus.Ok,
            Envelope = new Envelope(0, r.Kind == RecordKind.Quarter ? "q" : "gap", r.DeviceId, r.Epoch, r.Seq, r.PrevHash),
            V0 = r,
            PeriodStart = r.PeriodStart,
            Blocks = r.Blocks?.ToDictionary() ?? [],
        };
    }
}
