using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Core.Stempels;

/// <summary>Wat er uit een gecontroleerd token komt.</summary>
/// <param name="TokenZonderCertificaten">De TimeStampToken (CMS ContentInfo) zonder certificaten.</param>
/// <param name="Tokenhash">SHA-256 over de TSTInfo-bytes (eContent), §3.2.</param>
/// <param name="GenTimeMs">genTime in Unix-ms, naar boven afgerond op hele ms.</param>
/// <param name="AccuracyUs">Accuracy uit de TSTInfo, of null als het veld ontbreekt.</param>
/// <param name="Certificaten">Signer en tussenliggende certificaten uit het token en de meegegeven extra's (zonder het anker).</param>
/// <param name="QcStatement">Draagt de TSTInfo het ETSI qcStatement <c>esi4-qtstStatement-1</c>?</param>
public sealed record TokenGegevens(
    byte[] TokenZonderCertificaten,
    byte[] Tokenhash,
    DateTimeOffset GenTime,
    long GenTimeMs,
    long? AccuracyUs,
    string Policy,
    byte[] Serienummer,
    byte[] Nonce,
    byte[] Imprint,
    X509Certificate2 Signer,
    IReadOnlyList<X509Certificate2> Certificaten,
    bool QcStatement)
{
    /// <summary>De gevalideerde keten op genTime: signer eerst, anker als laatste (voor de intrekkingscontrole, A2).</summary>
    public IReadOnlyList<X509Certificate2> Keten { get; init; } = [];

    /// <summary><c>genTime + accuracy</c> in ms (met <see cref="StempelConstanten.AccuracyOnbekendS"/> zonder accuracy).</summary>
    public long VerbintenisMs => StempelConstanten.VerbintenisMs(GenTimeMs, AccuracyUs);

    /// <summary>SHA-256 van het DER van het signer-certificaat.</summary>
    public byte[] SignerHash => SHA256.HashData(Signer.RawData);
}

/// <summary>
/// Wat een controleur voor één dienst vertrouwt (ontwerp tijdstempels §10, reviewverwerking bouw A1): het anker, plus
/// de SPKI-SHA-256 (hex) van TSA-specifieke tussen-CA's waarvan er één in de gevalideerde keten moet zitten. Een lege
/// lijst betekent dat het anker zelf TSA-specifiek is (FreeTSA): een algemene publieke root zonder pin is te ruim,
/// want elke CA eronder kan dan een TSA-certificaat uitgeven.
/// </summary>
public sealed record TsaVertrouwen(X509Certificate2 Anker, IReadOnlyList<string> TussenPins)
{
    /// <summary>Alleen het anker (het anker is zelf TSA-specifiek).</summary>
    public static TsaVertrouwen AlleenAnker(X509Certificate2 anker) => new(anker, []);

    /// <summary>SHA-256 (hex, kleine letters) over de SubjectPublicKeyInfo van een certificaat.</summary>
    public static string SpkiPin(X509Certificate2 c) => Convert.ToHexStringLower(SHA256.HashData(c.PublicKey.ExportSubjectPublicKeyInfo()));
}

/// <summary>Uitkomst van een controle: <see cref="Gegevens"/> bij succes, anders <see cref="Fout"/>.</summary>
public sealed record TokenUitkomst(TokenGegevens? Gegevens, string? Fout)
{
    public bool Geldig => Gegevens is not null;

    public static TokenUitkomst Mis(string fout) => new(null, fout);
}

/// <summary>
/// Controle van een RFC 3161-token (ontwerp tijdstempels §5.2 en §9.4), behalve de klokmarge: envelop, EKU, handtekening en
/// keten naar het vastgepinde anker op <c>genTime</c>, zonder systeemtrust en zonder downloads. Gedeeld door het
/// knooppunt (bij ontvangst) en de referentieverifier.
/// </summary>
public static class TokenControle
{
    /// <summary>
    /// Controleert een token over <paramref name="wortel"/>. <paramref name="anker"/> is het enige vertrouwde
    /// rootcertificaat; <paramref name="extra"/> zijn certificaten die niet in het token zitten (bij een token zonder
    /// certificaten: signer en tussen-CA's).
    /// </summary>
    public static TokenUitkomst Controleer(ReadOnlyMemory<byte> token, ReadOnlySpan<byte> wortel, X509Certificate2 anker,
        IEnumerable<X509Certificate2>? extra = null) => Controleer(token, wortel, TsaVertrouwen.AlleenAnker(anker), extra);

    /// <summary>
    /// Als hierboven, met het vertrouwen van de dienst: anker en tussen-CA-pins. De keten moet op genTime naar het anker
    /// lopen, voor id-kp-timeStamping geldig zijn (ApplicationPolicy, voor elk certificaat met een EKU) en, als er pins
    /// zijn, een tussen-CA met een van die pins bevatten.
    /// </summary>
    public static TokenUitkomst Controleer(ReadOnlyMemory<byte> token, ReadOnlySpan<byte> wortel, TsaVertrouwen vertrouwen,
        IEnumerable<X509Certificate2>? extra = null)
    {
        var anker = vertrouwen.Anker;
        Rfc3161TimestampToken? tst;
        SignedCms cms;
        try
        {
            if (!Rfc3161TimestampToken.TryDecode(token, out tst, out var gelezen) || tst is null)
            {
                return TokenUitkomst.Mis("geen geldig RFC 3161-token (envelop, ESS of EKU van de signer)");
            }

            if (gelezen != token.Length) return TokenUitkomst.Mis("extra bytes na het token");
            cms = new SignedCms();
            cms.Decode(token.Span);
        }
        catch (CryptographicException e)
        {
            return TokenUitkomst.Mis($"token niet te lezen: {e.Message}");
        }

        // Envelop (§5.2).
        if (cms.ContentInfo.ContentType.Value != StempelConstanten.TstInfoOid) return TokenUitkomst.Mis("content-type is geen id-ct-TSTInfo");
        if (cms.SignerInfos.Count != 1) return TokenUitkomst.Mis($"verwacht precies één SignerInfo, gevonden {cms.SignerInfos.Count}");
        var info = tst.TokenInfo;
        if (info.Version != 1) return TokenUitkomst.Mis($"TSTInfo-versie {info.Version} ≠ 1");
        if (info.HashAlgorithmId.Value != StempelConstanten.Sha256Oid) return TokenUitkomst.Mis("imprint-algoritme is geen SHA-256");
        if (!info.GetMessageHash().Span.SequenceEqual(wortel)) return TokenUitkomst.Mis("imprint is niet de wortel");
        var qc = false;
        foreach (var ext in info.GetExtensions().Cast<X509Extension>())
        {
            if (ext.Oid?.Value == StempelConstanten.QcStatementsOid)
            {
                qc = BevatQtst(ext.RawData);
                if (ext.Critical) return TokenUitkomst.Mis("kritieke qcStatements-extensie");
            }
            else if (ext.Critical)
            {
                return TokenUitkomst.Mis($"onbekende kritieke extensie {ext.Oid?.Value}");
            }
        }

        // Handtekening, met de certificaten uit het token en de extra's als kandidaten.
        var kandidaten = new X509Certificate2Collection();
        foreach (var c in cms.Certificates) kandidaten.Add(c);
        if (extra is not null)
        {
            foreach (var c in extra) kandidaten.Add(c);
        }

        if (!tst.VerifySignatureForHash(wortel, HashAlgorithmName.SHA256, out var signer, kandidaten) || signer is null)
        {
            return TokenUitkomst.Mis("handtekening klopt niet of signer-certificaat ontbreekt");
        }

        // EKU: alleen id-kp-timeStamping, kritiek (RFC 3161 §2.3). TryDecode aanvaardt ook {timeStamping, codeSigning}.
        if (EkuFout(signer) is { } eku) return TokenUitkomst.Mis(eku);

        // Keten naar het anker van deze dienst, op genTime.
        var genTime = info.Timestamp;
        if (KetenFout(signer, vertrouwen, kandidaten, genTime, out var ketenElementen) is { } keten) return TokenUitkomst.Mis(keten);

        var certificaten = new List<X509Certificate2>();
        foreach (var c in kandidaten)
        {
            if (c.RawData.AsSpan().SequenceEqual(anker.RawData)) continue;
            if (certificaten.Any(x => x.RawData.AsSpan().SequenceEqual(c.RawData))) continue;
            certificaten.Add(c);
        }

        long? accuracy = info.AccuracyInMicroseconds is { } a ? checked((long)a) : null;
        var genMs = GenTimeMsNaarBoven(genTime);
        return new TokenUitkomst(new TokenGegevens(
            ZonderCertificaten(cms), SHA256.HashData(cms.ContentInfo.Content), genTime, genMs, accuracy, info.PolicyId.Value ?? "",
            info.GetSerialNumber().ToArray(), info.GetNonce()?.ToArray() ?? [], info.GetMessageHash().ToArray(), signer, certificaten, qc)
        {
            Keten = ketenElementen,
        }, null);
    }

    /// <summary>genTime in ms, naar boven afgerond (de strenge kant voor <c>genTime + accuracy</c>).</summary>
    public static long GenTimeMsNaarBoven(DateTimeOffset t)
    {
        var ticks = t.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        return ticks / TimeSpan.TicksPerMillisecond + (ticks % TimeSpan.TicksPerMillisecond > 0 ? 1 : 0);
    }

    /// <summary>Het token zonder certificaten (§8.2); de handtekening blijft geldig.</summary>
    public static byte[] ZonderCertificaten(SignedCms cms)
    {
        var kopie = new SignedCms();
        kopie.Decode(cms.Encode());
        foreach (var c in kopie.Certificates.Cast<X509Certificate2>().ToList()) kopie.RemoveCertificate(c);
        return kopie.Encode();
    }

    /// <summary>Tokenhash van een token: SHA-256 over de TSTInfo (eContent), los van meegestuurde certificaten.</summary>
    public static byte[] Tokenhash(ReadOnlyMemory<byte> token)
    {
        var cms = new SignedCms();
        cms.Decode(token.Span);
        return SHA256.HashData(cms.ContentInfo.Content);
    }

    /// <summary>Een TimeStampResp (status granted) rond een token, voor <c>openssl ts -reply</c> (§9.2).</summary>
    public static byte[] Antwoord(ReadOnlySpan<byte> token)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            using (w.PushSequence()) w.WriteInteger(0);
            w.WriteEncodedValue(token);
        }

        return w.Encode();
    }

    /// <summary>Null als de EKU precies {id-kp-timeStamping} en kritiek is; anders de fout.</summary>
    public static string? EkuFout(X509Certificate2 signer)
    {
        var eku = signer.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToList();
        if (eku.Count != 1) return "signer-certificaat zonder (of met meer dan één) EKU-extensie";
        if (!eku[0].Critical) return "EKU van de signer is niet kritiek";
        var oids = eku[0].EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value).ToList();
        if (oids.Count != 1 || oids[0] != StempelConstanten.TimeStampingOid) return $"EKU van de signer is niet alleen timeStamping ({string.Join(", ", oids)})";
        return null;
    }

    /// <summary>
    /// Keten van <paramref name="signer"/> naar <paramref name="anker"/> op <paramref name="tijd"/>: alleen dat anker
    /// vertrouwd (geen systeemtrust), geen downloads (AIA), intrekking apart (§8.2). Een tweede certificaat met hetzelfde
    /// onderwerp en dezelfde sleutel als het anker (een kruisgetekende variant, zoals DigiCert Trusted Root G4 onder
    /// Assured ID) gaat niet mee als kandidaat, zodat de keten op elk platform bij het vastgepinde anker eindigt.
    /// </summary>
    public static string? KetenFout(X509Certificate2 signer, X509Certificate2 anker, X509Certificate2Collection kandidaten, DateTimeOffset tijd) =>
        KetenFout(signer, TsaVertrouwen.AlleenAnker(anker), kandidaten, tijd, out _);

    /// <summary>Als hierboven, met ApplicationPolicy timeStamping en de tussen-CA-pins; geeft de gevalideerde keten terug.</summary>
    public static string? KetenFout(X509Certificate2 signer, TsaVertrouwen vertrouwen, X509Certificate2Collection kandidaten, DateTimeOffset tijd,
        out IReadOnlyList<X509Certificate2> keten)
    {
        keten = [];
        var anker = vertrouwen.Anker;
        using var chain = new X509Chain();
        var p = chain.ChainPolicy;
        p.ApplicationPolicy.Add(new Oid(StempelConstanten.TimeStampingOid));
        p.TrustMode = X509ChainTrustMode.CustomRootTrust;
        p.CustomTrustStore.Add(anker);
        p.DisableCertificateDownloads = true;
        p.RevocationMode = X509RevocationMode.NoCheck;
        p.VerificationTime = tijd.LocalDateTime;
        p.VerificationTimeIgnored = false;
        var ankerSleutel = anker.PublicKey.EncodedKeyValue.RawData;
        foreach (var c in kandidaten)
        {
            if (c.RawData.AsSpan().SequenceEqual(signer.RawData)) continue;
            if (c.SubjectName.RawData.AsSpan().SequenceEqual(anker.SubjectName.RawData) &&
                c.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(ankerSleutel)) continue;
            p.ExtraStore.Add(c);
        }

        if (!chain.Build(signer))
        {
            var status = string.Join(", ", chain.ChainStatus.Select(s => s.Status.ToString()).Distinct());
            return $"keten naar het anker klopt niet op genTime ({status})";
        }

        var elementen = chain.ChainElements.Select(e => e.Certificate).ToList();
        if (!elementen[^1].RawData.AsSpan().SequenceEqual(anker.RawData)) return "keten eindigt niet bij het vastgepinde anker";
        if (vertrouwen.TussenPins.Count > 0 && !elementen.Skip(1).SkipLast(1).Any(c => vertrouwen.TussenPins.Contains(TsaVertrouwen.SpkiPin(c))))
        {
            return "geen vastgepinde tussen-CA van deze dienst in de keten";
        }

        keten = elementen;
        return null;
    }

    /// <summary>Bevat een qcStatements-extensie (SEQUENCE OF QCStatement) het statement esi4-qtstStatement-1?</summary>
    private static bool BevatQtst(byte[] raw)
    {
        try
        {
            var r = new AsnReader(raw, AsnEncodingRules.DER);
            var seq = r.ReadSequence();
            while (seq.HasData)
            {
                var st = seq.ReadSequence();
                if (st.ReadObjectIdentifier() == StempelConstanten.QtstStatementOid) return true;
            }
        }
        catch (AsnContentException)
        {
            return false;
        }

        return false;
    }

    /// <summary>Leest een PEM- of DER-certificaat.</summary>
    public static X509Certificate2 LaadCertificaat(byte[] bytes) =>
        bytes.Length > 0 && bytes[0] == 0x30 ? X509CertificateLoader.LoadCertificate(bytes) : X509Certificate2.CreateFromPem(System.Text.Encoding.ASCII.GetString(bytes));
}
