using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Node;

public static class NodeCertificate
{
    public const string FileName = "knooppunt.pfx";

    /// <summary>Laadt het certificaat uit de datamap, of maakt een nieuw self-signed ECDSA P-256-certificaat.</summary>
    public static X509Certificate2 LoadOrCreate(string dataDir)
    {
        var path = Path.Combine(dataDir, FileName);
        if (File.Exists(path))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.Exportable);
        }

        Directory.CreateDirectory(dataDir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=obp-knooppunt", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("obp-knooppunt");
        req.CertificateExtensions.Add(san.Build());
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));

        var pfx = cert.Export(X509ContentType.Pkcs12);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, pfx);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(tmp, path);
        return X509CertificateLoader.LoadPkcs12(pfx, password: null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>SPKI-pin: base64 van SHA-256 over SubjectPublicKeyInfo (DER).</summary>
    public static string SpkiPin(X509Certificate2 cert) =>
        Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
}

public static class KestrelSetup
{
    public static void ConfigureObpKestrel(this IWebHostBuilder web, ObpOptions opt)
    {
        if (!opt.Https)
        {
            return; // tests en ontwikkeling: standaard Kestrel-instellingen
        }

        var cert = NodeCertificate.LoadOrCreate(opt.DataDir);
        Console.WriteLine($"OBP-knooppunt: HTTPS op poort {opt.Port}");
        Console.WriteLine($"SPKI-pin (voor de ESP32: set node_pin1 ...): {NodeCertificate.SpkiPin(cert)}");
        web.ConfigureKestrel(k =>
        {
            k.ListenAnyIP(opt.Port, l => l.UseHttps(cert));
            k.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
        });
    }
}
