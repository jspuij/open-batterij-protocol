using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Node.Tests;

public sealed class CertificateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("obp-cert-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Pin_is_stabiel_over_herstarts()
    {
        using var a = NodeCertificate.LoadOrCreate(_dir);
        using var b = NodeCertificate.LoadOrCreate(_dir);
        Assert.Equal(NodeCertificate.SpkiPin(a), NodeCertificate.SpkiPin(b));
        Assert.True(b.HasPrivateKey);
        Assert.Equal("ECDsa", b.GetECDsaPublicKey()!.SignatureAlgorithm);
    }

    /// <summary>Vector voor de firmware (obp_tlspin): certificaat-DER en de verwachte pin.</summary>
    [Fact]
    public void Pinvector_is_actueel()
    {
        var dir = Path.Combine(RepoRoot(), "testvectors", "pin");
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1" && !File.Exists(Path.Combine(dir, "cert.der")))
        {
            Directory.CreateDirectory(dir);
            using var cert = NodeCertificate.LoadOrCreate(_dir);
            File.WriteAllBytes(Path.Combine(dir, "cert.der"), cert.Export(X509ContentType.Cert));
            File.WriteAllText(Path.Combine(dir, "pin.txt"), NodeCertificate.SpkiPin(cert) + "\n");
        }

        using var stored = X509CertificateLoader.LoadCertificate(File.ReadAllBytes(Path.Combine(dir, "cert.der")));
        Assert.Equal(File.ReadAllText(Path.Combine(dir, "pin.txt")).Trim(), NodeCertificate.SpkiPin(stored));
        // Ter controle, onafhankelijk van NodeCertificate:
        Assert.Equal(File.ReadAllText(Path.Combine(dir, "pin.txt")).Trim(),
            Convert.ToBase64String(SHA256.HashData(stored.PublicKey.ExportSubjectPublicKeyInfo())));
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, ".git"))) d = d.Parent;
        return d!.FullName;
    }
}
