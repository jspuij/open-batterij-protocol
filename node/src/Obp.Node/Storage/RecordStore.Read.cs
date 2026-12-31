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
    IReadOnlyDictionary<string, string> Blocks) : IReadItem
{
    public string Kind => "q";
}

/// <summary>
/// Een gat-record. Bij <c>tijd</c> zijn <see cref="TimeFrom"/>/<see cref="TimeTo"/> de grenzen uit het record (inclusief);
/// bij <c>seq</c> zijn ze afgeleid uit de buurkwartieren in <see cref="GapEpoch"/>. Ontbreekt een buur, dan is die grens
/// null: het gat loopt aan die kant open door (en verschijnt in elk tijdvenster aan die kant).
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
    string? Reason) : IReadItem
{
    public string Kind => "gap";
}

/// <summary>Een ontbrekende voorganger die definitief is geweigerd: zijn seq en de reden uit <c>rejected</c>.</summary>
public sealed record RejectedSeqDto(ulong Seq, string Reason);

internal sealed record ChainProblemCounts(int Open, int Broken, int Explained, IReadOnlyList<RejectedSeqDto> Rejected);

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
            SELECT a.rx_id, r.bytes, r.received_at, r.versie, r.status, r.kind, r.detail FROM arrivals a
            JOIN records r ON r.device_id = a.device_id AND r.epoch = a.epoch AND r.seq = a.seq
            WHERE a.device_id = $d AND a.rx_id > $a ORDER BY a.rx_id LIMIT $n
            """, ("$d", deviceId), ("$a", afterRx), ("$n", limit + 1));
        var rows = ReadRows(q);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        var items = rows.Select(r => Map(c, deviceId, r)).ToList();
        return new QuarterPage(StoreId, items, rows.Count > 0 ? rows[^1].RxId : afterRx, more);
    }

    /// <summary>
    /// Kwartieren met <c>from ≤ period_start &lt; to</c>, plus gaten die dat venster overlappen, op tijd gesorteerd.
    /// Een seq-gat met een onbekende grens (buurkwartier ontbreekt) loopt aan die kant open door.
    /// </summary>
    public QuarterPage QuartersBetween(string deviceId, long from, long to)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT a.rx_id, r.bytes, r.received_at, r.versie, r.status, r.kind, r.detail FROM records r
            JOIN arrivals a ON a.device_id = r.device_id AND a.epoch = r.epoch AND a.seq = r.seq
            WHERE r.device_id = $d AND r.kind = 'q' AND r.period_start >= $f AND r.period_start < $t
            """, ("$d", deviceId), ("$f", from), ("$t", to));
        var items = ReadRows(q).Select(r => Map(c, deviceId, r)).ToList();

        // Gaten in SQL voorfilteren, zodat alleen de overlappende gat-records gedecodeerd worden. Bij tijdgaten staan
        // de grenzen (seconden) in gap_from/gap_to; bij seq-gaten volgen ze uit de buurkwartieren in gap_epoch.
        using var g = Cmd(c, """
            SELECT rx_id, bytes, received_at, versie, status, kind, detail FROM (
              SELECT a.rx_id, r.bytes, r.received_at, r.versie, r.status, r.kind, r.detail, r.gap_kind, r.gap_from, r.gap_to,
                CASE WHEN r.gap_kind = 'seq' THEN (
                  SELECT n.period_start FROM records n WHERE n.device_id = r.device_id AND n.epoch = r.gap_epoch
                    AND n.kind = 'q' AND n.period_start IS NOT NULL AND n.status IS NULL AND n.seq < r.gap_from ORDER BY n.seq DESC LIMIT 1) END AS voor,
                CASE WHEN r.gap_kind = 'seq' THEN (
                  SELECT n.period_start FROM records n WHERE n.device_id = r.device_id AND n.epoch = r.gap_epoch
                    AND n.kind = 'q' AND n.period_start IS NOT NULL AND n.status IS NULL AND n.seq > r.gap_to ORDER BY n.seq ASC LIMIT 1) END AS na
              FROM records r
              JOIN arrivals a ON a.device_id = r.device_id AND a.epoch = r.epoch AND a.seq = r.seq
              WHERE r.device_id = $d AND r.kind = 'gap')
            WHERE (gap_kind = 'tijd' AND gap_from < $t AND gap_to >= $f)
               OR (gap_kind = 'seq' AND (voor IS NULL OR voor + 900 < $t) AND (na IS NULL OR na - 1 >= $f))
            """, ("$d", deviceId), ("$f", from), ("$t", to));
        items.AddRange(ReadRows(g).Select(r => Map(c, deviceId, r)));

        var sorted = items
            .OrderBy(i => i switch
            {
                QuarterDto x => (long)x.PeriodStart,
                GapDto x => x.TimeFrom is { } tf ? (long)tf : long.MinValue, // open begin: vooraan
                QuarterV1Dto x => (long)x.PeriodStart,
                InvalidRecordDto { PeriodStart: { } ps } => (long)ps,
                _ => 0,
            })
            .ThenBy(i => ((IReadItem)i).Epoch)
            .ThenBy(i => ((IReadItem)i).Seq)
            .ToList();
        var next = sorted.Count == 0 ? 0 : sorted.Max(i => ((IReadItem)i).RxId);
        return new QuarterPage(StoreId, sorted, next, false);
    }

    private readonly record struct Row(long RxId, byte[] Bytes, long ReceivedAt, long Versie, string? Status, string Kind, string? Detail);

    private static List<Row> ReadRows(SqliteCommand q)
    {
        var rows = new List<Row>();
        using var rd = q.ExecuteReader();
        while (rd.Read())
        {
            rows.Add(new Row(rd.GetInt64(0), (byte[])rd[1], rd.GetInt64(2), rd.GetInt64(3), rd.IsDBNull(4) ? null : rd.GetString(4),
                rd.GetString(5), rd.IsDBNull(6) ? null : rd.GetString(6)));
        }

        return rows;
    }

    private static object Map(SqliteConnection c, string deviceId, Row row)
    {
        if (row.Versie != 0 || row.Status is not null) return MapV1(c, deviceId, row);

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

        return MapGap(c, deviceId, r.Epoch, r.Seq, row, r.GapKind!.Value, r.GapEpoch, r.GapFrom!.Value, r.GapTo!.Value, r.GapReason);
    }

    private static GapDto MapGap(SqliteConnection c, string deviceId, uint epoch, ulong seq, Row row, GapKind kind, uint? gapEpoch,
        ulong from, ulong to, string? reason)
    {
        if (kind == GapKind.Time)
        {
            return new GapDto(epoch, seq, row.RxId, row.ReceivedAt, "tijd", null, null, null, from, to, reason);
        }

        ulong? Neighbour(string sql, ulong s)
        {
            using var q = Cmd(c, sql, ("$d", deviceId), ("$e", (long)gapEpoch!.Value), ("$s", (long)s));
            return q.ExecuteScalar() is long ps ? (ulong)ps : null;
        }

        var before = Neighbour(
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND period_start IS NOT NULL AND status IS NULL AND seq<$s ORDER BY seq DESC LIMIT 1",
            from);
        var after = Neighbour(
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND period_start IS NOT NULL AND status IS NULL AND seq>$s ORDER BY seq ASC LIMIT 1",
            to);
        return new GapDto(epoch, seq, row.RxId, row.ReceivedAt, "seq", gapEpoch!.Value, from, to, before + 900, after - 1, reason);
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

    /// <summary>
    /// Kent het knooppunt dit apparaat? Net als <c>GET /v1/devices</c>: records óf weigeringen. Een apparaat met alleen
    /// weigeringen heeft lege kwartieren.
    /// </summary>
    public bool HasDevice(string deviceId)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT EXISTS(SELECT 1 FROM records WHERE device_id=$d) OR EXISTS(SELECT 1 FROM rejected WHERE device_id=$d)
            """, ("$d", deviceId));
        return Convert.ToInt64(q.ExecuteScalar()) != 0;
    }

    /// <summary>
    /// Ketenproblemen van een epoch in één query: records met seq &gt; 1 waarvan de voorganger ontbreekt
    /// (open, verklaard door een seq-gat, of definitief geweigerd) of een andere hash heeft (breuk).
    /// </summary>
    internal ChainProblemCounts ChainProblems(SqliteConnection c, string deviceId, uint epoch)
    {
        using var q = Cmd(c, """
            SELECT r.seq, p.hash IS NULL FROM records r
            LEFT JOIN records p ON p.device_id = r.device_id AND p.epoch = r.epoch AND p.seq = r.seq - 1
            WHERE r.device_id = $d AND r.epoch = $e AND r.seq > 1 AND (p.hash IS NULL OR p.hash <> r.prev_hash)
            ORDER BY r.seq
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

        int open = 0, explained = 0;
        var rejected = new List<RejectedSeqDto>();
        foreach (var s in missing)
        {
            if (IsGapExplained(c, deviceId, epoch, s - 1)) explained++;
            else if (RejectedReason(c, deviceId, epoch, s - 1) is { } reason) rejected.Add(new RejectedSeqDto(s - 1, reason));
            else open++;
        }

        return new ChainProblemCounts(open, broken, explained, rejected);
    }

    internal SqliteConnection OpenRead() => Open();
}
