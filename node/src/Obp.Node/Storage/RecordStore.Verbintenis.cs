using Microsoft.Data.Sqlite;
using Obp.Core.Installaties;
using Obp.Core.Stempels;

namespace Obp.Node.Storage;

public sealed partial class RecordStore
{
    /// <summary>
    /// Zoveel seconden vóór <c>period_start</c> van een record zoekt <see cref="IVerbintenisBron.Record"/> naar dekkende
    /// stempels. Een stempel kan een record pas dekken als het apparaat het gemaakt had (na <c>period_start</c>); de marge
    /// vangt een scheve apparaatklok op en houdt de zoekopdracht begrensd.
    /// </summary>
    internal const long DekkingMargeS = 3 * 86400;

    private readonly object _primairSlot = new();
    private readonly List<PrimairUitKop> _primair = [];
    private long _primairTot;

    /// <summary>
    /// De invoer van de verbintenisregel (ontwerp tijdstempels §6.3) uit de stempeltabellen, of null als er nooit een
    /// geldig token was: dan rekent de combinator precies zoals zonder stempels. Eén aanvraag lang gebruiken.
    /// </summary>
    public IVerbintenisBron? VerbintenisBron()
    {
        using var c = Open();
        if (!OoitGeslaagd(c)) return null;
        var eerste = new List<EersteToken>();
        using (var q = Cmd(c, """
                   SELECT volgnummer, gen_time, ontvangen FROM stempel_tokens
                   WHERE status = 'geldig' AND volgnummer = (SELECT MIN(volgnummer) FROM stempel_tokens WHERE status = 'geldig')
                   ORDER BY ontvangen, id
                   """))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) eerste.Add(new EersteToken(rd.GetInt64(0), rd.GetInt64(1), rd.GetInt64(2)));
        }

        return new OpslagVerbintenis(this, eerste, PrimairLijst(c));
    }

    /// <summary>
    /// De primaire diensten per stempel, alleen waar de lijst wisselt (plus de eerste). Stempels veranderen nooit, dus de
    /// lijst groeit alleen aan: per aanroep worden alleen de nieuwe kopbladen gelezen.
    /// </summary>
    private IReadOnlyList<PrimairUitKop> PrimairLijst(SqliteConnection c)
    {
        lock (_primairSlot)
        {
            using var q = Cmd(c, """
                SELECT s.volgnummer, s.kwartier, s.gebouwd_op, b.blad FROM stempels s
                JOIN stempel_bladen b ON b.volgnummer = s.volgnummer AND b.deel = '' AND b.soort = 'kop'
                WHERE s.volgnummer > $v ORDER BY s.volgnummer
                """, ("$v", _primairTot));
            using var rd = q.ExecuteReader();
            while (rd.Read())
            {
                var kop = (KopBlad)Blad.Decode((byte[])rd[3]);
                _primairTot = rd.GetInt64(0);
                if (_primair.Count > 0 && _primair[^1].Primair.SequenceEqual(kop.Primair, StringComparer.Ordinal)) continue;
                _primair.Add(new PrimairUitKop(rd.GetInt64(0), rd.GetInt64(1), rd.GetInt64(2), kop.Primair));
            }

            return _primair.ToList();
        }
    }

    private sealed class OpslagVerbintenis(RecordStore store, IReadOnlyList<EersteToken> eerste, IReadOnlyList<PrimairUitKop> primair)
        : IVerbintenisBron
    {
        private readonly Dictionary<(string, uint, ulong, long), IReadOnlyList<Verbinding>> _records = [];
        private readonly Dictionary<(string, string, int), IReadOnlyList<Verbinding>> _versies = [];

        public IReadOnlyList<EersteToken> EersteGeslaagde => eerste;

        public IReadOnlyList<PrimairUitKop> Primair => primair;

        public IReadOnlyList<Verbinding> Record(string deviceId, uint epoch, ulong seq, long totMs)
        {
            var k = (deviceId, epoch, seq, totMs);
            if (!_records.TryGetValue(k, out var l))
            {
                l = store.RecordVerbindingen(deviceId, epoch, seq, totMs);
                _records[k] = l;
            }

            return l;
        }

        public IReadOnlyList<Verbinding> Versie(string installatieId, string versiesoort, int versie, long totMs)
        {
            var k = (installatieId, versiesoort, versie);
            if (!_versies.TryGetValue(k, out var l))
            {
                l = store.VersieVerbindingen(installatieId, versiesoort, versie);
                _versies[k] = l;
            }

            return l.Where(v => v.VerbintenisMs <= totMs).ToList();
        }
    }

    /// <summary>
    /// Alle verbindingen van record (dev, epoch, seq) met <c>genTime + accuracy ≤ totMs</c> (§6.1): per geldig token op een
    /// stempel met een ketenblad (dev, epoch, s, h), s ≥ seq, waarvan de records seq … s in de database een sluitende keten
    /// vormen die in h eindigt. <c>BeschikbaarMs</c> is het maximum van <c>ontvangen</c> van het token en de ontvangsttijden
    /// van seq … s.
    /// </summary>
    internal IReadOnlyList<Verbinding> RecordVerbindingen(string dev, uint epoch, ulong seq, long totMs) =>
        RecordDekkingen(dev, epoch, seq, totMs).Select(d => d.Verbinding).ToList();

    /// <summary>Als <see cref="RecordVerbindingen"/>, met de seq van de dekkende top erbij (voor het bewijs).</summary>
    internal IReadOnlyList<(Verbinding Verbinding, long Top)> RecordDekkingen(string dev, uint epoch, ulong seq, long totMs)
    {
        using var c = Open();
        long periodStart;
        using (var q = Cmd(c, "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND seq=$s", ("$d", dev), ("$e", (long)epoch), ("$s", (long)seq)))
        {
            if (q.ExecuteScalar() is not long p) return [];
            periodStart = p;
        }

        return Dekkingen(c, dev, epoch, seq, (periodStart - DekkingMargeS) * 1000, totMs);
    }

    /// <summary>
    /// De dekkingen met stempels gebouwd in [<paramref name="minMs"/>, <paramref name="totMs"/>]. Review B6: eerst het bereik van
    /// volgnummers uit de index op <c>gebouwd_op</c>, dan alleen de bladen van die stempels (primaire sleutel), in plaats van
    /// alle latere ketenbladen van het apparaat; zo hangt de kosten af van de breedte van het venster, niet van de leeftijd
    /// van het record.
    /// </summary>
    /// <summary>
    /// De kandidaten van <see cref="Dekkingen"/>. <c>NOT INDEXED</c> houdt SQLite van de index op (device_id, epoch, seq), die alle
    /// latere ketenbladen van het apparaat zou langslopen; de primaire sleutel (volgnummerbereik) blijft bruikbaar.
    /// </summary>
    internal const string DekkingSql = """
                   SELECT b.volgnummer, b.seq, b.blad, t.dienst, t.gen_time, t.accuracy_us, t.ontvangen
                   FROM stempel_bladen b
                   JOIN stempels s ON s.volgnummer = b.volgnummer
                   JOIN stempel_tokens t ON t.volgnummer = b.volgnummer AND t.status = 'geldig'
                   WHERE b.volgnummer BETWEEN $van AND $vtot AND s.gebouwd_op BETWEEN $min AND $tot AND t.gen_time <= $tot
                     AND +b.soort = 'keten' AND +b.device_id = $d AND +b.epoch = $e AND +b.seq >= $s
                   ORDER BY b.seq, b.volgnummer, t.id
        """;

    private static List<(Verbinding Verbinding, long Top)> Dekkingen(SqliteConnection c, string dev, uint epoch, ulong seq, long minMs, long totMs)
    {
        long van, tot;
        using (var q = Cmd(c, "SELECT MIN(volgnummer), MAX(volgnummer) FROM stempels WHERE gebouwd_op BETWEEN $a AND $b", ("$a", minMs), ("$b", totMs)))
        using (var rd = q.ExecuteReader())
        {
            if (!rd.Read() || rd.IsDBNull(0)) return [];
            van = rd.GetInt64(0);
            tot = rd.GetInt64(1);
        }

        var kandidaten = new List<(long Vn, long S, byte[] Blad, string Dienst, long Gen, long? Acc, long Ontvangen)>();
        using (var q = Cmd(c, DekkingSql, ("$van", van), ("$vtot", tot), ("$min", minMs), ("$tot", totMs), ("$d", dev), ("$e", (long)epoch), ("$s", (long)seq)))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read())
            {
                kandidaten.Add((rd.GetInt64(0), rd.GetInt64(1), (byte[])rd[2], rd.GetString(3), rd.GetInt64(4), rd.IsDBNull(5) ? null : rd.GetInt64(5),
                    rd.GetInt64(6)));
            }
        }

        if (kandidaten.Count == 0) return [];

        // De keten seq … max(s) één keer lezen; per top controleren of hij sluit.
        var maxS = kandidaten.Max(x => x.S);
        var keten = new List<(long Seq, byte[] Hash, byte[] Prev, long Ontvangen)>();
        using (var q = Cmd(c, "SELECT seq, hash, prev_hash, received_at FROM records WHERE device_id=$d AND epoch=$e AND seq BETWEEN $a AND $b ORDER BY seq",
                   ("$d", dev), ("$e", (long)epoch), ("$a", (long)seq), ("$b", maxS)))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) keten.Add((rd.GetInt64(0), (byte[])rd[1], (byte[])rd[2], rd.GetInt64(3)));
        }

        // sluit[i] = de records seq … seq+i zijn aaneengesloten en elk verwijst naar de hash van zijn voorganger.
        var beschikbaarTot = new Dictionary<long, (byte[] Hash, long MaxOntvangen)>();
        long maxOntvangen = 0;
        for (var i = 0; i < keten.Count; i++)
        {
            var r = keten[i];
            if (r.Seq != (long)seq + i) break;
            if (i > 0 && !r.Prev.AsSpan().SequenceEqual(keten[i - 1].Hash)) break;
            maxOntvangen = Math.Max(maxOntvangen, r.Ontvangen);
            beschikbaarTot[r.Seq] = (r.Hash, maxOntvangen);
        }

        var uit = new List<(Verbinding, long)>();
        foreach (var k in kandidaten)
        {
            if (!beschikbaarTot.TryGetValue(k.S, out var top)) continue;
            if (Blad.Decode(k.Blad) is not KetenBlad kb || !kb.Recordhash.AsSpan().SequenceEqual(top.Hash)) continue;
            var vt = StempelConstanten.VerbintenisMs(k.Gen, k.Acc);
            if (vt > totMs) continue;
            uit.Add((new Verbinding(k.Dienst, k.Vn, vt, Math.Max(k.Ontvangen, top.MaxOntvangen)), k.S));
        }

        return uit;
    }

    /// <summary>
    /// De dekkingen waaruit het bewijs per dienst de vroegste kiest (review B6): in vensters op <c>gebouwd_op</c> die
    /// verdubbelen tot elke dienst met een geldig token een dekking heeft (of alle stempels gezien zijn), en dan nog één venster
    /// tot de grootste gevonden <c>genTime + accuracy</c>, zodat geen token met een kleinere verbintenistijd gemist wordt.
    /// </summary>
    internal IReadOnlyList<(Verbinding Verbinding, long Top)> VroegsteDekkingen(string dev, uint epoch, ulong seq)
    {
        using var c = Open();
        long periodStart, laatst;
        using (var q = Cmd(c, "SELECT period_start FROM records WHERE device_id=$d AND epoch=$e AND seq=$s", ("$d", dev), ("$e", (long)epoch), ("$s", (long)seq)))
        {
            if (q.ExecuteScalar() is not long p) return [];
            periodStart = p;
        }

        using (var q = Cmd(c, "SELECT MAX(gebouwd_op) FROM stempels"))
        {
            if (q.ExecuteScalar() is not long m) return [];
            laatst = m;
        }

        var diensten = new HashSet<string>();
        using (var q = Cmd(c, "SELECT DISTINCT dienst FROM stempel_tokens WHERE status = 'geldig'"))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) diensten.Add(rd.GetString(0));
        }

        var min = (periodStart - DekkingMargeS) * 1000;
        var venster = 2 * DekkingMargeS * 1000;
        while (true)
        {
            var tot = min + venster;
            var d = Dekkingen(c, dev, epoch, seq, min, tot);
            var gevonden = d.GroupBy(x => x.Verbinding.Dienst).ToDictionary(g => g.Key, g => g.Min(x => x.Verbinding.VerbintenisMs));
            if (diensten.All(gevonden.ContainsKey) || tot >= laatst)
            {
                var grens = gevonden.Count == 0 ? tot : gevonden.Values.Max();
                return grens > tot ? Dekkingen(c, dev, epoch, seq, min, grens) : d;
            }

            venster *= 2;
        }
    }

    /// <summary>
    /// Alle verbindingen van een versie (§6.1): geldige tokens op stempels met een versieblad dat exact de opgeslagen versie
    /// vastlegt (hash, <c>geldig_vanaf</c>). <c>BeschikbaarMs</c> is <c>ontvangen</c> van het token.
    /// </summary>
    internal IReadOnlyList<Verbinding> VersieVerbindingen(string inst, string soort, int versie)
    {
        using var c = Open();
        var tabel = soort == VersieBlad.Registratie ? "registratie" : "installatie_versies";
        byte[] hash;
        long vanaf;
        using (var q = Cmd(c, $"SELECT hash, geldig_vanaf FROM {tabel} WHERE installatie_id=$i AND versie=$v", ("$i", inst), ("$v", versie)))
        using (var rd = q.ExecuteReader())
        {
            if (!rd.Read()) return [];
            hash = (byte[])rd[0];
            vanaf = rd.GetInt64(1);
        }

        var uit = new List<Verbinding>();
        using (var q = Cmd(c, """
                   SELECT b.volgnummer, b.blad, t.dienst, t.gen_time, t.accuracy_us, t.ontvangen
                   FROM stempel_bladen b JOIN stempel_tokens t ON t.volgnummer = b.volgnummer AND t.status = 'geldig'
                   WHERE b.soort = 'versie' AND b.installatie_id = $i AND b.versiesoort = $s AND b.versie = $v
                   ORDER BY b.volgnummer, t.id
                   """, ("$i", inst), ("$s", soort), ("$v", versie)))
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read())
            {
                if (Blad.Decode((byte[])rd[1]) is not VersieBlad vb || !vb.Hash.AsSpan().SequenceEqual(hash) || (long)vb.GeldigVanaf != vanaf) continue;
                uit.Add(new Verbinding(rd.GetString(2), rd.GetInt64(0), StempelConstanten.VerbintenisMs(rd.GetInt64(3), rd.IsDBNull(4) ? null : rd.GetInt64(4)),
                    rd.GetInt64(5)));
            }
        }

        return uit;
    }
}
