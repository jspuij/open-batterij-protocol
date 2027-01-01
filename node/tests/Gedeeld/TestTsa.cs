using System.Formats.Asn1;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Tests.Gedeeld;

/// <summary>Hoe het signer-certificaat van de test-TSA eruitziet.</summary>
public enum TsaCert
{
    Goed,
    EkuNietKritiek,
    EkuMetCodeSigning,
}

/// <summary>
/// Zelf gegenereerde PKI voor tests (ontwerp tijdstempels §17 stap 2): een root, optioneel een tussen-CA, en een
/// TSA-certificaat. ECDSA P-256, zodat het aanmaken snel is. Geen verbinding met een echte dienst.
/// </summary>
public sealed class TestPki : IDisposable
{
    public X509Certificate2 Root { get; }
    public X509Certificate2? Tussen { get; }
    public X509Certificate2 Tsa { get; }
    private readonly ECDsa _rootKey;
    private readonly ECDsa? _tussenKey;

    /// <param name="onderRoot">Een bestaande root (met privésleutel) om onder te tekenen, zoals een tweede CA onder dezelfde publieke root.</param>
    /// <param name="tussenEku">EKU van de tussen-CA (bijvoorbeeld codeSigning), of null voor geen EKU.</param>
    public TestPki(string naam = "Test TSA", TsaCert soort = TsaCert.Goed, bool metTussen = false, string? crlUrl = null,
        X509Certificate2? onderRoot = null, string? tussenEku = null)
    {
        var van = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var tot = new DateTimeOffset(2045, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (onderRoot is not null)
        {
            _rootKey = onderRoot.GetECDsaPrivateKey()!;
            Root = onderRoot;
        }
        else
        {
            _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var rootReq = new CertificateRequest($"CN={naam} Root, O=OBP-test", _rootKey, HashAlgorithmName.SHA256);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));
            Root = rootReq.CreateSelfSigned(van, tot);
        }

        var uitgever = Root;
        var uitgeverKey = _rootKey;
        if (metTussen)
        {
            _tussenKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var tr = new CertificateRequest($"CN={naam} CA, O=OBP-test", _tussenKey, HashAlgorithmName.SHA256);
            tr.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            tr.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            tr.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(tr.PublicKey, false));
            tr.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
            if (tussenEku is not null) tr.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(tussenEku)], false));
            Tussen = tr.Create(Root, van, tot, Serie()).CopyWithPrivateKey(_tussenKey);
            uitgever = Tussen;
            uitgeverKey = _tussenKey;
        }

        TsaKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN={naam} Signer, O=OBP-test", TsaKey, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var oids = new OidCollection { new Oid("1.3.6.1.5.5.7.3.8") };
        if (soort == TsaCert.EkuMetCodeSigning) oids.Add(new Oid("1.3.6.1.5.5.7.3.3"));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, soort != TsaCert.EkuNietKritiek));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(uitgever, true, false));
        if (crlUrl is not null) req.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([crlUrl]));
        using var pub = req.Create(uitgever, van, tot, Serie());
        Tsa = pub.CopyWithPrivateKey(TsaKey);
    }

    public ECDsa TsaKey { get; }

    /// <summary>Willekeurig positief serienummer (twee PKI's onder dezelfde root krijgen verschillende nummers).</summary>
    private static byte[] Serie()
    {
        var b = RandomNumberGenerator.GetBytes(8);
        b[0] = (byte)((b[0] & 0x7F) | 0x01);
        return b;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TestPki> Cache = new();

    /// <summary>
    /// Een gedeelde PKI per naam (het aanmaken van certificaten met sleutel kost op macOS seconden). Niet weggooien.
    /// </summary>
    public static TestPki Gedeeld(string naam) => Cache.GetOrAdd(naam, n => new TestPki(n));

    /// <summary>De certificaten die in een token horen (signer, tussen-CA), niet het anker.</summary>
    public IReadOnlyList<X509Certificate2> Ketting => Tussen is null ? [Tsa] : [Tsa, Tussen];

    /// <summary>Een CRL van de uitgever van de signer die de signer intrekt met <paramref name="reden"/> op <paramref name="datum"/>.</summary>
    public byte[] CrlMetIntrekking(X509RevocationReason? reden, DateTimeOffset datum, DateTimeOffset thisUpdate)
    {
        var b = new CertificateRevocationListBuilder();
        if (reden is { } r) b.AddEntry(Tsa, datum, r);
        var uitgever = Tussen ?? Root;
        return b.Build(uitgever, BigInteger.One, thisUpdate.AddDays(30), HashAlgorithmName.SHA256, thisUpdate: thisUpdate);
    }

    public void Dispose()
    {
        _rootKey.Dispose();
        _tussenKey?.Dispose();
        TsaKey.Dispose();
    }
}

/// <summary>Hoe de test-TSA zich gedraagt bij één verzoek.</summary>
public sealed record TsaGedrag
{
    public static readonly TsaGedrag Goed = new();

    public bool VerkeerdeNonce { get; init; }
    public bool VerkeerdeImprint { get; init; }
    public bool Rejection { get; init; }
    public bool Http500 { get; init; }
    public bool TimeOut { get; init; }
    public bool GeenEss { get; init; }
    public bool ZonderAccuracy { get; init; }

    /// <summary>genTime ten opzichte van de klok van de TSA.</summary>
    public TimeSpan Klokfout { get; init; }

    /// <summary>Accuracy in µs (standaard 500 000, zoals FreeTSA).</summary>
    public long AccuracyUs { get; init; } = 500_000;

    public HttpStatusCode? Status { get; init; }
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>
/// Een RFC 3161-TSA in het geheugen: TSTInfo met <see cref="Rfc3161TimestampTokenInfo"/>, ondertekend met
/// <see cref="SignedCms"/> en een ESS signing-certificate-v2, en een TimeStampResp met <see cref="AsnWriter"/>.
/// </summary>
public sealed class TestTsa(TestPki pki, Func<DateTimeOffset> klok, string policy = "1.3.6.1.4.1.99999.1")
{
    private long _serie = 1000;

    public TestPki Pki { get; } = pki;

    /// <summary>Gedrag voor het volgende verzoek (daarna <see cref="Standaard"/>).</summary>
    public Queue<TsaGedrag> Volgende { get; } = new();

    public TsaGedrag Standaard { get; set; } = TsaGedrag.Goed;

    public int Verzoeken { get; private set; }

    /// <summary>Een token over <paramref name="imprint"/> (met certificaten in het token als <paramref name="metCertificaten"/>).</summary>
    public byte[] Token(byte[] imprint, byte[]? nonce, TsaGedrag g, bool metCertificaten = true, DateTimeOffset? genTime = null)
    {
        var serie = Interlocked.Increment(ref _serie);
        var info = new Rfc3161TimestampTokenInfo(new Oid(policy), new Oid("2.16.840.1.101.3.4.2.1"), imprint,
            BigInteger.Parse(serie.ToString()).ToByteArray(isUnsigned: true, isBigEndian: true),
            (genTime ?? klok()) + g.Klokfout, g.ZonderAccuracy ? null : g.AccuracyUs, nonce: nonce is null ? null : (ReadOnlyMemory<byte>?)nonce);
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()), detached: false);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, Pki.Tsa)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"),
            IncludeOption = metCertificaten ? X509IncludeOption.EndCertOnly : X509IncludeOption.None,
        };
        if (metCertificaten && Pki.Tussen is not null) signer.Certificates.Add(Pki.Tussen);
        if (!g.GeenEss) signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", Ess(Pki.Tsa)));
        cms.ComputeSignature(signer);
        return cms.Encode();
    }

    /// <summary>SigningCertificateV2 met één ESSCertIDv2 (hash-algoritme SHA-256, de standaard, dus weggelaten).</summary>
    private static byte[] Ess(X509Certificate2 cert)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        using (w.PushSequence())
        using (w.PushSequence())
        {
            w.WriteOctetString(SHA256.HashData(cert.RawData));
        }

        return w.Encode();
    }

    public static byte[] Antwoord(int status, byte[]? token)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            using (w.PushSequence()) w.WriteInteger(status);
            if (token is not null) w.WriteEncodedValue(token);
        }

        return w.Encode();
    }

    /// <summary>Beantwoordt een TimeStampReq zoals een TSA dat doet, volgens het gedrag.</summary>
    public async Task<HttpResponseMessage> Beantwoord(HttpRequestMessage req, CancellationToken ct)
    {
        Verzoeken++;
        var g = Volgende.Count > 0 ? Volgende.Dequeue() : Standaard;
        if (g.TimeOut) throw new TaskCanceledException("time-out (test)", new TimeoutException());
        if (g.Http500) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        if (g.Status is { } st)
        {
            var r = new HttpResponseMessage(st);
            if (g.RetryAfter is { } ra) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ra);
            return r;
        }

        var body = await req.Content!.ReadAsByteArrayAsync(ct);
        if (!Rfc3161TimestampRequest.TryDecode(body, out var tsq, out _) || tsq is null) return new HttpResponseMessage(HttpStatusCode.BadRequest);
        byte[] bytes;
        if (g.Rejection)
        {
            bytes = Antwoord(2, null);
        }
        else
        {
            var imprint = tsq.GetMessageHash().ToArray();
            if (g.VerkeerdeImprint) imprint[0] ^= 0xff;
            var nonce = tsq.GetNonce()?.ToArray();
            if (g.VerkeerdeNonce && nonce is not null) nonce[^1] ^= 0x01;
            bytes = Antwoord(0, Token(imprint, nonce, g, tsq.RequestSignerCertificate));
        }

        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/timestamp-reply");
        return resp;
    }
}

/// <summary>Nep-<see cref="HttpMessageHandler"/>: per host een antwoordfunctie; elk verzoek wordt bijgehouden.</summary>
public sealed class NepHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _routes = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Url, string? UserAgent, string? ContentType)> Verzoeken { get; } = [];

    public void Zet(string url, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> f) => _routes[url] = f;

    public void Zet(string url, TestTsa tsa) => _routes[url] = tsa.Beantwoord;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        lock (Verzoeken) Verzoeken.Add((url, request.Headers.UserAgent.ToString(), request.Content?.Headers.ContentType?.MediaType));
        if (_routes.TryGetValue(url, out var f)) return await f(request, ct);
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
