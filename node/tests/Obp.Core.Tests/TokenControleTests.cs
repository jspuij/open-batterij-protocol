using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Obp.Core.Stempels;
using Obp.Tests.Gedeeld;

namespace Obp.Core.Tests;

/// <summary>
/// Controle van tokens (ontwerp tijdstempels §5.2, §8.2): de test-TSA met al zijn varianten, en de echte tokens van FreeTSA,
/// DigiCert en GlobalSign uit testvectors/stempels/ (zonder certificaten opgeslagen, certificaten apart), gecontroleerd op
/// hun eigen genTime zonder systeemtrust.
/// </summary>
public sealed class TokenControleTests
{
    private static readonly DateTimeOffset Nu = new(2027, 1, 1, 10, 2, 7, TimeSpan.Zero);
    private static readonly byte[] Wortel = SHA256.HashData("wortel"u8.ToArray());

    internal static string Vector(string naam) => Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "stempels", naam);

    internal static X509Certificate2 Cert(string naam) => TokenControle.LaadCertificaat(File.ReadAllBytes(Vector(naam)));

    internal static byte[] Imprint(string naam) => Convert.FromHexString(File.ReadAllText(Vector(naam)).Trim());

    [Fact]
    public void Test_tsa_geeft_een_geldig_token()
    {
        using var pki = new TestPki();
        var tsa = new TestTsa(pki, () => Nu);
        var token = tsa.Token(Wortel, [1, 2, 3], TsaGedrag.Goed);
        var u = TokenControle.Controleer(token, Wortel, pki.Root);
        Assert.True(u.Geldig, u.Fout);
        var g = u.Gegevens!;
        Assert.Equal(Nu.ToUnixTimeMilliseconds(), g.GenTimeMs);
        Assert.Equal(500_000, g.AccuracyUs);
        Assert.Equal(Nu.ToUnixTimeMilliseconds() + 500, g.VerbintenisMs);
        Assert.Equal("1.3.6.1.4.1.99999.1", g.Policy);
        Assert.Equal(pki.Tsa.RawData, g.Signer.RawData);
        Assert.False(g.QcStatement);

        // Zonder certificaten: kleiner, dezelfde tokenhash, en geldig met de certificaten als extra kandidaten.
        Assert.True(g.TokenZonderCertificaten.Length < token.Length);
        Assert.Equal(g.Tokenhash, TokenControle.Tokenhash(token));
        Assert.Equal(g.Tokenhash, TokenControle.Tokenhash(g.TokenZonderCertificaten));
        Assert.False(TokenControle.Controleer(g.TokenZonderCertificaten, Wortel, pki.Root).Geldig);
        Assert.True(TokenControle.Controleer(g.TokenZonderCertificaten, Wortel, pki.Root, g.Certificaten).Geldig);

        // Tokenhash = SHA-256 over de TSTInfo (eContent).
        var cms = new SignedCms();
        cms.Decode(token);
        Assert.Equal(SHA256.HashData(cms.ContentInfo.Content), g.Tokenhash);
    }

    [Fact]
    public void Met_tussen_ca()
    {
        using var pki = new TestPki(metTussen: true);
        var tsa = new TestTsa(pki, () => Nu);
        var u = TokenControle.Controleer(tsa.Token(Wortel, null, TsaGedrag.Goed), Wortel, pki.Root);
        Assert.True(u.Geldig, u.Fout);
        Assert.Equal(2, u.Gegevens!.Certificaten.Count);
    }

    [Fact]
    public void Varianten_die_niet_tellen()
    {
        using var pki = new TestPki();
        var tsa = new TestTsa(pki, () => Nu);

        // Verkeerde imprint.
        var ander = SHA256.HashData("ander"u8.ToArray());
        Assert.Contains("imprint", TokenControle.Controleer(tsa.Token(ander, null, TsaGedrag.Goed), Wortel, pki.Root).Fout);

        // Geen ESS signing-certificate: TryDecode weigert het al.
        Assert.False(TokenControle.Controleer(tsa.Token(Wortel, null, new TsaGedrag { GeenEss = true }), Wortel, pki.Root).Geldig);

        // Onbekend anker.
        using var andere = new TestPki("Andere TSA");
        Assert.Contains("keten", TokenControle.Controleer(tsa.Token(Wortel, null, TsaGedrag.Goed), Wortel, andere.Root).Fout);

        // genTime buiten de geldigheid van de certificaten (vóór 2020): TryDecode of de keten op genTime weigert het.
        var oud = tsa.Token(Wortel, null, TsaGedrag.Goed, genTime: new DateTimeOffset(2019, 6, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.False(TokenControle.Controleer(oud, Wortel, pki.Root).Geldig);

        // Rommel en extra bytes.
        Assert.False(TokenControle.Controleer(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x00 }, Wortel, pki.Root).Geldig);
        var token = tsa.Token(Wortel, null, TsaGedrag.Goed);
        Assert.False(TokenControle.Controleer(token.Append((byte)0).ToArray(), Wortel, pki.Root).Geldig);
    }

    [Fact]
    public void Eku_niet_kritiek_wordt_geweigerd()
    {
        using var pki = new TestPki(soort: TsaCert.EkuNietKritiek);
        var tsa = new TestTsa(pki, () => Nu);
        Assert.False(TokenControle.Controleer(tsa.Token(Wortel, null, TsaGedrag.Goed), Wortel, pki.Root).Geldig);
        Assert.Equal("EKU van de signer is niet kritiek", TokenControle.EkuFout(pki.Tsa));
    }

    [Fact]
    public void Eku_met_codesigning_wordt_geweigerd_ook_al_aanvaardt_TryDecode_het()
    {
        using var pki = new TestPki(soort: TsaCert.EkuMetCodeSigning);
        var tsa = new TestTsa(pki, () => Nu);
        var token = tsa.Token(Wortel, null, TsaGedrag.Goed);
        Assert.True(Rfc3161TimestampToken.TryDecode(token, out _, out _));
        Assert.Contains("niet alleen timeStamping", TokenControle.Controleer(token, Wortel, pki.Root).Fout);
    }

    [Fact]
    public void Zonder_accuracy_rekent_met_de_protocolconstante()
    {
        using var pki = new TestPki();
        var tsa = new TestTsa(pki, () => Nu);
        var g = TokenControle.Controleer(tsa.Token(Wortel, null, new TsaGedrag { ZonderAccuracy = true }), Wortel, pki.Root).Gegevens!;
        Assert.Null(g.AccuracyUs);
        Assert.Equal(Nu.ToUnixTimeMilliseconds() + 60_000, g.VerbintenisMs);
    }

    [Fact]
    public void GenTime_wordt_naar_boven_afgerond_op_ms()
    {
        var t = DateTimeOffset.FromUnixTimeMilliseconds(1000).AddTicks(1);
        Assert.Equal(1001, TokenControle.GenTimeMsNaarBoven(t));
        Assert.Equal(1000, TokenControle.GenTimeMsNaarBoven(DateTimeOffset.FromUnixTimeMilliseconds(1000)));
    }

    [Fact]
    public void Antwoord_rond_een_token_is_een_granted_TimeStampResp()
    {
        using var pki = new TestPki();
        var tsa = new TestTsa(pki, () => Nu);
        var nonce = new byte[] { 9, 8, 7 };
        var req = Rfc3161TimestampRequest.CreateFromHash(Wortel, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true);
        var token = tsa.Token(Wortel, nonce, TsaGedrag.Goed);
        var terug = req.ProcessResponse(TokenControle.Antwoord(token), out _);
        Assert.Equal(TokenControle.Tokenhash(token), TokenControle.Tokenhash(terug.AsSignedCms().Encode()));
    }

    // ---------------------------------------------------------------------------------------------- vertrouwen per dienst (review A1)

    [Fact]
    public void Tussen_ca_met_codesigning_eku_wordt_geweigerd_ook_met_gentime_een_jaar_terug()
    {
        // Aanval uit review A1: eigen root → CA met EKU codeSigning → TSA-certificaat. Zonder ApplicationPolicy telde dat.
        using var pki = new TestPki("Aanvaller", metTussen: true, tussenEku: "1.3.6.1.5.5.7.3.3");
        var tsa = new TestTsa(pki, () => Nu);
        var token = tsa.Token(Wortel, null, TsaGedrag.Goed, genTime: Nu.AddYears(-1));
        var u = TokenControle.Controleer(token, Wortel, pki.Root);
        Assert.False(u.Geldig);
        Assert.Contains("keten", u.Fout);
    }

    [Fact]
    public void Alleen_de_vastgepinde_tussen_ca_telt_onder_een_algemene_root()
    {
        using var echt = new TestPki("Echte TSA", metTussen: true, tussenEku: StempelConstanten.TimeStampingOid);
        using var ander = new TestPki("Andere CA", metTussen: true, onderRoot: echt.Root, tussenEku: StempelConstanten.TimeStampingOid);
        var vertrouwen = new TsaVertrouwen(echt.Root, [TsaVertrouwen.SpkiPin(echt.Tussen!)]);

        var goed = TokenControle.Controleer(new TestTsa(echt, () => Nu).Token(Wortel, null, TsaGedrag.Goed), Wortel, vertrouwen);
        Assert.True(goed.Geldig, goed.Fout);
        Assert.Equal([echt.Tsa.RawData, echt.Tussen!.RawData, echt.Root.RawData], goed.Gegevens!.Keten.Select(c => c.RawData));

        // Een andere CA onder dezelfde (publieke) root: met alleen het anker geldig, met de pin niet.
        var vals = new TestTsa(ander, () => Nu).Token(Wortel, null, TsaGedrag.Goed);
        Assert.True(TokenControle.Controleer(vals, Wortel, echt.Root).Geldig);
        Assert.Contains("vastgepinde tussen-CA", TokenControle.Controleer(vals, Wortel, vertrouwen).Fout);
        // Een pin zonder tussen-CA in de keten (signer direct onder het anker) telt ook niet.
        using var direct = new TestPki("Direct", onderRoot: echt.Root);
        Assert.False(TokenControle.Controleer(new TestTsa(direct, () => Nu).Token(Wortel, null, TsaGedrag.Goed), Wortel, vertrouwen).Geldig);
    }

    [Fact]
    public void Echte_tokens_met_de_ingebouwde_tussen_ca_pins()
    {
        var dc = TokenControle.Controleer(File.ReadAllBytes(Vector("digicert.tst")), Imprint("digicert.imprint"),
            new TsaVertrouwen(Cert("digicert-trusted-root-g4.pem"), ["6806f8c7f9c356a294a28796c4db6425d132ca877bf4fded0c2bb00e38807c28"]),
            [Cert("digicert-signer.pem"), Cert("digicert-ca.pem"), Cert("digicert-g4-kruis.pem")]);
        Assert.True(dc.Geldig, dc.Fout);
        Assert.Equal("6806f8c7f9c356a294a28796c4db6425d132ca877bf4fded0c2bb00e38807c28", TsaVertrouwen.SpkiPin(Cert("digicert-ca.pem")));
        var gs = TokenControle.Controleer(File.ReadAllBytes(Vector("globalsign.tst")), Imprint("globalsign.imprint"),
            new TsaVertrouwen(Cert("globalsign-root-r6.pem"), ["16b0d55042a7d9ceb2f1204aa64c65b3a9046e9ecf1bef5421f3d2be1bc5ffac"]),
            [Cert("globalsign-signer.pem"), Cert("globalsign-ca.pem"), Cert("globalsign-timestamping-root-r45.pem")]);
        Assert.True(gs.Geldig, gs.Fout);
        // Met de pin van een andere dienst: niet geldig.
        Assert.False(TokenControle.Controleer(File.ReadAllBytes(Vector("digicert.tst")), Imprint("digicert.imprint"),
            new TsaVertrouwen(Cert("digicert-trusted-root-g4.pem"), ["16b0d55042a7d9ceb2f1204aa64c65b3a9046e9ecf1bef5421f3d2be1bc5ffac"]),
            [Cert("digicert-signer.pem"), Cert("digicert-ca.pem")]).Geldig);
    }

    // ---------------------------------------------------------------------------------------------- echte tokens

    [Fact]
    public void Echte_FreeTSA_token()
    {
        var u = TokenControle.Controleer(File.ReadAllBytes(Vector("freetsa.tst")), Imprint("freetsa.imprint"), Cert("freetsa-cacert.pem"),
            [Cert("freetsa-tsa.pem")]);
        Assert.True(u.Geldig, u.Fout);
        var g = u.Gegevens!;
        Assert.Equal(500_000, g.AccuracyUs);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 19, 47, 51, 742, TimeSpan.Zero).ToUnixTimeMilliseconds(), g.GenTimeMs);
        Assert.Equal(964, File.ReadAllBytes(Vector("freetsa.tst")).Length);
        // Zonder het signer-certificaat: niet te controleren.
        Assert.False(TokenControle.Controleer(File.ReadAllBytes(Vector("freetsa.tst")), Imprint("freetsa.imprint"), Cert("freetsa-cacert.pem")).Geldig);
        // Met een ander anker: niet geldig.
        Assert.False(TokenControle.Controleer(File.ReadAllBytes(Vector("freetsa.tst")), Imprint("freetsa.imprint"), Cert("digicert-trusted-root-g4.pem"),
            [Cert("freetsa-tsa.pem")]).Geldig);
    }

    [Fact]
    public void Echte_DigiCert_token_ook_met_de_kruisgetekende_G4_erbij()
    {
        var token = File.ReadAllBytes(Vector("digicert.tst"));
        var extra = new[] { Cert("digicert-signer.pem"), Cert("digicert-ca.pem") };
        var u = TokenControle.Controleer(token, Imprint("digicert.imprint"), Cert("digicert-trusted-root-g4.pem"), extra);
        Assert.True(u.Geldig, u.Fout);
        Assert.Null(u.Gegevens!.AccuracyUs); // DigiCert heeft geen accuracy-veld
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 19, 48, 21, TimeSpan.Zero).ToUnixTimeMilliseconds(), u.Gegevens.GenTimeMs);

        // Het echte token bevatte ook de kruisgetekende G4 (onder DigiCert Assured ID Root CA). De keten moet bij het
        // vastgepinde zelfondertekende anker eindigen, op elk platform (open punt 8, §5.2).
        var metKruis = TokenControle.Controleer(token, Imprint("digicert.imprint"), Cert("digicert-trusted-root-g4.pem"),
            [.. extra, Cert("digicert-g4-kruis.pem")]);
        Assert.True(metKruis.Geldig, metKruis.Fout);
    }

    [Fact]
    public void Echte_GlobalSign_token()
    {
        var token = File.ReadAllBytes(Vector("globalsign.tst"));
        var extra = new[] { Cert("globalsign-signer.pem"), Cert("globalsign-ca.pem"), Cert("globalsign-timestamping-root-r45.pem") };
        var u = TokenControle.Controleer(token, Imprint("globalsign.imprint"), Cert("globalsign-root-r6.pem"), extra);
        Assert.True(u.Geldig, u.Fout);
        Assert.Equal(1_000_000, u.Gegevens!.AccuracyUs);
        Assert.Equal(1153, token.Length);
    }

    [Fact]
    public void Echte_FreeTSA_CRL()
    {
        var crl = Crl.Lees(File.ReadAllBytes(Vector("freetsa-root.crl.pem")));
        Assert.NotNull(crl);
        Assert.True(crl.IsVan(Cert("freetsa-cacert.pem")));
        Assert.False(crl.IsVan(Cert("digicert-trusted-root-g4.pem")));
        Assert.Null(crl.Van(Cert("freetsa-tsa.pem")));
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 12, 20, 32, TimeSpan.Zero), crl.ThisUpdate);
    }

    [Fact]
    public void Test_CRL_met_reden()
    {
        using var pki = new TestPki(crlUrl: "http://crl.test/root.crl");
        Assert.Equal(["http://crl.test/root.crl"], Crl.Distributiepunten(pki.Tsa));
        var bytes = pki.CrlMetIntrekking(X509RevocationReason.KeyCompromise, Nu, Nu.AddHours(1));
        var crl = Crl.Lees(bytes)!;
        Assert.True(crl.IsVan(pki.Root));
        var i = crl.Van(pki.Tsa);
        Assert.NotNull(i);
        Assert.Equal(IntrekReden.KeyCompromise, i.Reden);
        Assert.True(Crl.IsCompromittering(i.Reden));
        Assert.False(Crl.IsCompromittering(IntrekReden.Superseded));
    }
}
