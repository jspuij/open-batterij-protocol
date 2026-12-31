using System.Security.Cryptography;
using Obp.Core.Cbor;
using Obp.Core.Records;
using Obp.Core.Records.V1;

namespace Obp.Core.Tests;

public class RecordCodecV1Tests
{
    internal const string Dev = "esp32:0123456789ab";
    internal const uint Ep = 0x0B0B0001;
    internal static readonly byte[] H1 = Enumerable.Repeat((byte)0x11, 32).ToArray();
    internal static readonly byte[] H2 = Enumerable.Repeat((byte)0x22, 32).ToArray();

    /// <summary>Grens aan het eind van het voorbeeldkwartier (2027-01-01T00:15:00Z) in ms.</summary>
    private const ulong B1 = 1798762500000;

    internal static RecordV1 Beschrijving(ulong seq = 1, byte[]? prev = null, string dev = Dev, uint epoch = Ep) => new()
    {
        DeviceId = dev,
        Epoch = epoch,
        Seq = seq,
        PrevHash = prev ?? (seq == 1 ? [] : H1),
        Description = new DeviceDescription
        {
            Device = new DeviceInfo { Brand = "obp", Model = "esp32-s3", Hardware = "rev-a", Firmware = "obp-fw 1.0.0" },
            Sources = new Dictionary<ulong, SourceInfo>
            {
                [1] = new() { Type = "dsmr5", MeterId = "E0000000000000001", Label = "p1" },
                [2] = new() { Type = "modbus:growatt-sph", Serials = [new SerialEntry("omvormer", "AB00000001")], Label = "omvormer" },
            },
            Channels = new Dictionary<ulong, ChannelInfo>
            {
                [1] = new()
                {
                    Source = 1, Quantity = "energie", Direction = "afname", MeasuringPoint = "net", Unit = "Wh", Kind = "teller",
                    Reset = "geen", Resolution = 1, IntervalMs = 1000, Label = "net_afname",
                },
                [2] = new()
                {
                    Source = 1, Quantity = "energie", Direction = "teruglevering", MeasuringPoint = "net", Unit = "Wh",
                    Kind = "teller", Reset = "geen", Resolution = 1, IntervalMs = 1000, Label = "net_teruglevering",
                },
                [3] = new()
                {
                    Source = 2, Quantity = "energie", Direction = "laden", MeasuringPoint = "accu-dc", Unit = "Wh", Exponent = 2,
                    Kind = "teller", Reset = "geen", Resolution = 1, IntervalMs = 10000, DelayS = 60, RefreshS = 0,
                    TimeKind = "ontvangst", Label = "accu_laden",
                },
                [4] = new()
                {
                    Source = 2, Quantity = "soc", MeasuringPoint = "accu-dc", Unit = "%", Kind = "momentwaarde", Resolution = 1,
                    IntervalMs = 10000, Label = "accu_soc",
                },
                [5] = new()
                {
                    Source = 2, Quantity = "energie", Direction = "productie", MeasuringPoint = "pv-dc", Unit = "Wh",
                    Factor = new Fraction(1, 10), Kind = "teller-geintegreerd", Reset = "geen", Wrap = 4294967296,
                    IntervalMs = 10000, Method = new IntegrationMethod { Name = "trapezium", GapMaxS = 30, DeadZoneW = 5 },
                    Label = "pv_dc",
                },
            },
            CreatedMs = 1798761590000,
        },
    };

    internal static RecordV1 Kwartier(byte[] dHash, ulong seq = 2, byte[]? prev = null, ulong periodStart = 1798761600,
        string dev = Dev, uint epoch = Ep) => new()
    {
        DeviceId = dev,
        Epoch = epoch,
        Seq = seq,
        PrevHash = prev ?? H1,
        Quarter = new QuarterV1
        {
            PeriodStart = periodStart,
            DescriptionHash = dHash,
            Channels = new Dictionary<ulong, ChannelQuarter>
            {
                [1] = new()
                {
                    End = 12_345_678, Status = "ok", Samples = 900, Failed = 0,
                    BoundarySamples = [new(B1 - 3200, 12_345_670), new(B1 - 1000, 12_345_675), new(B1 + 1100, 12_345_679)],
                },
                [2] = new() { End = 2_000_000, Status = "ok", Samples = 900, Failed = 0 },
                [3] = new()
                {
                    End = 120, Status = "ok", Samples = 90, Readings = [new(B1 - 61000, 119), new(B1 + 9000, 120)],
                },
                [4] = new() { End = 55, Status = "ok", Samples = 90, Min = 54, Max = 56 },
                [5] = new()
                {
                    End = 1000, Status = "deels", Samples = 80, Failed = 10,
                    BoundarySamples = [new(B1 - 9000, 990, 1001), new(B1 + 1000, 995, 1006)],
                },
                [9] = new() { End = null, Status = "ontbreekt", Samples = 0, Failed = 90 },
            },
            Blocks = new Dictionary<ulong, byte[]> { [2] = H2 },
            Serials = new Dictionary<ulong, IReadOnlyList<SerialEntry>> { [2] = [new SerialEntry("omvormer", "AB00000001")] },
            Clock = new ClockInfo
            {
                TimeSource = "ntp",
                Measurements = [new ClockMeasurement("apparaat", 1798762100000, -12, 40)],
                SntpSteps = [new ClockStep(1798761700000, 250)],
            },
        },
    };

    internal static RecordV1 SeqGat() => new()
    {
        DeviceId = Dev, Epoch = Ep, Seq = 3, PrevHash = H1, Gap = new GapV1(GapKind.Seq, Ep, 100, 150, "ring-vol"),
    };

    internal static RecordV1 TijdGat() => SeqGat() with
    {
        Gap = new GapV1(GapKind.Time, null, 1798761600, 1798763399, "stroomuitval"),
    };

    internal static byte[] DHash => SHA256.HashData(RecordCodecV1.Encode(Beschrijving()));

    internal static CMap Node(RecordV1 r) => (CMap)RecordCodecV1.ToNode(r);

    /// <summary>Zet (of vervangt) sleutel <paramref name="k"/> in een map met uint-sleutels.</summary>
    internal static CMap Met(CMap m, ulong k, CborNode v) =>
        new(m.Entries.Where(e => ((CUInt)e.Key).Value != k).Append(new(new CUInt(k), v)).ToList());

    internal static CMap Zonder(CMap m, ulong k) => new(m.Entries.Where(e => ((CUInt)e.Key).Value != k).ToList());

    internal static CborNode Get(CMap m, ulong k) => m.Entries.Single(e => ((CUInt)e.Key).Value == k).Value;

    /// <summary>Past de map onder <paramref name="pad"/> aan (elke stap een uint-sleutel).</summary>
    internal static CMap Pas(CMap m, ulong[] pad, Func<CMap, CMap> f) =>
        pad.Length == 0 ? f(m) : Met(m, pad[0], Pas((CMap)Get(m, pad[0]), pad[1..], f));

    private static Decoded Dec(CborNode n) => ObpDecoder.Decode(CborTree.Write(n));

    private static readonly ulong[] KanaalWaarde1 = [RecordCodecV1.K.Kanalen, 1];
    private static readonly ulong[] KanaalBeschr3 = [RecordCodecV1.K.KanaalBeschrijvingen, 3];

    public static TheoryData<string> Geldig => new("d", "q", "seq-gat", "tijd-gat");

    private static RecordV1 Maak(string naam) => naam switch
    {
        "d" => Beschrijving(),
        "q" => Kwartier(DHash),
        "seq-gat" => SeqGat(),
        _ => TijdGat(),
    };

    [Theory]
    [MemberData(nameof(Geldig))]
    public void Geldig_record_heen_en_terug(string naam)
    {
        var bytes = RecordCodecV1.Encode(Maak(naam));
        var d = ObpDecoder.Decode(bytes);
        Assert.Equal(DecodeStatus.Ok, d.Status);
        Assert.Equal(SHA256.HashData(bytes), d.Hash);
        Assert.Equal(bytes, RecordCodecV1.Encode(d.V1!));
        Assert.Equal(1UL, d.Envelope!.Versie);
    }

    [Fact]
    public void Kwartier_geeft_period_start_en_blokken()
    {
        var d = ObpDecoder.Decode(RecordCodecV1.Encode(Kwartier(DHash)));
        Assert.Equal("q", d.Kind);
        Assert.Equal(1798761600UL, d.PeriodStart);
        Assert.Equal(H2, d.Blocks["2"]);
        Assert.Null(d.V1!.Quarter!.Channels[9].End);
        Assert.Equal(1006L, d.V1.Quarter.Channels[5].BoundarySamples![1].High);
    }

    [Fact]
    public void V0_gaat_ongewijzigd_door_de_v0_decoder()
    {
        foreach (var naam in RecordCodecTests.Namen)
        {
            var bytes = RecordCodec.Encode(RecordCodecTests.Maak(naam));
            var d = ObpDecoder.Decode(bytes);
            Assert.Equal(DecodeStatus.Ok, d.Status);
            Assert.Equal(0UL, d.Envelope!.Versie);
            Assert.Equal(bytes, RecordCodec.Encode(d.V0!));
        }
    }

    [Fact]
    public void V0_schemafout_blijft_definitief()
    {
        var d = Dec(Met((CMap)RecordCodec.ToNode(RecordCodecTests.Kwartier()), 99, new CUInt(1)));
        Assert.Equal(DecodeStatus.Rejected, d.Status);
        Assert.Equal("schema", d.WireReason);
    }

    // ------------------------------------------------------------ must-ignore en extensies

    [Fact]
    public void Onbekende_sleutels_worden_genegeerd_ook_genest()
    {
        var q = Node(Kwartier(DHash));
        q = Met(q, 50, new CText("nieuw veld"));
        q = Met(q, 7, new CUInt(1));                        // v0-sleutel tijdbron: in v1 onbekend
        q = Pas(q, KanaalWaarde1, m => Met(m, 6, new CArray([new CUInt(1)])));   // gereserveerd (minuutdata)
        q = Pas(q, KanaalWaarde1, m => Met(m, 40, new CText("x")));
        q = Pas(q, [RecordCodecV1.K.Klok], m => Met(m, 9, CNull.Instance));
        Assert.Equal(DecodeStatus.Ok, Dec(q).Status);

        var d = Node(Beschrijving());
        d = Pas(d, KanaalBeschr3, m => Met(m, 40, new CText("x")));
        d = Pas(d, [RecordCodecV1.K.Apparaat], m => Met(m, 20, new CUInt(5)));
        d = Pas(d, [RecordCodecV1.K.Bronnen, 2], m => Met(m, 30, new CBytes([1, 2])));
        Assert.Equal(DecodeStatus.Ok, Dec(d).Status);
    }

    [Fact]
    public void Extensiesleutels_en_leveranciersmap_worden_genegeerd()
    {
        var vendor = new CMap([new(new CText("leverancier.veld"), new CArray([new CUInt(1), new CText("a")]))]);
        var q = Met(Met(Node(Kwartier(DHash)), 64, new CText("ext")), 1000, new CMap([]));
        q = Met(q, RecordCodecV1.VendorKey, vendor);
        q = Pas(q, KanaalWaarde1, m => Met(Met(m, 64, new CUInt(3)), RecordCodecV1.VendorKey, vendor));
        var d = Dec(q);
        Assert.Equal(DecodeStatus.Ok, d.Status);
        Assert.Equal("leverancier.veld", Assert.Single(d.V1!.Vendor!).Key);
    }

    [Fact]
    public void Leveranciersmap_met_uint_sleutels_is_ongeldig()
    {
        var q = Met(Node(Kwartier(DHash)), RecordCodecV1.VendorKey, new CMap([new(new CUInt(1), new CUInt(1))]));
        Assert.Equal(DecodeStatus.Invalid, Dec(q).Status);
        var nested = Pas(Node(Kwartier(DHash)), KanaalWaarde1, m => Met(m, RecordCodecV1.VendorKey, new CText("x")));
        Assert.Equal(DecodeStatus.Invalid, Dec(nested).Status);
    }

    [Fact]
    public void Kanaal_id_63_is_gewoon_een_kanaal()
    {
        var q = Pas(Node(Kwartier(DHash)), [RecordCodecV1.K.Kanalen], m => new CMap(m.Entries
            .Append(new(new CUInt(63), Get(m, 2))).ToList()));
        Assert.Equal(DecodeStatus.Ok, Dec(q).Status);
    }

    [Fact]
    public void Onbekende_waarden_in_open_lijsten_zijn_geldig()
    {
        var d = Pas(Node(Beschrijving()), KanaalBeschr3, m =>
            Met(Met(Met(Met(m, 1, new CText("temperatuur")), 2, new CText("diagonaal")), 3, new CText("dak")), 9, new CText("anders")));
        Assert.Equal(DecodeStatus.Ok, Dec(d).Status);
        var q = Pas(Node(Kwartier(DHash)), KanaalWaarde1, m => Met(m, 1, new CText("nieuwe-status-7")));
        Assert.Equal(DecodeStatus.Ok, Dec(q).Status);
    }

    // ------------------------------------------------------------ ongeldig (opslaan en bevestigen)

    [Fact]
    public void Typefout_op_bekende_sleutel_is_ongeldig_met_period_start()
    {
        var q = Pas(Node(Kwartier(DHash)), KanaalWaarde1, m => Met(m, 1, new CUInt(1)));
        var d = Dec(q);
        Assert.Equal(DecodeStatus.Invalid, d.Status);
        Assert.Equal("q", d.Kind);
        Assert.Equal(1798761600UL, d.PeriodStart);
        Assert.Equal(H2, d.Blocks["2"]);
        Assert.Contains("status", d.Detail);
    }

    [Theory]
    [InlineData("Status-Hoofdletters")]
    [InlineData("")]
    [InlineData("veel-te-lange-status-van-meer-dan-24")]
    public void Status_buiten_het_patroon_is_ongeldig(string status) =>
        Assert.Equal(DecodeStatus.Invalid, Dec(Pas(Node(Kwartier(DHash)), KanaalWaarde1, m => Met(m, 1, new CText(status)))).Status);

    [Fact]
    public void Float_achtige_waarden_bestaan_niet_breuk_heeft_noemer()
    {
        var d = Pas(Node(Beschrijving()), [RecordCodecV1.K.KanaalBeschrijvingen, 5], m => Met(m, 7, new CArray([new CUInt(1), new CUInt(0)])));
        Assert.Equal(DecodeStatus.Invalid, Dec(d).Status);
    }

    [Fact]
    public void Period_start_geen_kwartiergrens_is_ongeldig_zonder_period_start()
    {
        var d = Dec(Met(Node(Kwartier(DHash)), RecordCodecV1.K.PeriodStart, new CUInt(1798761601)));
        Assert.Equal(DecodeStatus.Invalid, d.Status);
        Assert.Null(d.PeriodStart);
    }

    [Theory]
    [InlineData(RecordCodecV1.K.Klok)]
    [InlineData(RecordCodecV1.K.Beschrijving)]
    [InlineData(RecordCodecV1.K.Kanalen)]
    [InlineData(RecordCodecV1.K.PeriodStart)]
    public void Ontbrekende_verplichte_sleutel_in_q_is_ongeldig(ulong k) =>
        Assert.Equal(DecodeStatus.Invalid, Dec(Zonder(Node(Kwartier(DHash)), k)).Status);

    [Theory]
    [InlineData(RecordCodecV1.K.Apparaat)]
    [InlineData(RecordCodecV1.K.Bronnen)]
    [InlineData(RecordCodecV1.K.KanaalBeschrijvingen)]
    public void Ontbrekende_verplichte_sleutel_in_d_is_ongeldig(ulong k) =>
        Assert.Equal(DecodeStatus.Invalid, Dec(Zonder(Node(Beschrijving()), k)).Status);

    [Fact]
    public void Kanaal_met_onbekende_bron_is_ongeldig() =>
        Assert.Equal(DecodeStatus.Invalid, Dec(Pas(Node(Beschrijving()), KanaalBeschr3, m => Met(m, 0, new CUInt(7)))).Status);

    [Fact]
    public void Grensmonster_met_vier_elementen_is_ongeldig()
    {
        var q = Pas(Node(Kwartier(DHash)), KanaalWaarde1, m => Met(m, 10,
            new CArray([new CArray([new CUInt(1), new CUInt(2), new CUInt(3), new CUInt(4)])])));
        Assert.Equal(DecodeStatus.Invalid, Dec(q).Status);
    }

    [Fact]
    public void Vorige_epoch_hash_alleen_bij_seq_1()
    {
        Assert.Equal(DecodeStatus.Ok, ObpDecoder.Decode(RecordCodecV1.Encode(Beschrijving() with { PrevEpochHash = H2 })).Status);
        Assert.Equal(DecodeStatus.Invalid, Dec(Met(Node(Kwartier(DHash)), RecordCodecV1.K.VorigeEpochHash, new CBytes(H2))).Status);
    }

    [Fact]
    public void Gat_regels_zoals_v0()
    {
        Assert.Equal(DecodeStatus.Invalid, Dec(Zonder(Node(SeqGat()), RecordCodecV1.K.GatEpoch)).Status);
        Assert.Equal(DecodeStatus.Invalid, Dec(Met(Node(TijdGat()), RecordCodecV1.K.GatEpoch, new CUInt(1))).Status);
        Assert.Equal(DecodeStatus.Invalid, Dec(Met(Node(SeqGat()), RecordCodecV1.K.GatVan, new CUInt(151))).Status);
        Assert.Equal(DecodeStatus.Invalid, Dec(Met(Node(SeqGat()), RecordCodecV1.K.GatSoort, new CText("anders"))).Status);
        Assert.Equal(DecodeStatus.Ok, Dec(Met(Node(SeqGat()), RecordCodecV1.K.GatReden, new CText("nieuwe-reden"))).Status);
    }

    // ------------------------------------------------------------ envelop en onbekend

    [Theory]
    [InlineData(RecordCodecV1.K.StreamEpoch, 0UL)]
    [InlineData(RecordCodecV1.K.Seq, 0UL)]
    [InlineData(RecordCodecV1.K.StreamEpoch, 4294967296UL)]
    public void Kapotte_envelop_is_definitief(ulong k, ulong v)
    {
        var d = Dec(Met(Node(Kwartier(DHash)), k, new CUInt(v)));
        Assert.Equal(DecodeStatus.Rejected, d.Status);
        Assert.Equal("schema", d.WireReason);
    }

    [Fact]
    public void Prev_hash_met_verkeerde_lengte_is_definitief()
    {
        Assert.Equal(DecodeStatus.Rejected, Dec(Met(Node(Kwartier(DHash)), RecordCodecV1.K.PrevHash, new CBytes([1]))).Status);
        Assert.Equal(DecodeStatus.Rejected, Dec(Met(Node(Beschrijving()), RecordCodecV1.K.PrevHash, new CBytes(H1))).Status);
    }

    [Theory]
    [InlineData("esp32:0123456789ab", true)]
    [InlineData("obp-0123456789ab", true)]
    [InlineData("victron:hq2207-abc.1_x", true)]
    [InlineData("ESP32:0123456789ab", false)]
    [InlineData("esp32:", false)]
    [InlineData(":abc", false)]
    [InlineData("abcdefghijklmnopq:x", false)]
    [InlineData("obp-0123456789AB", false)]
    [InlineData("meetkastje", false)]
    public void Device_id_patronen(string id, bool geldig)
    {
        Assert.Equal(geldig, RecordCodecV1.IsValidDeviceId(id));
        var d = Dec(Met(Node(Beschrijving()), RecordCodecV1.K.DeviceId, new CText(id)));
        Assert.Equal(geldig ? DecodeStatus.Ok : DecodeStatus.Rejected, d.Status);
    }

    [Fact]
    public void Hogere_versie_met_geldige_envelop_is_onbekend()
    {
        var n = Met(Met(Node(Kwartier(DHash)), 0, new CUInt(2)), 200, new CArray([new CText("wat-dan-ook")]));
        var d = Dec(Zonder(n, RecordCodecV1.K.Klok));
        Assert.Equal(DecodeStatus.Unknown, d.Status);
        Assert.Equal("onbekend", d.Kind);
        Assert.Equal((2UL, "q", Ep, 2UL), (d.Envelope!.Versie, d.Envelope.Soort, d.Envelope.Epoch, d.Envelope.Seq));
    }

    [Fact]
    public void Onbekende_soort_in_v1_is_onbekend()
    {
        var d = Dec(Met(Node(Kwartier(DHash)), RecordCodecV1.K.Soort, new CText("m")));
        Assert.Equal(DecodeStatus.Unknown, d.Status);
        Assert.Equal("m", d.Envelope!.Soort);
    }

    [Fact]
    public void Hogere_versie_zonder_envelop_is_definitief()
    {
        var d = Dec(Zonder(Met(Node(Kwartier(DHash)), 0, new CUInt(2)), RecordCodecV1.K.Seq));
        Assert.Equal(DecodeStatus.Rejected, d.Status);
        Assert.Equal("schema", d.WireReason);
    }

    [Fact]
    public void Hogere_versie_moet_de_cbor_regels_volgen()
    {
        // Versie 2 met een float (f9 3c00): de CBOR-regels zijn bevroren voor alle versies, dus definitief.
        var d = ObpDecoder.Decode(Convert.FromHexString("A3" + "0002" + "1863F93C00" + "18FF00"));
        Assert.Equal(DecodeStatus.Rejected, d.Status);
        Assert.Equal("schema", d.WireReason);
    }

    [Fact]
    public void Niet_canonieke_v1_is_definitief()
    {
        var hex = Convert.ToHexString(RecordCodecV1.Encode(Kwartier(DHash)));
        Assert.Equal("0001", hex[2..6]);   // map-header, dan sleutel 0 met waarde 1
        var d = ObpDecoder.Decode(Convert.FromHexString(hex[..2] + "001801" + hex[6..]));
        Assert.Equal(DecodeStatus.Rejected, d.Status);
        Assert.Equal("niet-canoniek", d.WireReason);
    }
}
