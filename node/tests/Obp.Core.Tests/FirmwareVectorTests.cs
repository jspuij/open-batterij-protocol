using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Records;

namespace Obp.Core.Tests;

/// <summary>
/// Vectoren die de firmware maakt (testvectors/fw/, geschreven door firmware/test_host):
/// het knooppunt moet het record accepteren en het blok kunnen uitpakken (plan B7, R-I6).
/// </summary>
public class FirmwareVectorTests
{
    internal sealed record FwVector(byte[] Record, byte[] Block, byte[] BlockSha256, int BlockRawLen);

    internal static FwVector Load()
    {
        var path = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "fw", "record-block.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var r = doc.RootElement;
        return new FwVector(
            Convert.FromHexString(r.GetProperty("record").GetString()!),
            Convert.FromHexString(r.GetProperty("block").GetString()!),
            Convert.FromHexString(r.GetProperty("block_sha256").GetString()!),
            r.GetProperty("block_raw_len").GetInt32());
    }

    [Fact]
    public void Firmware_record_is_accepted_and_refers_to_block()
    {
        var v = Load();
        var d = RecordDecoder.Decode(v.Record);
        Assert.True(d.Ok, d.Detail);
        var rec = d.Record!;
        Assert.Equal(RecordKind.Quarter, rec.Kind);
        Assert.Equal("obp-0123456789ab", rec.DeviceId);
        Assert.Equal(1UL, rec.Seq);
        Assert.Equal(v.BlockSha256, rec.Blocks!["envoy"]);
        Assert.Equal(15UL, rec.Channels!["pv_ac"].Samples);
        Assert.Equal("ok", rec.Channels!["pv_ac"].Status);
        Assert.Equal(15, rec.Envoy!.Count);
        // opnieuw coderen geeft dezelfde bytes: de firmware codeert deterministisch
        Assert.Equal(v.Record, RecordCodec.Encode(rec));
    }

    [Fact]
    public void Firmware_block_hash_matches_and_inflates_to_canonical_cbor()
    {
        var v = Load();
        Assert.Equal(v.BlockSha256, SHA256.HashData(v.Block));

        using var inflate = new DeflateStream(new MemoryStream(v.Block), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflate.CopyTo(raw);
        Assert.Equal(v.BlockRawLen, (int)raw.Length);

        var root = Assert.IsType<CMap>(CborTree.Read(raw.ToArray()));
        var keys = root.Entries.Select(e => ((CUInt)e.Key).Value).ToArray();
        Assert.Equal(new ulong[] { 0, 1, 2, 3, 4, 5, 6, 7 }, keys);
        Assert.Equal("envoy", ((CText)root.Entries[1].Value).Value);
        var polls = (CArray)root.Entries[3].Value;
        Assert.Equal(15, polls.Items.Count);
        var inverters = (CArray)root.Entries[7].Value;
        Assert.Equal(2, inverters.Items.Count);
    }
}
