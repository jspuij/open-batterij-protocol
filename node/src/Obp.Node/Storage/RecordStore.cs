using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Obp.Core.Cbor;
using Obp.Core.Records;

namespace Obp.Node.Storage;

public abstract record StoreOutcome
{
    /// <summary>
    /// Opgeslagen (of was er al). <paramref name="Marker"/> is een bijzonderheid voor het ack:
    /// <see cref="OpgeslagenOnbekend"/>, <see cref="OpgeslagenOngeldig"/>, <see cref="BeschrijvingOnbekend"/> of null.
    /// </summary>
    public sealed record Stored(uint Epoch, ulong Seq, bool Duplicate, string? Marker = null) : StoreOutcome;

    /// <summary>Onbekende hoofdversie of soort: envelop en keten gecontroleerd, opgeslagen in <c>records</c> en <c>onbekend</c>.</summary>
    public const string OpgeslagenOnbekend = "opgeslagen-onbekend";

    /// <summary>v1-record met een inhoudsfout (typefout op een bekende sleutel, …): opgeslagen, gemarkeerd als ongeldig.</summary>
    public const string OpgeslagenOngeldig = "opgeslagen-ongeldig";

    /// <summary>v1-<c>q</c> verwijst naar een beschrijving (<c>d</c>-hash) die het knooppunt (nog) niet heeft.</summary>
    public const string BeschrijvingOnbekend = "beschrijving-onbekend";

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
        var d = ObpDecoder.Decode(bytes);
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

        if (d.Status == DecodeStatus.Rejected)
        {
            if (d.Reason == RejectReason.VersieOnbekend)
            {
                // Alleen nog bereikbaar via de v0-decoder als de versie niet vooraf te lezen was; gedrag als vroeger.
                tx.Rollback();
                return new StoreOutcome.Later(null, null, d.WireReason!);
            }

            return Reject(d.Envelope?.Epoch, d.Envelope?.Seq, d.WireReason!, d.Detail);
        }

        var env = d.Envelope!;
        if (env.DeviceId != deviceId)
        {
            return Reject(env.Epoch, env.Seq, "ander-apparaat", $"record is van {env.DeviceId}");
        }

        // Al aanwezig?
        using (var q = Cmd(c, "SELECT hash, kind, status, d_hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
                   ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)env.Seq)))
        {
            using var rd = q.ExecuteReader();
            if (rd.Read())
            {
                var existing = (byte[])rd[0];
                if (existing.AsSpan().SequenceEqual(d.Hash))
                {
                    var marker = Marker(rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2),
                        rd.IsDBNull(3) ? null : (byte[])rd[3], c);
                    rd.Close();
                    tx.Commit();
                    return new StoreOutcome.Stored(env.Epoch, env.Seq, Duplicate: true, marker);
                }

                rd.Close();
                return Reject(env.Epoch, env.Seq, "seq-conflict", "andere bytes voor een bestaande epoch+seq");
            }
        }

        // De versie wisselt alleen bij een nieuwe epoch (ontwerp §4).
        // Invariant: één versie per epoch. Eén willekeurige rij van de epoch is dus genoeg (via de primaire sleutel, geen
        // scan over de hele epoch bij elk record).
        using (var mix = Cmd(c, "SELECT versie FROM records WHERE device_id=$d AND epoch=$e LIMIT 1",
                   ("$d", deviceId), ("$e", (long)env.Epoch)))
        {
            if (mix.ExecuteScalar() is long other && other != (long)Math.Min(env.Versie, long.MaxValue))
            {
                return Reject(env.Epoch, env.Seq, "versie-gemengd", $"epoch bevat al records van versie {other}");
            }
        }

        // Vanaf v1 wordt de keten bij ontvangst gecontroleerd tegen opgeslagen buren (v0: alleen achteraf als status).
        if (env.Versie >= 1 && ChainBreak(c, deviceId, env, d.Hash) is { } breuk)
        {
            return Reject(env.Epoch, env.Seq, "keten-breuk", breuk);
        }

        if (d.Kind == "q" && d.PeriodStart is { } periodStart)
        {
            // In milliseconden en als decimal: period_start kan elke uint zijn, ook ver na het jaar 9999.
            var endMs = (decimal)periodStart * 1000 + 900_000;
            bool After(TimeSpan tolerance) => endMs > Now + (decimal)tolerance.TotalMilliseconds;
            if (After(MaxFuture))
            {
                return Reject(env.Epoch, env.Seq, "tijd-onmogelijk",
                    $"kwartier eindigt meer dan {MaxFuture.TotalHours:0} uur na de klok van het knooppunt");
            }

            if (After(ClockSkew))
            {
                tx.Rollback();
                return new StoreOutcome.Later(env.Epoch, env.Seq, "kwartier-niet-voorbij");
            }

            if (!TimeIsMonotonic(c, deviceId, env.Epoch, env.Seq, periodStart))
            {
                return Reject(env.Epoch, env.Seq, "tijd-niet-oplopend", "period_start loopt niet op binnen de epoch");
            }
        }

        var gap = d.V0 is { Kind: RecordKind.Gap } g0 ? (g0.GapKind, g0.GapEpoch, g0.GapFrom, g0.GapTo)
            : d.V1?.Gap is { } g1 ? (g1.Kind, g1.GapEpoch, g1.From, g1.To)
            : ((GapKind?)null, (uint?)null, (ulong?)null, (ulong?)null);
        var status = d.Status == DecodeStatus.Invalid ? "ongeldig" : null;
        var dHash = d.V1?.Quarter?.DescriptionHash;
        using (var ins = Cmd(c, """
                INSERT INTO records(device_id, epoch, seq, kind, period_start, hash, prev_hash,
                                    gap_kind, gap_epoch, gap_from, gap_to, bytes, received_at, versie, status, detail, d_hash)
                VALUES ($d,$e,$s,$k,$p,$h,$ph,$gk,$ge,$gf,$gt,$b,$t,$v,$st,$dt,$dh)
                """,
                   ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)env.Seq),
                   ("$k", d.Kind), ("$p", (long?)d.PeriodStart), ("$h", d.Hash),
                   ("$ph", env.PrevHash),
                   ("$gk", gap.Item1 switch { GapKind.Seq => "seq", GapKind.Time => "tijd", _ => null }),
                   ("$ge", (long?)gap.Item2), ("$gf", (long?)gap.Item3), ("$gt", (long?)gap.Item4),
                   ("$b", bytes.ToArray()), ("$t", Now), ("$v", (long)Math.Min(env.Versie, long.MaxValue)),
                   ("$st", status), ("$dt", status is null && d.Status != DecodeStatus.Unknown ? null : d.Detail),
                   ("$dh", dHash)))
        {
            ins.ExecuteNonQuery();
        }

        using (var arr = Cmd(c, "INSERT INTO arrivals(device_id, epoch, seq) VALUES ($d,$e,$s)",
                   ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)env.Seq)))
        {
            arr.ExecuteNonQuery();
        }

        foreach (var (source, blockHash) in d.Blocks)
        {
            using var ins = Cmd(c, "INSERT INTO block_refs(record_hash, device_id, source, block_hash) VALUES ($r,$d,$s,$b)",
                ("$r", d.Hash), ("$d", deviceId), ("$s", source), ("$b", blockHash));
            ins.ExecuteNonQuery();
        }

        if (d.Status == DecodeStatus.Unknown)
        {
            using var ins = Cmd(c, """
                INSERT INTO onbekend(hash, device_id, epoch, seq, versie, soort, received_at) VALUES ($h,$d,$e,$s,$v,$k,$t)
                """, ("$h", d.Hash), ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)env.Seq),
                ("$v", (long)Math.Min(env.Versie, long.MaxValue)), ("$k", env.Soort), ("$t", Now));
            ins.ExecuteNonQuery();
        }

        if (d.V1?.Description is { } description)
        {
            using var ins = Cmd(c, """
                INSERT INTO beschrijvingen(hash, device_id, epoch, seq, bytes, json, received_at) VALUES ($h,$d,$e,$s,$b,$j,$t)
                """, ("$h", d.Hash), ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)env.Seq), ("$b", bytes.ToArray()),
                ("$j", System.Text.Json.JsonSerializer.Serialize(DescriptionJson.From(description, d.V1.Vendor), DescriptionJson.Options)),
                ("$t", Now));
            ins.ExecuteNonQuery();
        }

        var result = Marker(d.Kind!, status, dHash, c);
        tx.Commit();
        return new StoreOutcome.Stored(env.Epoch, env.Seq, Duplicate: false, result);
    }

    /// <summary>Bijzonderheid voor het ack (sleutel 4), of null voor een gewoon opgeslagen record.</summary>
    private static string? Marker(string kind, string? status, byte[]? dHash, SqliteConnection c)
    {
        if (kind == "onbekend") return StoreOutcome.OpgeslagenOnbekend;
        if (status == "ongeldig") return StoreOutcome.OpgeslagenOngeldig;
        if (dHash is not null)
        {
            using var q = Cmd(c, "SELECT 1 FROM beschrijvingen WHERE hash=$h", ("$h", dHash));
            if (q.ExecuteScalar() is null) return StoreOutcome.BeschrijvingOnbekend;
        }

        return null;
    }

    /// <summary>
    /// Ketencontrole bij ontvangst (vanaf v1): de opgeslagen voorganger moet de hash in <c>prev_hash</c> hebben, en een
    /// opgeslagen opvolger moet naar dit record verwijzen. Een ontbrekende buur is geen breuk (open gat).
    /// </summary>
    private static string? ChainBreak(SqliteConnection c, string deviceId, Obp.Core.Records.V1.Envelope env, byte[] hash)
    {
        if (env.Seq > 1)
        {
            using var p = Cmd(c, "SELECT hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
                ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)(env.Seq - 1)));
            if (p.ExecuteScalar() is byte[] pred && !pred.AsSpan().SequenceEqual(env.PrevHash))
            {
                return "prev_hash is niet de hash van de opgeslagen voorganger";
            }
        }

        using var n = Cmd(c, "SELECT prev_hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s",
            ("$d", deviceId), ("$e", (long)env.Epoch), ("$s", (long)(env.Seq + 1)));
        return n.ExecuteScalar() is byte[] next && !next.AsSpan().SequenceEqual(hash)
            ? "de opgeslagen opvolger verwijst naar een ander record"
            : null;
    }

    /// <summary>
    /// period_start moet strikt oplopen over de kwartierrecords van een epoch, ook als ze ongeordend binnenkomen.
    /// Opgeslagen-ongeldige records tellen als buur niet mee: hun period_start is niet te vertrouwen en mag geldige buren
    /// niet laten weigeren.
    /// </summary>
    private static bool TimeIsMonotonic(SqliteConnection c, string deviceId, uint epoch, ulong seq, ulong periodStart)
    {
        using var before = Cmd(c, """
            SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND period_start IS NOT NULL AND status IS NULL AND seq<$s
            ORDER BY seq DESC LIMIT 1
            """, ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        if (before.ExecuteScalar() is long pb && pb >= (long)periodStart)
        {
            return false;
        }

        using var after = Cmd(c, """
            SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND kind='q' AND period_start IS NOT NULL AND status IS NULL AND seq>$s
            ORDER BY seq ASC LIMIT 1
            """, ("$d", deviceId), ("$e", (long)epoch), ("$s", (long)seq));
        return !(after.ExecuteScalar() is long pa && pa <= (long)periodStart);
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
