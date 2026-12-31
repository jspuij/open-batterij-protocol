using System.Text.RegularExpressions;
using Obp.Core.Cbor;

namespace Obp.Core.Records.V1;

/// <summary>
/// Inhoud van een v1-record is ongeldig (typefout, ontbrekende verplichte sleutel, waarde buiten bereik), terwijl de
/// envelop klopt. Het knooppunt slaat zo'n record op en bevestigt het (<c>opgeslagen-ongeldig</c>).
/// </summary>
public sealed class InvalidContentException(string detail) : Exception(detail);

/// <summary>
/// Codec voor contract v1. Sleutelnummers staan in <c>site/docs/protocol/records-v1.md</c>.
/// Regels: must-ignore voor onbekende sleutels in elke map met integer-sleutels; sleutels ≥ 64 zijn extensies
/// (genegeerd); sleutel 63 is een map met tekstsleutels voor vrije velden van leveranciers (gecontroleerd op type,
/// verder genegeerd). Envelopfouten zijn definitief (<see cref="CborRejectException"/>, <c>schema</c>);
/// inhoudsfouten geven <see cref="InvalidContentException"/>.
/// </summary>
public static partial class RecordCodecV1
{
    public const ulong Version = 1;

    /// <summary>Sleutel voor vrije velden (map met tekstsleutels), in elke structuur-map.</summary>
    public const ulong VendorKey = 63;

    /// <summary>Kleinste extensiesleutel (register in de repository). Een lezer negeert ze.</summary>
    public const ulong FirstExtensionKey = 64;

    /// <summary>Bovenste niveau van een v1-record.</summary>
    public static class K
    {
        public const ulong Versie = 0, Soort = 1, DeviceId = 2, StreamEpoch = 3, Seq = 4, PrevHash = 5;
        public const ulong PeriodStart = 6, VorigeEpochHash = 9, Kanalen = 10, Blokken = 13, Serienummers = 14;
        public const ulong GatSoort = 20, GatEpoch = 21, GatVan = 22, GatTot = 23, GatReden = 24;
        public const ulong Beschrijving = 25, Klok = 26;
        public const ulong Apparaat = 30, Bronnen = 31, KanaalBeschrijvingen = 32, Tijdstip = 33;
    }

    public static readonly IReadOnlySet<string> KnownKinds = new HashSet<string> { "d", "q", "gap" };

    public static readonly IReadOnlySet<string> KnownGapReasons =
        new HashSet<string> { "ring-vol", "herstart", "geen-tijd", "stroomuitval" };

    [GeneratedRegex("^[a-z0-9]{1,16}:[a-z0-9._-]{1,47}$")]
    private static partial Regex DeviceIdV1Pattern();

    [GeneratedRegex("^obp-[0-9a-f]{12}$")]
    private static partial Regex DeviceIdV0Pattern();

    [GeneratedRegex("^[a-z0-9-]{1,24}$")]
    private static partial Regex StatusPattern();

    /// <summary>device_id volgens v1: <c>^[a-z0-9]{1,16}:[a-z0-9._-]{1,47}$</c> of de v0-vorm <c>^obp-[0-9a-f]{12}$</c>.</summary>
    public static bool IsValidDeviceId(string id) => DeviceIdV1Pattern().IsMatch(id) || DeviceIdV0Pattern().IsMatch(id);

    /// <summary>Status volgens de open verzameling <c>^[a-z0-9-]{1,24}$</c>. Alleen <c>ok</c> is bruikbaar.</summary>
    public static bool IsValidStatus(string s) => StatusPattern().IsMatch(s);

    // ---------------------------------------------------------------- envelop

    /// <summary>
    /// Leest de bevroren envelop (sleutels 0–5) uit een record van versie ≥ 1. Overige sleutels worden niet bekeken.
    /// Gooit <see cref="CborRejectException"/> (<c>schema</c>) bij een kapotte envelop.
    /// </summary>
    public static Envelope ReadEnvelope(CborNode root)
    {
        if (root is not CMap map) throw Reject("record moet een map zijn");
        var f = new Dictionary<ulong, CborNode>();
        foreach (var (k, v) in map.Entries)
        {
            if (k is not CUInt key) throw Reject("recordsleutels moeten uint zijn");
            f[key.Value] = v;
        }

        CborNode Get(ulong k) => f.TryGetValue(k, out var v) ? v : throw Reject($"envelopsleutel {k} ontbreekt");
        var versie = Get(K.Versie) is CUInt vu ? vu.Value : throw Reject("versie moet uint zijn");
        var soort = Get(K.Soort) is CText st && st.Value.Length > 0 ? st.Value : throw Reject("soort moet niet-lege tekst zijn");
        var dev = Get(K.DeviceId) is CText dt ? dt.Value : throw Reject("device_id moet tekst zijn");
        if (!IsValidDeviceId(dev)) throw Reject("ongeldig device_id");
        var epoch = Get(K.StreamEpoch) is CUInt eu && eu.Value is >= 1 and <= uint.MaxValue
            ? (uint)eu.Value
            : throw Reject("stream_epoch moet een uint van 1 tot 2^32-1 zijn");
        var seq = Get(K.Seq) is CUInt su && su.Value >= 1 ? su.Value : throw Reject("seq moet een uint ≥ 1 zijn");
        var prev = Get(K.PrevHash) is CBytes pb ? pb.Value : throw Reject("prev_hash moet bytes zijn");
        if (seq == 1 ? prev.Length != 0 : prev.Length != 32) throw Reject("prev_hash heeft de verkeerde lengte");
        return new Envelope(versie, soort, dev, epoch, seq, prev);
    }

    private static CborRejectException Reject(string msg) => new(RejectReason.Schema, msg);

    // ---------------------------------------------------------------- lezen

    /// <summary>
    /// Leest de inhoud van een v1-record met een bekende soort. Gooit <see cref="InvalidContentException"/> bij een
    /// inhoudsfout. De envelop moet al met <see cref="ReadEnvelope"/> gelezen zijn.
    /// </summary>
    public static RecordV1 ParseBody(Envelope env, CborNode root)
    {
        var f = Struct(root, "record");
        byte[]? prevEpoch = null;
        if (f.TryGetValue(K.VorigeEpochHash, out var n9))
        {
            if (env.Seq != 1) throw Invalid("vorige_epoch_hash alleen bij seq 1");
            prevEpoch = Hash32(n9, "vorige_epoch_hash");
        }

        var rec = new RecordV1
        {
            DeviceId = env.DeviceId,
            Epoch = env.Epoch,
            Seq = env.Seq,
            PrevHash = env.PrevHash,
            PrevEpochHash = prevEpoch,
            Vendor = f.TryGetValue(VendorKey, out var vn) ? VendorMap(vn) : null,
        };

        return env.Soort switch
        {
            "d" => rec with { Description = ParseDescription(f) },
            "q" => rec with { Quarter = ParseQuarter(f) },
            "gap" => rec with { Gap = ParseGap(f) },
            _ => throw new ArgumentException($"soort {env.Soort} is niet bekend", nameof(env)),
        };
    }

    private static DeviceDescription ParseDescription(Dictionary<ulong, CborNode> f)
    {
        var a = Struct(Req(f, K.Apparaat, "apparaat"), "apparaat");
        var device = new DeviceInfo
        {
            Brand = NonEmpty(Req(a, 0, "merk"), "merk"),
            Model = NonEmpty(Req(a, 1, "model"), "model"),
            Hardware = Opt(a, 2, n => Text(n, "hardware")),
            Firmware = NonEmpty(Req(a, 3, "firmware"), "firmware"),
            Serial = Opt(a, 4, n => Text(n, "serie")),
        };

        var sources = IdMap(Req(f, K.Bronnen, "bronnen"), "bronnen", (n, id) =>
        {
            var b = Struct(n, $"bron {id}");
            return new SourceInfo
            {
                Type = NonEmpty(Req(b, 0, "type"), "type"),
                Serials = Opt(b, 1, ParseSerials) ?? [],
                MeterId = Opt(b, 2, x => Text(x, "meter_id")),
                Label = Opt(b, 3, x => Text(x, "label")),
            };
        });

        var channels = IdMap(Req(f, K.KanaalBeschrijvingen, "kanalen"), "kanalen", (n, id) =>
        {
            var c = Struct(n, $"kanaal {id}");
            var src = UInt(Req(c, 0, "bron"), "bron");
            if (!sources.ContainsKey(src)) throw Invalid($"kanaal {id} verwijst naar onbekende bron {src}");
            return new ChannelInfo
            {
                Source = src,
                Quantity = NonEmpty(Req(c, 1, "grootheid"), "grootheid"),
                Direction = Opt(c, 2, x => NonEmpty(x, "richting")),
                MeasuringPoint = Opt(c, 3, x => NonEmpty(x, "meetpunt")),
                Instance = Opt<ulong?>(c, 4, x => UInt(x, "instantie")) ?? 0,
                Unit = NonEmpty(Req(c, 5, "eenheid"), "eenheid"),
                Exponent = Opt<long?>(c, 6, x => Long(x, "exponent")) ?? 0,
                Factor = Opt(c, 7, ParseFraction),
                Resolution = Opt<ulong?>(c, 8, x => Positive(x, "resolutie")),
                Kind = NonEmpty(Req(c, 9, "soort"), "soort"),
                Reset = Opt(c, 10, x => NonEmpty(x, "reset")),
                Wrap = Opt<ulong?>(c, 11, x => Positive(x, "wrap")),
                IntervalMs = Opt<ulong?>(c, 12, x => UInt(x, "interval_ms")),
                DelayS = Opt<ulong?>(c, 13, x => UInt(x, "vertraging_s")),
                RefreshS = Opt<ulong?>(c, 14, x => UInt(x, "verversing_s")),
                TimeKind = Opt(c, 15, x => NonEmpty(x, "tijdsoort")),
                SourceClockUncertaintyS = Opt<ulong?>(c, 16, x => UInt(x, "bron_klok_onzeker_s")),
                Method = Opt(c, 17, x =>
                {
                    var m = Struct(x, "methode");
                    return new IntegrationMethod
                    {
                        Name = Opt(m, 0, y => NonEmpty(y, "methode.naam")),
                        GapMaxS = Opt<ulong?>(m, 1, y => UInt(y, "gap_max_s")),
                        DeadZoneW = Opt<ulong?>(m, 2, y => UInt(y, "dode_zone_w")),
                    };
                }),
                Label = Opt(c, 18, x => Text(x, "label")),
            };
        });

        return new DeviceDescription
        {
            Device = device,
            Sources = sources,
            Channels = channels,
            CreatedMs = Opt<ulong?>(f, K.Tijdstip, x => UInt(x, "tijdstip_ms")),
        };
    }

    private static IReadOnlyList<SerialEntry> ParseSerials(CborNode n) =>
        ReadList(n, "serienummers", x =>
        {
            var s = Struct(x, "serienummer");
            return new SerialEntry(NonEmpty(Req(s, 0, "rol"), "rol"), NonEmpty(Req(s, 1, "serie"), "serie"));
        });

    private static Fraction ParseFraction(CborNode n)
    {
        var a = Arr(n, "factor", 2);
        var den = UInt(a[1], "noemer");
        if (den == 0) throw Invalid("noemer mag niet 0 zijn");
        return new Fraction(Long(a[0], "teller"), den);
    }

    private static QuarterV1 ParseQuarter(Dictionary<ulong, CborNode> f)
    {
        var ps = UInt(Req(f, K.PeriodStart, "period_start"), "period_start");
        if (ps % 900 != 0) throw Invalid("period_start is geen kwartiergrens");
        var dHash = Hash32(Req(f, K.Beschrijving, "beschrijving"), "beschrijving");

        var channels = IdMap(Req(f, K.Kanalen, "kanalen"), "kanalen", (n, id) =>
        {
            var c = Struct(n, $"kanaal {id}");
            var end = Req(c, 0, "eind");
            var status = Text(Req(c, 1, "status"), "status");
            if (!IsValidStatus(status)) throw Invalid($"status '{status}' past niet in ^[a-z0-9-]{{1,24}}$");
            return new ChannelQuarter
            {
                End = end is CNull ? null : Long(end, "eind"),
                Status = status,
                Samples = UInt(Req(c, 2, "samples"), "samples"),
                Failed = Opt<ulong?>(c, 3, x => UInt(x, "mislukt")),
                Min = Opt<long?>(c, 4, x => Long(x, "min")),
                Max = Opt<long?>(c, 5, x => Long(x, "max")),
                BoundarySamples = Opt(c, 10, x => ReadList(x, "grensmonsters", s =>
                {
                    if (s is not CArray { Items.Count: 2 or 3 } a) throw Invalid("grensmonster moet een array van 2 of 3 zijn");
                    return new BoundarySample(UInt(a.Items[0], "t_ms"), Long(a.Items[1], "waarde"),
                        a.Items.Count == 3 ? Long(a.Items[2], "hoog") : null);
                })),
                Readings = Opt(c, 11, x => ReadList(x, "aflezingen", s =>
                {
                    var a = Arr(s, "aflezing", 2);
                    return new SourceReading(UInt(a[0], "t_ms"), Long(a[1], "waarde"));
                })),
            };
        });

        var blocks = Opt(f, K.Blokken, x => IdMap(x, "blokken", (b, _) => Hash32(b, "blokhash")))
                     ?? new Dictionary<ulong, byte[]>();
        var serials = Opt(f, K.Serienummers, x => IdMap(x, "serienummers", (s, _) => ParseSerials(s)));

        var k = Struct(Req(f, K.Klok, "klok"), "klok");
        var clock = new ClockInfo
        {
            TimeSource = NonEmpty(Req(k, 0, "tijdbron"), "tijdbron"),
            Measurements = Opt(k, 1, x => ReadList(x, "metingen", m =>
            {
                var s = Struct(m, "meting");
                return new ClockMeasurement(NonEmpty(Req(s, 0, "klok"), "klok"), UInt(Req(s, 1, "tijdstip_ms"), "tijdstip_ms"),
                    Long(Req(s, 2, "afwijking_ms"), "afwijking_ms"), UInt(Req(s, 3, "onzekerheid_ms"), "onzekerheid_ms"));
            })) ?? [],
            SntpSteps = Opt(k, 2, x => ReadList(x, "sntp_stappen", s =>
            {
                var a = Arr(s, "sntp-stap", 2);
                return new ClockStep(UInt(a[0], "tijdstip_ms"), Long(a[1], "stap_ms"));
            })) ?? [],
        };

        return new QuarterV1
        {
            PeriodStart = ps,
            DescriptionHash = dHash,
            Channels = channels,
            Blocks = blocks,
            Serials = serials,
            Clock = clock,
        };
    }

    private static GapV1 ParseGap(Dictionary<ulong, CborNode> f)
    {
        var kind = Text(Req(f, K.GatSoort, "gat_soort"), "gat_soort") switch
        {
            "seq" => GapKind.Seq,
            "tijd" => GapKind.Time,
            _ => throw Invalid("onbekende gat_soort"),
        };

        uint? gapEpoch = null;
        if (kind == GapKind.Seq)
        {
            var e = UInt(Req(f, K.GatEpoch, "gat_epoch"), "gat_epoch");
            if (e is 0 or > uint.MaxValue) throw Invalid("gat_epoch moet een uint van 1 tot 2^32-1 zijn");
            gapEpoch = (uint)e;
        }
        else if (f.ContainsKey(K.GatEpoch))
        {
            throw Invalid("gat_epoch alleen bij gat_soort seq");
        }

        var from = UInt(Req(f, K.GatVan, "gat_van"), "gat_van");
        var to = UInt(Req(f, K.GatTot, "gat_tot"), "gat_tot");
        if (from > to) throw Invalid("gat_van > gat_tot");
        var reason = Text(Req(f, K.GatReden, "gat_reden"), "gat_reden");
        if (!IsValidStatus(reason)) throw Invalid($"gat_reden '{reason}' past niet in ^[a-z0-9-]{{1,24}}$");
        return new GapV1(kind, gapEpoch, from, to, reason);
    }

    /// <summary>
    /// Best effort voor een ongeldig <c>q</c>-record: een geldige <c>period_start</c> (uint, veelvoud van 900), zodat
    /// de tijdcontroles van het knooppunt ook voor ongeldige kwartieren gelden. Anders null.
    /// </summary>
    public static ulong? TryPeriodStart(CborNode root) =>
        root is CMap m && m.Entries.FirstOrDefault(e => e.Key is CUInt { Value: K.PeriodStart }).Value is CUInt { Value: var ps }
        && ps % 900 == 0
            ? ps
            : null;

    /// <summary>Best effort voor een ongeldig <c>q</c>-record: de blokhashes als sleutel 13 zelf geldig is.</summary>
    public static IReadOnlyDictionary<ulong, byte[]>? TryBlocks(CborNode root)
    {
        if (root is not CMap m || m.Entries.FirstOrDefault(e => e.Key is CUInt { Value: K.Blokken }).Value is not { } n) return null;
        try
        {
            return IdMap(n, "blokken", (b, _) => Hash32(b, "blokhash"));
        }
        catch (InvalidContentException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- hulpfuncties lezen

    private static InvalidContentException Invalid(string msg) => new(msg);

    /// <summary>Structuur-map met uint-sleutels; sleutel 63 moet (als hij er is) een map met tekstsleutels zijn.</summary>
    private static Dictionary<ulong, CborNode> Struct(CborNode n, string naam)
    {
        if (n is not CMap m) throw Invalid($"{naam} moet een map zijn");
        var d = new Dictionary<ulong, CborNode>();
        foreach (var (k, v) in m.Entries)
        {
            if (k is not CUInt u) throw Invalid($"sleutels van {naam} moeten uint zijn");
            d[u.Value] = v;
        }

        if (d.TryGetValue(VendorKey, out var vendor)) VendorMap(vendor);
        return d;
    }

    private static Dictionary<string, CborNode> VendorMap(CborNode n)
    {
        if (n is not CMap m) throw Invalid("sleutel 63 (leverancier) moet een map zijn");
        var d = new Dictionary<string, CborNode>();
        foreach (var (k, v) in m.Entries)
        {
            d[k is CText t ? t.Value : throw Invalid("sleutel 63 (leverancier) moet tekstsleutels hebben")] = v;
        }

        return d;
    }

    /// <summary>Map id → waarde met uint-sleutels (kanaal- en bron-ids). Geen gereserveerde sleutels.</summary>
    private static Dictionary<ulong, T> IdMap<T>(CborNode n, string naam, Func<CborNode, ulong, T> f)
    {
        if (n is not CMap m) throw Invalid($"{naam} moet een map zijn");
        var d = new Dictionary<ulong, T>();
        foreach (var (k, v) in m.Entries)
        {
            var id = k is CUInt u ? u.Value : throw Invalid($"sleutels van {naam} moeten uint zijn");
            d[id] = f(v, id);
        }

        return d;
    }

    private static List<T> ReadList<T>(CborNode n, string naam, Func<CborNode, T> f) =>
        n is CArray a ? a.Items.Select(f).ToList() : throw Invalid($"{naam} moet een array zijn");

    private static CborNode Req(Dictionary<ulong, CborNode> f, ulong k, string naam) =>
        f.TryGetValue(k, out var v) ? v : throw Invalid($"{naam} (sleutel {k}) ontbreekt");

    private static T? Opt<T>(Dictionary<ulong, CborNode> f, ulong k, Func<CborNode, T> read) =>
        f.TryGetValue(k, out var v) ? read(v) : default;

    private static ulong UInt(CborNode n, string naam) => n is CUInt u ? u.Value : throw Invalid($"{naam} moet uint zijn");

    private static ulong Positive(CborNode n, string naam)
    {
        var v = UInt(n, naam);
        return v > 0 ? v : throw Invalid($"{naam} moet ≥ 1 zijn");
    }

    private static long Long(CborNode n, string naam) => n switch
    {
        CUInt u when u.Value <= long.MaxValue => (long)u.Value,
        CNInt i => i.Value,
        _ => throw Invalid($"{naam} moet een geheel getal (int64) zijn"),
    };

    private static string Text(CborNode n, string naam) => n is CText t ? t.Value : throw Invalid($"{naam} moet tekst zijn");

    private static string NonEmpty(CborNode n, string naam)
    {
        var s = Text(n, naam);
        return s.Length > 0 ? s : throw Invalid($"{naam} mag niet leeg zijn");
    }

    private static byte[] Hash32(CborNode n, string naam) =>
        n is CBytes { Value.Length: 32 } b ? b.Value : throw Invalid($"{naam} moet 32 bytes zijn");

    private static IReadOnlyList<CborNode> Arr(CborNode n, string naam, int len) =>
        n is CArray a && a.Items.Count == len ? a.Items : throw Invalid($"{naam} moet een array van {len} zijn");

    // ---------------------------------------------------------------- schrijven

    public static byte[] Encode(RecordV1 r) => CborTree.Write(ToNode(r));

    public static CborNode ToNode(RecordV1 r)
    {
        var m = new List<KeyValuePair<CborNode, CborNode>>();
        void Put(ulong k, CborNode v) => m.Add(new(new CUInt(k), v));

        Put(K.Versie, new CUInt(Version));
        Put(K.Soort, new CText(r.Soort));
        Put(K.DeviceId, new CText(r.DeviceId));
        Put(K.StreamEpoch, new CUInt(r.Epoch));
        Put(K.Seq, new CUInt(r.Seq));
        Put(K.PrevHash, new CBytes(r.PrevHash));
        if (r.PrevEpochHash is { } peh) Put(K.VorigeEpochHash, new CBytes(peh));
        if (r.Vendor is { } vendor) Put(VendorKey, TMap(vendor, v => v));

        if (r.Description is { } d)
        {
            Put(K.Apparaat, UMap(
                (0, T(d.Device.Brand)), (1, T(d.Device.Model)), (2, OptT(d.Device.Hardware)), (3, T(d.Device.Firmware)),
                (4, OptT(d.Device.Serial))));
            Put(K.Bronnen, IdMapNode(d.Sources, s => UMap(
                (0, T(s.Type)), (1, s.Serials.Count > 0 ? SerialsNode(s.Serials) : null), (2, OptT(s.MeterId)), (3, OptT(s.Label)))));
            Put(K.KanaalBeschrijvingen, IdMapNode(d.Channels, c => UMap(
                (0, new CUInt(c.Source)), (1, T(c.Quantity)), (2, OptT(c.Direction)), (3, OptT(c.MeasuringPoint)),
                (4, c.Instance != 0 ? new CUInt(c.Instance) : null), (5, T(c.Unit)), (6, c.Exponent != 0 ? Int(c.Exponent) : null),
                (7, c.Factor is { } fr ? new CArray([Int(fr.Numerator), new CUInt(fr.Denominator)]) : null),
                (8, OptU(c.Resolution)), (9, T(c.Kind)), (10, OptT(c.Reset)), (11, OptU(c.Wrap)), (12, OptU(c.IntervalMs)),
                (13, OptU(c.DelayS)), (14, OptU(c.RefreshS)), (15, OptT(c.TimeKind)), (16, OptU(c.SourceClockUncertaintyS)),
                (17, c.Method is { } me ? UMap((0, OptT(me.Name)), (1, OptU(me.GapMaxS)), (2, OptU(me.DeadZoneW))) : null),
                (18, OptT(c.Label)))));
            if (d.CreatedMs is { } t) Put(K.Tijdstip, new CUInt(t));
        }

        if (r.Quarter is { } q)
        {
            Put(K.PeriodStart, new CUInt(q.PeriodStart));
            Put(K.Kanalen, IdMapNode(q.Channels, c => UMap(
                (0, c.End is { } e ? Int(e) : CNull.Instance), (1, T(c.Status)), (2, new CUInt(c.Samples)), (3, OptU(c.Failed)),
                (4, c.Min is { } mn ? Int(mn) : null), (5, c.Max is { } mx ? Int(mx) : null),
                (10, c.BoundarySamples is { } bs
                    ? new CArray(bs.Select(s => (CborNode)new CArray(s.High is { } h
                        ? [new CUInt(s.TimeMs), Int(s.Value), Int(h)]
                        : [new CUInt(s.TimeMs), Int(s.Value)])).ToList())
                    : null),
                (11, c.Readings is { } rd
                    ? new CArray(rd.Select(s => (CborNode)new CArray([new CUInt(s.TimeMs), Int(s.Value)])).ToList())
                    : null))));
            Put(K.Blokken, IdMapNode(q.Blocks, b => new CBytes(b)));
            if (q.Serials is { } se) Put(K.Serienummers, IdMapNode(se, SerialsNode));
            Put(K.Beschrijving, new CBytes(q.DescriptionHash));
            Put(K.Klok, UMap(
                (0, T(q.Clock.TimeSource)),
                (1, q.Clock.Measurements.Count > 0
                    ? new CArray(q.Clock.Measurements.Select(x => (CborNode)UMap(
                        (0, T(x.Clock)), (1, new CUInt(x.TimeMs)), (2, Int(x.OffsetMs)), (3, new CUInt(x.UncertaintyMs)))).ToList())
                    : null),
                (2, q.Clock.SntpSteps.Count > 0
                    ? new CArray(q.Clock.SntpSteps.Select(x => (CborNode)new CArray([new CUInt(x.TimeMs), Int(x.StepMs)])).ToList())
                    : null)));
        }

        if (r.Gap is { } g)
        {
            Put(K.GatSoort, T(g.Kind == GapKind.Seq ? "seq" : "tijd"));
            if (g.GapEpoch is { } ge) Put(K.GatEpoch, new CUInt(ge));
            Put(K.GatVan, new CUInt(g.From));
            Put(K.GatTot, new CUInt(g.To));
            Put(K.GatReden, T(g.Reason));
        }

        return new CMap(m);
    }

    private static CborNode SerialsNode(IReadOnlyList<SerialEntry> s) =>
        new CArray(s.Select(x => (CborNode)UMap((0, T(x.Role)), (1, T(x.Serial)))).ToList());

    private static CText T(string s) => new(s);

    private static CborNode? OptT(string? s) => s is null ? null : new CText(s);

    private static CborNode? OptU(ulong? v) => v is { } x ? new CUInt(x) : null;

    private static CborNode Int(long v) => v >= 0 ? new CUInt((ulong)v) : new CNInt(v);

    private static CMap UMap(params (ulong k, CborNode? v)[] e) =>
        new(e.Where(x => x.v is not null).Select(x => new KeyValuePair<CborNode, CborNode>(new CUInt(x.k), x.v!)).ToList());

    private static CMap IdMapNode<T>(IReadOnlyDictionary<ulong, T> d, Func<T, CborNode> f) =>
        new(d.Select(kv => new KeyValuePair<CborNode, CborNode>(new CUInt(kv.Key), f(kv.Value))).ToList());

    private static CMap TMap<T>(IReadOnlyDictionary<string, T> d, Func<T, CborNode> f) =>
        new(d.Select(kv => new KeyValuePair<CborNode, CborNode>(new CText(kv.Key), f(kv.Value))).ToList());
}
