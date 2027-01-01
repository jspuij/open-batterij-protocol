using Obp.Core.Stempels;
using Obp.Node.Stempels;
using Obp.Node.Storage;

namespace Obp.Node.Api;

/// <summary>
/// Lees-API van de tijdstempels (ontwerp tijdstempels §9.2), voor de rollen <c>lezer</c> en <c>beheer</c>. Een lezer mag
/// alle installaties lezen, dus ook alle deelbomen.
/// </summary>
public static class StempelEndpoints
{
    /// <summary>Langste venster van <c>GET /v1/stempels</c>.</summary>
    public const long MaxVensterS = 8 * 86_400;

    public static void MapStempels(this WebApplication app)
    {
        app.MapGet("/v1/stempels", Lijst);
        app.MapGet("/v1/stempels/status", Status);
        app.MapGet("/v1/stempels/{volgnummer:long}", Een);
        app.MapGet("/v1/stempels/{volgnummer:long}/tokens/{id:long}", Token);
        app.MapGet("/v1/devices/{id}/records/{epoch}/{seq}/bewijs", RecordBewijs);
        app.MapGet("/v1/installaties/{id}/beschrijvingen/{versie:int}/bewijs", (string id, int versie, HttpContext ctx, TokenStore tokens, RecordStore store) =>
            VersieBewijs(id, VersieBlad.Beschrijving, versie, ctx, tokens, store));
        app.MapGet("/v1/installaties/{id}/registraties/{versie:int}/bewijs", (string id, int versie, HttpContext ctx, TokenStore tokens, RecordStore store) =>
            VersieBewijs(id, VersieBlad.Registratie, versie, ctx, tokens, store));
        app.MapGet("/v1/certificaten/{hash}", Certificaat);
    }

    private static string H(byte[] b) => Convert.ToHexStringLower(b);

    private static object TokenUit(TokenRij t) => new
    {
        id = t.Id, dienst = t.Dienst, rol = t.Rol, url = t.Url, gen_time = t.GenTime, accuracy_us = t.AccuracyUs, status = t.Status,
        ontvangen = t.Ontvangen, tokenhash = H(t.Tokenhash), signer = H(t.Signer),
    };

    private static object StempelUit(RecordStore store, StempelOpties opties, StempelInfo s, long nuMs)
    {
        var tokens = store.Tokens(s.Volgnummer);
        var (status, gedeeltelijk) = RecordStore.StempelStatus(s, tokens, nuMs, StempelStatusBerekening.DeadlineMs(s, opties.VertragingS));
        return new
        {
            volgnummer = s.Volgnummer, kwartier = s.Kwartier, gebouwd_op = s.GebouwdOp, wortel = H(s.Wortel), vorige = s.Vorige, aantal = s.Aantal,
            primair = s.Primair, store_id = H(s.StoreId), status, gedeeltelijk, tokens = tokens.Select(TokenUit).ToList(),
        };
    }

    private static IResult Lijst(HttpContext ctx, TokenStore tokens, RecordStore store, StempelOpties opties, TimeProvider clock, long? van, long? tot)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        var nu = clock.GetUtcNow().ToUnixTimeSeconds();
        // Review B13: grenzen vóór het rekenen, zodat t − v niet kan overlopen.
        const long grens = 1L << 40;
        if (tot is < -grens or > grens || van is < -grens or > grens) return Results.BadRequest("venster: van en tot buiten het bereik");
        var t = tot ?? nu + 1;
        var v = van ?? t - 86_400;
        if (t <= v || t - v > MaxVensterS) return Results.BadRequest($"venster: van < tot en hoogstens {MaxVensterS} s");
        var nuMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return Results.Json(new { van = v, tot = t, stempels = store.Stempels(v, t).Select(s => StempelUit(store, opties, s, nuMs)).ToList() }, Endpoints.Json);
    }

    private static IResult Een(long volgnummer, HttpContext ctx, TokenStore tokens, RecordStore store, StempelOpties opties, TimeProvider clock)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        if (store.Stempel(volgnummer) is not { } s) return Results.NotFound();
        var bladen = store.Bladen(volgnummer).GroupBy(b => b.Deel).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Idx).Select(b => H(b.Blad)).ToList());
        return Results.Json(new
        {
            stempel = StempelUit(store, opties, s, clock.GetUtcNow().ToUnixTimeMilliseconds()),
            bladen,
            pogingen = store.Pogingen(volgnummer).Select(p => new { p.Dienst, p.Url, p.Tijd, p.Http, p.Uitkomst, p.Detail }).ToList(),
        }, Endpoints.Json);
    }

    /// <summary>Het token als <c>application/timestamp-reply</c>: een opnieuw opgebouwd antwoord (status granted), zonder certificaten.</summary>
    private static IResult Token(long volgnummer, long id, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        if (store.Token(id) is not { } t || t.Volgnummer != volgnummer) return Results.NotFound();
        return Results.Bytes(TokenControle.Antwoord(t.Token), "application/timestamp-reply", $"stempel-{volgnummer}-{t.Dienst}.tsr");
    }

    private static IResult Status(HttpContext ctx, TokenStore tokens, RecordStore store, StempelOpties opties, StempelPlanner planner, TimeProvider clock)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        return Results.Json(StempelStatusBerekening.Bereken(store, opties, planner.Waarschuwingen, clock.GetUtcNow().ToUnixTimeMilliseconds(), planner.Fout), Endpoints.Json);
    }

    private static bool WilJson(HttpContext ctx) =>
        ctx.Request.Headers.Accept.Any(a => a is not null && a.Contains("application/json", StringComparison.OrdinalIgnoreCase));

    private static IResult BewijsUit(Bewijs? b, HttpContext ctx) =>
        b is null ? Results.NotFound() : WilJson(ctx) ? Results.Text(b.NaarJson().ToJsonString(), "application/json") : Results.Bytes(b.Encode(), "application/cbor");

    private static IResult RecordBewijs(string id, string epoch, string seq, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        if (!uint.TryParse(epoch, out var e) || !ulong.TryParse(seq, out var s)) return Results.BadRequest("epoch en seq moeten gehele getallen zijn");
        return BewijsUit(store.RecordBewijs(id, e, s), ctx);
    }

    private static IResult VersieBewijs(string id, string soort, int versie, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        return BewijsUit(store.VersieBewijs(id, soort, versie), ctx);
    }

    private static IResult Certificaat(string hash, HttpContext ctx, TokenStore tokens, RecordStore store)
    {
        if (Endpoints.Reader(ctx, tokens) is { } denied) return denied;
        if (Endpoints.ParseHash(hash) is not { } h) return Results.BadRequest("hash moet 64 hex-tekens zijn");
        return store.Certificaat(h) is { } der ? Results.Bytes(der, "application/pkix-cert") : Results.NotFound();
    }
}
