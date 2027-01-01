using System.Text.Json.Nodes;
using Obp.Core.Cbor;

namespace Obp.Core.Stempels;

/// <summary>
/// Waar een bewijs over gaat (ontwerp tijdstempels §9.1, sleutel 1): een record of een versie. In CBOR een map met
/// tekstsleutels (<c>soort</c>, <c>device_id</c>, …), zoals in het ontwerp beschreven.
/// </summary>
public sealed record BewijsOnderwerp
{
    public const string Record = "record", Versie = "versie";

    public required string Soort { get; init; }
    public required byte[] Hash { get; init; }

    // record
    public string? DeviceId { get; init; }
    public uint Epoch { get; init; }
    public ulong Seq { get; init; }

    // versie (DeviceId alleen bij de impliciete beschrijving)
    public string? InstallatieId { get; init; }
    public string? Versiesoort { get; init; }
    public ulong VersieNummer { get; init; }
    public ulong GeldigVanaf { get; init; }

    /// <summary>Korte sleutel voor meldingen en uitkomsten.</summary>
    public string Sleutel => Soort == Record ? $"record {DeviceId}/{Epoch}/{Seq}" : $"{Versiesoort} {InstallatieId}/{VersieNummer}";

    public static BewijsOnderwerp VanRecord(string deviceId, uint epoch, ulong seq, byte[] hash) =>
        new() { Soort = Record, DeviceId = deviceId, Epoch = epoch, Seq = seq, Hash = hash };

    public static BewijsOnderwerp VanVersie(VersieBlad v) => new()
    {
        Soort = Versie, InstallatieId = v.InstallatieId, Versiesoort = v.Versiesoort, VersieNummer = v.Versie, Hash = v.Hash,
        GeldigVanaf = v.GeldigVanaf, DeviceId = v.DeviceId,
    };

    internal CborNode Cbor()
    {
        var e = new List<(string, CborNode)> { ("soort", new CText(Soort)), ("hash", new CBytes(Hash)) };
        if (Soort == Record)
        {
            e.Add(("device_id", new CText(DeviceId!)));
            e.Add(("epoch", new CUInt(Epoch)));
            e.Add(("seq", new CUInt(Seq)));
        }
        else
        {
            e.Add(("installatie_id", new CText(InstallatieId!)));
            e.Add(("versiesoort", new CText(Versiesoort!)));
            e.Add(("versie", new CUInt(VersieNummer)));
            e.Add(("geldig_vanaf", new CUInt(GeldigVanaf)));
            if (DeviceId is not null) e.Add(("device_id", new CText(DeviceId)));
        }

        return new CMap(e.Select(x => new KeyValuePair<CborNode, CborNode>(new CText(x.Item1), x.Item2)).ToList());
    }

    internal static BewijsOnderwerp UitCbor(CborNode n)
    {
        var m = BewijsCodec.TekstMap(n, "onderwerp");
        var soort = BewijsCodec.Tekst(m, "soort");
        var hash = BewijsCodec.Bytes(m, "hash", 32);
        return soort switch
        {
            Record => new BewijsOnderwerp
            {
                Soort = Record, Hash = hash, DeviceId = BewijsCodec.Tekst(m, "device_id"),
                Epoch = BewijsCodec.U(m, "epoch") is var e && e <= uint.MaxValue ? (uint)e : throw new StempelFormaatException("bewijs: epoch te groot"),
                Seq = BewijsCodec.U(m, "seq"),
            },
            Versie => new BewijsOnderwerp
            {
                Soort = Versie, Hash = hash, InstallatieId = BewijsCodec.Tekst(m, "installatie_id"), Versiesoort = BewijsCodec.Tekst(m, "versiesoort"),
                VersieNummer = BewijsCodec.U(m, "versie"), GeldigVanaf = BewijsCodec.U(m, "geldig_vanaf"),
                DeviceId = m.ContainsKey("device_id") ? BewijsCodec.Tekst(m, "device_id") : null,
            },
            _ => throw new StempelFormaatException($"bewijs: onbekende onderwerpsoort '{soort}'"),
        };
    }
}

/// <summary>Een blad met zijn pad naar de wortel (kop en vorige, §9.1 sleutel 6).</summary>
public sealed record BladMetPad(byte[] Blad, InclusieBewijs Pad);

/// <summary>Een token in een bewijs: dienst, URL, het token zonder certificaten en het moment van ontvangst (Unix-ms).</summary>
public sealed record BewijsToken(string Dienst, string Url, byte[] Token, long Ontvangen);

/// <summary>
/// Eén stempel in een bewijs (§9.1, sleutel 2): de recordbytes van <c>seq + 1 … top</c>, het blad, de eigen deelboom,
/// de paden, kop en vorige met hun paden, de stempelgegevens en de tokens.
/// </summary>
public sealed record StempelBewijs(
    IReadOnlyList<byte[]> Keten,
    byte[] Blad,
    string Deelsleutel,
    IReadOnlyList<byte[]> Deelbladen,
    InclusieBewijs PadDeel,
    InclusieBewijs PadBoven,
    BladMetPad Kop,
    BladMetPad? Vorige,
    long Volgnummer,
    long Kwartier,
    byte[] Wortel,
    IReadOnlyList<BewijsToken> Tokens);

/// <summary>
/// Een bewijs (ontwerp tijdstempels §9.1): één deterministische CBOR-map met uint-sleutels, ook als JSON (bytes hex,
/// tokens base64). Sleutel 4 (daghaak) wordt nog niet gemaakt.
/// </summary>
public sealed record Bewijs(BewijsOnderwerp Onderwerp, IReadOnlyList<StempelBewijs> Stempels, IReadOnlyList<byte[]> Certificaten, IReadOnlyList<byte[]> Crls)
{
    public byte[] Encode() => CborTree.Write(BewijsCodec.Cbor(this));

    public static Bewijs Decode(ReadOnlyMemory<byte> bytes) => BewijsCodec.Lees(bytes);

    public JsonObject NaarJson() => BewijsCodec.Json(this);

    public static Bewijs UitJson(JsonNode json) => BewijsCodec.UitJson(json);

    /// <summary>Leest CBOR of (als het eerste teken <c>{</c> is) JSON.</summary>
    public static Bewijs Lees(byte[] bytes)
    {
        var i = 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or 0xEF or 0xBB or 0xBF) i++;
        return i < bytes.Length && bytes[i] == (byte)'{' ? UitJson(JsonNode.Parse(bytes)!) : Decode(bytes);
    }
}

internal static class BewijsCodec
{
    private static KeyValuePair<CborNode, CborNode> E(ulong k, CborNode v) => new(new CUInt(k), v);

    private static CborNode Pad(InclusieBewijs p) =>
        new CMap([E(0, new CUInt((ulong)p.LeafIndex)), E(1, new CUInt((ulong)p.TreeSize)), E(2, new CArray(p.Pad.Select(h => (CborNode)new CBytes(h)).ToList()))]);

    private static CborNode PadBlad(BladMetPad b) => new CMap([E(0, new CBytes(b.Blad)), E(1, Pad(b.Pad))]);

    private static CArray Lijst(IEnumerable<byte[]> l) => new(l.Select(x => (CborNode)new CBytes(x)).ToList());

    public static CborNode Cbor(Bewijs b)
    {
        var stempels = b.Stempels.Select(s =>
        {
            var kv = new List<KeyValuePair<CborNode, CborNode>> { E(0, PadBlad(s.Kop)) };
            if (s.Vorige is not null) kv.Add(E(1, PadBlad(s.Vorige)));
            return (CborNode)new CMap(
            [
                E(1, Lijst(s.Keten)),
                E(2, new CBytes(s.Blad)),
                E(3, new CMap([E(0, new CText(s.Deelsleutel)), E(1, Lijst(s.Deelbladen))])),
                E(4, Pad(s.PadDeel)),
                E(5, Pad(s.PadBoven)),
                E(6, new CMap(kv)),
                E(7, new CMap([E(0, new CUInt((ulong)s.Volgnummer)), E(1, new CUInt((ulong)s.Kwartier)), E(2, new CBytes(s.Wortel))])),
                E(8, new CArray(s.Tokens.Select(t => (CborNode)new CMap(
                [
                    E(0, new CText(t.Dienst)), E(1, new CText(t.Url)), E(2, new CBytes(t.Token)), E(3, new CUInt((ulong)t.Ontvangen)),
                ])).ToList())),
            ]);
        }).ToList();
        return new CMap(
        [
            E(0, new CText(StempelConstanten.BewijsFormaat)),
            E(1, b.Onderwerp.Cbor()),
            E(2, new CArray(stempels)),
            E(3, new CMap([E(0, Lijst(b.Certificaten)), E(1, Lijst(b.Crls))])),
        ]);
    }

    public static Bewijs Lees(ReadOnlyMemory<byte> bytes)
    {
        CborNode root;
        try
        {
            root = CborTree.Read(bytes);
        }
        catch (CborRejectException e)
        {
            throw new StempelFormaatException($"bewijs: {e.Message}");
        }

        var m = UintMap(root, "bewijs");
        if (Tekst(m, 0) != StempelConstanten.BewijsFormaat) throw new StempelFormaatException("bewijs: onbekend formaat");
        var onderwerp = BewijsOnderwerp.UitCbor(m.GetValueOrDefault(1ul) ?? throw new StempelFormaatException("bewijs zonder onderwerp"));
        var stempels = LijstVan(m, 2).Select(n =>
        {
            var s = UintMap(n, "stempelbewijs");
            var deel = UintMap(s.GetValueOrDefault(3ul), "deel");
            var kv = UintMap(s.GetValueOrDefault(6ul), "kop/vorige");
            var st = UintMap(s.GetValueOrDefault(7ul), "stempel");
            return new StempelBewijs(
                BytesLijst(s, 1, null), Bytes(s, 2, null), Tekst(deel, 0), BytesLijst(deel, 1, null), PadUit(s.GetValueOrDefault(4ul)),
                PadUit(s.GetValueOrDefault(5ul)), PadBladUit(kv.GetValueOrDefault(0ul)), kv.ContainsKey(1) ? PadBladUit(kv[1]) : null,
                (long)U(st, 0), (long)U(st, 1), Bytes(st, 2, 32),
                LijstVan(s, 8).Select(t =>
                {
                    var tm = UintMap(t, "token");
                    return new BewijsToken(Tekst(tm, 0), Tekst(tm, 1), Bytes(tm, 2, null), (long)U(tm, 3));
                }).ToList());
        }).ToList();
        var val = UintMap(m.GetValueOrDefault(3ul), "validatie");
        var b = new Bewijs(onderwerp, stempels, BytesLijst(val, 0, null), BytesLijst(val, 1, null));
        if (!b.Encode().AsSpan().SequenceEqual(bytes.Span)) throw new StempelFormaatException("bewijs: onbekende sleutels of niet de canonieke vorm");
        return b;
    }

    private static InclusieBewijs PadUit(CborNode? n)
    {
        var m = UintMap(n, "pad");
        return new InclusieBewijs((long)U(m, 0), (long)U(m, 1), BytesLijst(m, 2, 32));
    }

    private static BladMetPad PadBladUit(CborNode? n)
    {
        var m = UintMap(n, "blad met pad");
        return new BladMetPad(Bytes(m, 0, null), PadUit(m.GetValueOrDefault(1ul)));
    }

    // ------------------------------------------------------------------ hulpjes voor uint- en tekstmaps

    public static Dictionary<ulong, CborNode> UintMap(CborNode? n, string wat)
    {
        if (n is not CMap m) throw new StempelFormaatException($"bewijs: {wat} is geen map");
        var d = new Dictionary<ulong, CborNode>();
        foreach (var (k, v) in m.Entries) d[k is CUInt u ? u.Value : throw new StempelFormaatException($"bewijs: sleutel in {wat} is geen uint")] = v;
        return d;
    }

    public static Dictionary<string, CborNode> TekstMap(CborNode? n, string wat)
    {
        if (n is not CMap m) throw new StempelFormaatException($"bewijs: {wat} is geen map");
        var d = new Dictionary<string, CborNode>();
        foreach (var (k, v) in m.Entries) d[k is CText t ? t.Value : throw new StempelFormaatException($"bewijs: sleutel in {wat} is geen tekst")] = v;
        return d;
    }

    public static ulong U(Dictionary<ulong, CborNode> m, ulong k) => UVan(m.GetValueOrDefault(k), k);

    public static ulong U(Dictionary<string, CborNode> m, string k) => UVan(m.GetValueOrDefault(k), k);

    public static string Tekst(Dictionary<ulong, CborNode> m, ulong k) => TekstVan(m.GetValueOrDefault(k), k);

    public static string Tekst(Dictionary<string, CborNode> m, string k) => TekstVan(m.GetValueOrDefault(k), k);

    public static byte[] Bytes(Dictionary<ulong, CborNode> m, ulong k, int? len) => BytesVan(m.GetValueOrDefault(k), k, len);

    public static byte[] Bytes(Dictionary<string, CborNode> m, string k, int? len) => BytesVan(m.GetValueOrDefault(k), k, len);

    private static ulong UVan(CborNode? n, object k) => n is CUInt u ? u.Value : throw new StempelFormaatException($"bewijs: {k} is geen uint");

    private static string TekstVan(CborNode? n, object k) => n is CText t ? t.Value : throw new StempelFormaatException($"bewijs: {k} is geen tekst");

    private static byte[] BytesVan(CborNode? n, object k, int? len) =>
        n is CBytes b && (len is null || b.Value.Length == len) ? b.Value : throw new StempelFormaatException($"bewijs: {k} is geen bytes van de juiste lengte");

    private static IReadOnlyList<CborNode> LijstVan(Dictionary<ulong, CborNode> m, ulong k) =>
        m.GetValueOrDefault(k) is CArray a ? a.Items : throw new StempelFormaatException($"bewijs: {k} is geen lijst");

    private static List<byte[]> BytesLijst(Dictionary<ulong, CborNode> m, ulong k, int? len) =>
        LijstVan(m, k).Select(x => x is CBytes b && (len is null || b.Value.Length == len) ? b.Value : throw new StempelFormaatException($"bewijs: {k} bevat geen bytes")).ToList();

    // ------------------------------------------------------------------ JSON

    private static string H(byte[] b) => Convert.ToHexStringLower(b);

    private static byte[] UitH(JsonNode? n) => Convert.FromHexString(n?.GetValue<string>() ?? throw new StempelFormaatException("bewijs (json): hex ontbreekt"));

    private static JsonObject PadJson(InclusieBewijs p) => new()
    {
        ["index"] = p.LeafIndex, ["grootte"] = p.TreeSize, ["pad"] = new JsonArray(p.Pad.Select(h => (JsonNode)H(h)).ToArray()),
    };

    private static InclusieBewijs PadUitJson(JsonNode? n) =>
        new(n!["index"]!.GetValue<long>(), n["grootte"]!.GetValue<long>(), n["pad"]!.AsArray().Select(UitH).ToList());

    private static JsonArray HexLijst(IEnumerable<byte[]> l) => new(l.Select(x => (JsonNode)H(x)).ToArray());

    public static JsonObject Json(Bewijs b)
    {
        var o = b.Onderwerp;
        var onderwerp = new JsonObject { ["soort"] = o.Soort, ["hash"] = H(o.Hash) };
        if (o.Soort == BewijsOnderwerp.Record)
        {
            onderwerp["device_id"] = o.DeviceId;
            onderwerp["epoch"] = o.Epoch;
            onderwerp["seq"] = o.Seq;
        }
        else
        {
            onderwerp["installatie_id"] = o.InstallatieId;
            onderwerp["versiesoort"] = o.Versiesoort;
            onderwerp["versie"] = o.VersieNummer;
            onderwerp["geldig_vanaf"] = o.GeldigVanaf;
            if (o.DeviceId is not null) onderwerp["device_id"] = o.DeviceId;
        }

        return new JsonObject
        {
            ["formaat"] = StempelConstanten.BewijsFormaat,
            ["onderwerp"] = onderwerp,
            ["stempels"] = new JsonArray(b.Stempels.Select(s => (JsonNode)new JsonObject
            {
                ["volgnummer"] = s.Volgnummer,
                ["kwartier"] = s.Kwartier,
                ["wortel"] = H(s.Wortel),
                ["keten"] = HexLijst(s.Keten),
                ["blad"] = H(s.Blad),
                ["deelsleutel"] = s.Deelsleutel,
                ["deelbladen"] = HexLijst(s.Deelbladen),
                ["pad_deel"] = PadJson(s.PadDeel),
                ["pad_boven"] = PadJson(s.PadBoven),
                ["kop"] = new JsonObject { ["blad"] = H(s.Kop.Blad), ["pad"] = PadJson(s.Kop.Pad) },
                ["vorige"] = s.Vorige is null ? null : new JsonObject { ["blad"] = H(s.Vorige.Blad), ["pad"] = PadJson(s.Vorige.Pad) },
                ["tokens"] = new JsonArray(s.Tokens.Select(t => (JsonNode)new JsonObject
                {
                    ["dienst"] = t.Dienst, ["url"] = t.Url, ["token"] = Convert.ToBase64String(t.Token), ["ontvangen"] = t.Ontvangen,
                }).ToArray()),
            }).ToArray()),
            ["validatie"] = new JsonObject { ["certificaten"] = HexLijst(b.Certificaten), ["crls"] = HexLijst(b.Crls) },
        };
    }

    public static Bewijs UitJson(JsonNode j)
    {
        try
        {
            if (j["formaat"]?.GetValue<string>() != StempelConstanten.BewijsFormaat) throw new StempelFormaatException("bewijs (json): onbekend formaat");
            var o = j["onderwerp"]!;
            var soort = o["soort"]!.GetValue<string>();
            var onderwerp = soort == BewijsOnderwerp.Record
                ? BewijsOnderwerp.VanRecord(o["device_id"]!.GetValue<string>(), o["epoch"]!.GetValue<uint>(), o["seq"]!.GetValue<ulong>(), UitH(o["hash"]))
                : new BewijsOnderwerp
                {
                    Soort = BewijsOnderwerp.Versie, Hash = UitH(o["hash"]), InstallatieId = o["installatie_id"]!.GetValue<string>(),
                    Versiesoort = o["versiesoort"]!.GetValue<string>(), VersieNummer = o["versie"]!.GetValue<ulong>(),
                    GeldigVanaf = o["geldig_vanaf"]!.GetValue<ulong>(), DeviceId = o["device_id"]?.GetValue<string>(),
                };
            var stempels = j["stempels"]!.AsArray().Select(s => new StempelBewijs(
                s!["keten"]!.AsArray().Select(UitH).ToList(), UitH(s["blad"]), s["deelsleutel"]!.GetValue<string>(),
                s["deelbladen"]!.AsArray().Select(UitH).ToList(), PadUitJson(s["pad_deel"]), PadUitJson(s["pad_boven"]),
                new BladMetPad(UitH(s["kop"]!["blad"]), PadUitJson(s["kop"]!["pad"])),
                s["vorige"] is { } v ? new BladMetPad(UitH(v["blad"]), PadUitJson(v["pad"])) : null,
                s["volgnummer"]!.GetValue<long>(), s["kwartier"]!.GetValue<long>(), UitH(s["wortel"]),
                s["tokens"]!.AsArray().Select(t => new BewijsToken(t!["dienst"]!.GetValue<string>(), t["url"]!.GetValue<string>(),
                    Convert.FromBase64String(t["token"]!.GetValue<string>()), t["ontvangen"]!.GetValue<long>())).ToList())).ToList();
            var val = j["validatie"]!;
            return new Bewijs(onderwerp, stempels, val["certificaten"]!.AsArray().Select(UitH).ToList(), val["crls"]!.AsArray().Select(UitH).ToList());
        }
        catch (Exception e) when (e is NullReferenceException or InvalidOperationException or FormatException)
        {
            throw new StempelFormaatException($"bewijs (json): {e.Message}");
        }
    }
}
