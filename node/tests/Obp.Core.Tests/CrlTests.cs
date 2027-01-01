using System.Security.Cryptography.X509Certificates;
using Obp.Core.Stempels;
using Obp.Tests.Gedeeld;

namespace Obp.Core.Tests;

/// <summary>
/// Review A2c: welke CRL's de verifier mag gebruiken. Delta-CRL's, een issuingDistributionPoint die niet past, onbekende
/// kritieke extensies (ook bij een intrekking, zoals certificateIssuer) en een ander handtekeningalgoritme binnen dan buiten
/// maken een CRL onbruikbaar.
/// </summary>
public sealed class CrlTests
{
    private const string Url = "http://crl.obp.test/tsa.crl";
    private static readonly TestPki Pki = new("Crl", crlUrl: Url);
    private static readonly DateTimeOffset T = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static Crl Lees(byte[] b) => Crl.Lees(b) ?? throw new InvalidOperationException("onleesbaar");

    [Fact]
    public void Gewone_crl_met_de_hand_is_bruikbaar_en_noemt_de_intrekking()
    {
        var crl = Lees(TestCrl.Bouw(Pki.Root, T, [new TestIntrekking(Pki.Tsa, T, X509RevocationReason.KeyCompromise)]));
        Assert.Null(crl.Fout);
        Assert.True(crl.IsVan(Pki.Root));
        Assert.Null(crl.PastNiet(Pki.Tsa, isCa: false));
        Assert.Equal(IntrekReden.KeyCompromise, crl.Van(Pki.Tsa)!.Reden);
    }

    [Fact]
    public void Delta_crl_wordt_niet_gebruikt()
    {
        var crl = Lees(TestCrl.Bouw(Pki.Root, T, delta: true));
        Assert.True(crl.IsVan(Pki.Root));
        Assert.Contains("delta", crl.PastNiet(Pki.Tsa, false));
    }

    [Fact]
    public void Onbekende_kritieke_extensies_maken_de_crl_onbruikbaar()
    {
        Assert.Contains("1.3.6.1.4.1.99999.9", Lees(TestCrl.Bouw(Pki.Root, T, onbekendKritiek: "1.3.6.1.4.1.99999.9")).PastNiet(Pki.Tsa, false));
        var indirect = Lees(TestCrl.Bouw(Pki.Root, T, [new TestIntrekking(Pki.Tsa, T, X509RevocationReason.Superseded, CertificateIssuerKritiek: true)]));
        Assert.Contains("2.5.29.29", indirect.PastNiet(Pki.Tsa, false));
    }

    [Fact]
    public void Algoritme_binnen_en_buiten_moet_gelijk_zijn()
    {
        var crl = Lees(TestCrl.Bouw(Pki.Root, T, binnenAlg: TestCrl.EcdsaSha384));
        Assert.True(crl.IsVan(Pki.Root)); // de handtekening zelf klopt
        Assert.Contains("verschillen", crl.PastNiet(Pki.Tsa, false));
    }

    [Fact]
    public void Issuing_distribution_point_moet_bij_het_certificaat_passen()
    {
        Assert.Null(Lees(TestCrl.Bouw(Pki.Root, T, idpUrls: [Url])).PastNiet(Pki.Tsa, false));
        Assert.Contains("verdeelpunt", Lees(TestCrl.Bouw(Pki.Root, T, idpUrls: ["http://elders.obp.test/x.crl"])).PastNiet(Pki.Tsa, false));
        Assert.Contains("CA's", Lees(TestCrl.Bouw(Pki.Root, T, idpAlleenCas: true)).PastNiet(Pki.Tsa, false));
        Assert.Contains("eindcertificaten", Lees(TestCrl.Bouw(Pki.Root, T, idpAlleenGebruikers: true)).PastNiet(Pki.Tsa, isCa: true));
        Assert.Null(Lees(TestCrl.Bouw(Pki.Root, T, idpAlleenGebruikers: true)).PastNiet(Pki.Tsa, false));
    }
}
