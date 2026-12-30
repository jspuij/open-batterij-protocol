using Microsoft.Data.Sqlite;
using Obp.Core.Records;

namespace Obp.Node.Storage;

public sealed record ChannelDto(long EndWh, string Status, ulong Samples);

/// <summary>Een kwartierrecord in de leesinterface. Alleen feiten; delta's rekent de lezer zelf.</summary>
public sealed record QuarterDto(
    uint Epoch,
    ulong Seq,
    long RxId,
    long ReceivedAt,
    ulong PeriodStart,
    IReadOnlyDictionary<string, string> Sources,
    IReadOnlyDictionary<string, ChannelDto> Channels,
    IReadOnlyDictionary<string, string> Blocks)
{
    public string Kind => "q";
}

/// <summary>
/// Een gat-record. Bij <c>tijd</c> zijn <see cref="TimeFrom"/>/<see cref="TimeTo"/> de grenzen uit het record (inclusief);
/// bij <c>seq</c> zijn ze afgeleid uit de buurkwartieren in <see cref="GapEpoch"/> (null als een buur ontbreekt).
/// <see cref="GapEpoch"/> bestaat alleen bij <c>seq</c>-gaten.
/// </summary>
public sealed record GapDto(
    uint Epoch,
    ulong Seq,
    long RxId,
    long ReceivedAt,
    string GapKind,
    uint? GapEpoch,
    ulong? SeqFrom,
    ulong? SeqTo,
    ulong? TimeFrom,
    ulong? TimeTo,
    string? Reason)
{
    public string Kind => "gap";
}

public sealed record QuarterPage(string StoreId, IReadOnlyList<object> Items, long NextRx, bool More);

public sealed partial class RecordStore
{
    public const int MaxPage = 2000;
    public static readonly TimeSpan MaxWindow = TimeSpan.FromDays(8);

    /// <summary>Alles wat na <paramref name="afterRx"/> is binnengekomen, in aankomstvolgorde.</summary>
    public QuarterPage QuartersAfter(string deviceId, long afterRx, int limit = MaxPage)
    {
        limit = Math.Clamp(limit, 1, MaxPage);
        using var c = Open();
        using var q = Cmd(c, """
            SELECT a.rx_id, r.bytes, r.received_at FROM arrivals a
            JOIN records r ON r.device_id = a.device_id AND r.epoch = a.epoch AND r.seq = a.seq
            WHERE a.device_id = $d AND a.rx_id > $a ORDER BY a.rx_id LIMIT $n
            """, ("$d", deviceId), ("$a", afterRx), ("$n", limit + 1));
        var rows = ReadRows(q);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        var items = rows.Select(r => Map(c, deviceId, r)).ToList();
        return new QuarterPage(StoreId, items, rows.Count > 0 ? rows[^1].RxId : afterRx, more);
    }

    /// <summary>Kwartieren met <c>from ≤ period_start &lt; to</c>, plus gaten die dat venster overlappen, op tijd gesorteerd.</summary>
    public QuarterPage QuartersBetween(string deviceId, long from, long to)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT a.rx_id, r.bytes, r.received_at FROM records r
            JOIN arrivals a ON a.device_id = r.device_id AND a.epoch = r.epoch AND a.seq = r.seq
            WHERE r.device_id = $d AND r.kind = 'q' AND r.period_start >= $f AND r.period_start < $t
            """, ("$d", deviceId), ("$f", from), ("$t", to));
        var items = ReadRows(q).Select(r => Map(c, deviceId, r)).ToList();

        // Gaten zijn er weinig; de tijdgrenzen van seq-gaten hangen af van buren, dus filteren na het afleiden.
        using var g = Cmd(c, """
            SELECT a.rx_id, r.bytes, r.received_at FROM records r
            JOIN arrivals a ON a.device_id = r.device_id AND a.epoch = r.epoch AND a.seq = r.seq
            WHERE r.device_id = $d AND r.kind = 'gap'
            """, ("$d", deviceId));
        foreach (var gap in ReadRows(g).Select(r => (GapDto)Map(c, deviceId, r)))
        {
            if (gap.TimeFrom is { } tf && gap.TimeTo is { } tt && (long)tf < to && (long)tt >= from)
            {
                items.Add(gap);
            }
        }

        var sorted = items
            .OrderBy(i => i switch { QuarterDto x => (long)x.PeriodStart, GapDto x => (long)x.TimeFrom!.Value, _ => 0 })
            .ThenBy(i => i switch { QuarterDto x => x.Epoch, GapDto x => x.Epoch, _ => 0u })
            .ThenBy(i => i switch { QuarterDto x => x.Seq, GapDto x => x.Seq, _ => 0UL })
            .ToList();
        var next = sorted.Count == 0 ? 0 : sorted.Max(i => i switch { QuarterDto x => x.RxId, GapDto x => x.RxId, _ => 0 });
        return new QuarterPage(StoreId, sorted, next, false);
    }

    private readonly record struct Row(long RxId, byte[] Bytes, long ReceivedAt);

    private static List<Row> ReadRows(SqliteCommand q)
    {
        var rows = new List<Row>();
        using var rd = q.ExecuteReader();
        while (rd.Read())
        {
            rows.Add(new Row(rd.GetInt64(0), (byte[])rd[1], rd.GetInt64(2)));
        }

        return rows;
    }

    private static object Map(SqliteConnection c, string deviceId, Row row)
    {
        // Opgeslagen records zijn bij ontvangst gevalideerd; een decodeerfout hier is een kapotte database.
        var r = RecordDecoder.Decode(row.Bytes).Record
                ?? throw new InvalidDataException("opgeslagen record is niet meer te decoderen");
        if (r.Kind == RecordKind.Quarter)
        {
            var blocks = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (source, hash) in r.Blocks ?? new Dictionary<string, byte[]>())
            {
                blocks[source] = BlockOn(c, hash) switch
                {
                    BlockStatus.Aanwezig => "aanwezig",
                    BlockStatus.Verloren => "verloren",
                    _ => "onderweg",
                };
            }

            return new QuarterDto(r.Epoch, r.Seq, row.RxId, row.ReceivedAt, r.PeriodStart!.Value,
                new SortedDictionary<string, string>(r.Serials?.ToDictionary() ?? [], StringComparer.Ordinal),
                new SortedDictionary<string, ChannelDto>(
                    (r.Channels ?? new Dictionary<string, ChannelValue>())
                    .ToDictionary(kv => kv.Key, kv => new ChannelDto(kv.Value.EndWh, kv.Value.Status, kv.Value.Samples)),
                    StringComparer.Ordinal),
                blocks);
        }

        if (r.GapKind == GapKind.Time)
        {
            return new GapDto(r.Epoch, r.Seq, row.RxId, row.ReceivedAt, "tijd", null, null, null,
                r.GapFrom, r.GapTo, r.GapReason);
        }

        ulong? Neighbour(string sql, ulong seq)
        {
            using var q = Cmd(c, sql, ("$d", deviceId), ("$e", (long)r.GapEpoch!.Value), ("$s", (long)seq));
            return q.ExecuteScalar() is long ps ? (ulong)ps : null;
        }

        var before = Neighbour(
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND seq<$s ORDER BY seq DESC LIMIT 1",
            r.GapFrom!.Value);
        var after = Neighbour(
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND seq>$s ORDER BY seq ASC LIMIT 1",
            r.GapTo!.Value);
        return new GapDto(r.Epoch, r.Seq, row.RxId, row.ReceivedAt, "seq", r.GapEpoch!.Value, r.GapFrom, r.GapTo,
            before + 900, after - 1, r.GapReason);
    }

    public BlockStatus Block(byte[] hash)
    {
        using var c = Open();
        return BlockOn(c, hash);
    }

    private static BlockStatus BlockOn(SqliteConnection c, byte[] hash)
    {
        using var q = Cmd(c, """
            SELECT EXISTS(SELECT 1 FROM blocks WHERE hash=$h),
                   EXISTS(SELECT 1 FROM block_lost WHERE block_hash=$h),
                   EXISTS(SELECT 1 FROM block_refs WHERE block_hash=$h)
            """, ("$h", hash));
        using var rd = q.ExecuteReader();
        rd.Read();
        if (rd.GetBoolean(0)) return BlockStatus.Aanwezig;
        if (rd.GetBoolean(1)) return BlockStatus.Verloren;
        return rd.GetBoolean(2) ? BlockStatus.Onderweg : BlockStatus.Onbekend;
    }

    public bool HasDevice(string deviceId)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT 1 FROM records WHERE device_id=$d LIMIT 1", ("$d", deviceId));
        return q.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Ketenproblemen van een epoch in één query: records met seq &gt; 1 waarvan de voorganger ontbreekt
    /// (open of verklaard door een seq-gat) of een andere hash heeft (breuk).
    /// </summary>
    internal (int Open, int Broken, int Explained) ChainProblems(SqliteConnection c, string deviceId, uint epoch)
    {
        using var q = Cmd(c, """
            SELECT r.seq, p.hash IS NULL FROM records r
            LEFT JOIN records p ON p.device_id = r.device_id AND p.epoch = r.epoch AND p.seq = r.seq - 1
            WHERE r.device_id = $d AND r.epoch = $e AND r.seq > 1 AND (p.hash IS NULL OR p.hash <> r.prev_hash)
            """, ("$d", deviceId), ("$e", (long)epoch));
        var missing = new List<ulong>();
        var broken = 0;
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read())
            {
                if (rd.GetBoolean(1)) missing.Add((ulong)rd.GetInt64(0));
                else broken++;
            }
        }

        var explained = missing.Count(s => IsGapExplained(c, deviceId, epoch, s - 1));
        return (missing.Count - explained, broken, explained);
    }

    internal SqliteConnection OpenRead() => Open();
}
