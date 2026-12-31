using System.Formats.Cbor;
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
using Obp.Core.Cbor;
using Obp.Core.Records;
using Obp.Core.Records.V1;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>v1-records in het knooppunt: uitkomsten (ontwerp §4), opslag, ack-bijzonderheden en de nieuwe endpoints.</summary>
public sealed class V1NodeTests : IDisposable
{
    private const string Dev = "esp32:0123456789ab";
    private const uint Ep = 21;
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1798761600); // 2027-01-01 00:00Z

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-v1-").FullName;
    private readonly FakeTimeProvider _clock = new(T0.AddHours(10));
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RecordStore _store;
    private readonly string _token;
    private readonly string _reader;

    public V1NodeTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Obp:DataDir", _dir);
            b.UseSetting("Obp:Https", "false");
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
        });
        var tokens = _factory.Services.GetRequiredService<TokenStore>();
        _store = _factory.Services.GetRequiredService<RecordStore>();
        _token = tokens.Create(Dev);
        _reader = tokens.Create("lezer", Role.Lezer);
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

    // ---- records bouwen ---------------------------------------------------------------------------

    private static RecordV1 D(ulong seq, byte[] prev, string firmware = "obp-fw 1.0.0", uint epoch = Ep, string dev = Dev) => new()
    {
        DeviceId = dev, Epoch = epoch, Seq = seq, PrevHash = prev,
        Description = new DeviceDescription
        {
            Device = new DeviceInfo { Brand = "obp", Model = "esp32-s3", Firmware = firmware },
            Sources = new Dictionary<ulong, SourceInfo>
            {
                [1] = new() { Type = "dsmr5", MeterId = "E0000000000000001" },
                [2] = new() { Type = "envoy-local", Serials = [new SerialEntry("envoy", "000000000001")] },
            },
            Channels = new Dictionary<ulong, ChannelInfo>
            {
                [1] = new() { Source = 1, Quantity = "energie", Direction = "afname", MeasuringPoint = "net", Unit = "Wh", Kind = "teller", Label = "net_afname" },
                [2] = new() { Source = 2, Quantity = "energie", Direction = "productie", MeasuringPoint = "pv-ac", Unit = "Wh", Kind = "teller", DelayS = 1200, RefreshS = 900 },
            },
        },
    };

    private static RecordV1 Q(ulong seq, byte[] prev, byte[] dHash, long quarter, uint epoch = Ep, byte[]? block = null) => new()
    {
        DeviceId = Dev, Epoch = epoch, Seq = seq, PrevHash = prev,
        Quarter = new QuarterV1
        {
            PeriodStart = (ulong)(T0.ToUnixTimeSeconds() + quarter * 900),
            DescriptionHash = dHash,
            Channels = new Dictionary<ulong, ChannelQuarter>
            {
                [1] = new()
                {
                    End = 1000 + quarter, Status = "ok", Samples = 900,
                    BoundarySamples = [new((ulong)(T0.ToUnixTimeMilliseconds() + (quarter + 1) * 900_000 - 500), 1000 + quarter)],
                },
                [2] = new() { End = null, Status = "verouderd", Samples = 0, Readings = [] },
            },
            Blocks = new Dictionary<ulong, byte[]> { [2] = block ?? SHA256.HashData([(byte)seq]) },
            Clock = new ClockInfo { TimeSource = "ntp", Measurements = [new ClockMeasurement("apparaat", 1798761000000, 7, 30)] },
        },
    };

    /// <summary>d op seq 1, daarna n kwartieren (seq 2 … n+1) vanaf T0.</summary>
    private static List<byte[]> Keten(int n, uint epoch = Ep)
    {
        var d = RecordCodecV1.Encode(D(1, [], epoch: epoch));
        var list = new List<byte[]> { d };
        var dh = SHA256.HashData(d);
        var prev = dh;
        for (var i = 0; i < n; i++)
        {
            var q = RecordCodecV1.Encode(Q((ulong)i + 2, prev, dh, i, epoch));
            list.Add(q);
            prev = SHA256.HashData(q);
        }

        return list;
    }

    private static byte[] Wijzig(byte[] record, Func<CMap, CMap> f) => CborTree.Write(f((CMap)CborTree.Read(record)));

    private static CMap Met(CMap m, ulong k, CborNode v) =>
        new(m.Entries.Where(e => ((CUInt)e.Key).Value != k).Append(new(new CUInt(k), v)).ToList());

    private static ByteArrayContent Batch(IEnumerable<byte[]> records)
    {
        var w = new CborWriter(CborConformanceMode.Canonical);
        var list = records.ToList();
        w.WriteStartArray(list.Count);
        foreach (var r in list) w.WriteByteString(r);
        w.WriteEndArray();
        var c = new ByteArrayContent(w.Encode());
        c.Headers.ContentType = new MediaTypeHeaderValue("application/cbor");
        return c;
    }

    // ---- opslag -----------------------------------------------------------------------------------

    [Fact]
    public void Beschrijving_en_kwartieren_worden_opgeslagen()
    {
        var k = Keten(2);
        foreach (var r in k) Assert.Null(Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, r)).Marker);
        Assert.Equal([(Ep, 1UL, 3UL)], _store.Ranges(Dev, [Ep]));
        Assert.Equal(ChainStatus.Ok, _store.Chain(Dev, Ep, 3));

        var d = _store.Description(SHA256.HashData(k[0]))!;
        Assert.Equal(Dev, d.DeviceId);
        Assert.Equal("obp-fw 1.0.0", d.Beschrijving.GetProperty("apparaat").GetProperty("firmware").GetString());
        Assert.Equal(k[0], Convert.FromBase64String(d.Cbor));
        Assert.Equal(k[1], _store.RecordBytes(Dev, Ep, 2));
    }

    [Fact]
    public void Kwartier_met_onbekende_beschrijving_wordt_opgeslagen_met_bijzonderheid()
    {
        var k = Keten(1);
        var q = Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, k[1]));
        Assert.Equal(StoreOutcome.BeschrijvingOnbekend, q.Marker);

        // De d komt alsnog binnen: vanaf dan is de beschrijving bekend (afgeleid bij het lezen, niets wordt bijgewerkt).
        Assert.Null(Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, k[0])).Marker);
        Assert.Null(Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, k[1])).Marker);
        var page = _store.QuartersAfter(Dev, 0);
        Assert.True(Assert.Single(page.Items.OfType<QuarterV1Dto>()).BeschrijvingBekend);
    }

    [Fact]
    public void Typefout_wordt_opgeslagen_als_ongeldig_en_herhaald_als_ongeldig()
    {
        var k = Keten(1);
        _store.Store(Dev, k[0]);
        var kapot = Wijzig(k[1], m => Met(m, RecordCodecV1.K.Klok, new CText("ntp")));
        var r = Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, kapot));
        Assert.Equal(StoreOutcome.OpgeslagenOngeldig, r.Marker);
        Assert.False(r.Duplicate);

        var again = Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, kapot));
        Assert.True(again.Duplicate);
        Assert.Equal(StoreOutcome.OpgeslagenOngeldig, again.Marker);
        Assert.Equal([(Ep, 1UL, 2UL)], _store.Ranges(Dev, [Ep]));

        var item = Assert.Single(_store.QuartersAfter(Dev, 0).Items.OfType<InvalidRecordDto>());
        Assert.Equal(("q", (ulong?)T0.ToUnixTimeSeconds()), (item.Soort, item.PeriodStart));
        Assert.Contains("klok", item.Reden);
        Assert.Equal(0, _store.RejectedCount(Dev));
    }

    [Fact]
    public void Ongeldig_kwartier_houdt_zich_aan_de_tijdregels()
    {
        // Ook een ongeldig kwartier met een leesbare period_start mag niet in de toekomst liggen.
        var k = Keten(1);
        var toekomst = Wijzig(RecordCodecV1.Encode(Q(2, SHA256.HashData(k[0]), SHA256.HashData(k[0]), 40)),
            m => Met(m, RecordCodecV1.K.Klok, new CUInt(1)));
        Assert.Equal("kwartier-niet-voorbij", Assert.IsType<StoreOutcome.Later>(_store.Store(Dev, toekomst)).Reason);
    }

    [Fact]
    public void Keten_breuk_is_definitief_in_v1()
    {
        var k = Keten(2);
        _store.Store(Dev, k[0]);
        var verkeerd = RecordCodecV1.Encode(Q(2, Enumerable.Repeat((byte)9, 32).ToArray(), SHA256.HashData(k[0]), 0));
        Assert.Equal("keten-breuk", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, verkeerd)).Reason);

        // Opvolger al binnen, voorganger met andere bytes (andere d) die niet past bij diens prev_hash.
        _store.Store(Dev, k[2]);
        var andereD = RecordCodecV1.Encode(D(1, [], firmware: "anders"));
        Assert.Equal("seq-conflict", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, andereD)).Reason);
        var andereQ = RecordCodecV1.Encode(Q(2, SHA256.HashData(k[0]), SHA256.HashData(k[0]), 0, block: SHA256.HashData([99])));
        Assert.Equal("keten-breuk", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, andereQ)).Reason);
        Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, k[1]));
    }

    [Fact]
    public void Versie_wisselt_alleen_bij_een_nieuwe_epoch()
    {
        _store.Store(Dev, Keten(0)[0]);
        var v2 = Wijzig(RecordCodecV1.Encode(D(2, SHA256.HashData(Keten(0)[0]))), m => Met(m, 0, new CUInt(2)));
        Assert.Equal("versie-gemengd", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, v2)).Reason);
    }

    [Fact]
    public void Tijd_moet_oplopen_en_ander_apparaat_wordt_geweigerd()
    {
        var k = Keten(1);
        _store.Store(Dev, k[0]);
        _store.Store(Dev, k[1]); // seq 2: kwartier 0
        var dh = SHA256.HashData(k[0]);
        var zelfde = RecordCodecV1.Encode(Q(3, SHA256.HashData(k[1]), dh, 0));
        Assert.Equal("tijd-niet-oplopend", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, zelfde)).Reason);

        var vreemd = RecordCodecV1.Encode(D(1, [], dev: "esp32:000000000001"));
        Assert.Equal("ander-apparaat", Assert.IsType<StoreOutcome.Final>(_store.Store(Dev, vreemd)).Reason);
    }

    [Fact]
    public void Onbekende_soort_en_versie_komen_in_tabel_onbekend()
    {
        var k = Keten(1);
        _store.Store(Dev, k[0]);
        var m = Wijzig(k[1], x => Met(x, RecordCodecV1.K.Soort, new CText("m")));
        Assert.Equal(StoreOutcome.OpgeslagenOnbekend, Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, m)).Marker);
        var v3 = CborTree.Write(new CMap([
            new(new CUInt(0), new CUInt(3)), new(new CUInt(1), new CText("q")), new(new CUInt(2), new CText(Dev)),
            new(new CUInt(3), new CUInt(Ep + 1)), new(new CUInt(4), new CUInt(1)), new(new CUInt(5), new CBytes([])),
            new(new CUInt(6), new CText("onbekende inhoud")),
        ]));
        Assert.Equal(StoreOutcome.OpgeslagenOnbekend, Assert.IsType<StoreOutcome.Stored>(_store.Store(Dev, v3)).Marker);

        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT group_concat(versie || ':' || soort || ':' || seq, ',') FROM (SELECT * FROM onbekend ORDER BY versie)";
        Assert.Equal("1:m:2,3:q:1", q.ExecuteScalar());

        var items = _store.QuartersAfter(Dev, 0).Items.OfType<UnknownRecordDto>().ToList();
        Assert.Equal([(1UL, "m"), (3UL, "q")], items.Select(i => (i.RecordVersie, i.Soort)));
    }

    [Fact]
    public void Migratie_van_een_v0_database_accepteert_daarna_v1()
    {
        // Een v0-database met een echt v0-record, geopend door deze versie: het record blijft leesbaar en v1 kan erbij.
        var dir = Directory.CreateTempSubdirectory("obp-mig1-").FullName;
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "obp.db"), Pooling = false }.ToString();
            var v0 = RecordCodec.Encode(new ObpRecord
            {
                Kind = RecordKind.Quarter, DeviceId = "obp-0123456789ab", Epoch = 7, Seq = 1, PrevHash = [],
                PeriodStart = (ulong)T0.ToUnixTimeSeconds(), TimeSource = "ntp", Firmware = "obp-fw 0.1.3",
                Channels = new Dictionary<string, ChannelValue> { ["pv_ac"] = new(5, "ok", 15) }, Envoy = [],
                Blocks = new Dictionary<string, byte[]>(), Serials = new Dictionary<string, string>(),
            });
            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE records (
                        device_id TEXT NOT NULL, epoch INTEGER NOT NULL, seq INTEGER NOT NULL,
                        kind TEXT NOT NULL CHECK (kind IN ('q','gap')), period_start INTEGER, hash BLOB NOT NULL UNIQUE,
                        prev_hash BLOB NOT NULL, gap_kind TEXT, gap_epoch INTEGER, gap_from INTEGER, gap_to INTEGER,
                        bytes BLOB NOT NULL, received_at INTEGER NOT NULL, PRIMARY KEY (device_id, epoch, seq)) WITHOUT ROWID;
                    CREATE TRIGGER records_geen_delete BEFORE DELETE ON records BEGIN SELECT RAISE(ABORT, 'nee'); END;
                    INSERT INTO records VALUES ('obp-0123456789ab', 7, 1, 'q', 1798761600, $h, x'', null, null, null, null, $b, 100);
                    """;
                cmd.Parameters.AddWithValue("$h", SHA256.HashData(v0));
                cmd.Parameters.AddWithValue("$b", v0);
                cmd.ExecuteNonQuery();
            }

            var store = new RecordStore(dir, _clock);
            Assert.Equal(v0, store.RecordBytes("obp-0123456789ab", 7, 1));
            Assert.True(store.Store("obp-0123456789ab", v0) is StoreOutcome.Stored { Duplicate: true, Marker: null });
            Assert.Null(Assert.IsType<StoreOutcome.Stored>(store.Store(Dev, Keten(0)[0])).Marker);
            Assert.Equal("obp-fw 0.1.3", store.All().Devices.Single(x => x.DeviceId == "obp-0123456789ab").Firmware);

            // Alleen toevoegen geldt ook na de herbouw.
            using var check = new SqliteConnection(cs);
            check.Open();
            using var del = check.CreateCommand();
            del.CommandText = "DELETE FROM records";
            Assert.Throws<SqliteException>(() => del.ExecuteNonQuery());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- API --------------------------------------------------------------------------------------

    [Fact]
    public async Task Ack_bevat_knooppunttijd_en_bijzonderheden()
    {
        var k = Keten(1);
        var kapot = Wijzig(k[1], m => Met(m, RecordCodecV1.K.Klok, new CText("ntp")));
        var resp = await Client(_token).PostAsync("/v1/records", Batch([k[0], kapot]));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var r = new CborReader(await resp.Content.ReadAsByteArrayAsync(), CborConformanceMode.Canonical);
        Assert.Equal(5, r.ReadStartMap());
        Assert.Equal(0u, r.ReadUInt32()); r.SkipValue();
        Assert.Equal(1u, r.ReadUInt32()); Assert.Equal(0, r.ReadStartArray()); r.ReadEndArray();
        Assert.Equal(2u, r.ReadUInt32()); Assert.Equal(0, r.ReadStartArray()); r.ReadEndArray();
        Assert.Equal(3u, r.ReadUInt32());
        Assert.Equal(1, r.ReadStartArray());
        Assert.Equal((ulong)_clock.GetUtcNow().ToUnixTimeMilliseconds(), r.ReadUInt64());
        r.ReadEndArray();
        Assert.Equal(4u, r.ReadUInt32());
        Assert.Equal(1, r.ReadStartArray());
        r.ReadStartArray();
        Assert.Equal((Ep, 2UL, "opgeslagen-ongeldig", 1), (r.ReadUInt32(), r.ReadUInt64(), r.ReadTextString(), r.ReadInt32()));
    }

    /// <summary>
    /// Een echt ack-antwoord met alle sleutels (0–4) als vector voor de firmware (testvectors/ack/ack-v1.json).
    /// Batch: [d, kapot, q met typefout, q in de toekomst, versie 2]. Met OBP_WRITE_VECTORS=1 opnieuw schrijven.
    /// </summary>
    [Fact]
    public async Task Ack_v1_vector_for_firmware()
    {
        var k = Keten(1);
        var kapot = Wijzig(k[1], m => Met(m, RecordCodecV1.K.Klok, new CUInt(0)));
        var dh = SHA256.HashData(k[0]);
        var toekomst = RecordCodecV1.Encode(Q(3, SHA256.HashData(kapot), dh, 40));
        var v2 = Wijzig(RecordCodecV1.Encode(D(1, [], epoch: Ep + 1)), m => Met(m, 0, new CUInt(2)));
        var resp = await Client(_token).PostAsync("/v1/records", Batch([k[0], [0xff], kapot, toekomst, v2]));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var bytes = await resp.Content.ReadAsByteArrayAsync();

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "testvectors", "ack", "ack-v1.json");
        var json = JsonSerializer.Serialize(new
        {
            note = "echt antwoord van POST /v1/records met de sleutels 3 (knooppunttijd) en 4 (bijzonderheden); V1NodeTests.Ack_v1_vector_for_firmware",
            items = new object[]
            {
                new { epoch = Ep, seq = 1 }, new { epoch = Ep, seq = 99 }, new { epoch = Ep, seq = 2 }, new { epoch = Ep, seq = 3 },
                new { epoch = Ep + 1, seq = 1 },
            },
            expected = new[] { "stored", "handled", "stored", "pending", "stored" },
            watermark_index = 2,
            node_time_ms = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
            response = Convert.ToHexStringLower(bytes),
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            File.WriteAllText(path, json);
        }

        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public async Task Tijd_voor_elk_geldig_token()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/v1/tijd")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client("onzin").GetAsync("/v1/tijd")).StatusCode);
        var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        foreach (var t in new[] { _token, _reader })
        {
            var j = JsonNode.Parse(await Client(t).GetStringAsync("/v1/tijd"))!;
            Assert.Equal(now, j["tijd_ms"]!.GetValue<long>());
        }

        var c = Client(_token);
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/cbor"));
        var resp = await c.GetAsync("/v1/tijd");
        Assert.Equal("application/cbor", resp.Content.Headers.ContentType?.MediaType);
        var r = new CborReader(await resp.Content.ReadAsByteArrayAsync(), CborConformanceMode.Canonical);
        Assert.Equal(1, r.ReadStartMap());
        Assert.Equal(0u, r.ReadUInt32());
        Assert.Equal((ulong)now, r.ReadUInt64());
    }

    [Fact]
    public async Task Ruwe_records_en_beschrijvingen_voor_lezers()
    {
        var k = Keten(1);
        foreach (var r in k) _store.Store(Dev, r);
        var lezer = Client(_reader);

        var raw = await lezer.GetAsync($"/v1/devices/{Dev}/records/{Ep}/2");
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
        Assert.Equal("application/cbor", raw.Content.Headers.ContentType?.MediaType);
        Assert.Equal(k[1], await raw.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await lezer.GetAsync($"/v1/devices/{Dev}/records/{Ep}/9")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await lezer.GetAsync($"/v1/devices/{Dev}/records/x/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(_token).GetAsync($"/v1/devices/{Dev}/records/{Ep}/2")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync($"/v1/devices/{Dev}/records/{Ep}/2")).StatusCode);

        var hash = Convert.ToHexStringLower(SHA256.HashData(k[0]));
        var d = JsonNode.Parse(await lezer.GetStringAsync($"/v1/beschrijvingen/{hash}"))!;
        Assert.Equal(hash, d["hash"]!.GetValue<string>());
        Assert.Equal(Dev, d["device_id"]!.GetValue<string>());
        Assert.Equal(1, d["seq"]!.GetValue<int>());
        Assert.Equal("dsmr5", d["beschrijving"]!["bronnen"]!["1"]!["type"]!.GetValue<string>());
        Assert.Equal("net_afname", d["beschrijving"]!["kanalen"]!["1"]!["label"]!.GetValue<string>());
        Assert.Equal(1200, d["beschrijving"]!["kanalen"]!["2"]!["vertraging_s"]!.GetValue<int>());
        Assert.Null(d["beschrijving"]!["kanalen"]!["2"]!["label"]);
        Assert.Equal(k[0], Convert.FromBase64String(d["cbor"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await lezer.GetAsync($"/v1/beschrijvingen/{new string('0', 64)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await lezer.GetAsync("/v1/beschrijvingen/abc")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(_token).GetAsync($"/v1/beschrijvingen/{hash}")).StatusCode);
    }

    [Fact]
    public async Task Leesinterface_toont_v1_records_met_eigen_soorten()
    {
        var k = Keten(2);
        foreach (var r in k) _store.Store(Dev, r);
        var gat = RecordCodecV1.Encode(new RecordV1
        {
            DeviceId = Dev, Epoch = Ep, Seq = 4, PrevHash = SHA256.HashData(k[2]),
            Gap = new GapV1(GapKind.Time, null, (ulong)T0.ToUnixTimeSeconds() + 1800, (ulong)T0.ToUnixTimeSeconds() + 2699, "stroomuitval"),
        });
        _store.Store(Dev, gat);
        var lezer = Client(_reader);

        var page = JsonNode.Parse(await lezer.GetStringAsync($"/v1/devices/{Dev}/quarters?after_rx=0"))!;
        var items = page["items"]!.AsArray();
        Assert.Equal(["d", "q1", "q1", "gap"], items.Select(i => i!["kind"]!.GetValue<string>()));
        var q = items[1]!;
        Assert.Equal(1, q["versie"]!.GetValue<int>());
        Assert.True(q["beschrijving_bekend"]!.GetValue<bool>());
        Assert.Equal("net_afname", q["kanalen"]!["1"]!["label"]!.GetValue<string>());
        Assert.Equal(1000, q["kanalen"]!["1"]!["eind"]!.GetValue<long>());
        Assert.Null(q["kanalen"]!["2"]!["eind"]);
        Assert.Equal("verouderd", q["kanalen"]!["2"]!["status"]!.GetValue<string>());
        Assert.Equal(2, q["kanalen"]!["1"]!["grensmonsters"]![0]!.AsArray().Count);
        Assert.Equal("onderweg", q["blokken"]!["2"]!.GetValue<string>());
        Assert.Equal(7, q["klok"]!["metingen"]![0]!["afwijking_ms"]!.GetValue<int>());
        Assert.Equal("tijd", items[3]!["gap_kind"]!.GetValue<string>());

        var window = JsonNode.Parse(await lezer.GetStringAsync(
            $"/v1/devices/{Dev}/quarters?from={T0.ToUnixTimeSeconds()}&to={T0.ToUnixTimeSeconds() + 3600}"))!;
        Assert.Equal(["q1", "q1", "gap"], window["items"]!.AsArray().Select(i => i!["kind"]!.GetValue<string>()));

        var dev = JsonNode.Parse(await lezer.GetStringAsync("/v1/devices"))!["devices"]!.AsArray().Single()!;
        Assert.Equal("obp-fw 1.0.0", dev["firmware"]!.GetValue<string>());
        Assert.Equal(["2", "net_afname"], dev["channels"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal("ok", dev["chain"]!.GetValue<string>());
        Assert.Equal(4, dev["last_seq"]!.GetValue<int>());
    }

    [Fact]
    public async Task Blokken_van_v1_kwartieren_worden_aangenomen()
    {
        var blok = "blokinhoud"u8.ToArray();
        var d = RecordCodecV1.Encode(D(1, []));
        var dh = SHA256.HashData(d);
        var q = RecordCodecV1.Encode(Q(2, dh, dh, 0, block: SHA256.HashData(blok)));
        _store.Store(Dev, d);
        _store.Store(Dev, q);
        var content = new ByteArrayContent(blok);
        var resp = await Client(_token).PutAsync($"/v1/blocks/{Convert.ToHexStringLower(SHA256.HashData(blok))}", content);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
    }
}
