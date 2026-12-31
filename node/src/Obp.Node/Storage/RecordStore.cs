using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Obp.Core.Records;

namespace Obp.Node.Storage;

public abstract record StoreOutcome
{
    public sealed record Stored(uint Epoch, ulong Seq, bool Duplicate) : StoreOutcome;

    /// <summary>Definitief geweigerd. Het record is bewaard in <c>rejected</c>; de ESP mag het vrijgeven.</summary>
    public sealed record Final(uint? Epoch, ulong? Seq, string Reason, string? Detail) : StoreOutcome;

    /// <summary>
    /// Tijdelijk geweigerd; later opnieuw aanbieden. Niet bewaard. <c>Epoch</c> en <c>Seq</c> zijn null als het record
    /// een onbekende versie heeft (dan is niet bekend wat de sleutels betekenen).
    /// </summary>
    public sealed record Later(uint? Epoch, ulong? Seq, string Reason) : StoreOutcome;
}

public enum ChainStatus
{
    Ok,
    Open,
    Broken,
    GapExplained,

    /// <summary>De voorganger ontbreekt, maar is definitief geweigerd (staat in <c>rejected</c>).</summary>
    Rejected,
}

public enum BlockStatus
{
    Onbekend,
    Onderweg,
    Aanwezig,
    Verloren,
}

public enum BlockPut
{
    Created,
    Exists,
    WrongHash,
    NotReferenced,
}

/// <summary>
/// Alleen-toevoegende opslag van records en blokken (SQLite + bestanden).
/// Geen enkele tabel wordt ooit bijgewerkt of geleegd; afgeleide toestand (ketenstatus,
/// blokstatus) wordt bij het opvragen berekend.
/// </summary>
public sealed partial class RecordStore
{
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Eindigt een kwartier meer dan dit na de klok van het knooppunt, dan is het record definitief onmogelijk
    /// (<c>tijd-onmogelijk</c>) in plaats van tijdelijk (<c>kwartier-niet-voorbij</c>). Anders zou één record met een
    /// verkeerde tijd het watermark van het apparaat voor altijd tegenhouden.
    /// </summary>
    public static readonly TimeSpan MaxFuture = TimeSpan.FromHours(24);

    private readonly string _dir;
    private readonly string _cs;
    private readonly TimeProvider _clock;

    public RecordStore(string dataDir, TimeProvider clock)
    {
        _dir = dataDir;
        _clock = clock;
        Directory.CreateDirectory(Path.Combine(dataDir, "blokken"));
        _cs = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dataDir, "obp.db"),
            Pooling = true,
        }.ToString();
        using var c = Open();
        Schema.Migrate(c);
        using var q = Cmd(c, "SELECT value FROM meta WHERE key = 'store_id'");
        StoreId = (string)q.ExecuteScalar()!;
    }

    /// <summary>Willekeurig gekozen bij het aanmaken van de database; verandert na een terugzet van een andere database.</summary>
    public string StoreId { get; }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        Exec(c, "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
        return c;
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] p)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in p)
        {
            cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        }

        return cmd;
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    internal DateTimeOffset UtcNow => _clock.GetUtcNow();

    public StoreOutcome Store(string deviceId, ReadOnlyMemory<byte> bytes)
    {
        var d = RecordDecoder.Decode(bytes);
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);

        StoreOutcome Reject(uint? ep, ulong? seq, string reason, string? detail)
        {
            using var dup = Cmd(c, "SELECT 1 FROM rejected WHERE device_id=$d AND hash=$h", ("$d", deviceId), ("$h", d.Hash));
            if (dup.ExecuteScalar() is null)
            {
                using var ins = Cmd(c,
                    "INSERT INTO rejected(device_id, epoch, seq, reason, detail, hash, bytes, received_at) VALUES ($d,$e,$s,$r,$x,$h,$b,$t)",
                    ("$d", deviceId), ("$e", (long?)ep), ("$s", (long?)seq), ("$r", reason), ("$x", detail), ("$h", d.Hash),
                    ("$b", bytes.ToArray()), ("$t", Now));
                ins.ExecuteNonQuery();
            }

            tx.Commit();
            return new StoreOutcome.Final(ep, seq, reason, detail);
        }

        if (!d.Ok)
        {
            if (d.Temporary)
            {
                tx.Rollback();
                return new StoreOutcome.Later(null, null, d.WireReason!);
            }

            return Reject(null, null, d.WireReason!, d.Detail);
        }

        var r = d.Record!;
        if (r.DeviceId != deviceId)
        {
            return Reject(r.Epoch, r.Seq, "ander-apparaat", $"record is van {r.DeviceId}");
        }

        // Al aanwezig?
        using (var q = Cmd(c, "SELECT hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
                   ("$d", deviceId), ("$e", (long)r.Epoch), ("$s", (long)r.Seq)))
        {
            if (q.ExecuteScalar() is byte[] existing)
            {
                if (existing.AsSpan().SequenceEqual(d.Hash))
                {
                    tx.Commit();
                    return new StoreOutcome.Stored(r.Epoch, r.Seq, Duplicate: true);
                }

                return Reject(r.Epoch, r.Seq, "seq-conflict", "andere bytes voor een bestaande epoch+seq");
            }
        }

        if (r.Kind == RecordKind.Quarter)
        {
            // In milliseconden en als decimal: period_start kan elke uint zijn, ook ver na het jaar 9999.
            var endMs = (decimal)r.PeriodStart!.Value * 1000 + 900_000;
            bool After(TimeSpan tolerance) => endMs > Now + (decimal)tolerance.TotalMilliseconds;
            if (After(MaxFuture))
            {
                return Reject(r.Epoch, r.Seq, "tijd-onmogelijk",
                    $"kwartier eindigt meer dan {MaxFuture.TotalHours:0} uur na de klok van het knooppunt");
            }

            if (After(ClockSkew))
            {
                tx.Rollback();
                return new StoreOutcome.Later(r.Epoch, r.Seq, "kwartier-niet-voorbij");
            }

            if (!TimeIsMonotonic(c, deviceId, r))
            {
                return Reject(r.Epoch, r.Seq, "tijd-niet-oplopend", "period_start loopt niet op binnen de epoch");
            }
        }

        using (var ins = Cmd(c, """
                INSERT INTO records(device_id, epoch, seq, kind, period_start, hash, prev_hash,
                                    gap_kind, gap_epoch, gap_from, gap_to, bytes, received_at)
                VALUES ($d,$e,$s,$k,$p,$h,$ph,$gk,$ge,$gf,$gt,$b,$t)
                """,
                   ("$d", deviceId), ("$e", (long)r.Epoch), ("$s", (long)r.Seq),
                   ("$k", r.Kind == RecordKind.Quarter ? "q" : "gap"), ("$p", (long?)r.PeriodStart), ("$h", d.Hash),
                   ("$ph", r.PrevHash),
                   ("$gk", r.GapKind switch { GapKind.Seq => "seq", GapKind.Time => "tijd", _ => null }),
                   ("$ge", (long?)r.GapEpoch), ("$gf", (long?)r.GapFrom), ("$gt", (long?)r.GapTo),
                   ("$b", bytes.ToArray()), ("$t", Now)))
        {
            ins.ExecuteNonQuery();
        }

        using (var arr = Cmd(c, "INSERT INTO arrivals(device_id, epoch, seq) VALUES ($d,$e,$s)",
                   ("$d", deviceId), ("$e", (long)r.Epoch), ("$s", (long)r.Seq)))
        {
            arr.ExecuteNonQuery();
        }

        if (r.Blocks is { } blocks)
        {
            foreach (var (source, blockHash) in blocks)
            {
                using var ins = Cmd(c, "INSERT INTO block_refs(record_hash, device_id, source, block_hash) VALUES ($r,$d,$s,$b)",
                    ("$r", d.Hash), ("$d", deviceId), ("$s", source), ("$b", blockHash));
                ins.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return new StoreOutcome.Stored(r.Epoch, r.Seq, Duplicate: false);
    }

    /// <summary>period_start moet strikt oplopen over de kwartierrecords van een epoch, ook als ze ongeordend binnenkomen.</summary>
    private static bool TimeIsMonotonic(SqliteConnection c, string deviceId, ObpRecord r)
    {
        using var before = Cmd(c,
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND seq<$s ORDER BY seq DESC LIMIT 1",
            ("$d", deviceId), ("$e", (long)r.Epoch), ("$s", (long)r.Seq));
        if (before.ExecuteScalar() is long pb && pb >= (long)r.PeriodStart!.Value)
        {
            return false;
        }

        using var after = Cmd(c,
            "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND seq>$s ORDER BY seq ASC LIMIT 1",
            ("$d", deviceId), ("$e", (long)r.Epoch), ("$s", (long)r.Seq));
        return !(after.ExecuteScalar() is long pa && pa <= (long)r.PeriodStart!.Value);
    }

    /// <summary>Aaneengesloten bereiken van opgeslagen seqs, per gevraagde epoch.</summary>
    public IReadOnlyList<(uint Epoch, ulong From, ulong To)> Ranges(string deviceId, IEnumerable<uint> epochs)
    {
        var result = new List<(uint, ulong, ulong)>();
        using var c = Open();
        foreach (var ep in epochs.Distinct().Order())
        {
            // Klassieke "gaps and islands": seq - rangnummer is constant binnen een eiland.
            using var q = Cmd(c, """
                SELECT MIN(seq), MAX(seq) FROM (
                  SELECT seq, seq - ROW_NUMBER() OVER (ORDER BY seq) AS grp
                  FROM records WHERE device_id=$d AND epoch=$e)
                GROUP BY grp ORDER BY MIN(seq)
                """, ("$d", deviceId), ("$e", (long)ep));
            using var rd = q.ExecuteReader();
            while (rd.Read())
            {
                result.Add((ep, (ulong)rd.GetInt64(0), (ulong)rd.GetInt64(1)));
            }
        }

        return result;
    }

    public ChainStatus Chain(string deviceId, uint epoch, ulong seq)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT prev_hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
            ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        if (q.ExecuteScalar() is not byte[] prev)
        {
            throw new KeyNotFoundException($"record {epoch}/{seq} bestaat niet");
        }

        if (seq == 1)
        {
            return ChainStatus.Ok;
        }

        using var p = Cmd(c, "SELECT hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
            ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)(seq - 1)));
        if (p.ExecuteScalar() is byte[] predHash)
        {
            return predHash.AsSpan().SequenceEqual(prev) ? ChainStatus.Ok : ChainStatus.Broken;
        }

        if (IsGapExplained(c, deviceId, epoch, seq - 1)) return ChainStatus.GapExplained;
        return RejectedReason(c, deviceId, epoch, seq - 1) is not null ? ChainStatus.Rejected : ChainStatus.Open;
    }

    /// <summary>
    /// De reden waarom (epoch, seq) van dit apparaat definitief is geweigerd, of null. Weigeringen met
    /// <c>ander-apparaat</c> tellen niet: hun epoch en seq horen bij een ander apparaat.
    /// </summary>
    internal static string? RejectedReason(SqliteConnection c, string deviceId, uint epoch, ulong seq)
    {
        using var q = Cmd(c, """
            SELECT reason FROM rejected WHERE device_id=$d AND epoch=$e AND seq=$s AND reason <> 'ander-apparaat'
            ORDER BY id LIMIT 1
            """, ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        return q.ExecuteScalar() as string;
    }

    public bool IsGapExplained(string deviceId, uint epoch, ulong seq)
    {
        using var c = Open();
        return IsGapExplained(c, deviceId, epoch, seq);
    }

    private static bool IsGapExplained(SqliteConnection c, string deviceId, uint epoch, ulong seq)
    {
        using var q = Cmd(c, """
            SELECT 1 FROM records WHERE device_id=$d AND kind='gap' AND gap_kind='seq'
              AND gap_epoch=$e AND gap_from<=$s AND gap_to>=$s LIMIT 1
            """, ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        return q.ExecuteScalar() is not null;
    }

    public int RejectedCount(string deviceId)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT COUNT(*) FROM rejected WHERE device_id=$d", ("$d", deviceId));
        return Convert.ToInt32(q.ExecuteScalar());
    }

    public string BlockPath(byte[] hash)
    {
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return Path.Combine(_dir, "blokken", hex[..2], hex + ".bin");
    }

    public BlockPut PutBlock(string deviceId, byte[] hash, ReadOnlySpan<byte> data)
    {
        using var c = Open();
        using (var refq = Cmd(c, "SELECT 1 FROM block_refs WHERE device_id=$d AND block_hash=$h LIMIT 1",
                   ("$d", deviceId), ("$h", hash)))
        {
            if (refq.ExecuteScalar() is null)
            {
                return BlockPut.NotReferenced;
            }
        }

        if (!SHA256.HashData(data).AsSpan().SequenceEqual(hash))
        {
            return BlockPut.WrongHash;
        }

        using var tx = c.BeginTransaction(deferred: false);
        using (var ex = Cmd(c, "SELECT 1 FROM blocks WHERE hash=$h", ("$h", hash)))
        {
            if (ex.ExecuteScalar() is not null)
            {
                tx.Commit();
                return BlockPut.Exists;
            }
        }

        var path = BlockPath(hash);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);
        }

        File.Move(tmp, path, overwrite: true); // inhoud is per definitie gelijk (zelfde hash)
        using (var ins = Cmd(c, "INSERT INTO blocks(hash, size, received_at) VALUES ($h,$s,$t)",
                   ("$h", hash), ("$s", data.Length), ("$t", Now)))
        {
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return BlockPut.Created;
    }

    public void MarkLost(string deviceId, IEnumerable<byte[]> hashes)
    {
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        foreach (var h in hashes)
        {
            using var ins = Cmd(c, """
                INSERT INTO block_lost(device_id, block_hash, reported_at)
                SELECT $d, $h, $t WHERE EXISTS (SELECT 1 FROM block_refs WHERE device_id=$d AND block_hash=$h)
                  AND NOT EXISTS (SELECT 1 FROM block_lost WHERE device_id=$d AND block_hash=$h)
                """, ("$d", deviceId), ("$h", h), ("$t", Now));
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }
}
