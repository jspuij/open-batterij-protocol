using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Records;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>
/// Leesinterface voor Home Assistant: rollen, <c>GET /v1/devices/{id}/quarters</c> en de gedeelde testvector
/// <c>testvectors/ha/quarters.json</c> (met OBP_WRITE_VECTORS=1 opnieuw schrijven).
/// </summary>
public sealed class ReadApiTests : IDisposable
{
    private const string Dev = "obp-0123456789ab";
    private const string Serial = "122233334444";
    private static readonly long T0 = 1798761600; // 2027-01-01 00:00Z (01:00 in Nederland)

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-read-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.FromUnixTimeSeconds(T0).AddHours(10));
    private readonly WebApplicationFactory<Program> _factory;
    private readonly TokenStore _tokens;
    private readonly RecordStore _store;

    public ReadApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Obp:DataDir", _dir);
            b.UseSetting("Obp:Https", "false");
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
        });
        _tokens = _factory.Services.GetRequiredService<TokenStore>();
        _store = _factory.Services.GetRequiredService<RecordStore>();
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private HttpClient Client(string? token)
    {
        var c = _factory.CreateClient();
        if (token is not null) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    // ---- scenario -------------------------------------------------------------------------------

    private sealed class Chain(uint epoch)
    {
        private byte[] _prev = [];
        public uint Epoch { get; } = epoch;
        public ulong Seq { get; private set; }
        public Dictionary<ulong, byte[]> Bytes { get; } = [];

        public byte[] Quarter(long ps, long wh, string status, ulong samples = 15, string? serial = Serial)
        {
            Seq++;
            return Add(new ObpRecord
            {
                Kind = RecordKind.Quarter, DeviceId = Dev, Epoch = Epoch, Seq = Seq, PrevHash = _prev,
                PeriodStart = (ulong)ps, TimeSource = "ntp", Firmware = "obp-fw 0.1.0",
                Channels = new Dictionary<string, ChannelValue> { ["pv_ac"] = new(wh, status, samples) }, Envoy = [],
                Blocks = new Dictionary<string, byte[]> { ["envoy"] = SHA256.HashData(BitConverter.GetBytes(ps + Epoch)) },
                Serials = serial is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["envoy"] = serial },
            });
        }

        public byte[] TimeGap(long from, long to, string reason)
        {
            Seq++;
            return Add(new ObpRecord
            {
                Kind = RecordKind.Gap, DeviceId = Dev, Epoch = Epoch, Seq = Seq, PrevHash = _prev, TimeSource = "ntp",
                Firmware = "obp-fw 0.1.0", GapKind = GapKind.Time, GapFrom = (ulong)from, GapTo = (ulong)to,
                GapReason = reason,
            });
        }

        public byte[] SeqGap(ulong from, ulong to, string reason)
        {
            Seq++;
            return Add(new ObpRecord
            {
                Kind = RecordKind.Gap, DeviceId = Dev, Epoch = Epoch, Seq = Seq, PrevHash = _prev, TimeSource = "ntp",
                Firmware = "obp-fw 0.1.0", GapKind = GapKind.Seq, GapEpoch = Epoch, GapFrom = from, GapTo = to,
                GapReason = reason,
            });
        }

        private byte[] Add(ObpRecord r)
        {
            var b = RecordCodec.Encode(r);
            _prev = SHA256.HashData(b);
            Bytes[r.Seq] = b;
            return b;
        }
    }

    private static long Q(int n) => T0 + n * 900L;

    /// <summary>
    /// Alle gevallen voor de delta-regel in HA (zie testvectors/ha/deltas.json): deels als eerste kwartier, fout met herhaalde
    /// stand, tijdgat na stroomuitval, geen-data met stand 0, negatieve sprong, reset, ander serienummer, ontbrekend
    /// serienummer, seq-gat (verloren records), nieuwe epoch met dezelfde bron, twee epochs met hetzelfde kwartier.
    /// Aankomst is bewust ongeordend: seq 2 en het tijdgat komen laat.
    /// </summary>
    private void StoreScenario()
    {
        var a = new Chain(7);
        var r = new Dictionary<string, byte[]>();
        r["7/1"] = a.Quarter(Q(0), 1000, "deels", 8);
        r["7/2"] = a.Quarter(Q(1), 1010, "ok");
        r["7/3"] = a.Quarter(Q(2), 1010, "fout", 0);
        r["7/4"] = a.Quarter(Q(3), 1025, "ok");
        r["7/5"] = a.TimeGap(Q(4), Q(6) - 1, "stroomuitval");
        r["7/6"] = a.Quarter(Q(6), 1060, "deels", 9);
        r["7/7"] = a.Quarter(Q(7), 0, "geen-data", 0);
        r["7/8"] = a.Quarter(Q(8), 1070, "ok");
        r["7/9"] = a.Quarter(Q(9), 1050, "ok");
        r["7/10"] = a.Quarter(Q(10), 1052, "ok");
        r["7/11"] = a.Quarter(Q(11), 500, "reset");
        r["7/12"] = a.Quarter(Q(12), 510, "ok");
        r["7/13"] = a.Quarter(Q(13), 520, "ok", serial: "999999999999");
        r["7/14"] = a.Quarter(Q(14), 530, "ok", serial: "999999999999");
        r["7/15"] = a.Quarter(Q(15), 540, "ok", serial: null);
        a.Quarter(Q(16), 548, "ok", serial: null);   // seq 16 en 17 gaan verloren in de ring
        a.Quarter(Q(17), 555, "ok", serial: null);
        r["7/18"] = a.SeqGap(16, 17, "ring-vol");
        r["7/19"] = a.Quarter(Q(18), 560, "ok", serial: null);

        var b = new Chain(8);
        r["8/1"] = b.Quarter(Q(20), 580, "deels", 5, serial: null);
        r["8/2"] = b.Quarter(Q(21), 600, "ok", serial: null);
        var c = new Chain(9);
        r["9/1"] = c.Quarter(Q(21), 605, "ok", serial: null);   // zelfde kwartier als 8/2, andere stand
        r["9/2"] = c.Quarter(Q(22), 610, "ok", serial: null);

        string[] order =
        [
            "7/1", "7/3", "7/4", "7/6", "7/7", "7/8", "7/9", "7/10", "7/2", "7/11", "7/12", "7/13", "7/14", "7/15",
            "7/5", "7/18", "7/19", "8/1", "8/2", "9/1", "9/2",
        ];
        foreach (var k in order)
        {
            _clock.Advance(TimeSpan.FromSeconds(7));
            var o = _store.Store(Dev, r[k]);
            Assert.True(o is StoreOutcome.Stored, $"{k}: {o}");
        }

        // Blokstatus: één aanwezig, één verloren, de rest onderweg.
        var first = RecordDecoder.Decode(r["7/1"]).Record!.Blocks!["envoy"];
        Assert.Equal(BlockPut.Created, _store.PutBlock(Dev, first, BitConverter.GetBytes(Q(0) + 7)));
        var lost = RecordDecoder.Decode(r["7/2"]).Record!.Blocks!["envoy"];
        _store.MarkLost(Dev, [lost]);
    }

    [Fact]
    public async Task Vector_for_home_assistant()
    {
        StoreScenario();
        var lezer = _tokens.Create("homeassistant", Role.Lezer);
        var all = await Client(lezer).GetStringAsync($"/v1/devices/{Dev}/quarters?after_rx=0");
        var day = await Client(lezer).GetStringAsync($"/v1/devices/{Dev}/quarters?from={T0 - 3600}&to={T0 + 23 * 3600}");
        var devices = await Client(lezer).GetStringAsync("/v1/devices");

        // store_id is willekeurig per database: in de vector vervangen door een vaste waarde.
        string Fix(string json)
        {
            var n = JsonNode.Parse(json)!;
            n["store_id"] = "0123456789abcdef0123456789abcdef";
            return n.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        var vector = new JsonObject
        {
            ["note"] = "echte antwoorden van het knooppunt (ReadApiTests.Vector_for_home_assistant); deltas.json hoort erbij",
            ["device_id"] = Dev,
            ["after_rx_0"] = JsonNode.Parse(Fix(all)),
            ["window"] = new JsonObject { ["from"] = T0 - 3600, ["to"] = T0 + 23 * 3600, ["response"] = JsonNode.Parse(Fix(day)) },
            ["devices"] = JsonNode.Parse(Fix(devices)),
        };
        var text = vector.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        var path = Path.Combine(RepoRoot(), "testvectors", "ha", "quarters.json");
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        Assert.Equal(text, File.ReadAllText(path));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo-root niet gevonden");
    }

    // ---- rollen ---------------------------------------------------------------------------------

    [Fact]
    public async Task Rollen_bepalen_wat_mag()
    {
        StoreScenario();
        var device = _tokens.Create(Dev);
        var lezer = _tokens.Create("homeassistant", Role.Lezer);
        var beheer = _tokens.Create(TokenStore.AdminDevice);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client("onzin").GetAsync("/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(device).GetAsync("/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(device).GetAsync($"/v1/devices/{Dev}/quarters?after_rx=0")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client(lezer).GetAsync("/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client(beheer).GetAsync($"/v1/devices/{Dev}/quarters?after_rx=0")).StatusCode);

        // Lezer en beheer mogen niets aanleveren: 403, geen 401 (geen onterechte reauth in HA).
        foreach (var t in new[] { lezer, beheer })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(t).PostAsync("/v1/records", new ByteArrayContent([0x80]))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(t).PutAsync($"/v1/blocks/{new string('0', 64)}", new ByteArrayContent([1]))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(t).PostAsync("/v1/blocks/lost", new ByteArrayContent([0x80]))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await Client(device).PostAsync("/v1/records", new ByteArrayContent([0x80]))).StatusCode);
    }

    // ---- quarters ---------------------------------------------------------------------------------

    private async Task<JsonElement> Get(string url)
    {
        var lezer = _tokens.Create("t", Role.Lezer);
        var resp = await Client(lezer).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    [Fact]
    public async Task After_rx_pagineert_in_aankomstvolgorde()
    {
        StoreScenario();
        var seen = new List<string>();
        long after = 0;
        var pages = 0;
        while (true)
        {
            var page = await Get($"/v1/devices/{Dev}/quarters?after_rx={after}&limit=5");
            pages++;
            var rx = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("rx_id").GetInt64()).ToList();
            Assert.True(rx.SequenceEqual(rx.Order()));
            Assert.All(rx, r => Assert.True(r > after));
            seen.AddRange(page.GetProperty("items").EnumerateArray()
                .Select(i => $"{i.GetProperty("epoch").GetUInt32()}/{i.GetProperty("seq").GetUInt64()}"));
            after = page.GetProperty("next_rx").GetInt64();
            if (!page.GetProperty("more").GetBoolean()) break;
        }

        Assert.Equal(5, pages);
        Assert.Equal(21, seen.Count);
        Assert.Equal("7/2", seen[8]);   // laat binnengekomen
        var empty = await Get($"/v1/devices/{Dev}/quarters?after_rx={after}");
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal(after, empty.GetProperty("next_rx").GetInt64());
    }

    [Fact]
    public async Task Venster_rondt_af_en_neemt_overlappende_gaten_mee()
    {
        StoreScenario();
        // 01:05..01:50Z → [01:00, 02:00): kwartieren 4..7; tijdgat 4..5 overlapt.
        var page = await Get($"/v1/devices/{Dev}/quarters?from={Q(4) + 300}&to={Q(7) + 600}");
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["gap", "q", "q"], items.Select(i => i.GetProperty("kind").GetString()));
        var gap = items[0];
        Assert.Equal("tijd", gap.GetProperty("gap_kind").GetString());
        Assert.Equal(Q(4), gap.GetProperty("time_from").GetInt64());
        Assert.Equal(Q(6) - 1, gap.GetProperty("time_to").GetInt64());
        Assert.Equal(JsonValueKind.Null, gap.GetProperty("seq_from").ValueKind);
        Assert.Equal("stroomuitval", gap.GetProperty("reason").GetString());

        var q = items[1];
        Assert.Equal(Q(6), q.GetProperty("period_start").GetInt64());
        var ch = q.GetProperty("channels").GetProperty("pv_ac");
        Assert.Equal(1060, ch.GetProperty("end_wh").GetInt64());
        Assert.Equal("deels", ch.GetProperty("status").GetString());
        Assert.Equal(9UL, ch.GetProperty("samples").GetUInt64());
        Assert.Equal(Serial, q.GetProperty("sources").GetProperty("envoy").GetString());
    }

    [Fact]
    public async Task Seq_gat_krijgt_tijden_van_de_buren()
    {
        StoreScenario();
        var page = await Get($"/v1/devices/{Dev}/quarters?from={Q(16)}&to={Q(18)}");
        var gap = page.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("seq", gap.GetProperty("gap_kind").GetString());
        Assert.Equal(16UL, gap.GetProperty("seq_from").GetUInt64());
        Assert.Equal(17UL, gap.GetProperty("seq_to").GetUInt64());
        Assert.Equal(Q(16), gap.GetProperty("time_from").GetInt64());   // na seq 15 (Q15)
        Assert.Equal(Q(18) - 1, gap.GetProperty("time_to").GetInt64()); // vóór seq 19 (Q18)
    }

    [Theory]
    [InlineData("from=0&to=691201", HttpStatusCode.BadRequest)]  // 8 dagen + afronding
    [InlineData("from=0&to=691200", HttpStatusCode.OK)]
    [InlineData("from=900&to=900", HttpStatusCode.BadRequest)]
    [InlineData("from=x&to=1", HttpStatusCode.BadRequest)]
    [InlineData("after_rx=-1", HttpStatusCode.BadRequest)]
    [InlineData("after_rx=0&limit=0", HttpStatusCode.BadRequest)]
    [InlineData("", HttpStatusCode.BadRequest)]
    public async Task Ongeldige_parameters(string qs, HttpStatusCode expected)
    {
        StoreScenario();
        var lezer = _tokens.Create("t", Role.Lezer);
        Assert.Equal(expected, (await Client(lezer).GetAsync($"/v1/devices/{Dev}/quarters?{qs}")).StatusCode);
    }

    [Fact]
    public async Task Seq_gat_met_ontbrekende_buur_loopt_open_door()
    {
        // Epoch 7: seq 1 (Q0) is er; seq 2..3 zijn verloren; het gat-record (seq 4) is er, maar geen kwartier erna.
        var a = new Chain(7);
        var r1 = a.Quarter(Q(0), 1000, "ok");
        a.Quarter(Q(1), 1010, "ok");
        a.Quarter(Q(2), 1020, "ok");
        var gat = a.SeqGap(2, 3, "ring-vol");
        Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, r1));
        Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, gat));

        // Een venster ver na Q0: het gat begint na Q0 en heeft geen bekend einde, dus het overlapt.
        var page = await Get($"/v1/devices/{Dev}/quarters?from={Q(8)}&to={Q(12)}");
        var g = page.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("seq", g.GetProperty("gap_kind").GetString());
        Assert.Equal(Q(1), g.GetProperty("time_from").GetInt64());
        Assert.Equal(JsonValueKind.Null, g.GetProperty("time_to").ValueKind);

        // Een venster dat eindigt vóór het begin van het gat bevat het niet.
        var before = await Get($"/v1/devices/{Dev}/quarters?from={Q(-4)}&to={Q(1)}");
        Assert.Equal(["q"], before.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task Apparaat_met_alleen_weigeringen_heeft_lege_kwartieren()
    {
        Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, new byte[] { 0xff }));
        var devices = await Get("/v1/devices");
        var dev = devices.GetProperty("devices").EnumerateArray().Single();
        Assert.Equal(Dev, dev.GetProperty("device_id").GetString());
        Assert.Equal(1, dev.GetProperty("rejected").GetInt32());

        var page = await Get($"/v1/devices/{Dev}/quarters?after_rx=0");
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(0, page.GetProperty("next_rx").GetInt64());
        var window = await Get($"/v1/devices/{Dev}/quarters?from={Q(0)}&to={Q(4)}");
        Assert.Empty(window.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Onbekend_apparaat_is_404()
    {
        var lezer = _tokens.Create("t", Role.Lezer);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(lezer).GetAsync("/v1/devices/obp-000000000000/quarters?after_rx=0")).StatusCode);
    }

    [Fact]
    public async Task Overzicht_ketenstatus_klopt_met_chain()
    {
        StoreScenario();
        var devices = await Get("/v1/devices");
        var dev = devices.GetProperty("devices").EnumerateArray().Single();
        Assert.Equal("ok", dev.GetProperty("chain").GetString());
        Assert.Equal(9U, dev.GetProperty("current_epoch").GetUInt32());
        Assert.Equal(Q(22), dev.GetProperty("last_period_start").GetInt64());
        Assert.Equal(21, dev.GetProperty("last_rx_id").GetInt64());
        Assert.Equal(2, dev.GetProperty("gap_records").GetInt32());
        Assert.Equal("obp-fw 0.1.0", dev.GetProperty("firmware").GetString());
        var e7 = dev.GetProperty("epochs").EnumerateArray().First();
        Assert.Equal(1, e7.GetProperty("gap_explained").GetInt32());
        Assert.Equal(0, e7.GetProperty("chain_open").GetInt32());
        Assert.Equal(ChainStatus.GapExplained, _store.Chain(Dev, 7, 18));
    }

    // ---- migratie ---------------------------------------------------------------------------------

    [Fact]
    public void Migratie_van_een_database_zonder_rollen_en_aankomsten()
    {
        var dir = Directory.CreateTempSubdirectory("obp-mig-").FullName;
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "obp.db"), Pooling = false }.ToString();
            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                // Schema van versie 0 (zoals uitgerold op 2026-12-30), met twee records die in omgekeerde volgorde binnenkwamen.
                cmd.CommandText = """
                    CREATE TABLE tokens (token_hash BLOB PRIMARY KEY, device_id TEXT NOT NULL, created_at INTEGER NOT NULL) WITHOUT ROWID;
                    INSERT INTO tokens VALUES (x'01', 'beheer', 1), (x'02', 'obp-0123456789ab', 1);
                    CREATE TABLE records (
                        device_id TEXT NOT NULL, epoch INTEGER NOT NULL, seq INTEGER NOT NULL,
                        kind TEXT NOT NULL CHECK (kind IN ('q','gap')), period_start INTEGER, hash BLOB NOT NULL UNIQUE,
                        prev_hash BLOB NOT NULL, gap_kind TEXT, gap_epoch INTEGER, gap_from INTEGER, gap_to INTEGER,
                        bytes BLOB NOT NULL, received_at INTEGER NOT NULL, PRIMARY KEY (device_id, epoch, seq)) WITHOUT ROWID;
                    INSERT INTO records VALUES ('obp-0123456789ab', 7, 1, 'q', 0, x'aa', x'', null, null, null, null, x'', 200);
                    INSERT INTO records VALUES ('obp-0123456789ab', 7, 2, 'q', 900, x'bb', x'aa', null, null, null, null, x'', 100);
                    """;
                cmd.ExecuteNonQuery();
            }

            var tokens = new TokenStore(dir);
            var store = new RecordStore(dir, TimeProvider.System);
            _ = tokens;
            using var check = new SqliteConnection(cs);
            check.Open();
            string Q1(string sql)
            {
                using var q = check.CreateCommand();
                q.CommandText = sql;
                return string.Join(",", Read(q));
            }

            static IEnumerable<string> Read(SqliteCommand q)
            {
                using var rd = q.ExecuteReader();
                while (rd.Read()) yield return Convert.ToString(rd.GetValue(0))!;
            }

            Assert.Equal("4", Q1("PRAGMA user_version")); // schemaversies 3 (fase K2) en 4 (tijdstempels) voegen alleen tabellen toe
            // Schemaversie 2 bouwt records opnieuw op: rijen en bytes blijven, nieuwe kolommen hebben hun standaardwaarde.
            Assert.Equal("1:0:,2:0:", Q1("SELECT seq || ':' || versie || ':' || coalesce(status, '') FROM records ORDER BY seq"));
            Assert.Equal("aa,bb", Q1("SELECT lower(hex(hash)) FROM records ORDER BY seq"));
            Assert.Equal("beheer,device", Q1("SELECT role FROM tokens ORDER BY token_hash"));
            Assert.Equal("2,1", Q1("SELECT seq FROM arrivals ORDER BY rx_id"));   // op ontvangsttijd
            Assert.Matches("^[0-9a-f]{32}$", store.StoreId);

            // Opnieuw openen verandert niets.
            var again = new RecordStore(dir, TimeProvider.System);
            Assert.Equal(store.StoreId, again.StoreId);
            Assert.Equal("2,1", Q1("SELECT seq FROM arrivals ORDER BY rx_id"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("UPDATE arrivals SET seq = 99")]
    [InlineData("DELETE FROM arrivals")]
    public void Arrivals_is_alleen_toevoegen(string sql)
    {
        StoreScenario();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }
}
