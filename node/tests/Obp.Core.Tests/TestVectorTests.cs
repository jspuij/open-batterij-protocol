using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Records;

namespace Obp.Core.Tests;

/// <summary>
/// Gedeelde testvectoren voor de firmware (testvectors/ in de repo-root).
/// Normaal controleert deze test dat de bestanden overeenkomen met wat de code nu maakt.
/// Met OBP_WRITE_VECTORS=1 worden ze opnieuw geschreven.
/// </summary>
public class TestVectorTests
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo-root niet gevonden");
    }

    private static CborNode I(long v) => v >= 0 ? new CUInt((ulong)v) : new CNInt(v);

    private static CborNode T(string s) => new CText(s);

    private static CMap UMap(params (ulong k, CborNode v)[] e) =>
        new(e.Select(x => new KeyValuePair<CborNode, CborNode>(new CUInt(x.k), x.v)).ToList());

    private static CMap TMap(params (string k, CborNode v)[] e) =>
        new(e.Select(x => new KeyValuePair<CborNode, CborNode>(new CText(x.k), x.v)).ToList());

    /// <summary>Primitieve gevallen voor de encoder in de firmware (obp_cbor). Waarden staan in invoervolgorde; de encoder moet sorteren.</summary>
    private static IEnumerable<(string Name, CborNode Value)> CborCases() =>
    [
        ("uint-0", I(0)), ("uint-23", I(23)), ("uint-24", I(24)), ("uint-255", I(255)), ("uint-256", I(256)),
        ("uint-65535", I(65535)), ("uint-65536", I(65536)), ("uint-4294967295", I(4294967295)),
        ("uint-4294967296", I(4294967296)), ("uint-max", new CUInt(ulong.MaxValue)),
        ("nint-1", I(-1)), ("nint-24", I(-24)), ("nint-25", I(-25)), ("nint-256", I(-256)), ("nint-257", I(-257)),
        ("nint-int64-min", I(long.MinValue)),
        ("text-empty", T("")), ("text-a", T("a")), ("text-unicode", T("é€")),
        ("bytes-empty", new CBytes([])), ("bytes-32", new CBytes(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray())),
        ("null", CNull.Instance),
        ("array-empty", new CArray([])), ("array-nested", new CArray([I(1), new CArray([I(2), I(-3)]), CNull.Instance])),
        ("map-uint-unsorted", UMap((256, I(0)), (24, I(1)), (255, I(2)), (23, I(3)))),
        ("map-text-unsorted", TMap(("b", I(0)), ("aa", I(1)), ("a", I(2)))),
        ("array-24-items", new CArray(Enumerable.Range(0, 24).Select(i => I(i)).ToList())),
    ];

    private static IEnumerable<(string Name, string Hex, string Diag)> BuildCbor() =>
        CborCases().Select(c =>
        {
            var bytes = CborTree.Write(c.Value);
            return (c.Name, Convert.ToHexString(bytes).ToLowerInvariant(), CborDiag.Format(CborTree.Read(bytes)));
        });

    private static IEnumerable<(string Name, string Hex, string Sha256, string Diag)> BuildRecords() =>
        RecordCodecTests.Namen.Select(name =>
        {
            var bytes = RecordCodec.Encode(RecordCodecTests.Maak(name));
            return (name, Convert.ToHexString(bytes).ToLowerInvariant(),
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), CborDiag.Format(CborTree.Read(bytes)));
        });

    [Fact]
    public void Vectoren_zijn_actueel()
    {
        var dir = Path.Combine(RepoRoot(), "testvectors");
        var cbor = JsonSerializer.Serialize(BuildCbor().Select(x => new { name = x.Name, hex = x.Hex, diag = x.Diag }), Json);
        var records = JsonSerializer.Serialize(
            BuildRecords().Select(x => new { name = x.Name, hex = x.Hex, sha256 = x.Sha256, diag = x.Diag }), Json);

        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "cbor.json"), cbor + "\n");
            File.WriteAllText(Path.Combine(dir, "records.json"), records + "\n");
        }

        Assert.Equal(cbor + "\n", File.ReadAllText(Path.Combine(dir, "cbor.json")));
        Assert.Equal(records + "\n", File.ReadAllText(Path.Combine(dir, "records.json")));
    }

    [Fact]
    public void Recordvectoren_worden_door_de_decoder_geaccepteerd()
    {
        foreach (var r in BuildRecords())
        {
            var res = RecordDecoder.Decode(Convert.FromHexString(r.Hex));
            Assert.True(res.Ok, $"{r.Name}: {res.Detail}");
        }
    }
}
