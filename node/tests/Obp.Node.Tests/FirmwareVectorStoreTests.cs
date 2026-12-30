using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using System.Text.Json;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>Het firmwarerecord en -blok uit testvectors/fw/ gaan door de opslag van het knooppunt (plan B7).</summary>
public sealed class FirmwareVectorStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("obp-fw-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Store_accepts_firmware_record_then_block()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "testvectors", "fw", "record-block.json")));
        byte[] Hex(string k) => Convert.FromHexString(doc.RootElement.GetProperty(k).GetString()!);
        var (record, block, blockHash) = (Hex("record"), Hex("block"), Hex("block_sha256"));
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1798761600 + 3600));
        var store = new RecordStore(_dir, clock);

        var outcome = store.Store("obp-0123456789ab", record);
        var stored = Assert.IsType<StoreOutcome.Stored>(outcome);
        Assert.Equal(1UL, stored.Seq);

        Assert.Equal(BlockPut.Created, store.PutBlock("obp-0123456789ab", blockHash, block));
        Assert.Equal(BlockPut.Exists, store.PutBlock("obp-0123456789ab", blockHash, block));
    }
}
