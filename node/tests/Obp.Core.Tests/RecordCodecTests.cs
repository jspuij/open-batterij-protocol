using System.Security.Cryptography;
using Obp.Core.Cbor;
using Obp.Core.Records;

namespace Obp.Core.Tests;

public class RecordCodecTests
{
    internal static readonly byte[] H1 = Enumerable.Repeat((byte)0x11, 32).ToArray();
    internal static readonly byte[] H2 = Enumerable.Repeat((byte)0x22, 32).ToArray();

    internal static ObpRecord Kwartier(ulong seq = 2, byte[]? prev = null) => new()
    {
        Kind = RecordKind.Quarter,
        DeviceId = "obp-0123456789ab",
        Epoch = 0xA1B2C3D4,
        Seq = seq,
        PrevHash = prev ?? (seq == 1 ? [] : H1),
        PeriodStart = 1798761600, // 2027-01-01T00:00:00Z
        TimeSource = "ntp",
        Firmware = "obp-fw 0.1.0",
        Channels = new Dictionary<string, ChannelValue> { ["pv_ac"] = new(12_345_678, "ok", 15) },
        Minutes = new Dictionary<string, long[]?> { ["pv_ac"] = null },
        Envoy = [new(1798761612000, 12_345_600), new(1798761672000, 12_345_678)],
        Blocks = new Dictionary<string, byte[]> { ["envoy"] = H2 },
        Serials = new Dictionary<string, string> { ["envoy"] = "122233334444" },
    };

    internal static ObpRecord SeqGat() => new()
    {
        Kind = RecordKind.Gap,
        DeviceId = "obp-0123456789ab",
        Epoch = 0xA1B2C3D4,
        Seq = 3,
        PrevHash = H1,
        TimeSource = "ntp",
        Firmware = "obp-fw 0.1.0",
        GapKind = GapKind.Seq,
        GapEpoch = 0x01020304,
        GapFrom = 100,
        GapTo = 150,
        GapReason = "ring-vol",
    };

    internal static ObpRecord TijdGat() => SeqGat() with
    {
        GapKind = GapKind.Time,
        GapEpoch = null,
        GapFrom = 1798761600,
        GapTo = 1798763399,
        GapReason = "stroomuitval",
    };

    internal static readonly string[] Namen = ["kwartier", "kwartier-seq1", "seq-gat", "tijd-gat"];

    public static TheoryData<string> GeldigeRecords => new(Namen);

    internal static ObpRecord Maak(string naam) => naam switch
    {
        "kwartier" => Kwartier(),
        "kwartier-seq1" => Kwartier(seq: 1) with { PrevEpochHash = H2 },
        "seq-gat" => SeqGat(),
        "tijd-gat" => TijdGat(),
        _ => throw new ArgumentException(naam),
    };

    [Theory]
    [MemberData(nameof(GeldigeRecords))]
    public void Geldig_record_heen_en_terug(string naam)
    {
        var rec = Maak(naam);
        var bytes = RecordCodec.Encode(rec);

        var result = RecordDecoder.Decode(bytes);

        Assert.True(result.Ok, result.Detail);
        Assert.Equal(SHA256.HashData(bytes), result.Hash);
        Assert.Equal(bytes, RecordCodec.Encode(result.Record!));
    }

    [Fact]
    public void Seq1_heeft_lege_prev_hash_als_0x40()
    {
        var bytes = RecordCodec.Encode(Kwartier(seq: 1));
        // sleutel 5 gevolgd door een lege bytestring
        Assert.Contains("0540", Convert.ToHexString(bytes));
    }

    private static string Weigering(CborNode node) => RecordDecoder.Decode(CborTree.Write(node)).WireReason!;

    private static CMap Zonder(CMap m, ulong key) =>
        new(m.Entries.Where(e => ((CUInt)e.Key).Value != key).ToList());

    private static CMap Met(CMap m, ulong key, CborNode value) =>
        new(Zonder(m, key).Entries.Append(new(new CUInt(key), value)).ToList());

    private static CMap Node(ObpRecord r) => (CMap)RecordCodec.ToNode(r);

    [Theory]
    [InlineData(0UL)]
    [InlineData(2UL)]
    [InlineData(10UL)]
    [InlineData(13UL)]
    public void Kwartier_zonder_verplichte_sleutel_is_schema(ulong key) =>
        Assert.Equal("schema", Weigering(Zonder(Node(Kwartier()), key)));

    [Fact]
    public void Onbekende_sleutel_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 99, new CUInt(1))));

    [Fact]
    public void Gat_sleutel_in_kwartier_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 20, new CText("seq"))));

    [Fact]
    public void Kanalen_in_gat_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(SeqGat()), 10, new CMap([]))));

    [Fact]
    public void Seq_gat_zonder_epoch_is_schema() =>
        Assert.Equal("schema", Weigering(Zonder(Node(SeqGat()), 21)));

    [Fact]
    public void Gat_van_groter_dan_tot_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(SeqGat()), 22, new CUInt(151))));

    [Fact]
    public void Prev_hash_verkeerde_lengte_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 5, new CBytes(new byte[31]))));

    [Fact]
    public void Seq1_met_niet_lege_prev_hash_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier(seq: 1)), 5, new CBytes(H1))));

    [Fact]
    public void Vorige_epoch_hash_buiten_seq1_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 9, new CBytes(H2))));

    [Fact]
    public void Period_start_geen_kwartiergrens_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 6, new CUInt(1798761601))));

    [Theory]
    [InlineData("obp-0123456789AB")]
    [InlineData("obp-0123456789ab1")]
    [InlineData("xyz-0123456789ab")]
    public void Ongeldig_device_id_is_schema(string id) =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 2, new CText(id))));

    [Fact]
    public void Onbekende_kanaalstatus_is_schema()
    {
        var kanalen = new CMap([new(new CText("pv_ac"), new CArray([new CUInt(1), new CText("prima"), new CUInt(1)]))]);
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 10, kanalen)));
    }

    [Fact]
    public void Minuten_met_verkeerde_lengte_is_schema()
    {
        var minuten = new CMap([new(new CText("pv_ac"), new CArray([new CUInt(1)]))]);
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 11, minuten)));
    }

    [Fact]
    public void Versie_1_is_tijdelijk_versie_onbekend()
    {
        var r = RecordDecoder.Decode(CborTree.Write(Met(Node(Kwartier()), 0, new CUInt(1))));
        Assert.Equal("versie-onbekend", r.WireReason);
        Assert.True(r.Temporary);
    }

    [Fact]
    public void Nieuwere_versie_met_onbekende_sleutels_en_typen_is_versie_onbekend()
    {
        // Versie 2 met een sleutel die v0 niet kent en een float (in v0 verboden): nog steeds tijdelijk.
        var bytes = Convert.FromHexString("A3" + "0002" + "1863F93C00" + "18FF00");
        var r = RecordDecoder.Decode(bytes);
        Assert.Equal("versie-onbekend", r.WireReason);
        Assert.True(r.Temporary);
    }

    [Fact]
    public void Versie_als_tekst_is_schema()
    {
        var r = RecordDecoder.Decode(CborTree.Write(Met(Node(Kwartier()), 0, new CText("1"))));
        Assert.Equal("schema", r.WireReason);
        Assert.False(r.Temporary);
    }

    [Fact]
    public void Versie_0_met_onbekende_sleutel_blijft_definitief()
    {
        var r = RecordDecoder.Decode(CborTree.Write(Met(Node(Kwartier()), 99, new CUInt(1))));
        Assert.Equal("schema", r.WireReason);
        Assert.False(r.Temporary);
    }

    [Fact]
    public void Epoch_0_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(Kwartier()), 3, new CUInt(0))));

    [Fact]
    public void Gat_epoch_0_is_schema() =>
        Assert.Equal("schema", Weigering(Met(Node(SeqGat()), 21, new CUInt(0))));

    [Fact]
    public void Ongeldige_utf8_in_tekst_is_niet_canoniek()
    {
        // firmware "obp-fw 0.1.0" (6C …) vervangen door een tekst van 1 byte die geen geldige UTF-8 is.
        var hex = Convert.ToHexString(RecordCodec.Encode(Kwartier()));
        var fw = "08" + "6C" + Convert.ToHexString("obp-fw 0.1.0"u8);
        Assert.Contains(fw, hex);
        var kapot = Convert.FromHexString(hex.Replace(fw, "08" + "61" + "FF"));
        var r = RecordDecoder.Decode(kapot);
        Assert.Equal("niet-canoniek", r.WireReason);
        Assert.False(r.Temporary);
    }

    [Fact]
    public void Niet_canonieke_bytes_geven_niet_canoniek()
    {
        var bytes = RecordCodec.Encode(Kwartier());
        // Maak sleutel 0 (waarde 0) niet-kortst: 00 -> 18 00. Eerste paar is "00 00" direct na de map-header.
        var hex = Convert.ToHexString(bytes);
        Assert.StartsWith("AE0000", hex);
        var kapot = Convert.FromHexString("AE001800" + hex[6..]);
        Assert.Equal("niet-canoniek", RecordDecoder.Decode(kapot).WireReason);
    }
}
