using Microsoft.Data.Sqlite;
using Obp.Core.Records;

namespace Obp.Node.Storage;

public sealed record RangeDto(ulong From, ulong To);

public sealed record EpochSummary(
    uint Epoch,
    ulong LastSeq,
    long? LastPeriodStart,
    IReadOnlyList<RangeDto> Ranges,
    int ChainOpen,
    int ChainBroken,
    int GapExplained,
    int GapRecords,
    int ChainRejected,
    IReadOnlyList<RejectedSeqDto> RejectedSeqs);

public sealed record BlockCounts(int Aanwezig, int Onderweg, int Verloren);

public sealed record DeviceSummary(
    string DeviceId,
    uint? CurrentEpoch,
    ulong? LastSeq,
    long? LastPeriodStart,
    long LastReceivedAt,
    long LastRxId,
    string Chain,
    int GapRecords,
    string? Firmware,
    IReadOnlyList<string> Channels,
    int Rejected,
    BlockCounts Blocks,
    IReadOnlyList<EpochSummary> Epochs);

public sealed record DevicesResponse(string StoreId, IReadOnlyList<DeviceSummary> Devices);

public static class DeviceSummaries
{
    /// <summary>Kanalenlijst: vereniging over de kwartieren van de laatste zoveel tijd vóór het nieuwste kwartier.</summary>
    public static readonly TimeSpan ChannelWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// Overzicht per apparaat. Ketenstatus: <c>breuk</c> gaat voor <c>onverklaard-gat</c>, dat gaat voor
    /// <c>geweigerd</c>, anders <c>ok</c>.
    /// </summary>
    public static DevicesResponse All(this RecordStore store)
    {
        using var c = store.OpenRead();

        var devices = new List<string>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT DISTINCT device_id FROM records UNION SELECT DISTINCT device_id FROM rejected ORDER BY 1";
            using var rd = q.ExecuteReader();
            while (rd.Read()) devices.Add(rd.GetString(0));
        }

        var result = new List<DeviceSummary>();
        foreach (var dev in devices)
        {
            var epochs = new List<(uint Epoch, ulong LastSeq, long? LastPs, int Gaps)>();
            using (var q = Cmd(c, """
                       SELECT epoch, MAX(seq), MAX(period_start), SUM(kind = 'gap')
                       FROM records WHERE device_id = $d GROUP BY epoch ORDER BY MIN(received_at)
                       """, dev))
            {
                using var rd = q.ExecuteReader();
                while (rd.Read())
                {
                    epochs.Add(((uint)rd.GetInt64(0), (ulong)rd.GetInt64(1), rd.IsDBNull(2) ? null : rd.GetInt64(2), rd.GetInt32(3)));
                }
            }

            var epochSummaries = new List<EpochSummary>();
            foreach (var e in epochs)
            {
                var ranges = store.Ranges(dev, [e.Epoch]).Select(r => new RangeDto(r.From, r.To)).ToList();
                var p = store.ChainProblems(c, dev, e.Epoch);
                epochSummaries.Add(new EpochSummary(e.Epoch, e.LastSeq, e.LastPs, ranges, p.Open, p.Broken, p.Explained, e.Gaps,
                    p.Rejected.Count, p.Rejected));
            }

            int Count(string sql)
            {
                using var q = Cmd(c, sql, dev);
                return Convert.ToInt32(q.ExecuteScalar());
            }

            var blocks = new BlockCounts(
                Count("SELECT COUNT(DISTINCT r.block_hash) FROM block_refs r JOIN blocks b ON b.hash = r.block_hash WHERE r.device_id = $d"),
                Count("""
                      SELECT COUNT(DISTINCT r.block_hash) FROM block_refs r WHERE r.device_id = $d
                        AND NOT EXISTS (SELECT 1 FROM blocks b WHERE b.hash = r.block_hash)
                        AND NOT EXISTS (SELECT 1 FROM block_lost l WHERE l.block_hash = r.block_hash)
                      """),
                Count("""
                      SELECT COUNT(*) FROM block_lost l WHERE l.device_id = $d
                        AND NOT EXISTS (SELECT 1 FROM blocks b WHERE b.hash = l.block_hash)
                      """));

            // Laatst ontvangen record (aankomstvolgorde) voor ontvangsttijd en cursor;
            // nieuwste kwartier (tijd) voor firmware en kanalen.
            long lastReceived = 0, lastRx = 0;
            using (var q = Cmd(c, """
                       SELECT a.rx_id, r.received_at FROM arrivals a
                       JOIN records r ON r.device_id = a.device_id AND r.epoch = a.epoch AND r.seq = a.seq
                       WHERE a.device_id = $d ORDER BY a.rx_id DESC LIMIT 1
                       """, dev))
            {
                using var rd = q.ExecuteReader();
                if (rd.Read()) (lastRx, lastReceived) = (rd.GetInt64(0), rd.GetInt64(1));
            }

            // Firmware en kanalen: kwartieren in de toekomst (voorbij de klokmarge) tellen niet mee, zodat één record met
            // een verkeerde tijd ze niet vastzet. Kanalen zijn de vereniging over ChannelWindow vóór het nieuwste kwartier,
            // zodat een kanaal dat in één kwartier ontbreekt niet verdwijnt.
            var maxPs = (store.UtcNow + RecordStore.ClockSkew).ToUnixTimeSeconds() - 900;
            // Ongeldige v1-kwartieren (status 'ongeldig') tellen niet mee; v0-records hebben altijd status null.
            Decoded? newest = null;
            long newestPs = 0;
            using (var q = Cmd(c, """
                       SELECT bytes, period_start FROM records WHERE device_id = $d AND kind = 'q' AND status IS NULL
                         AND period_start <= $m
                       ORDER BY period_start DESC, received_at DESC LIMIT 1
                       """, dev))
            {
                q.Parameters.AddWithValue("$m", maxPs);
                using var rd = q.ExecuteReader();
                if (rd.Read()) (newest, newestPs) = (ObpDecoder.Decode((byte[])rd[0]), rd.GetInt64(1));
            }

            var channels = new SortedSet<string>(StringComparer.Ordinal);
            if (newest is not null)
            {
                using var q = Cmd(c, """
                    SELECT bytes FROM records WHERE device_id = $d AND kind = 'q' AND status IS NULL
                      AND period_start <= $m AND period_start > $v
                    """, dev);
                q.Parameters.AddWithValue("$m", maxPs);
                q.Parameters.AddWithValue("$v", newestPs - (long)ChannelWindow.TotalSeconds);
                using var rd = q.ExecuteReader();
                while (rd.Read())
                {
                    foreach (var ch in ChannelNames(c, ObpDecoder.Decode((byte[])rd[0]))) channels.Add(ch);
                }
            }

            var current = epochSummaries.Count > 0 ? epochSummaries[^1] : null;
            var chain = epochSummaries.Any(e => e.ChainBroken > 0) ? "breuk"
                : epochSummaries.Any(e => e.ChainOpen > 0) ? "onverklaard-gat"
                : epochSummaries.Any(e => e.ChainRejected > 0) ? "geweigerd"
                : "ok";
            result.Add(new DeviceSummary(
                dev,
                current?.Epoch,
                current?.LastSeq,
                epochSummaries.Max(e => e.LastPeriodStart),
                lastReceived,
                lastRx,
                chain,
                epochSummaries.Sum(e => e.GapRecords),
                Firmware(c, newest),
                channels.ToList(),
                Count("SELECT COUNT(*) FROM rejected WHERE device_id = $d"),
                blocks,
                epochSummaries));
        }

        return new DevicesResponse(store.StoreId, result);
    }

    /// <summary>v0: firmware uit het record. v1: firmware uit de geldende beschrijving (als het knooppunt die heeft).</summary>
    private static string? Firmware(SqliteConnection c, Decoded? d) =>
        d?.V0?.Firmware
        ?? (d?.V1?.Quarter is { } q ? RecordStore.DescriptionOn(c, q.DescriptionHash)?.Device.Firmware : null);

    /// <summary>v0: kanaalnamen. v1: het label uit de beschrijving, anders het kanaal-id.</summary>
    private static IEnumerable<string> ChannelNames(SqliteConnection c, Decoded d)
    {
        if (d.V0?.Channels is { } v0) return v0.Keys;
        if (d.V1?.Quarter is not { } q) return [];
        var desc = RecordStore.DescriptionOn(c, q.DescriptionHash);
        return q.Channels.Keys.Select(id =>
            desc is not null && desc.Channels.TryGetValue(id, out var info) && !string.IsNullOrEmpty(info.Label)
                ? info.Label
                : id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static SqliteCommand Cmd(SqliteConnection c, string sql, string dev)
    {
        var q = c.CreateCommand();
        q.CommandText = sql;
        q.Parameters.AddWithValue("$d", dev);
        return q;
    }
}
