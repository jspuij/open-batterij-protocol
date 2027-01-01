using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using Obp.Core.Stempels;

namespace Obp.Node.Stempels;

/// <summary>Uitkomst van één verzoek aan een dienst (een regel in <c>stempel_pogingen</c>).</summary>
/// <param name="Uitkomst"><c>geldig</c>, <c>afwijkend</c>, <c>fout</c> (HTTP, time-out, verbinding), <c>geweigerd</c> (PKIStatus) of <c>ongeldig</c> (controle faalde).</param>
public sealed record TsaPoging(string Uitkomst, int? Http, string? Detail, TokenGegevens? Token, TimeSpan? RetryAfter)
{
    /// <summary>Het eigen verzendmoment van het verzoek (review B16).</summary>
    public DateTimeOffset? Verzonden { get; init; }

    public const string Geldig = "geldig", Afwijkend = "afwijkend", Fout = "fout", Geweigerd = "geweigerd", Ongeldig = "ongeldig";
}

/// <summary>
/// Vraagt een tijdstempel over een wortel en controleert het antwoord volledig (ontwerp tijdstempels §5.2). Alleen de
/// wortel en een nonce gaan naar buiten, met een generieke User-Agent.
/// </summary>
public sealed class TsaClient(HttpMessageHandler handler, TimeProvider clock, TimeSpan timeOut, TimeSpan klokMarge)
{
    /// <summary>Grootste TimeStampResp die gelezen wordt; HttpClient stopt met lezen zodra het meer wordt (review B8).</summary>
    public const int MaxAntwoord = 64 * 1024;

    /// <summary>Grootste CRL die gelezen wordt.</summary>
    public const int MaxCrl = 16 * 1024 * 1024;

    private readonly HttpClient _http = new(handler, disposeHandler: false) { Timeout = timeOut, MaxResponseContentBufferSize = MaxAntwoord };
    private readonly HttpClient _crl = new(handler, disposeHandler: false) { Timeout = timeOut, MaxResponseContentBufferSize = MaxCrl };

    public async Task<TsaPoging> Vraag(StempelDienstConfig dienst, byte[] wortel, CancellationToken ct)
    {
        var nonce = RandomNumberGenerator.GetBytes(16);
        nonce[0] &= 0x7f; // positief INTEGER zonder voorloopnul-gedoe
        if (nonce[0] == 0) nonce[0] = 1;
        var req = Rfc3161TimestampRequest.CreateFromHash(wortel, HashAlgorithmName.SHA256, requestedPolicyId: null, nonce: nonce,
            requestSignerCertificates: true);
        using var msg = new HttpRequestMessage(HttpMethod.Post, dienst.Url) { Content = new ByteArrayContent(req.Encode()) };
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        msg.Headers.UserAgent.ParseAdd(StempelOpties.UserAgent);

        var verzonden = clock.GetUtcNow();
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(msg, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TsaPoging(TsaPoging.Fout, null, "time-out", null, null);
        }
        catch (HttpRequestException e)
        {
            return new TsaPoging(TsaPoging.Fout, null, $"verbinding: {e.Message}", null, null);
        }

        using (resp)
        {
            var code = (int)resp.StatusCode;
            if (resp.StatusCode != HttpStatusCode.OK)
            {
                TimeSpan? na = resp.Headers.RetryAfter is { } ra
                    ? ra.Delta ?? (ra.Date is { } d ? d - clock.GetUtcNow() : null)
                    : null;
                return new TsaPoging(TsaPoging.Fout, code, $"HTTP {code}", null, resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable ? na : null);
            }

            if (resp.Content.Headers.ContentType?.MediaType != "application/timestamp-reply")
            {
                return new TsaPoging(TsaPoging.Fout, code, $"content-type '{resp.Content.Headers.ContentType?.MediaType}'", null, null);
            }

            byte[] bytes;
            try
            {
                bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            }
            catch (HttpRequestException)
            {
                return new TsaPoging(TsaPoging.Fout, code, "antwoord te groot of afgebroken", null, null);
            }

            if (bytes.Length > MaxAntwoord) return new TsaPoging(TsaPoging.Fout, code, "antwoord te groot", null, null);
            if (PkiStatus(bytes) is { } status and not (0 or 1))
            {
                return new TsaPoging(TsaPoging.Geweigerd, code, $"PKIStatus {status}", null, null);
            }

            Rfc3161TimestampToken token;
            try
            {
                // PKIStatus granted(WithMods), imprint = wortel, nonce gelijk, token aanwezig.
                token = req.ProcessResponse(bytes, out var gelezen);
                if (gelezen != bytes.Length) return new TsaPoging(TsaPoging.Ongeldig, code, "extra bytes na het antwoord", null, null);
            }
            catch (CryptographicException e)
            {
                return new TsaPoging(TsaPoging.Ongeldig, code, e.Message, null, null);
            }

            var u = TokenControle.Controleer(token.AsSignedCms().Encode(), wortel, dienst.Vertrouwen);
            if (u.Gegevens is not { } g) return new TsaPoging(TsaPoging.Ongeldig, code, u.Fout, null, null);
            // Review B16: genTime hoort tussen het eigen verzendmoment en de ontvangst te liggen; de afwijking is de afstand tot dat venster.
            var afwijking = TimeSpan.FromMilliseconds(Math.Abs(StempelStatusBerekening.Afwijking(g.GenTimeMs, verzonden.ToUnixTimeMilliseconds(),
                clock.GetUtcNow().ToUnixTimeMilliseconds())));
            return afwijking <= klokMarge
                ? new TsaPoging(TsaPoging.Geldig, code, null, g, null) { Verzonden = verzonden }
                : new TsaPoging(TsaPoging.Afwijkend, code, $"genTime wijkt {afwijking.TotalSeconds:0} s af van de klok van het knooppunt", g, null) { Verzonden = verzonden };
        }
    }

    /// <summary>De PKIStatus uit een TimeStampResp, of null als die niet te lezen is.</summary>
    private static int? PkiStatus(byte[] bytes)
    {
        try
        {
            var r = new System.Formats.Asn1.AsnReader(bytes, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence();
            return r.ReadSequence().TryReadInt32(out var s) ? s : null;
        }
        catch (System.Formats.Asn1.AsnContentException)
        {
            return null;
        }
    }

    /// <summary>Haalt een CRL op (GET), of null bij een fout.</summary>
    public async Task<byte[]?> HaalCrl(string url, CancellationToken ct)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Get, url);
            msg.Headers.UserAgent.ParseAdd(StempelOpties.UserAgent);
            using var resp = await _crl.SendAsync(msg, ct);
            if (resp.StatusCode != HttpStatusCode.OK) return null;
            var b = await resp.Content.ReadAsByteArrayAsync(ct);
            return b.Length <= MaxCrl ? b : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
