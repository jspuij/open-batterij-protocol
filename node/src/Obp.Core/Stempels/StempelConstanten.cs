namespace Obp.Core.Stempels;

/// <summary>
/// Protocolconstanten van de tijdstempels (ontwerp tijdstempels, kop). Vast en niet configureerbaar: een leverancier
/// rekent met dezelfde waarden.
/// </summary>
public static class StempelConstanten
{
    /// <summary>Tijdige verbintenis na <c>q_einde</c> (v1 §7.4), in seconden.</summary>
    public const long VerbintenisTermijnS = 3600;

    /// <summary>Extra ruimte voor bronnen met vertraging (§6.1), in seconden (45 min).</summary>
    public const long VertragingMaxS = 2700;

    /// <summary>Accuracy van een token zonder accuracy-veld (§5.2), in seconden.</summary>
    public const long AccuracyOnbekendS = 60;

    /// <summary>Langste tijd tussen het bouwen van een stempel en zijn laatste token (§5.1, §9.4), in seconden.</summary>
    public const long HerpogingMaxS = 960;

    /// <summary>Grens voor kwartier q: een record telt als <c>vt_V(r) ≤ q_einde + GrensNaS</c> (105 min).</summary>
    public const long GrensNaS = VerbintenisTermijnS + VertragingMaxS;

    /// <summary>Formaat van het kopblad (sleutel 1).</summary>
    public const ulong KopFormaat = 1;

    /// <summary>Formaat van een bewijs (sleutel 0).</summary>
    public const string BewijsFormaat = "obp-bewijs/1";

    /// <summary>Deelsleutel van een ongekoppeld apparaat: <c>"apparaat:" ‖ device_id</c>.</summary>
    public const string ApparaatDeelPrefix = "apparaat:";

    /// <summary>OID van id-ct-TSTInfo (RFC 3161).</summary>
    public const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";

    /// <summary>OID van id-kp-timeStamping.</summary>
    public const string TimeStampingOid = "1.3.6.1.5.5.7.3.8";

    /// <summary>OID van SHA-256.</summary>
    public const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    /// <summary>OID van de qcStatements-extensie (RFC 3739).</summary>
    public const string QcStatementsOid = "1.3.6.1.5.5.7.1.3";

    /// <summary>ETSI EN 319 422 esi4-qtstStatement-1: het token is gekwalificeerd volgens de TSA.</summary>
    public const string QtstStatementOid = "0.4.0.19422.1.1";

    /// <summary>Accuracy in µs waarmee gerekend wordt: de waarde uit het token, of <see cref="AccuracyOnbekendS"/>.</summary>
    public static long AccuracyUs(long? accuracyUs) => accuracyUs ?? AccuracyOnbekendS * 1_000_000;

    /// <summary>
    /// Verbintenistijd van één token (§6.1): <c>genTime + accuracy</c> in ms, naar boven afgerond (de strenge kant).
    /// <paramref name="genTimeMs"/> is zelf al naar boven afgerond op ms.
    /// </summary>
    public static long VerbintenisMs(long genTimeMs, long? accuracyUs) => genTimeMs + (AccuracyUs(accuracyUs) + 999) / 1000;
}
