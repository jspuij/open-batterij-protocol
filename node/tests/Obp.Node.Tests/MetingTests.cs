using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Stempels;
using Obp.Node.Storage;
using Xunit.Abstractions;

namespace Obp.Node.Tests;

/// <summary>
/// Metingen voor review B6/B7 op een synthetische database van ongeveer een jaar (35 000 kwartieren, 3 apparaten, een
/// stempel per kwartier met twee tokens). Alleen met <c>OBP_METING=1</c>: de opbouw kost tientallen seconden.
/// </summary>
public sealed class MetingTests(ITestOutputHelper uit) : IDisposable
{
    private const long T0 = InstallatieTests.T0;
    private const int Kwartieren = 35_000;
    private static readonly string[] Apparaten = ["esp32:000000000001", "esp32:000000000002", "esp32:000000000003"];
    private readonly string _dir = Directory.CreateTempSubdirectory("obp-meting-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static byte[] Hash(string dev, long seq) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{dev}/{seq}"));

    /// <summary>Vult de database rechtstreeks: records met een sluitende keten, stempels met kop- en ketenbladen, tokens.</summary>
    private RecordStore Bouw(FakeTimeProvider klok)
    {
        var store = new RecordStore(_dir, klok);
        var storeId = store.StoreIdBytes;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        using var tx = c.BeginTransaction();
        SqliteCommand Cmd(string sql)
        {
            var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            return cmd;
        }

        using var rec = Cmd("INSERT INTO records(device_id, epoch, seq, kind, period_start, hash, prev_hash, bytes, received_at) VALUES ($d, 1, $s, 'q', $p, $h, $v, x'00', $o)");
        foreach (var n in new[] { "$d", "$s", "$p", "$h", "$v", "$o" }) rec.Parameters.Add(new SqliteParameter(n, null));
        foreach (var dev in Apparaten)
        {
            var prev = Array.Empty<byte>();
            for (long s = 1; s <= Kwartieren; s++)
            {
                var h = Hash(dev, s);
                var ps = T0 + (s - 1) * 900;
                rec.Parameters["$d"].Value = dev;
                rec.Parameters["$s"].Value = s;
                rec.Parameters["$p"].Value = ps;
                rec.Parameters["$h"].Value = h;
                rec.Parameters["$v"].Value = prev;
                rec.Parameters["$o"].Value = (ps + 960) * 1000;
                rec.ExecuteNonQuery();
                prev = h;
            }
        }

        using var st = Cmd("INSERT INTO stempels(volgnummer, kwartier, gebouwd_op, wortel, vorige, aantal) VALUES ($n, $k, $g, $w, $v, 5)");
        using var bl = Cmd("INSERT INTO stempel_bladen(volgnummer, deel, idx, soort, blad, device_id, epoch, seq) VALUES ($n, $d, $i, $s, $b, $dev, $e, $q)");
        using var tk = Cmd("""
            INSERT INTO stempel_tokens(volgnummer, dienst, rol, url, token, tokenhash, gen_time, accuracy_us, policy, serienummer, signer, ontvangen, status)
            VALUES ($n, $d, 'primair', 'http://x', x'00', $h, $g, 500000, '1', $s, x'00', $o, 'geldig')
            """);
        foreach (var n in new[] { "$n", "$k", "$g", "$w", "$v" }) st.Parameters.Add(new SqliteParameter(n, null));
        foreach (var n in new[] { "$n", "$d", "$i", "$s", "$b", "$dev", "$e", "$q" }) bl.Parameters.Add(new SqliteParameter(n, null));
        foreach (var n in new[] { "$n", "$d", "$h", "$g", "$s", "$o" }) tk.Parameters.Add(new SqliteParameter(n, null));
        byte[]? vorigeWortel = null;
        var vorigeTokens = new List<byte[]>();
        for (long vn = 1; vn <= Kwartieren; vn++)
        {
            var k = T0 + vn * 900;
            var g = (k + 150) * 1000;
            var kop = new KopBlad(storeId, (ulong)vn, (ulong)k, (ulong)g, ["a", "b"]);
            var vorige = vorigeWortel is null ? null : new VorigeBlad((ulong)vn - 1, vorigeWortel, vorigeTokens);
            var boom = StempelBoom.Bouw(kop, vorige, Apparaten.Select(d => ("huis", (Blad)new KetenBlad(d, 1, (ulong)vn, Hash(d, vn)))));

            // Bladen eerst (de trigger van review A4), dan de stempelregel.
            foreach (var (deel, lijst) in boom.Bomen)
            {
                for (var i = 0; i < lijst.Count; i++)
                {
                    var b = Blad.Decode(lijst[i]);
                    bl.Parameters["$n"].Value = vn;
                    bl.Parameters["$d"].Value = deel;
                    bl.Parameters["$i"].Value = i;
                    bl.Parameters["$s"].Value = b.Soort;
                    bl.Parameters["$b"].Value = lijst[i];
                    bl.Parameters["$dev"].Value = (object?)(b as KetenBlad)?.DeviceId ?? DBNull.Value;
                    bl.Parameters["$e"].Value = b is KetenBlad ? 1L : DBNull.Value;
                    bl.Parameters["$q"].Value = b is KetenBlad kb ? (long)kb.Seq : DBNull.Value;
                    bl.ExecuteNonQuery();
                }
            }

            st.Parameters["$n"].Value = vn;
            st.Parameters["$k"].Value = k;
            st.Parameters["$g"].Value = g;
            st.Parameters["$w"].Value = boom.Wortel;
            st.Parameters["$v"].Value = vn == 1 ? DBNull.Value : vn - 1;
            st.ExecuteNonQuery();
            vorigeWortel = boom.Wortel;
            vorigeTokens = [];
            foreach (var d in new[] { "a", "b" })
            {
                var th = RandomNumberGenerator.GetBytes(32);
                vorigeTokens.Add(th);
                tk.Parameters["$n"].Value = vn;
                tk.Parameters["$d"].Value = d;
                tk.Parameters["$h"].Value = th;
                tk.Parameters["$g"].Value = g + 500;
                tk.Parameters["$s"].Value = RandomNumberGenerator.GetBytes(8);
                tk.Parameters["$o"].Value = g + 1000;
                tk.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return store;
    }

    private double Ms(Action a, int n = 1)
    {
        a(); // opwarmen
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < n; i++) a();
        return sw.Elapsed.TotalMilliseconds / n;
    }

    [Fact]
    public void Jaar_aan_kwartieren_dekking_bewijs_en_bouwen()
    {
        if (Environment.GetEnvironmentVariable("OBP_METING") != "1") return;
        var klok = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(T0 + (Kwartieren + 2) * 900L));
        var sw = Stopwatch.StartNew();
        var store = Bouw(klok);
        uit.WriteLine($"opbouw: {sw.Elapsed.TotalSeconds:0.0} s");

        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString()))
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "EXPLAIN QUERY PLAN " + RecordStore.DekkingSql;
            foreach (var p in new[] { "$van", "$vtot", "$min", "$tot", "$e", "$s" }) q.Parameters.AddWithValue(p, 1L);
            q.Parameters.AddWithValue("$d", Apparaten[0]);
            using var rd = q.ExecuteReader();
            while (rd.Read()) uit.WriteLine($"plan: {rd.GetString(3)}");
        }

        long Grens(long seq) => (T0 + (seq - 1) * 900 + 900 + StempelConstanten.GrensNaS) * 1000;
        foreach (var seq in new long[] { 100, Kwartieren / 2, Kwartieren - 100 })
        {
            var n = store.RecordVerbindingen(Apparaten[0], 1, (ulong)seq, Grens(seq)).Count;
            uit.WriteLine($"dekking seq {seq}: {Ms(() => store.RecordVerbindingen(Apparaten[0], 1, (ulong)seq, Grens(seq)), 20):0.00} ms ({n} verbindingen)");
        }

        uit.WriteLine($"bijwerken 1000 records van één apparaat (vanaf seq 1): {Ms(() =>
        {
            for (long s = 1; s <= 1000; s++) store.RecordVerbindingen(Apparaten[0], 1, (ulong)s, Grens(s));
        }):0} ms");
        uit.WriteLine($"bewijs seq 100: {Ms(() => store.RecordBewijs(Apparaten[0], 1, 100), 5):0.0} ms");
        uit.WriteLine($"bewijs seq {Kwartieren / 2}: {Ms(() => store.RecordBewijs(Apparaten[0], 1, Kwartieren / 2), 5):0.0} ms");
        uit.WriteLine($"verbintenisbron openen: {Ms(() => store.VerbintenisBron(), 5):0.0} ms");
        klok.Advance(TimeSpan.FromMinutes(20));
        sw.Restart();
        var s = store.BouwStempel(T0 + (Kwartieren + 2) * 900L, ["a", "b"]);
        uit.WriteLine($"stempel bouwen (eilandtoppen, dekking): {sw.Elapsed.TotalMilliseconds:0} ms, {s?.Aantal} bladen");
    }
}
