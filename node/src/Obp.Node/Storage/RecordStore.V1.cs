using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Obp.Core.Records;
using Obp.Core.Records.V1;

namespace Obp.Node.Storage;

/// <summary>Gemeenschappelijk voor alle items van de leesinterface (sortering en cursor).</summary>
public interface IReadItem
{
    uint Epoch { get; }
    ulong Seq { get; }
    long RxId { get; }
}

public sealed record ChannelV1Dto(
    string? Label,
    long? Eind,
    string Status,
    ulong Samples,
    ulong? Mislukt,
    long? Min,
    long? Max,
    IReadOnlyList<long[]>? Grensmonsters,
    IReadOnlyList<long[]>? Aflezingen);

public sealed record ClockMeasurementDto(string Klok, ulong TijdstipMs, long AfwijkingMs, ulong OnzekerheidMs);

public sealed record ClockDto(string Tijdbron, IReadOnlyList<ClockMeasurementDto> Metingen, IReadOnlyList<long[]> SntpStappen);

/// <summary>
/// Een v1-kwartierrecord in de leesinterface. Eigen <c>kind</c> (<c>q1</c>), zodat lezers die alleen v0 kennen
/// (<c>q</c> met <c>channels</c>/<c>end_wh</c>) het overslaan. Kanaalsleutels zijn de kanaal-ids als tekst.
/// </summary>
public sealed record QuarterV1Dto(
    uint Epoch,
    ulong Seq,
    long RxId,
    long ReceivedAt,
    ulong PeriodStart,
    string Beschrijving,
    bool BeschrijvingBekend,
    IReadOnlyDictionary<string, ChannelV1Dto> Kanalen,
    IReadOnlyDictionary<string, string> Blokken,
    IReadOnlyDictionary<string, IReadOnlyList<SerialDto>>? Serienummers,
    ClockDto Klok) : IReadItem
{
    public string Kind => "q1";
    public int Versie => 1;
}

public sealed record SerialDto(string Rol, string Serie);

/// <summary>Een apparaatbeschrijving (<c>d</c>) in de stroom; de inhoud staat op <c>GET /v1/beschrijvingen/{hash}</c>.</summary>
public sealed record DescriptionItemDto(uint Epoch, ulong Seq, long RxId, long ReceivedAt, string Hash) : IReadItem
{
    public string Kind => "d";
    public int Versie => 1;
}

/// <summary>Record van een onbekende versie of soort: alleen de envelop is gelezen.</summary>
public sealed record UnknownRecordDto(uint Epoch, ulong Seq, long RxId, long ReceivedAt, ulong RecordVersie, string Soort, string Hash)
    : IReadItem
{
    public string Kind => "onbekend";
}

/// <summary>v1-record met een inhoudsfout; opgeslagen en bevestigd, maar onbruikbaar (<c>schema</c>).</summary>
public sealed record InvalidRecordDto(uint Epoch, ulong Seq, long RxId, long ReceivedAt, string Soort, ulong? PeriodStart, string? Reden)
    : IReadItem
{
    public string Kind => "ongeldig";
}

/// <summary>Antwoord van <c>GET /v1/beschrijvingen/{hash}</c>.</summary>
public sealed record DescriptionDto(string Hash, string DeviceId, uint Epoch, ulong Seq, long ReceivedAt, JsonElement Beschrijving, string Cbor);

public sealed partial class RecordStore
{
    /// <summary>Geparste beschrijvingen op hash (onveranderlijk: dezelfde hash is dezelfde inhoud).</summary>
    private static readonly ConcurrentDictionary<string, DeviceDescription> DescriptionCache = new();

    /// <summary>De exacte bytes van een opgeslagen record, of null.</summary>
    public byte[]? RecordBytes(string deviceId, uint epoch, ulong seq)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT bytes FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
            ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        return q.ExecuteScalar() as byte[];
    }

    /// <summary>Een opgeslagen apparaatbeschrijving op hash, of null.</summary>
    public DescriptionDto? Description(byte[] hash)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT device_id, epoch, seq, received_at, json, bytes FROM beschrijvingen WHERE hash=$h", ("$h", hash));
        using var rd = q.ExecuteReader();
        if (!rd.Read()) return null;
        using var doc = JsonDocument.Parse(rd.GetString(4));
        return new DescriptionDto(Convert.ToHexStringLower(hash), rd.GetString(0), (uint)rd.GetInt64(1), (ulong)rd.GetInt64(2),
            rd.GetInt64(3), doc.RootElement.Clone(), Convert.ToBase64String((byte[])rd[5]));
    }

    internal static DeviceDescription? DescriptionOn(SqliteConnection c, byte[] hash)
    {
        // De cache bewaart alleen het parsen; of déze database de beschrijving heeft, wordt altijd opgezocht.
        var key = Convert.ToHexStringLower(hash);
        if (DescriptionCache.TryGetValue(key, out var hit))
        {
            using var e = Cmd(c, "SELECT 1 FROM beschrijvingen WHERE hash=$h", ("$h", hash));
            return e.ExecuteScalar() is null ? null : hit;
        }

        using var q = Cmd(c, "SELECT bytes FROM beschrijvingen WHERE hash=$h", ("$h", hash));
        if (q.ExecuteScalar() is not byte[] bytes || ObpDecoder.Decode(bytes).V1?.Description is not { } d) return null;
        DescriptionCache[key] = d;
        return d;
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static object MapV1(SqliteConnection c, string deviceId, Row row)
    {
        var d = ObpDecoder.Decode(row.Bytes);
        var env = d.Envelope ?? throw new InvalidDataException("opgeslagen record is niet meer te decoderen");
        if (row.Status == "ongeldig")
        {
            return new InvalidRecordDto(env.Epoch, env.Seq, row.RxId, row.ReceivedAt, env.Soort, d.PeriodStart, row.Detail);
        }

        if (row.Kind == "onbekend")
        {
            return new UnknownRecordDto(env.Epoch, env.Seq, row.RxId, row.ReceivedAt, env.Versie, env.Soort,
                Convert.ToHexStringLower(d.Hash));
        }

        var r = d.V1 ?? throw new InvalidDataException("opgeslagen v1-record is niet meer te decoderen");
        if (r.Description is not null)
        {
            return new DescriptionItemDto(r.Epoch, r.Seq, row.RxId, row.ReceivedAt, Convert.ToHexStringLower(d.Hash));
        }

        if (r.Gap is { } g)
        {
            return MapGap(c, deviceId, r.Epoch, r.Seq, row, g.Kind, g.GapEpoch, g.From, g.To, g.Reason);
        }

        var q = r.Quarter!;
        var desc = DescriptionOn(c, q.DescriptionHash);
        var channels = new Dictionary<string, ChannelV1Dto>();
        foreach (var (id, v) in q.Channels.OrderBy(kv => kv.Key))
        {
            channels[Id(id)] = new ChannelV1Dto(
                desc is not null && desc.Channels.TryGetValue(id, out var info) ? info.Label : null,
                v.End, v.Status, v.Samples, v.Failed, v.Min, v.Max,
                v.BoundarySamples?.Select(s => s.High is { } h ? new[] { (long)s.TimeMs, s.Value, h } : [(long)s.TimeMs, s.Value]).ToList(),
                v.Readings?.Select(s => new[] { (long)s.TimeMs, s.Value }).ToList());
        }

        var blocks = new Dictionary<string, string>();
        foreach (var (source, hash) in q.Blocks.OrderBy(kv => kv.Key))
        {
            blocks[Id(source)] = BlockOn(c, hash) switch
            {
                BlockStatus.Aanwezig => "aanwezig",
                BlockStatus.Verloren => "verloren",
                _ => "onderweg",
            };
        }

        return new QuarterV1Dto(r.Epoch, r.Seq, row.RxId, row.ReceivedAt, q.PeriodStart, Convert.ToHexStringLower(q.DescriptionHash),
            desc is not null, channels, blocks,
            q.Serials?.OrderBy(kv => kv.Key).ToDictionary(kv => Id(kv.Key),
                kv => (IReadOnlyList<SerialDto>)kv.Value.Select(s => new SerialDto(s.Role, s.Serial)).ToList()),
            new ClockDto(q.Clock.TimeSource,
                q.Clock.Measurements.Select(m => new ClockMeasurementDto(m.Clock, m.TimeMs, m.OffsetMs, m.UncertaintyMs)).ToList(),
                q.Clock.SntpSteps.Select(s => new[] { (long)s.TimeMs, s.StepMs }).ToList()));
    }
}
