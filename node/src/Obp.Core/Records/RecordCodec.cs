using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Obp.Core.Cbor;

namespace Obp.Core.Records;

/// <summary>Zet records om tussen het model en CBOR, en controleert het schema van contract v0.</summary>
public static partial class RecordCodec
{
    public static readonly IReadOnlySet<string> ChannelStatuses =
        new HashSet<string> { "ok", "geen-data", "deels", "reset", "token-verlopen", "fout" };

    public static readonly IReadOnlySet<string> GapReasons =
        new HashSet<string> { "ring-vol", "herstart", "geen-tijd", "stroomuitval" };

    private static readonly ulong[] QuarterRequired = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 13, 14];
    private static readonly ulong[] QuarterAllowed = [.. QuarterRequired, 9, 11, 15, 16, 17, 18, 19];
    private static readonly ulong[] GapRequired = [0, 1, 2, 3, 4, 5, 7, 8, 20, 22, 23, 24];
    private static readonly ulong[] GapAllowed = [.. GapRequired, 9, 21];

    [GeneratedRegex("^obp-[0-9a-f]{12}$")]
    private static partial Regex DeviceIdPattern();

    /// <summary>Voldoet <paramref name="id"/> aan het device_id-patroon <c>^obp-[0-9a-f]{12}$</c>?</summary>
    public static bool IsValidDeviceId(string id) => DeviceIdPattern().IsMatch(id);

    public static byte[] Encode(ObpRecord r) => CborTree.Write(ToNode(r));

    public static CborNode ToNode(ObpRecord r)
    {
        var m = new List<KeyValuePair<CborNode, CborNode>>();
        void Put(ulong k, CborNode v) => m.Add(new(new CUInt(k), v));

        Put(0, new CUInt(r.Version));
        Put(1, new CText(r.Kind == RecordKind.Quarter ? "q" : "gap"));
        Put(2, new CText(r.DeviceId));
        Put(3, new CUInt(r.Epoch));
        Put(4, new CUInt(r.Seq));
        Put(5, new CBytes(r.PrevHash));
        if (r.PeriodStart is { } ps) Put(6, new CUInt(ps));
        Put(7, new CText(r.TimeSource));
        Put(8, new CText(r.Firmware));
        if (r.PrevEpochHash is { } peh) Put(9, new CBytes(peh));
        if (r.Channels is { } ch)
        {
            Put(10, TextMap(ch, c => new CArray([Int(c.EndWh), new CText(c.Status), new CUInt(c.Samples)])));
        }

        if (r.Minutes is { } mi)
        {
            Put(11, TextMap(mi, a => a is null ? CNull.Instance : new CArray(a.Select(Int).ToList())));
        }

        if (r.Envoy is { } en)
        {
            Put(12, new CArray(en.Select(e => (CborNode)new CArray([Int(e.ReadMs), Int(e.WhLifetime)])).ToList()));
        }

        if (r.Blocks is { } bl) Put(13, TextMap(bl, b => new CBytes(b)));
        if (r.Serials is { } se) Put(14, TextMap(se, s => new CText(s)));
        if (r.Reserved is { } res)
        {
            foreach (var (k, v) in res) Put(k, v);
        }

        if (r.GapKind is { } gk) Put(20, new CText(gk == GapKind.Seq ? "seq" : "tijd"));
        if (r.GapEpoch is { } ge) Put(21, new CUInt(ge));
        if (r.GapFrom is { } gf) Put(22, new CUInt(gf));
        if (r.GapTo is { } gt) Put(23, new CUInt(gt));
        if (r.GapReason is { } gr) Put(24, new CText(gr));
        return new CMap(m);
    }

    private static CborNode Int(long v) => v >= 0 ? new CUInt((ulong)v) : new CNInt(v);

    private static CMap TextMap<T>(IReadOnlyDictionary<string, T> d, Func<T, CborNode> f) =>
        new(d.Select(kv => new KeyValuePair<CborNode, CborNode>(new CText(kv.Key), f(kv.Value))).ToList());

    /// <summary>
    /// Controleert het schema en bouwt het model. Gooit <see cref="CborRejectException"/> met reden Schema, of
    /// VersieOnbekend als sleutel 0 niet 0 is.
    /// </summary>
    public static ObpRecord Parse(CborNode root)
    {
        if (root is not CMap map) throw Fail("record moet een map zijn");

        var f = new Dictionary<ulong, CborNode>();
        foreach (var (k, v) in map.Entries)
        {
            if (k is not CUInt key) throw Fail("recordsleutels moeten uint zijn");
            f[key.Value] = v;
        }

        var versie = UInt(Req(f, 0), "versie");
        if (versie != 0) throw new CborRejectException(RejectReason.VersieOnbekend, $"recordversie {versie} is onbekend");
        var kindText = Text(Req(f, 1), "soort");
        var kind = kindText switch
        {
            "q" => RecordKind.Quarter,
            "gap" => RecordKind.Gap,
            _ => throw Fail("onbekende soort"),
        };

        var (required, allowed) = kind == RecordKind.Quarter ? (QuarterRequired, QuarterAllowed) : (GapRequired, GapAllowed);
        foreach (var k in required)
        {
            if (!f.ContainsKey(k)) throw Fail($"sleutel {k} ontbreekt");
        }

        foreach (var k in f.Keys)
        {
            if (!allowed.Contains(k)) throw Fail($"sleutel {k} niet toegestaan bij soort {kindText}");
        }

        var deviceId = Text(f[2], "device_id");
        if (!DeviceIdPattern().IsMatch(deviceId)) throw Fail("ongeldig device_id");
        var epoch = UInt32(f[3], "stream_epoch");
        if (epoch == 0) throw Fail("stream_epoch mag niet 0 zijn");
        var seq = UInt(f[4], "seq");
        if (seq == 0) throw Fail("seq moet ≥ 1 zijn");
        var prev = Bytes(f[5], "prev_hash");
        if (seq == 1 ? prev.Length != 0 : prev.Length != 32) throw Fail("prev_hash heeft de verkeerde lengte");
        var timeSource = Text(f[7], "tijdbron");
        if (timeSource is not ("ntp" or "p1")) throw Fail("onbekende tijdbron");
        var firmware = Text(f[8], "firmware");
        if (firmware.Length == 0) throw Fail("firmware is leeg");

        byte[]? prevEpochHash = null;
        if (f.TryGetValue(9, out var n9))
        {
            if (seq != 1) throw Fail("vorige_epoch_hash alleen bij seq 1");
            prevEpochHash = Hash32(n9, "vorige_epoch_hash");
        }

        var rec = new ObpRecord
        {
            Kind = kind,
            DeviceId = deviceId,
            Epoch = epoch,
            Seq = seq,
            PrevHash = prev,
            TimeSource = timeSource,
            Firmware = firmware,
            PrevEpochHash = prevEpochHash,
        };

        return kind == RecordKind.Quarter ? ParseQuarter(rec, f) : ParseGap(rec, f);
    }

    private static ObpRecord ParseQuarter(ObpRecord rec, Dictionary<ulong, CborNode> f)
    {
        var periodStart = UInt(f[6], "period_start");
        if (periodStart % 900 != 0) throw Fail("period_start is geen kwartiergrens");

        var channels = ReadTextMap(f[10], "kanalen", v =>
        {
            var a = Arr(v, "kanaal", 3);
            var status = Text(a[1], "kanaalstatus");
            if (!ChannelStatuses.Contains(status)) throw Fail($"onbekende kanaalstatus '{status}'");
            return new ChannelValue(Long(a[0], "eindstand_wh"), status, UInt(a[2], "samples"));
        });

        IReadOnlyDictionary<string, long[]?>? minutes = null;
        if (f.TryGetValue(11, out var n11))
        {
            minutes = ReadTextMap<long[]?>(n11, "minuten", v =>
                v is CNull ? null : Arr(v, "minuten", 15).Select(x => Long(x, "minuut")).ToArray());
        }

        var envoy = ((f[12] as CArray) ?? throw Fail("envoy moet een array zijn")).Items
            .Select(i =>
            {
                var a = Arr(i, "envoy-aflezing", 2);
                return new EnvoyReading(Long(a[0], "leestijd_ms"), Long(a[1], "wh_lifetime"));
            })
            .ToList();

        var blocks = ReadTextMap(f[13], "blokken", v => Hash32(v, "blokhash"));
        var serials = ReadTextMap(f[14], "serienummers", v => Text(v, "serienummer"));

        Dictionary<ulong, CborNode>? reserved = null;
        foreach (var k in new ulong[] { 15, 16, 17, 18, 19 })
        {
            if (f.TryGetValue(k, out var v))
            {
                ValidateReserved(k, v);
                (reserved ??= [])[k] = v;
            }
        }

        return rec with
        {
            PeriodStart = periodStart,
            Channels = channels,
            Minutes = minutes,
            Envoy = envoy,
            Blocks = blocks,
            Serials = serials,
            Reserved = reserved,
        };
    }

    private static void ValidateReserved(ulong key, CborNode v)
    {
        switch (key)
        {
            case 15 or 16:
                Text(v, $"sleutel {key}");
                break;
            case 17:
                Long(v, "p1_klokafwijking_ms");
                break;
            case 18:
                ReadTextMap(v, "minuutstatus", x => Arr(x, "minuutstatus", 15).Select(y => UInt(y, "status")).ToArray());
                break;
            case 19:
                ReadTextMap(v, "minuut_max_w", x => Arr(x, "minuut_max_w", 15).Select(y => Long(y, "max_w")).ToArray());
                break;
        }
    }

    private static ObpRecord ParseGap(ObpRecord rec, Dictionary<ulong, CborNode> f)
    {
        var gapKind = Text(f[20], "gat_soort") switch
        {
            "seq" => GapKind.Seq,
            "tijd" => GapKind.Time,
            _ => throw Fail("onbekende gat_soort"),
        };

        uint? gapEpoch = null;
        if (gapKind == GapKind.Seq)
        {
            gapEpoch = UInt32(f.TryGetValue(21, out var n21) ? n21 : throw Fail("gat_epoch ontbreekt"), "gat_epoch");
            if (gapEpoch == 0) throw Fail("gat_epoch mag niet 0 zijn");
        }
        else if (f.ContainsKey(21))
        {
            throw Fail("gat_epoch alleen bij gat_soort seq");
        }

        var from = UInt(f[22], "gat_van");
        var to = UInt(f[23], "gat_tot");
        if (from > to) throw Fail("gat_van > gat_tot");
        var reason = Text(f[24], "gat_reden");
        if (!GapReasons.Contains(reason)) throw Fail("onbekende gat_reden");

        return rec with { GapKind = gapKind, GapEpoch = gapEpoch, GapFrom = from, GapTo = to, GapReason = reason };
    }

    private static CborRejectException Fail(string msg) => new(RejectReason.Schema, msg);

    private static CborNode Req(Dictionary<ulong, CborNode> f, ulong k) =>
        f.TryGetValue(k, out var v) ? v : throw Fail($"sleutel {k} ontbreekt");

    private static ulong UInt(CborNode n, string naam) => n is CUInt u ? u.Value : throw Fail($"{naam} moet uint zijn");

    private static uint UInt32(CborNode n, string naam)
    {
        var v = UInt(n, naam);
        return v <= uint.MaxValue ? (uint)v : throw Fail($"{naam} past niet in 32 bits");
    }

    private static long Long(CborNode n, string naam) => n switch
    {
        CUInt u when u.Value <= long.MaxValue => (long)u.Value,
        CNInt i => i.Value,
        _ => throw Fail($"{naam} moet een geheel getal (int64) zijn"),
    };

    private static string Text(CborNode n, string naam) => n is CText t ? t.Value : throw Fail($"{naam} moet tekst zijn");

    private static byte[] Bytes(CborNode n, string naam) => n is CBytes b ? b.Value : throw Fail($"{naam} moet bytes zijn");

    private static byte[] Hash32(CborNode n, string naam)
    {
        var b = Bytes(n, naam);
        return b.Length == 32 ? b : throw Fail($"{naam} moet 32 bytes zijn");
    }

    private static IReadOnlyList<CborNode> Arr(CborNode n, string naam, int len) =>
        n is CArray a && a.Items.Count == len ? a.Items : throw Fail($"{naam} moet een array van {len} zijn");

    private static Dictionary<string, T> ReadTextMap<T>(CborNode n, string naam, Func<CborNode, T> f)
    {
        if (n is not CMap m) throw Fail($"{naam} moet een map zijn");
        var d = new Dictionary<string, T>();
        foreach (var (k, v) in m.Entries)
        {
            d[Text(k, $"sleutel in {naam}")] = f(v);
        }

        return d;
    }
}

public sealed record DecodeResult(ObpRecord? Record, byte[] Hash, RejectReason? Reason, string? Detail)
{
    public bool Ok => Record is not null;

    public string? WireReason => Reason?.Wire();

    /// <summary>
    /// Tijdelijke weigering: het record is misschien geldig voor een nieuwere versie van het knooppunt.
    /// Het knooppunt bewaart het niet; het apparaat houdt het vast en biedt het later opnieuw aan.
    /// </summary>
    public bool Temporary => Reason == RejectReason.VersieOnbekend;
}

/// <summary>
/// Decoder voor contract v0. Het knooppunt gebruikt <see cref="ObpDecoder"/>, dat versie 0 hierheen doorstuurt; dit
/// gedrag (inclusief de tijdelijke weigering <c>versie-onbekend</c> voor andere versies) blijft ongewijzigd.
/// </summary>
public static class RecordDecoder
{
    /// <summary>Decodeert en valideert één record. De hash is altijd SHA-256 over de invoerbytes.</summary>
    public static DecodeResult Decode(ReadOnlyMemory<byte> bytes)
    {
        var hash = SHA256.HashData(bytes.Span);

        // Eerst de versie, vóór de strenge controle: een nieuwere versie mag CBOR of sleutels gebruiken die
        // versie 0 verbiedt, en mag dan niet definitief geweigerd worden (anders gooit het apparaat het weg).
        if (PeekVersion(bytes) is { } v and not 0)
        {
            return new DecodeResult(null, hash, RejectReason.VersieOnbekend, $"recordversie {v} is onbekend");
        }

        try
        {
            return new DecodeResult(RecordCodec.Parse(CborTree.Read(bytes)), hash, null, null);
        }
        catch (CborRejectException e)
        {
            return new DecodeResult(null, hash, e.Reason, e.Message);
        }
    }

    /// <summary>
    /// De recordversie als de bytes beginnen met een map waarvan het eerste paar <c>0: uint</c> is (in canonieke CBOR
    /// staat sleutel 0 altijd vooraan); anders null. Leest soepel en kijkt niet verder dan dat ene paar.
    /// </summary>
    internal static ulong? PeekVersion(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            var r = new CborReader(bytes, CborConformanceMode.Lax);
            if (r.PeekState() != CborReaderState.StartMap) return null;
            r.ReadStartMap();
            if (r.PeekState() != CborReaderState.UnsignedInteger || r.ReadUInt64() != 0) return null;
            return r.PeekState() == CborReaderState.UnsignedInteger ? r.ReadUInt64() : null;
        }
        catch (Exception e) when (e is CborContentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }
}
