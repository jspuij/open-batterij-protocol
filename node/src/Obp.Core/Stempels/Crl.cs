using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Core.Stempels;

/// <summary>Reden van intrekking (RFC 5280 §5.3.1).</summary>
public enum IntrekReden
{
    Unspecified = 0,
    KeyCompromise = 1,
    CaCompromise = 2,
    AffiliationChanged = 3,
    Superseded = 4,
    CessationOfOperation = 5,
    CertificateHold = 6,
    RemoveFromCrl = 8,
    PrivilegeWithdrawn = 9,
    AaCompromise = 10,
}

/// <summary>Eén ingetrokken certificaat in een CRL.</summary>
public sealed record Intrekking(BigInteger Serienummer, DateTimeOffset Datum, IntrekReden Reden);

/// <summary>
/// Een X.509-CRL (RFC 5280 §5), gelezen met <see cref="AsnReader"/> zodat ook de reden per certificaat beschikbaar is
/// (ontwerp tijdstempels §8.2, open punt 7).
/// </summary>
public sealed class Crl
{
    /// <summary>De verdeelpuntbeperking uit de CRL-extensie issuingDistributionPoint (RFC 5280 §5.2.5).</summary>
    public sealed record VerdeelPunt(IReadOnlyList<string> Urls, bool AlleenGebruikers, bool AlleenCas, bool SommigeRedenen, bool Indirect, bool AlleenAttributen);

    /// <summary>Waarom deze CRL niet bruikbaar is (delta-CRL, onbekende kritieke extensie, algoritmen verschillen), of null (review A2c).</summary>
    public string? Fout { get; private init; }

    /// <summary>De issuingDistributionPoint, of null.</summary>
    public VerdeelPunt? Idp { get; private init; }

    private Crl(byte[] tbs, string algoritme, byte[] handtekening, byte[] uitgever, DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate,
        IReadOnlyList<Intrekking> ingetrokken)
    {
        Tbs = tbs;
        Algoritme = algoritme;
        Handtekening = handtekening;
        Uitgever = uitgever;
        ThisUpdate = thisUpdate;
        NextUpdate = nextUpdate;
        Ingetrokken = ingetrokken;
    }

    public byte[] Tbs { get; }
    public string Algoritme { get; }
    public byte[] Handtekening { get; }

    /// <summary>DER van de Name van de uitgever.</summary>
    public byte[] Uitgever { get; }

    public DateTimeOffset ThisUpdate { get; }
    public DateTimeOffset? NextUpdate { get; }
    public IReadOnlyList<Intrekking> Ingetrokken { get; }

    /// <summary>Leest een CRL (DER of PEM); null als het geen geldige CRL is.</summary>
    public static Crl? Lees(byte[] bytes)
    {
        try
        {
            var der = bytes;
            if (bytes.Length > 0 && bytes[0] != 0x30)
            {
                var pem = System.Text.Encoding.ASCII.GetString(bytes);
                var f = PemEncoding.Find(pem);
                der = Convert.FromBase64String(pem[f.Base64Data]);
            }

            var r = new AsnReader(der, AsnEncodingRules.DER);
            var cl = r.ReadSequence();
            var tbsBytes = cl.PeekEncodedValue().ToArray();
            var tbs = cl.ReadSequence();
            var alg = cl.ReadSequence().ReadObjectIdentifier();
            var sig = cl.ReadBitString(out _);
            if (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) tbs.ReadInteger();
            var binnenAlg = tbs.ReadSequence().ReadObjectIdentifier(); // signature (binnen)
            string? fout = binnenAlg == alg ? null : $"handtekeningalgoritme binnen ({binnenAlg}) en buiten ({alg}) verschillen";
            var issuer = tbs.ReadEncodedValue().ToArray();
            var thisUpdate = Tijd(tbs);
            DateTimeOffset? nextUpdate = null;
            if (tbs.HasData && (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) || tbs.PeekTag().HasSameClassAndValue(Asn1Tag.GeneralizedTime)))
            {
                nextUpdate = Tijd(tbs);
            }

            var lijst = new List<Intrekking>();
            if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                var revoked = tbs.ReadSequence();
                while (revoked.HasData)
                {
                    var e = revoked.ReadSequence();
                    var serie = e.ReadInteger();
                    var datum = Tijd(e);
                    var reden = IntrekReden.Unspecified;
                    if (e.HasData)
                    {
                        var exts = e.ReadSequence();
                        while (exts.HasData)
                        {
                            var ext = exts.ReadSequence();
                            var oid = ext.ReadObjectIdentifier();
                            var kritiek = ext.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && ext.ReadBoolean();
                            var waarde = ext.ReadOctetString();
                            if (kritiek && oid is not ("2.5.29.21" or "2.5.29.24"))
                            {
                                fout ??= $"onbekende kritieke extensie {oid} bij een ingetrokken certificaat (bijvoorbeeld certificateIssuer)";
                            }

                            if (oid == "2.5.29.21")
                            {
                                var er = new AsnReader(waarde, AsnEncodingRules.DER);
                                reden = (IntrekReden)(int)er.ReadEnumeratedBytes().Span[^1];
                            }
                        }
                    }

                    lijst.Add(new Intrekking(serie, datum, reden));
                }
            }

            VerdeelPunt? idp = null;
            if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
            {
                var exts = tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
                while (exts.HasData)
                {
                    var ext = exts.ReadSequence();
                    var oid = ext.ReadObjectIdentifier();
                    var kritiek = ext.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && ext.ReadBoolean();
                    var waarde = ext.ReadOctetString();
                    switch (oid)
                    {
                        case "2.5.29.27":
                            fout ??= "delta-CRL (deltaCRLIndicator) wordt niet gebruikt";
                            break;
                        case "2.5.29.28":
                            idp = LeesIdp(waarde);
                            break;
                        case "2.5.29.20" or "2.5.29.35" or "2.5.29.46" or "1.3.6.1.5.5.7.1.1":
                            break; // crlNumber, AKI, freshestCRL, AIA
                        default:
                            if (kritiek) fout ??= $"onbekende kritieke CRL-extensie {oid}";
                            break;
                    }
                }
            }

            return new Crl(tbsBytes, alg, sig, issuer, thisUpdate, nextUpdate, lijst) { Fout = fout, Idp = idp };
        }
        catch (Exception e) when (e is AsnContentException or FormatException or ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    private static VerdeelPunt LeesIdp(byte[] waarde)
    {
        var r = new AsnReader(waarde, AsnEncodingRules.DER).ReadSequence();
        var urls = new List<string>();
        bool gebruikers = false, cas = false, redenen = false, indirect = false, attributen = false;
        while (r.HasData)
        {
            var tag = r.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific)
            {
                r.ReadEncodedValue();
                continue;
            }

            switch (tag.TagValue)
            {
                case 0:
                {
                    var dpn = r.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                    if (dpn.HasData && dpn.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                    {
                        var namen = dpn.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                        while (namen.HasData)
                        {
                            var t = namen.PeekTag();
                            if (t.TagClass == TagClass.ContextSpecific && t.TagValue == 6) urls.Add(namen.ReadCharacterString(UniversalTagNumber.IA5String, t));
                            else namen.ReadEncodedValue();
                        }
                    }
                    else
                    {
                        urls.Add("(relatieve naam)"); // nameRelativeToCRLIssuer: past nooit bij een URL
                    }

                    break;
                }

                case 1: gebruikers = r.ReadBoolean(tag); break;
                case 2: cas = r.ReadBoolean(tag); break;
                case 3: r.ReadEncodedValue(); redenen = true; break;
                case 4: indirect = r.ReadBoolean(tag); break;
                case 5: attributen = r.ReadBoolean(tag); break;
                default: r.ReadEncodedValue(); break;
            }
        }

        return new VerdeelPunt(urls, gebruikers, cas, redenen, indirect, attributen);
    }

    /// <summary>
    /// Mag deze CRL gebruikt worden voor <paramref name="cert"/> (review A2c)? Niet bij een <see cref="Fout"/>, en niet als de
    /// issuingDistributionPoint de reikwijdte beperkt op een manier die niet past: alleen sommige redenen, indirect, alleen
    /// attribuutcertificaten, alleen gebruikers terwijl het een CA is (of omgekeerd), of een verdeelpunt dat niet in de
    /// CRL-distributiepunten van het certificaat staat. Null als het past, anders de reden.
    /// </summary>
    public string? PastNiet(X509Certificate2 cert, bool isCa)
    {
        if (Fout is not null) return Fout;
        if (Idp is not { } i) return null;
        if (i.SommigeRedenen) return "CRL dekt maar een deel van de redenen (onlySomeReasons)";
        if (i.Indirect) return "indirecte CRL";
        if (i.AlleenAttributen) return "CRL alleen voor attribuutcertificaten";
        if (i.AlleenGebruikers && isCa) return "CRL alleen voor eindcertificaten, het certificaat is een CA";
        if (i.AlleenCas && !isCa) return "CRL alleen voor CA's, het certificaat is een eindcertificaat";
        if (i.Urls.Count > 0 && !i.Urls.Intersect(Distributiepunten(cert), StringComparer.Ordinal).Any()) return "verdeelpunt van de CRL hoort niet bij het certificaat";
        return null;
    }

    private static DateTimeOffset Tijd(AsnReader r) =>
        r.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? r.ReadUtcTime() : r.ReadGeneralizedTime();

    /// <summary>Is de CRL uitgegeven door <paramref name="uitgever"/> en klopt de handtekening?</summary>
    public bool IsVan(X509Certificate2 uitgever)
    {
        if (!uitgever.SubjectName.RawData.AsSpan().SequenceEqual(Uitgever)) return false;
        var hash = Algoritme switch
        {
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            _ => default,
        };
        if (hash == default) return false;
        try
        {
            if (Algoritme.StartsWith("1.2.840.113549", StringComparison.Ordinal))
            {
                using var rsa = uitgever.GetRSAPublicKey();
                return rsa is not null && rsa.VerifyData(Tbs, Handtekening, hash, RSASignaturePadding.Pkcs1);
            }

            using var ec = uitgever.GetECDsaPublicKey();
            return ec is not null && ec.VerifyData(Tbs, Handtekening, hash, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>De intrekking van <paramref name="cert"/> in deze CRL, of null.</summary>
    public Intrekking? Van(X509Certificate2 cert)
    {
        var serie = new BigInteger(cert.SerialNumberBytes.Span, isUnsigned: false, isBigEndian: true);
        return Ingetrokken.FirstOrDefault(i => i.Serienummer == serie);
    }

    /// <summary>
    /// Maakt deze reden alle tokens van de sleutel onbetrouwbaar, ongeacht genTime (§8.2)? <c>keyCompromise</c>,
    /// <c>cACompromise</c>, <c>aACompromise</c> en zonder reden (bij twijfel als compromittering).
    /// </summary>
    public static bool IsCompromittering(IntrekReden r) =>
        r is IntrekReden.KeyCompromise or IntrekReden.CaCompromise or IntrekReden.AaCompromise or IntrekReden.Unspecified;

    /// <summary>De CRL-distributiepunten (http/https) van een certificaat.</summary>
    public static IReadOnlyList<string> Distributiepunten(X509Certificate2 cert)
    {
        var ext = cert.Extensions["2.5.29.31"];
        if (ext is null) return [];
        var uit = new List<string>();
        try
        {
            var r = new AsnReader(ext.RawData, AsnEncodingRules.DER).ReadSequence();
            while (r.HasData)
            {
                var dp = r.ReadSequence();
                if (!dp.HasData || !dp.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) continue;
                var naam = dp.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                if (!naam.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) continue;
                var namen = naam.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                while (namen.HasData)
                {
                    var tag = namen.PeekTag();
                    if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 6)
                    {
                        var url = namen.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
                        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) uit.Add(url);
                    }
                    else
                    {
                        namen.ReadEncodedValue();
                    }
                }
            }
        }
        catch (AsnContentException)
        {
            return uit;
        }

        return uit;
    }
}
