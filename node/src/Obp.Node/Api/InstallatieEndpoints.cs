using System.Text.Json;
using Obp.Core.Installaties;
using Obp.Node.Storage;

namespace Obp.Node.Api;

/// <summary>
/// Installaties (ontwerp v1 §6, §7, §9): lezen met een lezer- of beheertoken, schrijven alleen met een beheertoken.
/// </summary>
public static class InstallatieEndpoints
{
    public const int MaxBodyBytes = 64 * 1024;

    public static void MapInstallaties(this WebApplication app)
    {
        app.MapGet("/v1/installaties", Lijst);
        app.MapGet("/v1/installaties/{id}", Detail);
        app.MapGet("/v1/installaties/{id}/kwartieren", Kwartieren);
        app.MapPost("/v1/installaties", Nieuw);
        app.MapPost("/v1/installaties/{id}/apparaten", Koppel);
        app.MapPost("/v1/installaties/{id}/beschrijvingen", Beschrijving);
        app.MapPost("/v1/installaties/{id}/registraties", Registratie);
    }

    private static Principal? Caller(HttpContext ctx, TokenStore tokens)
    {
        var h = ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.Ordinal) ? tokens.Resolve(h[7..].Trim()) : null;
    }

    private static IResult? Lezer(HttpContext ctx, TokenStore tokens) => Caller(ctx, tokens) switch
    {
        null => Results.Unauthorized(),
        { CanRead: true } => null,
        _ => Results.StatusCode(StatusCodes.Status403Forbidden),
    };

    private static IResult? Beheerder(HttpContext ctx, TokenStore tokens) => Caller(ctx, tokens) switch
    {
        null => Results.Unauthorized(),
        { Role: Role.Beheer } => null,
        _ => Results.StatusCode(StatusCodes.Status403Forbidden),
    };

    private static IResult Fout(BeheerException e) => Results.Json(new { fouten = e.Fouten }, Endpoints.Json, statusCode: e.Status);

    private static async Task<(JsonElement? Json, IResult? Fout)> Body(HttpRequest req, CancellationToken ct)
    {
        if (req.ContentLength > MaxBodyBytes) return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await req.Body.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > MaxBodyBytes) return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
            ms.Write(buf, 0, n);
        }

        try
        {
            using var doc = JsonDocument.Parse(ms.ToArray());
            return (doc.RootElement.Clone(), null);
        }
        catch (JsonException)
        {
            return (null, Results.Json(new { fouten = new[] { "geen geldige JSON" } }, Endpoints.Json, statusCode: 400));
        }
    }

    private static IResult Lijst(HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Lezer(ctx, tokens) is { } denied) return denied;
        return Results.Json(new { installaties = new InstallatieDienst(store).Lijst() }, Endpoints.Json);
    }

    private static IResult Detail(string id, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Lezer(ctx, tokens) is { } denied) return denied;
        return new InstallatieDienst(store).Detail(id) is { } d ? Results.Json(d, Endpoints.Json) : Results.NotFound();
    }

    /// <summary><c>?van=s&amp;tot=s</c>: venster [van, tot), afgerond op hele kwartieren, maximaal 8 dagen.</summary>
    private static IResult Kwartieren(string id, HttpContext ctx, TokenStore tokens, RecordStore store, ILogger<InstallatieDienst> log)
    {
        if (Lezer(ctx, tokens) is { } denied) return denied;
        var qs = ctx.Request.Query;
        if (!long.TryParse(qs["van"], out var van) || !long.TryParse(qs["tot"], out var tot) || van < 0)
        {
            return Results.BadRequest("geef van en tot (unix-seconden)");
        }

        van -= van % 900;
        tot += (900 - tot % 900) % 900;
        if (tot <= van) return Results.BadRequest("tot moet na van liggen");
        if (tot - van > (long)RecordStore.MaxWindow.TotalSeconds) return Results.BadRequest("venster is langer dan 8 dagen");
        return new InstallatieDienst(store, log).Kwartieren(id, van, tot) is { } a ? Results.Json(a, KwartierUit.Json) : Results.NotFound();
    }

    private static async Task<IResult> Nieuw(HttpContext ctx, TokenStore tokens, RecordStore store, CancellationToken ct)
    {
        if (Beheerder(ctx, tokens) is { } denied) return denied;
        var (json, fout) = await Body(ctx.Request, ct);
        if (fout is not null) return fout;
        if (json is not { ValueKind: JsonValueKind.Object } j || !j.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
        {
            return Results.Json(new { fouten = new[] { "verwacht {\"id\": \"…\"}" } }, Endpoints.Json, statusCode: 400);
        }

        try
        {
            store.NieuweInstallatie(idEl.GetString()!);
            return Results.Json(new { id = idEl.GetString() }, Endpoints.Json, statusCode: 201);
        }
        catch (BeheerException e)
        {
            return Fout(e);
        }
    }

    private static async Task<IResult> Koppel(string id, HttpContext ctx, TokenStore tokens, RecordStore store, CancellationToken ct)
    {
        if (Beheerder(ctx, tokens) is { } denied) return denied;
        var (json, fout) = await Body(ctx.Request, ct);
        if (fout is not null) return fout;
        if (json is not { ValueKind: JsonValueKind.Object } j || !j.TryGetProperty("device_id", out var d) || d.ValueKind != JsonValueKind.String)
        {
            return Results.Json(new { fouten = new[] { "verwacht {\"device_id\": \"…\"}" } }, Endpoints.Json, statusCode: 400);
        }

        try
        {
            store.Koppel(id, d.GetString()!);
            return Results.Json(new { id, device_id = d.GetString() }, Endpoints.Json, statusCode: 201);
        }
        catch (BeheerException e)
        {
            return Fout(e);
        }
    }

    private static async Task<IResult> Beschrijving(string id, HttpContext ctx, TokenStore tokens, RecordStore store, CancellationToken ct)
    {
        if (Beheerder(ctx, tokens) is { } denied) return denied;
        var (json, fout) = await Body(ctx.Request, ct);
        if (fout is not null) return fout;
        try
        {
            return Results.Json(new InstallatieDienst(store).BeschrijvingUitJson(id, json!.Value), Endpoints.Json, statusCode: 201);
        }
        catch (BeheerException e)
        {
            return Fout(e);
        }
    }

    private static async Task<IResult> Registratie(string id, HttpContext ctx, TokenStore tokens, RecordStore store, CancellationToken ct)
    {
        if (Beheerder(ctx, tokens) is { } denied) return denied;
        var (json, fout) = await Body(ctx.Request, ct);
        if (fout is not null) return fout;
        try
        {
            return Results.Json(new InstallatieDienst(store).RegistratieUitJson(id, json!.Value), Endpoints.Json, statusCode: 201);
        }
        catch (BeheerException e)
        {
            return Fout(e);
        }
    }
}
