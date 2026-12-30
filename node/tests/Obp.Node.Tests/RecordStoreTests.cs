using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Records;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

public sealed class RecordStoreTests : IDisposable
{
    private const string Dev = "obp-0123456789ab";
    private const uint Ep = 7;
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1798761600); // 2027-01-01 00:00Z

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-store-").FullName;
    private readonly FakeTimeProvider _clock = new(T0.AddHours(10));
    private readonly RecordStore _store;

    public RecordStoreTests() => _store = new RecordStore(_dir, _clock);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Bouwt een keten van kwartierrecords seq 1..n, één per kwartier vanaf T0.</summary>
    private static List<byte[]> Keten(int n, uint epoch = Ep, string dev = Dev)
    {
        var list = new List<byte[]>();
        byte[] prev = [];
        for (var i = 1; i <= n; i++)
        {
            var bytes = RecordCodec.Encode(Kwartier((ulong)i, prev, epoch, dev, (ulong)T0.ToUnixTimeSeconds() + (ulong)(i - 1) * 900));
            list.Add(bytes);
            prev = SHA256.HashData(bytes);
        }

        return list;
    }

    private static ObpRecord Kwartier(ulong seq, byte[] prev, uint epoch, string dev, ulong periodStart,
        byte[]? block = null) => new()
    {
        Kind = RecordKind.Quarter,
        DeviceId = dev,
        Epoch = epoch,
        Seq = seq,
        PrevHash = prev,
        PeriodStart = periodStart,
        TimeSource = "ntp",
        Firmware = "test",
        Channels = new Dictionary<string, ChannelValue> { ["pv_ac"] = new(1000 + (long)seq, "ok", 15) },
        Envoy = [],
        Blocks = new Dictionary<string, byte[]> { ["envoy"] = block ?? SHA256.HashData([(byte)seq]) },
        Serials = new Dictionary<string, string>(),
    };

    [Fact]
    public void Opslaan_en_bereiken()
    {
        var k = Keten(5);
        foreach (var i in new[] { 0, 1, 3, 4 })
        {
            Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, k[i]));
        }

        Assert.Equal([(Ep, 1UL, 2UL), (Ep, 4UL, 5UL)], _store.Ranges(Dev, [Ep]));
    }

    [Fact]
    public void Duplicaat_met_dezelfde_bytes_is_idempotent()
    {
        var k = Keten(1);
        Assert.False(((StoreOutcome.Stored)_store.Store(Dev, k[0])).Duplicate);
        Assert.True(((StoreOutcome.Stored)_store.Store(Dev, k[0])).Duplicate);
    }

    [Fact]
    public void Andere_bytes_met_dezelfde_seq_is_seq_conflict_en_wordt_bewaard()
    {
        var k = Keten(1);
        _store.Store(Dev, k[0]);
        var ander = RecordCodec.Encode(Kwartier(1, [], Ep, Dev, (ulong)T0.ToUnixTimeSeconds(), block: new byte[32]));

        var r = Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, ander));

        Assert.Equal("seq-conflict", r.Reason);
        Assert.Equal(1, _store.RejectedCount(Dev));
    }

    [Fact]
    public void Ongeldig_record_is_definitief_geweigerd_en_bewaard()
    {
        var r = Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, new byte[] { 0x00 }));
        Assert.Equal("schema", r.Reason);
        Assert.Equal(1, _store.RejectedCount(Dev));
    }

    [Fact]
    public void Record_van_ander_apparaat_is_definitief_geweigerd()
    {
        var k = Keten(1, dev: "obp-000000000001");
        Assert.Equal("ander-apparaat", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, k[0])).Reason);
    }

    [Fact]
    public void Kwartier_dat_nog_niet_voorbij_is_komt_later()
    {
        var clock = new FakeTimeProvider(T0.AddSeconds(900 - 121)); // einde kwartier ligt meer dan 120 s in de toekomst
        var store = new RecordStore(Directory.CreateDirectory(Path.Combine(_dir, "eigen")).FullName, clock);
        var k = Keten(1);
        Assert.Equal("kwartier-niet-voorbij", Assert.IsType<StoreOutcome.Later>(store.Store(Dev, k[0])).Reason);

        clock.SetUtcNow(T0.AddSeconds(900 - 120)); // binnen de tolerantie van 2 minuten
        Assert.IsType<StoreOutcome.Stored>(store.Store(Dev, k[0]));
    }

    [Fact]
    public void Tijd_moet_binnen_een_epoch_oplopen()
    {
        var k = Keten(2);
        _store.Store(Dev, k[0]);
        // seq 3 met dezelfde period_start als seq 1
        var terug = RecordCodec.Encode(Kwartier(3, SHA256.HashData(k[1]), Ep, Dev, (ulong)T0.ToUnixTimeSeconds()));
        Assert.Equal("tijd-niet-oplopend", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, terug)).Reason);
    }

    [Fact]
    public void Ketenstatus_ok_open_fout()
    {
        var k = Keten(3);
        _store.Store(Dev, k[0]);
        _store.Store(Dev, k[2]);
        Assert.Equal(ChainStatus.Ok, _store.Chain(Dev, Ep, 1));
        Assert.Equal(ChainStatus.Open, _store.Chain(Dev, Ep, 3));

        _store.Store(Dev, k[1]);
        Assert.Equal(ChainStatus.Ok, _store.Chain(Dev, Ep, 3));

        var fout = RecordCodec.Encode(Kwartier(4, new byte[32], Ep, Dev, (ulong)T0.ToUnixTimeSeconds() + 3 * 900));
        _store.Store(Dev, fout);
        Assert.Equal(ChainStatus.Broken, _store.Chain(Dev, Ep, 4));
    }

    [Fact]
    public void Seq_gat_verklaart_ontbrekende_voorganger()
    {
        var k = Keten(2);
        _store.Store(Dev, k[0]);
        // seq 2..149 zijn nooit aangekomen; seq 150 is een gat-record over 2..149.
        // prev_hash wijst zoals altijd naar seq-1 (149), dat het knooppunt niet heeft.
        var gat = RecordCodec.Encode(new ObpRecord
        {
            Kind = RecordKind.Gap, DeviceId = Dev, Epoch = Ep, Seq = 150, PrevHash = SHA256.HashData("149"u8),
            TimeSource = "ntp", Firmware = "test", GapKind = GapKind.Seq, GapEpoch = Ep, GapFrom = 2, GapTo = 149,
            GapReason = "ring-vol",
        });
        _store.Store(Dev, gat);
        var na = RecordCodec.Encode(Kwartier(151, SHA256.HashData(gat), Ep, Dev, (ulong)T0.ToUnixTimeSeconds() + 20 * 900));
        _store.Store(Dev, na);

        Assert.Equal(ChainStatus.GapExplained, _store.Chain(Dev, Ep, 150));
        Assert.Equal(ChainStatus.Ok, _store.Chain(Dev, Ep, 151));
        Assert.True(_store.IsGapExplained(Dev, Ep, 2));
        Assert.True(_store.IsGapExplained(Dev, Ep, 149));
        Assert.False(_store.IsGapExplained(Dev, Ep, 150));
    }

    [Theory]
    [InlineData("UPDATE records SET seq = 99")]
    [InlineData("DELETE FROM records")]
    [InlineData("DELETE FROM rejected")]
    [InlineData("UPDATE blocks SET size = 0")]
    [InlineData("DELETE FROM block_refs")]
    [InlineData("DELETE FROM block_lost")]
    public void Tabellen_zijn_alleen_toevoegend(string sql)
    {
        // Triggers vuren alleen op bestaande rijen: vul elke tabel.
        var k = Keten(2);
        _store.Store(Dev, k[0]);
        _store.Store(Dev, k[1]);
        _store.Store(Dev, new byte[] { 0x00 });
        var blok = "blok"u8.ToArray();
        var r3 = RecordCodec.Encode(Kwartier(3, SHA256.HashData(k[1]), Ep, Dev, (ulong)T0.ToUnixTimeSeconds() + 1800,
            SHA256.HashData(blok)));
        _store.Store(Dev, r3);
        Assert.Equal(BlockPut.Created, _store.PutBlock(Dev, SHA256.HashData(blok), blok));
        _store.MarkLost(Dev, [SHA256.HashData([(byte)1])]);
        using var c = new SqliteConnection($"Data Source={Path.Combine(_dir, "obp.db")}");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
        Assert.Contains("alleen toevoegen", ex.Message);
    }

    [Fact]
    public void Blokken_aanwezig_onderweg_verloren()
    {
        var blok1 = "blok-een"u8.ToArray();
        var blok2 = "blok-twee"u8.ToArray();
        var h1 = SHA256.HashData(blok1);
        var h2 = SHA256.HashData(blok2);
        var r1 = RecordCodec.Encode(Kwartier(1, [], Ep, Dev, (ulong)T0.ToUnixTimeSeconds(), h1));
        var r2 = RecordCodec.Encode(Kwartier(2, SHA256.HashData(r1), Ep, Dev, (ulong)T0.ToUnixTimeSeconds() + 900, h2));
        Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, r1));
        Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, r2));

        Assert.Equal(BlockStatus.Onderweg, _store.Block(h1));
        Assert.Equal(BlockPut.Created, _store.PutBlock(Dev, h1, blok1));
        Assert.Equal(BlockPut.Exists, _store.PutBlock(Dev, h1, blok1));
        Assert.Equal(BlockStatus.Aanwezig, _store.Block(h1));
        Assert.Equal(blok1, File.ReadAllBytes(_store.BlockPath(h1)));

        Assert.Equal(BlockPut.WrongHash, _store.PutBlock(Dev, h2, blok1));
        Assert.Equal(BlockPut.NotReferenced, _store.PutBlock(Dev, SHA256.HashData("x"u8), "x"u8.ToArray()));
        Assert.Equal(BlockPut.NotReferenced, _store.PutBlock("obp-000000000001", h2, blok2));

        _store.MarkLost(Dev, [h2]);
        Assert.Equal(BlockStatus.Verloren, _store.Block(h2));
    }
}
