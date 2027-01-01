using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.Sqlite;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Stempels;

namespace Obp.Node.Storage;

/// <summary>Een opgeslagen stempel (<c>stempels</c>) met de primaire diensten en <c>store_id</c> uit zijn kopblad.</summary>
public sealed record StempelInfo(long Volgnummer, long Kwartier, long GebouwdOp, byte[] Wortel, long? Vorige, int Aantal,
    IReadOnlyList<string> Primair, byte[] StoreId);

/// <summary>Een bewaard token (<c>stempel_tokens</c>).</summary>
public sealed record TokenRij(long Id, long Volgnummer, string Dienst, string Rol, string Url, byte[] Token, byte[] Tokenhash, long GenTime,
    long? AccuracyUs, string Policy, byte[] Serienummer, byte[] Signer, long Ontvangen, string Status, long Verzonden)
{
    public bool Geldig => Status == "geldig";

    /// <summary><c>genTime + accuracy</c> (ms), met <see cref="StempelConstanten.AccuracyOnbekendS"/> zonder accuracy.</summary>
    public long VerbintenisMs => StempelConstanten.VerbintenisMs(GenTime, AccuracyUs);
}

/// <summary>Een regel uit het logboek <c>stempel_pogingen</c>.</summary>
public sealed record PogingRij(long Volgnummer, string Dienst, string Url, long Tijd, int? Http, string Uitkomst, string? Detail);

/// <summary>Een opgeslagen blad met zijn plaats.</summary>
public sealed record BladRij(long Volgnummer, string Deel, int Idx, string Soort, byte[] Blad);

public sealed partial class RecordStore
{
    /// <summary>Aan als de beheerder stempels aanzette (configuratie); stuurt alleen de aanvaardingsregels van versies (§7.3, §7.4).</summary>
    public bool StempelsAan { get; set; }

    /// <summary>Test-haak: wordt aangeroepen binnen de schrijfvergrendeling van <see cref="BouwStempel"/>.</summary>
    internal Action? NaVergrendeling { get; set; }

    /// <summary>Gelden de regels van stempels voor nieuwe versies: stempels aan, of er is ooit een stempel gebouwd.</summary>
    public bool StempelregelsActief() => StempelsAan || HeeftStempels();

    public bool HeeftStempels()
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT 1 FROM stempels LIMIT 1");
        return q.ExecuteScalar() is not null;
    }

    /// <summary>Is er ooit een token met status <c>geldig</c> ontvangen?</summary>
    public bool OoitGeslaagd()
    {
        using var c = Open();
        return OoitGeslaagd(c);
    }

    private static bool OoitGeslaagd(SqliteConnection c)
    {
        using var q = Cmd(c, "SELECT 1 FROM stempel_tokens WHERE status = 'geldig' LIMIT 1");
        return q.ExecuteScalar() is not null;
    }

    public byte[] StoreIdBytes => Convert.FromHexString(StoreId);

    // ================================================================================================ lezen

    private static StempelInfo LeesStempel(SqliteConnection c, SqliteDataReader rd)
    {
        var vn = rd.GetInt64(0);
        var kop = Kop(c, vn);
        return new StempelInfo(vn, rd.GetInt64(1), rd.GetInt64(2), (byte[])rd[3], rd.IsDBNull(4) ? null : rd.GetInt64(4), rd.GetInt32(5),
            kop.Primair, kop.StoreId);
    }

    private static KopBlad Kop(SqliteConnection c, long volgnummer)
    {
        using var q = Cmd(c, "SELECT blad FROM stempel_bladen WHERE volgnummer=$v AND deel='' AND soort='kop'", ("$v", volgnummer));
        return (KopBlad)Blad.Decode((byte[])q.ExecuteScalar()!);
    }

    private const string StempelKolommen = "volgnummer, kwartier, gebouwd_op, wortel, vorige, aantal";

    public StempelInfo? LaatsteStempel()
    {
        using var c = Open();
        return LaatsteStempel(c);
    }

    private static StempelInfo? LaatsteStempel(SqliteConnection c)
    {
        using var q = Cmd(c, $"SELECT {StempelKolommen} FROM stempels ORDER BY volgnummer DESC LIMIT 1");
        using var rd = q.ExecuteReader();
        return rd.Read() ? LeesStempel(c, rd) : null;
    }

    public StempelInfo? Stempel(long volgnummer)
    {
        using var c = Open();
        using var q = Cmd(c, $"SELECT {StempelKolommen} FROM stempels WHERE volgnummer=$v", ("$v", volgnummer));
        using var rd = q.ExecuteReader();
        return rd.Read() ? LeesStempel(c, rd) : null;
    }

    /// <summary>Stempels met <c>kwartier</c> in [<paramref name="van"/>, <paramref name="tot"/>) (Unix-s).</summary>
    public IReadOnlyList<StempelInfo> Stempels(long van, long tot)
    {
        using var c = Open();
        using var q = Cmd(c, $"SELECT {StempelKolommen} FROM stempels WHERE kwartier >= $a AND kwartier < $b ORDER BY volgnummer", ("$a", van), ("$b", tot));
        using var rd = q.ExecuteReader();
        var l = new List<StempelInfo>();
        while (rd.Read()) l.Add(LeesStempel(c, rd));
        return l;
    }

    private const string TokenKolommen =
        "id, volgnummer, dienst, rol, url, token, tokenhash, gen_time, accuracy_us, policy, serienummer, signer, ontvangen, status, COALESCE(verzonden, ontvangen)";

    private static TokenRij LeesToken(SqliteDataReader rd) => new(rd.GetInt64(0), rd.GetInt64(1), rd.GetString(2), rd.GetString(3), rd.GetString(4),
        (byte[])rd[5], (byte[])rd[6], rd.GetInt64(7), rd.IsDBNull(8) ? null : rd.GetInt64(8), rd.GetString(9), (byte[])rd[10], (byte[])rd[11],
        rd.GetInt64(12), rd.GetString(13), rd.GetInt64(14));

    /// <summary>Het laatst bewaarde token (hoogste id), eventueel alleen geldige.</summary>
    public TokenRij? LaatsteToken(bool alleenGeldig)
    {
        using var c = Open();
        using var q = Cmd(c, $"SELECT {TokenKolommen} FROM stempel_tokens {(alleenGeldig ? "WHERE status = 'geldig'" : "")} ORDER BY id DESC LIMIT 1");
        using var rd = q.ExecuteReader();
        return rd.Read() ? LeesToken(rd) : null;
    }

    public IReadOnlyList<TokenRij> Tokens(long volgnummer)
    {
        using var c = Open();
        return Tokens(c, volgnummer);
    }

    private static List<TokenRij> Tokens(SqliteConnection c, long volgnummer)
    {
        using var q = Cmd(c, $"SELECT {TokenKolommen} FROM stempel_tokens WHERE volgnummer=$v ORDER BY id", ("$v", volgnummer));
        using var rd = q.ExecuteReader();
        var l = new List<TokenRij>();
        while (rd.Read()) l.Add(LeesToken(rd));
        return l;
    }

    public TokenRij? Token(long id)
    {
        using var c = Open();
        using var q = Cmd(c, $"SELECT {TokenKolommen} FROM stempel_tokens WHERE id=$i", ("$i", id));
        using var rd = q.ExecuteReader();
        return rd.Read() ? LeesToken(rd) : null;
    }

    public IReadOnlyList<PogingRij> Pogingen(long volgnummer)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT volgnummer, dienst, url, tijd, http, uitkomst, detail FROM stempel_pogingen WHERE volgnummer=$v ORDER BY id", ("$v", volgnummer));
        using var rd = q.ExecuteReader();
        var l = new List<PogingRij>();
        while (rd.Read())
        {
            l.Add(new PogingRij(rd.GetInt64(0), rd.GetString(1), rd.GetString(2), rd.GetInt64(3), rd.IsDBNull(4) ? null : rd.GetInt32(4),
                rd.GetString(5), rd.IsDBNull(6) ? null : rd.GetString(6)));
        }

        return l;
    }

    public IReadOnlyList<BladRij> Bladen(long volgnummer)
    {
        using var c = Open();
        return Bladen(c, volgnummer);
    }

    private static List<BladRij> Bladen(SqliteConnection c, long volgnummer)
    {
        using var q = Cmd(c, "SELECT volgnummer, deel, idx, soort, blad FROM stempel_bladen WHERE volgnummer=$v ORDER BY deel, idx", ("$v", volgnummer));
        using var rd = q.ExecuteReader();
        var l = new List<BladRij>();
        while (rd.Read()) l.Add(new BladRij(rd.GetInt64(0), rd.GetString(1), rd.GetInt32(2), rd.GetString(3), (byte[])rd[4]));
        return l;
    }

    /// <summary>De boom van een stempel uit de opgeslagen bladen.</summary>
    public StempelBoom? Boom(long volgnummer)
    {
        var bladen = Bladen(volgnummer);
        if (bladen.Count == 0) return null;
        return StempelBoom.UitBladen(bladen.GroupBy(b => b.Deel).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Idx).Select(b => b.Blad).ToList()));
    }

    /// <summary>Per dienstnaam de url's waaronder tokens zijn bewaard (herkennen van hergebruikte namen, §10).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DienstUrls()
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT DISTINCT dienst, url FROM stempel_tokens");
        using var rd = q.ExecuteReader();
        var d = new Dictionary<string, List<string>>();
        while (rd.Read())
        {
            if (!d.TryGetValue(rd.GetString(0), out var l)) d[rd.GetString(0)] = l = [];
            l.Add(rd.GetString(1));
        }

        return d.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value);
    }

    // ================================================================================================ bouwen

    /// <summary>
    /// Bouwt de volgende stempel voor kwartier <paramref name="kwartier"/> (<c>q_einde</c>, Unix-s) en slaat hem op, in één
    /// <c>BEGIN IMMEDIATE</c>-transactie (§5.1): de laatste stempel lezen, ongedekte eilandtoppen en versies bepalen, bladen en
    /// wortel berekenen, <c>stempels</c> en <c>stempel_bladen</c> schrijven. Null als er geen keten- of versieblad is (dan
    /// wordt er geen volgnummer gebruikt). <paramref name="primair"/> staat in het kopblad en bepaalt wat "gedekt" is.
    /// </summary>
    public StempelInfo? BouwStempel(long kwartier, IReadOnlyList<string> primair)
    {
        // Review B4: zonder primaire dienst dekt geen enkel token iets; zo'n stempel wordt nooit gebouwd.
        if (primair.Count == 0) throw new ArgumentException("een stempel vraagt minstens één primaire dienst", nameof(primair));
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false); // BEGIN IMMEDIATE: meteen de schrijfvergrendeling
        NaVergrendeling?.Invoke();
        var vorigeStempel = LaatsteStempel(c);
        // Review B14: de laatste stempel binnen de vergrendeling gelezen; een gelijktijdige bouwer die al dit (of een later)
        // kwartier stempelde, wint. Uitzondering (review B2): een stempel die "later" gebouwd is dan de klok nu aangeeft en geen
        // geldig token heeft, komt van een vooruitgesprongen klok en is opgegeven; daarna mag een eerder kwartier.
        var toekomst = vorigeStempel is not null && vorigeStempel.GebouwdOp > Now && !Tokens(c, vorigeStempel.Volgnummer).Any(t => t.Geldig);
        if (vorigeStempel is not null && vorigeStempel.Kwartier >= kwartier && !toekomst)
        {
            tx.Rollback();
            return null;
        }

        var p = primair.Order(StringComparer.Ordinal).ToList();
        var bladen = new List<(string Deel, Blad Blad)>();

        // Koppelingen: deelsleutel per apparaat (een koppeling verandert nooit).
        var koppeling = new Dictionary<string, (string Inst, long Aangemaakt)>();
        using (var q = Cmd(c, "SELECT device_id, installatie_id, aangemaakt FROM apparaat_installatie"))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) koppeling[rd.GetString(0)] = (rd.GetString(1), rd.GetInt64(2));
        }

        // Eilandtoppen (§3.1): per (device_id, epoch) de hoogste seq van elk aaneengesloten bereik.
        var toppen = new List<(string Dev, long Epoch, long Seq, byte[] Hash)>();
        using (var q = Cmd(c, """
                   SELECT r.device_id, r.epoch, r.seq, r.hash FROM records r
                   WHERE NOT EXISTS (SELECT 1 FROM records n WHERE n.device_id = r.device_id AND n.epoch = r.epoch AND n.seq = r.seq + 1)
                   ORDER BY r.device_id, r.epoch, r.seq
                   """))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) toppen.Add((rd.GetString(0), rd.GetInt64(1), rd.GetInt64(2), (byte[])rd[3]));
        }

        foreach (var (dev, epoch, seq, hash) in toppen)
        {
            using var q = Cmd(c, """
                SELECT DISTINCT t.dienst FROM stempel_bladen b JOIN stempel_tokens t ON t.volgnummer = b.volgnummer AND t.status = 'geldig'
                WHERE b.soort = 'keten' AND b.device_id = $d AND b.epoch = $e AND b.seq = $s
                """, ("$d", dev), ("$e", epoch), ("$s", seq));
            if (p.All(Lees(q).Contains)) continue;
            var deel = koppeling.TryGetValue(dev, out var k) ? k.Inst : StempelConstanten.ApparaatDeelPrefix + dev;
            bladen.Add((deel, new KetenBlad(dev, (uint)epoch, (ulong)seq, hash)));
        }

        // Versies (§3.2, §7.4): tot elke primaire dienst ze gedekt heeft.
        foreach (var (tabel, soort) in new[] { ("installatie_versies", VersieBlad.Beschrijving), ("registratie", VersieBlad.Registratie) })
        {
            var versies = new List<(string Inst, long Versie, byte[] Hash, long Vanaf, long Aangemaakt)>();
            using (var q = Cmd(c, $"SELECT installatie_id, versie, hash, geldig_vanaf, aangemaakt FROM {tabel} ORDER BY installatie_id, versie"))
            using (var rd = q.ExecuteReader())
            {
                while (rd.Read()) versies.Add((rd.GetString(0), rd.GetInt64(1), (byte[])rd[2], rd.GetInt64(3), rd.GetInt64(4)));
            }

            foreach (var v in versies)
            {
                using var q = Cmd(c, """
                    SELECT DISTINCT t.dienst FROM stempel_bladen b JOIN stempel_tokens t ON t.volgnummer = b.volgnummer AND t.status = 'geldig'
                    WHERE b.soort = 'versie' AND b.installatie_id = $i AND b.versiesoort = $s AND b.versie = $v
                    """, ("$i", v.Inst), ("$s", soort), ("$v", v.Versie));
                if (p.All(Lees(q).Contains)) continue;
                string? dev = null;
                if (soort == VersieBlad.Beschrijving && v.Hash.AsSpan().SequenceEqual(ImplicieteV0.Hash))
                {
                    dev = ImplicietApparaat(koppeling.Where(x => x.Value.Inst == v.Inst).Select(x => (x.Key, x.Value.Aangemaakt)), v.Aangemaakt);
                }

                bladen.Add((v.Inst, new VersieBlad(v.Inst, soort, (ulong)v.Versie, v.Hash, (ulong)v.Vanaf, dev)));
            }
        }

        if (bladen.Count == 0)
        {
            tx.Rollback();
            return null; // geen stempel zonder nieuw blad
        }

        var volgnummer = (vorigeStempel?.Volgnummer ?? 0) + 1;
        var kop = new KopBlad(StoreIdBytes, (ulong)volgnummer, (ulong)kwartier, (ulong)Now, p);
        VorigeBlad? vorige = null;
        if (vorigeStempel is not null)
        {
            vorige = new VorigeBlad((ulong)vorigeStempel.Volgnummer, vorigeStempel.Wortel, Tokens(c, vorigeStempel.Volgnummer).Select(t => t.Tokenhash).ToList());
        }

        var boom = StempelBoom.Bouw(kop, vorige, bladen);
        foreach (var (deel, lijst) in boom.Bomen)
        {
            for (var i = 0; i < lijst.Count; i++)
            {
                var b = Blad.Decode(lijst[i]);
                using var ins = Cmd(c, """
                    INSERT INTO stempel_bladen(volgnummer, deel, idx, soort, blad, device_id, epoch, seq, installatie_id, versiesoort, versie)
                    VALUES ($n, $d, $i, $s, $b, $dev, $e, $q, $inst, $vs, $v)
                    """, ("$n", volgnummer), ("$d", deel), ("$i", i), ("$s", b.Soort), ("$b", lijst[i]),
                    ("$dev", (b as KetenBlad)?.DeviceId), ("$e", (long?)(b as KetenBlad)?.Epoch), ("$q", (long?)(b as KetenBlad)?.Seq),
                    ("$inst", (b as VersieBlad)?.InstallatieId), ("$vs", (b as VersieBlad)?.Versiesoort), ("$v", (long?)(b as VersieBlad)?.Versie));
                ins.ExecuteNonQuery();
            }
        }

        // Review A4: de stempelregel als laatste; daarna weigert een trigger nieuwe bladen voor dit volgnummer.
        using (var ins = Cmd(c, "INSERT INTO stempels(volgnummer, kwartier, gebouwd_op, wortel, vorige, aantal) VALUES ($n, $k, $g, $w, $v, $a)",
                   ("$n", volgnummer), ("$k", kwartier), ("$g", (long)kop.BouwtijdMs), ("$w", boom.Wortel), ("$v", vorigeStempel?.Volgnummer), ("$a", boom.Aantal)))
        {
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return new StempelInfo(volgnummer, kwartier, (long)kop.BouwtijdMs, boom.Wortel, vorigeStempel?.Volgnummer, boom.Aantal, p, kop.StoreId);
    }

    /// <summary>
    /// Het device_id voor de plaatshouder van de impliciete beschrijving (§7.4): het enige v0-apparaat (<c>obp-…</c>) van
    /// de installatie met <c>aangemaakt ≤</c> het aanmaken van de versie; null bij geen of meer dan één.
    /// </summary>
    public static string? ImplicietApparaat(IEnumerable<(string DeviceId, long Aangemaakt)> koppelingen, long versieAangemaakt)
    {
        var v0 = koppelingen.Where(k => RecordCodec.IsValidDeviceId(k.DeviceId) && k.Aangemaakt <= versieAangemaakt).Select(k => k.DeviceId).ToList();
        return v0.Count == 1 ? v0[0] : null;
    }

    private static HashSet<string> Lees(SqliteCommand q)
    {
        using var rd = q.ExecuteReader();
        var s = new HashSet<string>();
        while (rd.Read()) s.Add(rd.GetString(0));
        return s;
    }

    // ================================================================================================ tokens

    public void BewaarPoging(long volgnummer, string dienst, string url, long tijd, int? http, string uitkomst, string? detail)
    {
        using var c = Open();
        using var ins = Cmd(c, "INSERT INTO stempel_pogingen(volgnummer, dienst, url, tijd, http, uitkomst, detail) VALUES ($v,$d,$u,$t,$h,$o,$x)",
            ("$v", volgnummer), ("$d", dienst), ("$u", url), ("$t", tijd), ("$h", http), ("$o", uitkomst), ("$x", detail));
        ins.ExecuteNonQuery();
    }

    /// <summary>
    /// Bewaart een gecontroleerd token zonder certificaten, met status <c>geldig</c> of <c>afwijkend</c> (één keer bij
    /// ontvangst bepaald, §5.2); nieuwe certificaten gaan eenmalig naar <c>certificaten</c>. Geeft het token-id.
    /// </summary>
    /// <param name="verzonden">Het eigen verzendmoment van het verzoek (Unix-ms, review B16); standaard <paramref name="ontvangen"/>.</param>
    public long BewaarToken(long volgnummer, string dienst, string rol, string url, TokenGegevens g, long ontvangen, string status, long? verzonden = null)
    {
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        long id;
        using (var ins = Cmd(c, """
                   INSERT INTO stempel_tokens(volgnummer, dienst, rol, url, token, tokenhash, gen_time, accuracy_us, policy, serienummer, signer, ontvangen, status, verzonden)
                   VALUES ($v,$d,$r,$u,$t,$h,$g,$a,$p,$s,$x,$o,$st,$vz) RETURNING id
                   """, ("$v", volgnummer), ("$d", dienst), ("$r", rol), ("$u", url), ("$t", g.TokenZonderCertificaten), ("$h", g.Tokenhash),
                   ("$g", g.GenTimeMs), ("$a", g.AccuracyUs), ("$p", g.Policy), ("$s", g.Serienummer), ("$x", g.SignerHash), ("$o", ontvangen), ("$st", status),
                   ("$vz", verzonden ?? ontvangen)))
        {
            id = (long)ins.ExecuteScalar()!;
        }

        foreach (var cert in g.Certificaten)
        {
            var hash = SHA256.HashData(cert.RawData);
            using (var ins = Cmd(c, """
                       INSERT INTO certificaten(hash, der, onderwerp, uitgever, geldig_van, geldig_tot, eerst_gezien)
                       SELECT $h, $d, $o, $u, $v, $t, $n WHERE NOT EXISTS (SELECT 1 FROM certificaten WHERE hash = $h)
                       """, ("$h", hash), ("$d", cert.RawData), ("$o", cert.Subject), ("$u", cert.Issuer),
                       ("$v", new DateTimeOffset(cert.NotBefore.ToUniversalTime()).ToUnixTimeMilliseconds()),
                       ("$t", new DateTimeOffset(cert.NotAfter.ToUniversalTime()).ToUnixTimeMilliseconds()), ("$n", ontvangen)))
            {
                ins.ExecuteNonQuery();
            }

            using var koppel = Cmd(c, "INSERT INTO token_certificaten(token, certificaat) VALUES ($t, $c)", ("$t", id), ("$c", hash));
            koppel.ExecuteNonQuery();
        }

        tx.Commit();
        return id;
    }

    public byte[]? Certificaat(byte[] hash)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT der FROM certificaten WHERE hash=$h", ("$h", hash));
        return q.ExecuteScalar() as byte[];
    }

    /// <summary>De certificaten (DER) die bij een token hoorden.</summary>
    public IReadOnlyList<byte[]> TokenCertificaten(long tokenId)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT c.der FROM token_certificaten t JOIN certificaten c ON c.hash = t.certificaat WHERE t.token=$t ORDER BY c.hash", ("$t", tokenId));
        using var rd = q.ExecuteReader();
        var l = new List<byte[]>();
        while (rd.Read()) l.Add((byte[])rd[0]);
        return l;
    }

    /// <summary>Moet de CRL voor dit certificaat (opnieuw) opgehaald worden: nog nooit, of langer dan een dag geleden?</summary>
    public bool CrlNodig(byte[] certHash)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT MAX(opgehaald) FROM intrekking WHERE certificaat=$c AND soort='crl'", ("$c", certHash));
        var laatst = Math.Max(q.ExecuteScalar() is long t ? t : long.MinValue / 2, _crlGezien.GetValueOrDefault(Convert.ToHexString(certHash), long.MinValue / 2));
        return Now - laatst >= 86_400_000;
    }

    /// <summary>
    /// Bewaart een opgehaalde CRL, behalve als de laatst bewaarde CRL van dit certificaat dezelfde bytes of dezelfde
    /// thisUpdate heeft (review B15: een dagelijkse herhaling van dezelfde CRL groeit de database niet). Geeft of er iets
    /// bewaard is; het ophalen telt in beide gevallen voor <see cref="CrlNodig"/>.
    /// </summary>
    public bool BewaarCrl(byte[] certHash, string url, byte[] bytes, long? thisUpdate, long? nextUpdate)
    {
        using var c = Open();
        using (var q = Cmd(c, "SELECT bytes, this_update FROM intrekking WHERE certificaat=$c AND soort='crl' ORDER BY opgehaald DESC, id DESC LIMIT 1",
                   ("$c", certHash)))
        using (var rd = q.ExecuteReader())
        {
            if (rd.Read() && (((byte[])rd[0]).AsSpan().SequenceEqual(bytes) || (!rd.IsDBNull(1) && thisUpdate == rd.GetInt64(1))))
            {
                _crlGezien[Convert.ToHexString(certHash)] = Now;
                return false;
            }
        }

        using var ins = Cmd(c, "INSERT INTO intrekking(certificaat, soort, url, bytes, this_update, next_update, opgehaald) VALUES ($c,'crl',$u,$b,$t,$n,$o)",
            ("$c", certHash), ("$u", url), ("$b", bytes), ("$t", thisUpdate), ("$n", nextUpdate), ("$o", Now));
        ins.ExecuteNonQuery();
        return true;
    }

    /// <summary>Laatste keer (Unix-ms) dat een ongewijzigde CRL is opgehaald, per certificaathash (alleen in het geheugen).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _crlGezien = new();

    /// <summary>Bewaarde CRL's van een certificaat, nieuwste eerst.</summary>
    public IReadOnlyList<byte[]> Crls(byte[] certHash)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT bytes FROM intrekking WHERE certificaat=$c AND soort='crl' ORDER BY opgehaald DESC, id DESC", ("$c", certHash));
        using var rd = q.ExecuteReader();
        var l = new List<byte[]>();
        while (rd.Read()) l.Add((byte[])rd[0]);
        return l;
    }

    // ================================================================================================ afgeleid

    /// <summary>
    /// Status van een stempel (§8.1): <c>geslaagd</c> met een geldig token; <c>bezig</c> zolang <paramref name="deadlineMs"/>
    /// (het volgende stempelmoment) niet voorbij is; anders <c>mislukt</c>. <c>Gedeeltelijk</c> als een primaire dienst uit het
    /// kopblad geen geldig token heeft.
    /// </summary>
    public static (string Status, bool Gedeeltelijk) StempelStatus(StempelInfo s, IReadOnlyList<TokenRij> tokens, long nuMs, long deadlineMs)
    {
        var geldig = tokens.Where(t => t.Geldig).Select(t => t.Dienst).ToHashSet();
        var status = geldig.Count > 0 ? "geslaagd" : nuMs < deadlineMs ? "bezig" : "mislukt";
        return (status, !s.Primair.All(geldig.Contains));
    }

    /// <summary>Diensten met een geldig token op een stempel met een ketenblad voor exact (dev, epoch, seq).</summary>
    public IReadOnlySet<string> GedektDoor(string dev, uint epoch, ulong seq)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT DISTINCT t.dienst FROM stempel_bladen b JOIN stempel_tokens t ON t.volgnummer = b.volgnummer AND t.status = 'geldig'
            WHERE b.soort = 'keten' AND b.device_id = $d AND b.epoch = $e AND b.seq = $s
            """, ("$d", dev), ("$e", (long)epoch), ("$s", (long)seq));
        return Lees(q);
    }
}

/// <summary>Uitkomst van <see cref="RecordStore.Controleer"/>: fouten (iets klopt niet) en meldingen (niet gecontroleerd).</summary>
public sealed record StempelControle(int Stempels, int Tokens, IReadOnlyList<string> Fouten, IReadOnlyList<string> Meldingen);

public sealed partial class RecordStore
{
    /// <summary>
    /// Controleert de opgeslagen stempels opnieuw (review A4): per stempel de wortel uit de bladen, de sortering, het kopblad
    /// tegen de kolommen, het vorige-blad tegen de vorige stempel en zijn tokens; per token de volledige controle van §5.2
    /// tegen de wortel en de kolommen (genTime, tokenhash, serienummer, policy, signer). <paramref name="vertrouwen"/> geeft per
    /// dienstnaam het vertrouwen, of null als de dienst niet (meer) is geconfigureerd.
    /// </summary>
    public StempelControle Controleer(Func<string, TsaVertrouwen?> vertrouwen)
    {
        var fouten = new List<string>();
        var meldingen = new List<string>();
        var stempels = Stempels(long.MinValue, long.MaxValue);
        var aantalTokens = 0;
        StempelInfo? vorige = null;
        foreach (var s in stempels)
        {
            var bladen = Bladen(s.Volgnummer);
            var bomen = bladen.GroupBy(b => b.Deel).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Idx).Select(b => b.Blad).ToList());
            if (bomen.Values.Any(l => !StempelBoom.IsGesorteerd(l))) fouten.Add($"stempel {s.Volgnummer}: bladen niet gesorteerd");
            StempelBoom boom;
            try
            {
                boom = StempelBoom.UitBladen(bomen);
            }
            catch (Exception e) when (e is StempelFormaatException or KeyNotFoundException or InvalidOperationException)
            {
                fouten.Add($"stempel {s.Volgnummer}: bladen onleesbaar ({e.Message})");
                vorige = s;
                continue;
            }

            if (!boom.Wortel.AsSpan().SequenceEqual(s.Wortel)) fouten.Add($"stempel {s.Volgnummer}: wortel klopt niet met de bladen");
            if (boom.Aantal != s.Aantal) fouten.Add($"stempel {s.Volgnummer}: aantal bladen {boom.Aantal} ≠ {s.Aantal}");
            var boven = bladen.Where(b => b.Deel == StempelBoom.Boven).Select(b => Blad.Decode(b.Blad)).ToList();
            if (boven.OfType<KopBlad>().SingleOrDefault() is not { } kop ||
                kop.Volgnummer != (ulong)s.Volgnummer || kop.Kwartier != (ulong)s.Kwartier || kop.BouwtijdMs != (ulong)s.GebouwdOp ||
                !kop.StoreId.AsSpan().SequenceEqual(StoreIdBytes))
            {
                fouten.Add($"stempel {s.Volgnummer}: kopblad past niet bij de stempel");
            }

            var vb = boven.OfType<VorigeBlad>().SingleOrDefault();
            if (vorige is null != (vb is null) || (vorige is not null && vb is not null &&
                (vb.Volgnummer != (ulong)vorige.Volgnummer || !vb.Wortel.AsSpan().SequenceEqual(vorige.Wortel) || s.Vorige != vorige.Volgnummer)))
            {
                fouten.Add($"stempel {s.Volgnummer}: vorige-blad sluit niet aan op stempel {vorige?.Volgnummer}");
            }
            else if (vb is not null && vorige is not null)
            {
                // Het vorige-blad noemt de tokens die er bij het bouwen waren; latere tokens mogen ontbreken, onbekende niet.
                var bekend = Tokens(vorige.Volgnummer).Select(t => Convert.ToHexString(t.Tokenhash)).ToHashSet();
                if (vb.Tokenhashes.Any(h => !bekend.Contains(Convert.ToHexString(h)))) fouten.Add($"stempel {s.Volgnummer}: vorige-blad noemt een onbekend token");
            }

            foreach (var t in Tokens(s.Volgnummer))
            {
                aantalTokens++;
                if (vertrouwen(t.Dienst) is not { } v)
                {
                    meldingen.Add($"stempel {s.Volgnummer}, token {t.Id} ({t.Dienst}): dienst niet geconfigureerd, niet gecontroleerd");
                    continue;
                }

                var certs = TokenCertificaten(t.Id).Select(X509CertificateLoader.LoadCertificate).ToList();
                var u = TokenControle.Controleer(t.Token, s.Wortel, v, certs);
                if (u.Gegevens is not { } g)
                {
                    fouten.Add($"stempel {s.Volgnummer}, token {t.Id} ({t.Dienst}): {u.Fout}");
                    continue;
                }

                if (g.GenTimeMs != t.GenTime || !g.Tokenhash.AsSpan().SequenceEqual(t.Tokenhash) || !g.Serienummer.AsSpan().SequenceEqual(t.Serienummer) ||
                    g.Policy != t.Policy || !g.SignerHash.AsSpan().SequenceEqual(t.Signer) || g.AccuracyUs != t.AccuracyUs)
                {
                    fouten.Add($"stempel {s.Volgnummer}, token {t.Id} ({t.Dienst}): kolommen wijken af van het token");
                }
            }

            vorige = s;
        }

        return new StempelControle(stempels.Count, aantalTokens, fouten, meldingen);
    }
}
