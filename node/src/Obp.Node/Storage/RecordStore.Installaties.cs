using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Records.V1;

namespace Obp.Node.Storage;

/// <summary>Fout bij het beheren van een installatie; <see cref="Status"/> is de HTTP-status.</summary>
public sealed class BeheerException(int status, IReadOnlyList<string> fouten) : Exception(string.Join("; ", fouten))
{
    public int Status { get; } = status;
    public IReadOnlyList<string> Fouten { get; } = fouten;

    public BeheerException(int status, string fout) : this(status, [fout])
    {
    }
}

/// <summary>Uitkomst van het opslaan van een nieuwe versie.</summary>
public sealed record VersieOpgeslagen(int Versie, string Hash, long GeldigVanaf, IReadOnlyList<string> Waarschuwingen);

/// <summary>Een definitief kwartier zoals bewaard in <c>installatie_kwartieren</c>.</summary>
public sealed record BewaardKwartier(long PeriodStart, string Json, string Toestand);

public sealed partial class RecordStore
{
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,47}$")]
    private static partial Regex InstallatieIdPattern();

    public static bool IsGeldigInstallatieId(string id) => InstallatieIdPattern().IsMatch(id);

    /// <summary>
    /// Vroegste toegestane <c>geldig_vanaf</c> (Unix-s): een kwartiergrens, niet vóór aanmaken + 1 kwartier (ontwerp v1
    /// §6; zolang er geen verbintenis met een leverancier is, telt het moment van aanmaken). Met stempels (aan, of ooit
    /// gebouwd) is het kwartiergrens↑(nu) + 1 800 s: dan zit er altijd één volledig stempelmoment met herpogingsruimte
    /// tussen (ontwerp tijdstempels §7.3).
    /// </summary>
    public long VroegsteGeldigVanaf()
    {
        if (StempelregelsActief()) return (Now + 899_999) / 900_000 * 900 + 1800;
        var min = Now + 900_000;
        var s = (min + 999) / 1000;
        return (s + 899) / 900 * 900;
    }

    public void NieuweInstallatie(string id)
    {
        if (!IsGeldigInstallatieId(id)) throw new BeheerException(400, $"ongeldig installatie-id '{id}': verwacht ^[a-z0-9][a-z0-9._-]{{0,47}}$");
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        using (var q = Cmd(c, "SELECT 1 FROM installaties WHERE id=$i", ("$i", id)))
        {
            if (q.ExecuteScalar() is not null) throw new BeheerException(409, $"installatie '{id}' bestaat al");
        }

        using (var ins = Cmd(c, "INSERT INTO installaties(id, aangemaakt) VALUES ($i, $t)", ("$i", id), ("$t", Now)))
        {
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public bool HeeftInstallatie(string id)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT 1 FROM installaties WHERE id=$i", ("$i", id));
        return q.ExecuteScalar() is not null;
    }

    /// <summary>Koppelt een apparaat aan een installatie. Een apparaat hoort bij ten hoogste één installatie, voorgoed.</summary>
    public void Koppel(string id, string deviceId)
    {
        if (!RecordCodecV1.IsValidDeviceId(deviceId)) throw new BeheerException(400, $"'{deviceId}' is geen geldig device_id");
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        using (var q = Cmd(c, "SELECT 1 FROM installaties WHERE id=$i", ("$i", id)))
        {
            if (q.ExecuteScalar() is null) throw new BeheerException(404, $"installatie '{id}' bestaat niet");
        }

        using (var q = Cmd(c, "SELECT installatie_id FROM apparaat_installatie WHERE device_id=$d", ("$d", deviceId)))
        {
            if (q.ExecuteScalar() is string bestaand)
            {
                if (bestaand == id)
                {
                    tx.Commit();
                    return;
                }

                throw new BeheerException(409, $"{deviceId} is al gekoppeld aan installatie '{bestaand}'");
            }
        }

        using (var ins = Cmd(c, "INSERT INTO apparaat_installatie(device_id, installatie_id, aangemaakt) VALUES ($d, $i, $t)",
                   ("$d", deviceId), ("$i", id), ("$t", Now)))
        {
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>Slaat een nieuwe versie van de installatiebeschrijving op (canonieke CBOR).</summary>
    public VersieOpgeslagen NieuweBeschrijving(string id, InstallatieBeschrijving b, long? geldigVanaf)
    {
        var inst = Installatie(id) ?? throw new BeheerException(404, $"installatie '{id}' bestaat niet");
        if (b.Impliciet && StempelregelsActief() && Koppelingen(id).Count(k => RecordCodec.IsValidDeviceId(k.DeviceId)) != 1)
        {
            // Ontwerp tijdstempels §7.4: het versieblad legt het v0-apparaat vast; dat moet eenduidig zijn.
            throw new BeheerException(409, "een impliciete beschrijving vraagt precies één gekoppeld v0-apparaat (met tijdstempels legt de versie het apparaat vast)");
        }

        var fouten = BeschrijvingCodec.Controleer(b, inst.Apparaten);
        var vanaf = ControleerVanaf(geldigVanaf, fouten);
        if (fouten.Count > 0) throw new BeheerException(400, fouten);
        var bytes = BeschrijvingCodec.Encode(b);
        var waarschuwingen = new List<string>();
        if (inst.RegistratieOp(vanaf)?.Inhoud is { } reg) waarschuwingen.AddRange(Vergelijk(b, reg));
        else waarschuwingen.Add("er is nog geen registratie voor dit moment: de kwartieren zijn config-ongeldig tot er een is");
        var versie = Voeg("installatie_versies", id, bytes, vanaf);
        return new VersieOpgeslagen(versie, Convert.ToHexStringLower(SHA256.HashData(bytes)), vanaf, waarschuwingen);
    }

    /// <summary>Slaat een nieuwe versie van het registratieblok op (canonieke CBOR).</summary>
    public VersieOpgeslagen NieuweRegistratie(string id, RegistratieBlok r, long? geldigVanaf)
    {
        var inst = Installatie(id) ?? throw new BeheerException(404, $"installatie '{id}' bestaat niet");
        var fouten = RegistratieCodec.Controleer(r);
        var vanaf = ControleerVanaf(geldigVanaf, fouten);
        if (fouten.Count > 0) throw new BeheerException(400, fouten);
        var bytes = RegistratieCodec.Encode(r);
        var waarschuwingen = new List<string>();
        if (inst.BeschrijvingOp(vanaf)?.Inhoud is { } b) waarschuwingen.AddRange(Vergelijk(b, r));
        var versie = Voeg("registratie", id, bytes, vanaf);
        return new VersieOpgeslagen(versie, Convert.ToHexStringLower(SHA256.HashData(bytes)), vanaf, waarschuwingen);
    }

    private static IEnumerable<string> Vergelijk(InstallatieBeschrijving b, RegistratieBlok r)
    {
        var accus = b.AccusGeordend;
        var pv = b.PvGeordend;
        if (b.Impliciet)
        {
            if (r.Accus.Count != 1) yield return "v0-regels: de registratie moet precies één accu hebben";
            if (r.AansluitwaardeW is null) yield return "v0-regels: de registratie mist aansluitwaarde_w";
        }

        if (r.Accus.Count != accus.Count || r.Accus.Zip(accus).Any(x => x.First.Koppeling != x.Second.Koppeling))
        {
            yield return "accu's in beschrijving en registratie verschillen (aantal of koppeling): elk kwartier wordt config-ongeldig";
        }

        if (r.Pv.Count != pv.Count || r.Pv.Zip(pv).Any(x => x.First.Koppeling != x.Second.Koppeling))
        {
            yield return "PV-velden in beschrijving en registratie verschillen (aantal of koppeling): elk kwartier wordt config-ongeldig";
        }

        if (!b.Impliciet && r.MeterId is null) yield return "registratie zonder meter_id: elk kwartier wordt config-ongeldig";
        if (!b.Impliciet && b.MeterId is { } m && r.MeterId is { } rm && m != rm) yield return "meter_id van beschrijving en registratie verschillen";
    }

    private long ControleerVanaf(long? geldigVanaf, List<string> fouten)
    {
        var vroegst = VroegsteGeldigVanaf();
        var vanaf = geldigVanaf ?? vroegst;
        if (vanaf % 900 != 0) fouten.Add("geldig_vanaf ligt niet op een kwartiergrens");
        if (vanaf < vroegst)
        {
            fouten.Add($"geldig_vanaf ligt te vroeg: niets werkt met terugwerkende kracht (vroegst {vroegst}, aanmaken + 1 kwartier)");
        }

        return vanaf;
    }

    private int Voeg(string tabel, string id, byte[] bytes, long vanaf)
    {
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        int versie;
        using (var q = Cmd(c, $"SELECT COALESCE(MAX(versie), 0) + 1 FROM {tabel} WHERE installatie_id=$i", ("$i", id)))
        {
            versie = Convert.ToInt32(q.ExecuteScalar());
        }

        using (var ins = Cmd(c, $"""
                INSERT INTO {tabel}(installatie_id, versie, hash, cbor, geldig_vanaf, aangemaakt, verbintenis)
                VALUES ($i, $v, $h, $b, $g, $t, NULL)
                """, ("$i", id), ("$v", versie), ("$h", SHA256.HashData(bytes)), ("$b", bytes), ("$g", vanaf), ("$t", Now)))
        {
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return versie;
    }

    public IReadOnlyList<string> InstallatieIds()
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT id FROM installaties ORDER BY id");
        using var rd = q.ExecuteReader();
        var l = new List<string>();
        while (rd.Read()) l.Add(rd.GetString(0));
        return l;
    }

    public long? InstallatieAangemaakt(string id)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT aangemaakt FROM installaties WHERE id=$i", ("$i", id));
        return q.ExecuteScalar() as long?;
    }

    /// <summary>Alles van één installatie voor de combinator, of null als ze niet bestaat.</summary>
    public InstallatieGegevens? Installatie(string id)
    {
        using var c = Open();
        using (var q = Cmd(c, "SELECT 1 FROM installaties WHERE id=$i", ("$i", id)))
        {
            if (q.ExecuteScalar() is null) return null;
        }

        var apparaten = new List<string>();
        var gekoppeld = new Dictionary<string, long>();
        using (var q = Cmd(c, "SELECT device_id, aangemaakt FROM apparaat_installatie WHERE installatie_id=$i ORDER BY device_id", ("$i", id)))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read())
            {
                apparaten.Add(rd.GetString(0));
                gekoppeld[rd.GetString(0)] = rd.GetInt64(1);
            }
        }

        return new InstallatieGegevens(id, Versies(c, "installatie_versies", id, b => BeschrijvingCodec.Decode(b)),
            Versies(c, "registratie", id, b => RegistratieCodec.Decode(b)), apparaten, gekoppeld);
    }

    /// <summary>Aanmaakmoment per gekoppeld apparaat.</summary>
    public IReadOnlyList<(string DeviceId, long Aangemaakt)> Koppelingen(string id)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT device_id, aangemaakt FROM apparaat_installatie WHERE installatie_id=$i ORDER BY device_id", ("$i", id));
        using var rd = q.ExecuteReader();
        var l = new List<(string, long)>();
        while (rd.Read()) l.Add((rd.GetString(0), rd.GetInt64(1)));
        return l;
    }

    /// <summary>De CBOR-bytes van een versie (beschrijving of registratie).</summary>
    public byte[]? VersieBytes(bool registratie, string id, int versie)
    {
        using var c = Open();
        using var q = Cmd(c, $"SELECT cbor FROM {(registratie ? "registratie" : "installatie_versies")} WHERE installatie_id=$i AND versie=$v",
            ("$i", id), ("$v", versie));
        return q.ExecuteScalar() as byte[];
    }

    private static List<DocumentVersie<T>> Versies<T>(SqliteConnection c, string tabel, string id, Func<byte[], T> lees)
    {
        using var q = Cmd(c, $"SELECT versie, hash, cbor, geldig_vanaf, aangemaakt FROM {tabel} WHERE installatie_id=$i ORDER BY versie", ("$i", id));
        using var rd = q.ExecuteReader();
        var l = new List<DocumentVersie<T>>();
        while (rd.Read())
        {
            l.Add(new DocumentVersie<T>(rd.GetInt32(0), (byte[])rd[1], lees((byte[])rd[2]), rd.GetInt64(3), rd.GetInt64(4)));
        }

        return l;
    }

    // ---- definitieve kwartieren

    public BewaardKwartier? LaatsteDefinitief(string id)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT period_start, json, toestand FROM installatie_kwartieren WHERE installatie_id=$i ORDER BY period_start DESC LIMIT 1",
            ("$i", id));
        using var rd = q.ExecuteReader();
        return rd.Read() ? new BewaardKwartier(rd.GetInt64(0), rd.GetString(1), rd.GetString(2)) : null;
    }

    public IReadOnlyList<BewaardKwartier> Definitief(string id, long van, long tot)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT period_start, json, toestand FROM installatie_kwartieren
            WHERE installatie_id=$i AND period_start >= $a AND period_start < $b ORDER BY period_start
            """, ("$i", id), ("$a", van), ("$b", tot));
        using var rd = q.ExecuteReader();
        var l = new List<BewaardKwartier>();
        while (rd.Read()) l.Add(new BewaardKwartier(rd.GetInt64(0), rd.GetString(1), rd.GetString(2)));
        return l;
    }

    /// <summary>
    /// Bewaart een definitief kwartier. Bestaat het al, dan blijft het bestaande staan (definitief is definitief, §7.5);
    /// alleen toevoegen, nooit bijwerken.
    /// </summary>
    public void BewaarDefinitief(string id, KwartierUit k, string json, string toestand) => BewaarDefinitief(id, [(k, json, toestand)]);

    /// <summary>Bewaart een reeks definitieve kwartieren in één transactie (een achterstand inhalen zonder commit per kwartier).</summary>
    public void BewaarDefinitief(string id, IReadOnlyList<(KwartierUit K, string Json, string Toestand)> kwartieren)
    {
        if (kwartieren.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        foreach (var (k, json, toestand) in kwartieren)
        {
            using var ins = Cmd(c, """
            INSERT OR IGNORE INTO installatie_kwartieren(installatie_id, period_start, bibliotheek, combinator, eta_versie, geldig, reden,
                                                          json, toestand, aangemaakt)
            VALUES ($i, $p, $b, $c, $e, $g, $r, $j, $s, $t)
            """, ("$i", id), ("$p", k.PeriodStart), ("$b", k.Bibliotheek), ("$c", k.Combinator), ("$e", k.EtaTabel), ("$g", k.Geldig ? 1 : 0),
            ("$r", k.Reden), ("$j", json), ("$s", toestand), ("$t", Now));
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }

    // ---- bron voor de combinator

    /// <summary>Recordbron op deze database, met een cache per dag en apparaat (één aanvraag lang gebruiken).</summary>
    public IRecordBron Bron() => new OpslagBron(this);

    private sealed class OpslagBron(RecordStore store) : IRecordBron
    {
        private const long Dag = 86400;
        private readonly Dictionary<(string, long), List<BronRecord>> _dagen = [];
        private readonly Dictionary<string, List<BronGat>> _gaten = [];
        private readonly Dictionary<string, (DeviceDescription, long)?> _beschrijvingen = [];

        public IReadOnlyList<BronRecord> Kwartieren(string deviceId, long vanS, long totS)
        {
            var uit = new List<BronRecord>();
            for (var dag = vanS >= 0 ? vanS / Dag : (vanS - Dag + 1) / Dag; dag * Dag <= totS; dag++)
            {
                if (!_dagen.TryGetValue((deviceId, dag), out var l))
                {
                    l = store.LeesDag(deviceId, dag * Dag, dag * Dag + Dag - 1);
                    _dagen[(deviceId, dag)] = l;
                }

                uit.AddRange(l.Where(r => r.PeriodStart >= vanS && r.PeriodStart <= totS));
            }

            return uit;
        }

        public IReadOnlyList<BronGat> Gaten(string deviceId)
        {
            if (!_gaten.TryGetValue(deviceId, out var l))
            {
                l = store.LeesGaten(deviceId);
                _gaten[deviceId] = l;
            }

            return l;
        }

        public IReadOnlyList<(ulong Seq, long OntvangenMs)> Seqs(string deviceId, uint epoch, ulong van, ulong tot) =>
            store.LeesSeqs(deviceId, epoch, van, tot);

        public (DeviceDescription Beschrijving, long OntvangenMs)? Beschrijving(byte[] hash)
        {
            var k = Convert.ToHexStringLower(hash);
            if (!_beschrijvingen.TryGetValue(k, out var d))
            {
                d = store.LeesBeschrijving(hash);
                _beschrijvingen[k] = d;
            }

            return d;
        }
    }

    private List<BronRecord> LeesDag(string deviceId, long van, long tot)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT epoch, seq, period_start, received_at, status, detail, bytes FROM records
            WHERE device_id=$d AND kind='q' AND period_start BETWEEN $a AND $b ORDER BY period_start, epoch
            """, ("$d", deviceId), ("$a", van), ("$b", tot));
        using var rd = q.ExecuteReader();
        var l = new List<BronRecord>();
        while (rd.Read())
        {
            var ongeldig = !rd.IsDBNull(4) && rd.GetString(4) == "ongeldig";
            var dec = ongeldig ? null : ObpDecoder.Decode((byte[])rd[6]);
            l.Add(new BronRecord(deviceId, (uint)rd.GetInt64(0), (ulong)rd.GetInt64(1), rd.GetInt64(2), rd.GetInt64(3), ongeldig,
                rd.IsDBNull(5) ? null : rd.GetString(5), dec?.V0, dec?.V1));
        }

        return l;
    }

    private List<BronGat> LeesGaten(string deviceId)
    {
        using var c = Open();
        using var q = Cmd(c, """
            SELECT epoch, seq, gap_kind, gap_epoch, gap_from, gap_to, received_at FROM records
            WHERE device_id=$d AND kind='gap' AND gap_kind IS NOT NULL
            """, ("$d", deviceId));
        using var rd = q.ExecuteReader();
        var l = new List<BronGat>();
        while (rd.Read())
        {
            l.Add(new BronGat(deviceId, (uint)rd.GetInt64(0), (ulong)rd.GetInt64(1), rd.GetString(2) == "seq" ? GapKind.Seq : GapKind.Time,
                rd.IsDBNull(3) ? null : (uint)rd.GetInt64(3), (ulong)rd.GetInt64(4), (ulong)rd.GetInt64(5), rd.GetInt64(6)));
        }

        return l;
    }

    private List<(ulong, long)> LeesSeqs(string deviceId, uint epoch, ulong van, ulong tot)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT seq, received_at FROM records WHERE device_id=$d AND epoch=$e AND seq BETWEEN $a AND $b",
            ("$d", deviceId), ("$e", (long)epoch), ("$a", (long)Math.Min(van, long.MaxValue)), ("$b", (long)Math.Min(tot, long.MaxValue)));
        using var rd = q.ExecuteReader();
        var l = new List<(ulong, long)>();
        while (rd.Read()) l.Add(((ulong)rd.GetInt64(0), rd.GetInt64(1)));
        return l;
    }

    private (DeviceDescription, long)? LeesBeschrijving(byte[] hash)
    {
        using var c = Open();
        var d = DescriptionOn(c, hash);
        if (d is null) return null;
        using var q = Cmd(c, "SELECT received_at FROM beschrijvingen WHERE hash=$h", ("$h", hash));
        return (d, (long)q.ExecuteScalar()!);
    }
}
