using System.Formats.Cbor;
using System.Text.Json;
using Obp.Node.Storage;

namespace Obp.Node.Api;

public static class Endpoints
{
    public const int MaxRecordsPerBatch = 64;
    public const int MaxRecordBatchBytes = 256 * 1024;
    public const int MaxBlockBytes = 1024 * 1024;
    private const string Cbor = "application/cbor";

    public static void MapObp(this WebApplication app)
    {
        app.MapPost("/v1/records", PostRecords);
        app.MapPut("/v1/blocks/{hash}", PutBlock);
        app.MapPost("/v1/blocks/lost", PostLost);
        app.MapGet("/v1/devices", GetDevices);
        app.MapGet("/v1/devices/{id}/quarters", GetQuarters);
        app.MapGet("/v1/devices/{id}/records/{epoch}/{seq}", GetRecord);
        app.MapGet("/v1/beschrijvingen/{hash}", GetDescription);
        app.MapGet("/v1/tijd", GetTime);
        app.MapInstallaties();
        app.MapStempels();
    }

    /// <summary>JSON van de leesinterface: snake_case; sleutels van maps (kanaal- en bronnamen) blijven letterlijk.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static Principal? Caller(HttpContext ctx, TokenStore tokens)
    {
        var h = ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.Ordinal) ? tokens.Resolve(h[7..].Trim()) : null;
    }

    /// <summary>
    /// Schrijvende endpoints: alleen apparaattokens. Geen token → 401; een geldig token met een andere rol → 403
    /// (zodat een lezer als Home Assistant geen onterechte herauthenticatie start).
    /// </summary>
    private static IResult? Writer(HttpContext ctx, TokenStore tokens, out string device)
    {
        device = "";
        switch (Caller(ctx, tokens))
        {
            case null:
                return Results.Unauthorized();
            case { Role: Role.Device } p:
                device = p.Name;
                return null;
            default:
                return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    internal static IResult? Reader(HttpContext ctx, TokenStore tokens) =>
        Caller(ctx, tokens) switch
        {
            null => Results.Unauthorized(),
            { CanRead: true } => null,
            _ => Results.StatusCode(StatusCodes.Status403Forbidden),
        };

    /// <summary>Leest de body tot maximaal <paramref name="max"/> bytes; null als het meer is.</summary>
    private static async Task<byte[]?> ReadBody(HttpRequest req, int max, CancellationToken ct)
    {
        if (req.ContentLength > max) return null;
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = await req.Body.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > max) return null;
            ms.Write(buf, 0, n);
        }

        return ms.ToArray();
    }

    private static async Task<IResult> PostRecords(HttpContext ctx, TokenStore tokens, RecordStore store, TimeProvider clock,
        CancellationToken ct)
    {
        if (Writer(ctx, tokens, out var dev) is { } denied) return denied;

        var body = await ReadBody(ctx.Request, MaxRecordBatchBytes, ct);
        if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        // De buitenste array mag soepel gelezen worden; elk record zelf wordt streng gecontroleerd.
        var records = new List<byte[]>();
        try
        {
            var r = new CborReader(body, CborConformanceMode.Lax);
            var len = r.ReadStartArray();
            while (len is null ? r.PeekState() != CborReaderState.EndArray : records.Count < len)
            {
                if (records.Count == MaxRecordsPerBatch) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                if (r.PeekState() != CborReaderState.ByteString) return Results.BadRequest("elk element moet een bytestring zijn");
                records.Add(r.ReadByteString());
            }

            r.ReadEndArray();
            if (r.BytesRemaining != 0) return Results.BadRequest("extra bytes na de array");
        }
        catch (Exception e) when (e is CborContentException or InvalidOperationException)
        {
            return Results.BadRequest("geen geldige CBOR-array");
        }

        var epochs = new HashSet<uint>();
        var handled = new List<(uint? Epoch, ulong? Seq, string Reason, int Index)>();
        var later = new List<(uint? Epoch, ulong? Seq, string Reason, int Index)>();
        var notes = new List<(uint Epoch, ulong Seq, string Marker, int Index)>();
        for (var i = 0; i < records.Count; i++)
        {
            switch (store.Store(dev, records[i]))
            {
                case StoreOutcome.Stored s:
                    epochs.Add(s.Epoch);
                    if (s.Marker is { } marker) notes.Add((s.Epoch, s.Seq, marker, i));
                    break;
                case StoreOutcome.Final f:
                    if (f.Epoch is { } fe && f.Reason != "ander-apparaat") epochs.Add(fe);
                    handled.Add((f.Epoch, f.Seq, f.Reason, i));
                    break;
                case StoreOutcome.Later l:
                    if (l.Epoch is { } le) epochs.Add(le);
                    later.Add((l.Epoch, l.Seq, l.Reason, i));
                    break;
            }
        }

        // Sleutels 3 en 4 zijn toegevoegd na v0. De v0-firmware (obp_ack.c) slaat onbekende sleutels over zolang hun
        // waarde een array is; beide zijn daarom arrays.
        var w = new CborWriter(CborConformanceMode.Canonical);
        w.WriteStartMap(5);
        w.WriteUInt32(0);
        var ranges = store.Ranges(dev, epochs);
        w.WriteStartArray(ranges.Count);
        foreach (var (e, from, to) in ranges)
        {
            w.WriteStartArray(3);
            w.WriteUInt32(e);
            w.WriteUInt64(from);
            w.WriteUInt64(to);
            w.WriteEndArray();
        }

        w.WriteEndArray();
        w.WriteUInt32(1);
        w.WriteStartArray(handled.Count);
        foreach (var (e, s, reason, idx) in handled)
        {
            w.WriteStartArray(4);
            if (e is { } ev) w.WriteUInt32(ev); else w.WriteNull();
            if (s is { } sv) w.WriteUInt64(sv); else w.WriteNull();
            w.WriteTextString(reason);
            w.WriteInt32(idx);
            w.WriteEndArray();
        }

        w.WriteEndArray();
        w.WriteUInt32(2);
        w.WriteStartArray(later.Count);
        foreach (var (e, s, reason, idx) in later)
        {
            // epoch en seq zijn null bij een onbekende recordversie.
            w.WriteStartArray(4);
            if (e is { } ev) w.WriteUInt32(ev); else w.WriteNull();
            if (s is { } sv) w.WriteUInt64(sv); else w.WriteNull();
            w.WriteTextString(reason);
            w.WriteInt32(idx);
            w.WriteEndArray();
        }

        w.WriteEndArray();
        w.WriteUInt32(3);
        w.WriteStartArray(1);
        w.WriteUInt64((ulong)clock.GetUtcNow().ToUnixTimeMilliseconds());
        w.WriteEndArray();
        w.WriteUInt32(4);
        w.WriteStartArray(notes.Count);
        foreach (var (e, s, marker, idx) in notes)
        {
            w.WriteStartArray(4);
            w.WriteUInt32(e);
            w.WriteUInt64(s);
            w.WriteTextString(marker);
            w.WriteInt32(idx);
            w.WriteEndArray();
        }

        w.WriteEndArray();
        w.WriteEndMap();
        return Results.Bytes(w.Encode(), Cbor);
    }

    internal static byte[]? ParseHash(string hex)
    {
        if (hex.Length != 64) return null;
        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static async Task<IResult> PutBlock(string hash, HttpContext ctx, TokenStore tokens, RecordStore store,
        CancellationToken ct)
    {
        if (Writer(ctx, tokens, out var dev) is { } denied) return denied;
        var h = ParseHash(hash);
        if (h is null) return Results.BadRequest("hash moet 64 hex-tekens zijn");
        var body = await ReadBody(ctx.Request, MaxBlockBytes, ct);
        if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        return store.PutBlock(dev, h, body) switch
        {
            BlockPut.Created => Results.StatusCode(StatusCodes.Status201Created),
            BlockPut.Exists => Results.Ok(),
            BlockPut.WrongHash => Results.UnprocessableEntity("hash past niet bij de inhoud"),
            _ => Results.NotFound("geen record van dit apparaat verwijst naar dit blok"),
        };
    }

    private static async Task<IResult> PostLost(HttpContext ctx, TokenStore tokens, RecordStore store, CancellationToken ct)
    {
        if (Writer(ctx, tokens, out var dev) is { } denied) return denied;
        var body = await ReadBody(ctx.Request, 64 * 1024, ct);
        if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var hashes = new List<byte[]>();
        try
        {
            var r = new CborReader(body, CborConformanceMode.Lax);
            var len = r.ReadStartArray() ?? throw new InvalidOperationException();
            for (var i = 0; i < len; i++)
            {
                var b = r.ReadByteString();
                if (b.Length != 32) return Results.BadRequest("hashes moeten 32 bytes zijn");
                hashes.Add(b);
            }

            r.ReadEndArray();
        }
        catch (Exception e) when (e is CborContentException or InvalidOperationException)
        {
            return Results.BadRequest("verwacht een CBOR-array van bytestrings");
        }

        store.MarkLost(dev, hashes);
        return Results.NoContent();
    }

    /// <summary>
    /// Tijd van het knooppunt in ms sinds 1970 (UTC), voor de klokmeting van apparaten (ontwerp §5). Elk geldig token.
    /// JSON <c>{"tijd_ms": n}</c>, of CBOR <c>{0: n}</c> als de client <c>application/cbor</c> vraagt.
    /// </summary>
    private static IResult GetTime(HttpContext ctx, TokenStore tokens, TimeProvider clock)
    {
        if (Caller(ctx, tokens) is null) return Results.Unauthorized();
        var now = (ulong)clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (ctx.Request.Headers.Accept.ToString().Contains(Cbor, StringComparison.OrdinalIgnoreCase))
        {
            var w = new CborWriter(CborConformanceMode.Canonical);
            w.WriteStartMap(1);
            w.WriteUInt32(0);
            w.WriteUInt64(now);
            w.WriteEndMap();
            return Results.Bytes(w.Encode(), Cbor);
        }

        return Results.Json(new { tijd_ms = now });
    }

    /// <summary>De exacte bytes van één opgeslagen record (elke versie en soort), als <c>application/cbor</c>.</summary>
    private static IResult GetRecord(string id, string epoch, string seq, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Reader(ctx, tokens) is { } denied) return denied;
        if (!uint.TryParse(epoch, out var e) || !ulong.TryParse(seq, out var s)) return Results.BadRequest("epoch en seq moeten gehele getallen zijn");
        return store.RecordBytes(id, e, s) is { } bytes ? Results.Bytes(bytes, Cbor) : Results.NotFound();
    }

    /// <summary>Een apparaatbeschrijving op hash: de geparste JSON plus de CBOR in base64.</summary>
    private static IResult GetDescription(string hash, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Reader(ctx, tokens) is { } denied) return denied;
        var h = ParseHash(hash);
        if (h is null) return Results.BadRequest("hash moet 64 hex-tekens zijn");
        return store.Description(h) is { } d ? Results.Json(d, Json) : Results.NotFound();
    }

    private static IResult GetDevices(HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Reader(ctx, tokens) is { } denied) return denied;
        return Results.Json(store.All(), Json);
    }

    /// <summary>
    /// <c>?after_rx=n</c>: alles wat na aankomstnummer n binnenkwam (gepagineerd). <c>?from=s&amp;to=s</c>: kwartieren in het
    /// venster [from, to), afgerond op hele kwartieren, maximaal 8 dagen, plus overlappende gaten.
    /// </summary>
    private static IResult GetQuarters(string id, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Reader(ctx, tokens) is { } denied) return denied;
        if (!store.HasDevice(id)) return Results.NotFound();
        var qs = ctx.Request.Query;
        if (qs.ContainsKey("after_rx"))
        {
            if (!long.TryParse(qs["after_rx"], out var after) || after < 0) return Results.BadRequest("after_rx moet een geheel getal ≥ 0 zijn");
            var limit = RecordStore.MaxPage;
            if (qs.ContainsKey("limit") && (!int.TryParse(qs["limit"], out limit) || limit < 1)) return Results.BadRequest("limit moet ≥ 1 zijn");
            return Results.Json(store.QuartersAfter(id, after, limit), Json);
        }

        if (!long.TryParse(qs["from"], out var from) || !long.TryParse(qs["to"], out var to) || from < 0)
        {
            return Results.BadRequest("geef after_rx, of from en to (unix-seconden)");
        }

        from -= from % 900;
        to += (900 - to % 900) % 900;
        if (to <= from) return Results.BadRequest("to moet na from liggen");
        if (to - from > (long)RecordStore.MaxWindow.TotalSeconds) return Results.BadRequest("venster is langer dan 8 dagen");
        return Results.Json(store.QuartersBetween(id, from, to), Json);
    }
}
