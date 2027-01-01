using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Obp.Tests.Gedeeld;

/// <summary>Een intrekking in een <see cref="TestCrl"/>.</summary>
/// <param name="CertificateIssuerKritiek">Zet een kritieke certificateIssuer-extensie bij deze intrekking (indirecte CRL).</param>
public sealed record TestIntrekking(X509Certificate2 Cert, DateTimeOffset Datum, X509RevocationReason? Reden, bool CertificateIssuerKritiek = false);

/// <summary>
/// Bouwt een CRL met de hand (ECDSA-uitgever met privésleutel), zodat tests ook CRL's kunnen maken die
/// <see cref="CertificateRevocationListBuilder"/> niet maakt: delta-CRL's, een issuingDistributionPoint, onbekende kritieke
/// extensies en een ander handtekeningalgoritme binnen dan buiten (review A2).
/// </summary>
public static class TestCrl
{
    public const string EcdsaSha256 = "1.2.840.10045.4.3.2";
    public const string EcdsaSha384 = "1.2.840.10045.4.3.3";

    public static byte[] Bouw(X509Certificate2 uitgever, DateTimeOffset thisUpdate, IEnumerable<TestIntrekking>? intrekkingen = null, bool delta = false,
        IReadOnlyList<string>? idpUrls = null, bool idpAlleenCas = false, bool idpAlleenGebruikers = false, string? onbekendKritiek = null,
        string binnenAlg = EcdsaSha256)
    {
        using var key = uitgever.GetECDsaPrivateKey() ?? throw new ArgumentException("uitgever zonder ECDSA-privésleutel");
        var tbs = new AsnWriter(AsnEncodingRules.DER);
        using (tbs.PushSequence())
        {
            tbs.WriteInteger(1);
            Alg(tbs, binnenAlg);
            tbs.WriteEncodedValue(uitgever.SubjectName.RawData);
            tbs.WriteUtcTime(thisUpdate);
            tbs.WriteUtcTime(thisUpdate.AddDays(30));
            var lijst = intrekkingen?.ToList() ?? [];
            if (lijst.Count > 0)
            {
                using (tbs.PushSequence())
                {
                    foreach (var i in lijst)
                    {
                        using (tbs.PushSequence())
                        {
                            tbs.WriteInteger(new BigInteger(i.Cert.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true));
                            tbs.WriteUtcTime(i.Datum);
                            if (i.Reden is not null || i.CertificateIssuerKritiek)
                            {
                                using (tbs.PushSequence())
                                {
                                    if (i.Reden is { } r)
                                    {
                                        var w = new AsnWriter(AsnEncodingRules.DER);
                                        w.WriteEnumeratedValue(r);
                                        Extensie(tbs, "2.5.29.21", false, w.Encode());
                                    }

                                    if (i.CertificateIssuerKritiek)
                                    {
                                        var w = new AsnWriter(AsnEncodingRules.DER);
                                        using (w.PushSequence())
                                        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, true)))
                                        {
                                            w.WriteEncodedValue(uitgever.SubjectName.RawData);
                                        }

                                        Extensie(tbs, "2.5.29.29", true, w.Encode());
                                    }
                                }
                            }
                        }
                    }
                }
            }

            var exts = new List<(string, bool, byte[])>();
            if (delta)
            {
                var w = new AsnWriter(AsnEncodingRules.DER);
                w.WriteInteger(1);
                exts.Add(("2.5.29.27", true, w.Encode()));
            }

            if (idpUrls is not null || idpAlleenCas || idpAlleenGebruikers)
            {
                var w = new AsnWriter(AsnEncodingRules.DER);
                using (w.PushSequence())
                {
                    if (idpUrls is not null)
                    {
                        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                        {
                            foreach (var u in idpUrls) w.WriteCharacterString(UniversalTagNumber.IA5String, u, new Asn1Tag(TagClass.ContextSpecific, 6));
                        }
                    }

                    if (idpAlleenGebruikers) w.WriteBoolean(true, new Asn1Tag(TagClass.ContextSpecific, 1));
                    if (idpAlleenCas) w.WriteBoolean(true, new Asn1Tag(TagClass.ContextSpecific, 2));
                }

                exts.Add(("2.5.29.28", true, w.Encode()));
            }

            if (onbekendKritiek is not null)
            {
                var w = new AsnWriter(AsnEncodingRules.DER);
                w.WriteNull();
                exts.Add((onbekendKritiek, true, w.Encode()));
            }

            if (exts.Count > 0)
            {
                using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                using (tbs.PushSequence())
                {
                    foreach (var (oid, kritiek, waarde) in exts) Extensie(tbs, oid, kritiek, waarde);
                }
            }
        }

        var tbsBytes = tbs.Encode();
        var sig = key.SignData(tbsBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var crl = new AsnWriter(AsnEncodingRules.DER);
        using (crl.PushSequence())
        {
            crl.WriteEncodedValue(tbsBytes);
            Alg(crl, EcdsaSha256);
            crl.WriteBitString(sig);
        }

        return crl.Encode();
    }

    private static void Alg(AsnWriter w, string oid)
    {
        using (w.PushSequence()) w.WriteObjectIdentifier(oid);
    }

    private static void Extensie(AsnWriter w, string oid, bool kritiek, byte[] waarde)
    {
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier(oid);
            if (kritiek) w.WriteBoolean(true);
            w.WriteOctetString(waarde);
        }
    }
}
