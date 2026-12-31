using System.Formats.Cbor;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Records;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

public sealed class ApiTests : IDisposable
{
    private const string Dev = "obp-0123456789ab";
    private const uint Ep = 7;
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1798761600);

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-api-").FullName;
    private readonly FakeTimeProvider _clock = new(T0.AddHours(10));
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _token;

    public ApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Obp:DataDir", _dir);
            b.UseSetting("Obp:Https", "false");
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
        });
        _token = _factory.Services.GetRequiredService<TokenStore>().Create(Dev);
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private HttpClient Client(string? token = null)
    {
        var c = _factory.CreateClient();
        if (token is not null) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static byte[] Blok(int i)
    {
        var w = new CborWriter(CborConformanceMode.Canonical);
        w.WriteStartMap(2);
        w.WriteUInt32(0); w.WriteUInt32(0);
        w.WriteUInt32(1); w.WriteTextString("envoy");
        w.WriteEndMap();
        var raw = w.Encode();
        using var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)) d.Write(raw);
        ms.WriteByte((byte)i); // maakt elk blok uniek; DeflateStream negeert bytes na het eindblok
        return ms.ToArray();
    }

    private static List<byte[]> Keten(int n, string dev = Dev, long start = 0)
    {
        var list = new List<byte[]>();
        byte[] prev = [];
        for (var i = 1; i <= n; i++)
        {
            var bytes = RecordCodec.Encode(new ObpRecord
            {
                Kind = RecordKind.Quarter, DeviceId = dev, Epoch = Ep, Seq = (ulong)i, PrevHash = prev,
                PeriodStart = (ulong)(T0.ToUnixTimeSeconds() + start) + (ulong)(i - 1) * 900, TimeSource = "ntp", Firmware = "test",
                Channels = new Dictionary<string, ChannelValue> { ["pv_ac"] = new(i, "ok", 15) }, Envoy = [],
                Blocks = new Dictionary<string, byte[]> { ["envoy"] = SHA256.HashData(Blok(i)) },
                Serials = new Dictionary<string, string>(),
            });
            list.Add(bytes);
            prev = SHA256.HashData(bytes);
        }

        return list;
    }

    /// <summary>
    /// Een echt ack-antwoord als vector voor obp_ack in de firmware (testvectors/ack/ack.json).
    /// Batch: [opgeslagen, kapot, later, later]. Met OBP_WRITE_VECTORS=1 opnieuw schrijven.
    /// </summary>
    [Fact]
    public async Task Ack_vector_for_firmware()
    {
        var k = Keten(3, start: 10 * 3600 - 900);   // seq 1 is voorbij, seq 2 en 3 nog niet
        var resp = await Client(_token).PostAsync("/v1/records", Batch([k[0], new byte[] { 0xff }, k[1], k[2]]));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var full = await resp.Content.ReadAsByteArrayAsync();

        // ack.json bevat sleutels 0–2 van het antwoord, ongewijzigd sinds v0. Het volledige antwoord (met de later
        // toegevoegde sleutels 3 en 4) staat in ack-v1.json (Ack_v1_vector_for_firmware).
        var bytes = AckKeys(full, maxKey: 2);
        Assert.Equal(full, AckKeys(full, maxKey: uint.MaxValue));

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "testvectors", "ack", "ack.json");
        var json = JsonSerializer.Serialize(new
        {
            note = "echt antwoord van POST /v1/records (ApiTests.Ack_vector_for_firmware)",
            items = new object[]
            {
                new { epoch = Ep, seq = 1 }, new { epoch = Ep, seq = 99 }, new { epoch = Ep, seq = 2 }, new { epoch = Ep, seq = 3 },
            },
            response = Convert.ToHexStringLower(bytes),
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, json);
        }

        Assert.Equal(json, File.ReadAllText(path));
    }

    /// <summary>Codeert het ack opnieuw met alleen de sleutels ≤ <paramref name="maxKey"/> (canoniek, waarden ongewijzigd).</summary>
    private static byte[] AckKeys(byte[] ack, uint maxKey)
    {
        var r = new CborReader(ack, CborConformanceMode.Canonical);
        var kept = new List<(uint Key, ReadOnlyMemory<byte> Value)>();
        var n = r.ReadStartMap();
        for (var i = 0; i < n; i++)
        {
            var key = r.ReadUInt32();
            var value = r.ReadEncodedValue();
            if (key <= maxKey) kept.Add((key, value));
        }

        r.ReadEndMap();
        var w = new CborWriter(CborConformanceMode.Canonical);
        w.WriteStartMap(kept.Count);
        foreach (var (key, value) in kept)
        {
            w.WriteUInt32(key);
            w.WriteEncodedValue(value.Span);
        }

        w.WriteEndMap();
        return w.Encode();
    }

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

    private sealed record Ack(List<(uint, ulong, ulong)> Ranges, List<(uint?, ulong?, string, int)> Handled,
        List<(uint?, ulong?, string, int)> Later)
    {
        /// <summary>Sleutel 3: tijd van het knooppunt (ms).</summary>
        public ulong? NodeTimeMs { get; set; }

        /// <summary>Sleutel 4: bijzonderheden bij opgeslagen records.</summary>
        public List<(uint, ulong, string, int)> Notes { get; } = [];
    }

    private static async Task<Ack> ReadAck(HttpResponseMessage resp)
    {
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/cbor", resp.Content.Headers.ContentType?.MediaType);
        var r = new CborReader(await resp.Content.ReadAsByteArrayAsync(), CborConformanceMode.Canonical);
        var ack = new Ack([], [], []);
        var n = r.ReadStartMap();
        for (var i = 0; i < n; i++)
        {
            var key = r.ReadUInt32();
            if (key == 3)
            {
                Assert.Equal(1, r.ReadStartArray());
                ack.NodeTimeMs = r.ReadUInt64();
                r.ReadEndArray();
                continue;
            }

            if (key == 4)
            {
                var m = r.ReadStartArray();
                for (var j = 0; j < m; j++)
                {
                    Assert.Equal(4, r.ReadStartArray());
                    ack.Notes.Add((r.ReadUInt32(), r.ReadUInt64(), r.ReadTextString(), r.ReadInt32()));
                    r.ReadEndArray();
                }

                r.ReadEndArray();
                continue;
            }

            var len = r.ReadStartArray();
            for (var j = 0; j < len; j++)
            {
                r.ReadStartArray();
                switch (key)
                {
                    case 0: ack.Ranges.Add((r.ReadUInt32(), r.ReadUInt64(), r.ReadUInt64())); break;
                    case 1:
                        uint? e = r.PeekState() == CborReaderState.Null ? Nul(r) : r.ReadUInt32();
                        ulong? s = r.PeekState() == CborReaderState.Null ? Nul(r) : r.ReadUInt64();
                        ack.Handled.Add((e, s, r.ReadTextString(), r.ReadInt32()));
                        break;
                    case 2:
                        uint? le = r.PeekState() == CborReaderState.Null ? Nul(r) : r.ReadUInt32();
                        ulong? ls = r.PeekState() == CborReaderState.Null ? Nul(r) : r.ReadUInt64();
                        ack.Later.Add((le, ls, r.ReadTextString(), r.ReadInt32()));
                        break;
                }

                r.ReadEndArray();
            }

            r.ReadEndArray();
        }

        return ack;

        static uint? Nul(CborReader r)
        {
            r.ReadNull();
            return null;
        }
    }

    [Fact]
    public async Task Zonder_of_met_verkeerd_token_is_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().PostAsync("/v1/records", Batch(Keten(1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client("verkeerd").PostAsync("/v1/records", Batch(Keten(1)))).StatusCode);
    }

    [Fact]
    public async Task Batch_geeft_bereiken_en_splitst_weigeringen()
    {
        var k = Keten(4);
        var vreemd = Keten(1, dev: "obp-000000000001")[0];
        var ack = await ReadAck(await Client(_token).PostAsync("/v1/records",
            Batch([k[0], k[1], k[3], new byte[] { 0xff }, vreemd])));

        Assert.Equal([(Ep, 1UL, 2UL), (Ep, 4UL, 4UL)], ack.Ranges);
        Assert.Contains((null, null, "niet-canoniek", 3), ack.Handled);
        Assert.Contains((Ep, 1UL, "ander-apparaat", 4), ack.Handled);
        Assert.Empty(ack.Later);
    }

    [Fact]
    public async Task Kwartier_in_de_toekomst_komt_in_later()
    {
        // De klok staat op T0+10h; een kwartier dat om T0+10h begint is nog niet voorbij.
        var ack = await ReadAck(await Client(_token).PostAsync("/v1/records", Batch(Keten(1, start: 10 * 3600))));
        Assert.Equal([(Ep, 1UL, "kwartier-niet-voorbij", 0)], ack.Later);
        Assert.Empty(ack.Ranges);
    }

    [Fact]
    public async Task Onbekende_recordversie_wordt_opgeslagen_en_bevestigd_met_bijzonderheid()
    {
        // Vanaf v1 kent het knooppunt versie 1. Een hogere versie met een geldige envelop wordt opgeslagen (tabel onbekend),
        // staat in de bereiken van sleutel 0, en krijgt in sleutel 4 de bijzonderheid opgeslagen-onbekend.
        // (Tot en met v0 gaf het knooppunt hier later/versie-onbekend.)
        // De versie wisselt alleen bij een nieuwe epoch: het record van versie 2 begint epoch Ep + 1.
        var k = Keten(2);
        var v0 = (Obp.Core.Cbor.CMap)RecordCodec.ToNode(RecordDecoder.Decode(Keten(1)[0]).Record!);
        var nieuw = Obp.Core.Cbor.CborTree.Write(new Obp.Core.Cbor.CMap(v0.Entries
            .Select(e => ((Obp.Core.Cbor.CUInt)e.Key).Value switch
            {
                0 => new(e.Key, new Obp.Core.Cbor.CUInt(2)),
                3 => new KeyValuePair<Obp.Core.Cbor.CborNode, Obp.Core.Cbor.CborNode>(e.Key, new Obp.Core.Cbor.CUInt(Ep + 1)),
                _ => e,
            }).ToList()));
        var ack = await ReadAck(await Client(_token).PostAsync("/v1/records", Batch([k[0], k[1], nieuw])));

        Assert.Equal([(Ep, 1UL, 2UL), (Ep + 1, 1UL, 1UL)], ack.Ranges);
        Assert.Empty(ack.Handled);
        Assert.Empty(ack.Later);
        Assert.Equal([(Ep + 1, 1UL, "opgeslagen-onbekend", 2)], ack.Notes);
        Assert.Equal((ulong)_clock.GetUtcNow().ToUnixTimeMilliseconds(), ack.NodeTimeMs);
        Assert.Equal(0, _factory.Services.GetRequiredService<RecordStore>().RejectedCount(Dev));
    }

    [Fact]
    public async Task Kwartier_meer_dan_een_dag_in_de_toekomst_is_afgehandeld()
    {
        var ack = await ReadAck(await Client(_token).PostAsync("/v1/records", Batch(Keten(1, start: 40 * 3600))));
        Assert.Equal([(Ep, 1UL, "tijd-onmogelijk", 0)], ack.Handled);
        Assert.Empty(ack.Later);
    }

    [Fact]
    public void Token_voor_ongeldig_device_id_wordt_geweigerd()
    {
        var tokens = _factory.Services.GetRequiredService<TokenStore>();
        Assert.Throws<ArgumentException>(() => tokens.Create("obp-0123456789AB"));
        Assert.Throws<ArgumentException>(() => tokens.Create("meetkastje"));
        Assert.NotNull(tokens.Create(TokenStore.AdminDevice));
        Assert.NotNull(tokens.Create("homeassistant", Role.Lezer));
    }

    [Theory]
    [InlineData("OBP-0123456789AB", 2)]
    [InlineData("obp-0123456789ab", 0)]
    [InlineData("beheer", 0)]
    public void Cli_token_nieuw_controleert_device_id(string device, int exit)
    {
        var err = Console.Error;
        var output = Console.Out;
        var sw = new StringWriter();
        Console.SetError(sw);
        Console.SetOut(TextWriter.Null);
        try
        {
            Assert.Equal(exit, Obp.Node.Cli.Run(["token", "nieuw", device, $"--Obp:DataDir={_dir}"]));
        }
        finally
        {
            Console.SetError(err);
            Console.SetOut(output);
        }

        if (exit != 0) Assert.Contains("Ongeldig device_id", sw.ToString());
    }

    [Fact]
    public async Task Te_grote_batch_is_413()
    {
        var many = Enumerable.Repeat(Keten(1)[0], 65);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await Client(_token).PostAsync("/v1/records", Batch(many))).StatusCode);
    }

    [Fact]
    public async Task Buitenste_array_moet_bytestrings_bevatten()
    {
        var c = new ByteArrayContent([0x81, 0x01]); // [1]
        c.Headers.ContentType = new MediaTypeHeaderValue("application/cbor");
        Assert.Equal(HttpStatusCode.BadRequest, (await Client(_token).PostAsync("/v1/records", c)).StatusCode);
    }

    private static ByteArrayContent Raw(byte[] b) => new(b);

    [Fact]
    public async Task Blokken_uploaden()
    {
        var k = Keten(2);
        await Client(_token).PostAsync("/v1/records", Batch(k));
        var b1 = Blok(1);
        var h1 = Convert.ToHexString(SHA256.HashData(b1)).ToLowerInvariant();
        var c = Client(_token);

        Assert.Equal(HttpStatusCode.Created, (await c.PutAsync($"/v1/blocks/{h1}", Raw(b1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PutAsync($"/v1/blocks/{h1}", Raw(b1))).StatusCode);
        var h2 = Convert.ToHexString(SHA256.HashData(Blok(2))).ToLowerInvariant();
        Assert.Equal((HttpStatusCode)422, (await c.PutAsync($"/v1/blocks/{h2}", Raw(b1))).StatusCode);
        var onbekend = Convert.ToHexString(SHA256.HashData("x"u8)).ToLowerInvariant();
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsync($"/v1/blocks/{onbekend}", Raw("x"u8.ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().PutAsync($"/v1/blocks/{h1}", Raw(b1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsync("/v1/blocks/xyz", Raw(b1))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await c.PutAsync($"/v1/blocks/{h1}", Raw(new byte[1024 * 1024 + 1]))).StatusCode);

        // Het blok is raw deflate met daarin CBOR.
        var path = _factory.Services.GetRequiredService<RecordStore>().BlockPath(SHA256.HashData(b1));
        using var inflate = new DeflateStream(File.OpenRead(path), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        inflate.CopyTo(ms);
        var rd = new CborReader(ms.ToArray(), CborConformanceMode.Canonical);
        Assert.Equal(2, rd.ReadStartMap());
    }

    [Fact]
    public async Task Verloren_blokken_melden()
    {
        await Client(_token).PostAsync("/v1/records", Batch(Keten(1)));
        var h = SHA256.HashData(Blok(1));
        var w = new CborWriter();
        w.WriteStartArray(1);
        w.WriteByteString(h);
        w.WriteEndArray();
        var c = new ByteArrayContent(w.Encode());
        c.Headers.ContentType = new MediaTypeHeaderValue("application/cbor");

        Assert.Equal(HttpStatusCode.NoContent, (await Client(_token).PostAsync("/v1/blocks/lost", c)).StatusCode);
        Assert.Equal(BlockStatus.Verloren, _factory.Services.GetRequiredService<RecordStore>().Block(h));
    }

    [Fact]
    public async Task Status_toont_apparaat()
    {
        var k = Keten(3);
        await Client(_token).PostAsync("/v1/records", Batch([k[0], k[2]]));

        // Lezen vereist een lezer- of beheertoken, ook lokaal.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().GetAsync("/v1/devices")).StatusCode);
        var beheer = _factory.Services.GetRequiredService<TokenStore>().Create(TokenStore.AdminDevice);
        var json = await Client(beheer).GetStringAsync("/v1/devices");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(_factory.Services.GetRequiredService<RecordStore>().StoreId, doc.RootElement.GetProperty("store_id").GetString());
        var dev = doc.RootElement.GetProperty("devices").EnumerateArray().Single();
        Assert.Equal(Dev, dev.GetProperty("device_id").GetString());
        Assert.Equal("onverklaard-gat", dev.GetProperty("chain").GetString());
        Assert.Equal(["pv_ac"], dev.GetProperty("channels").EnumerateArray().Select(e => e.GetString()));
        var ep = dev.GetProperty("epochs").EnumerateArray().Single();
        Assert.Equal(3, ep.GetProperty("last_seq").GetInt64());
        Assert.Equal(1, ep.GetProperty("chain_open").GetInt32());
        Assert.Equal(2, dev.GetProperty("blocks").GetProperty("onderweg").GetInt32());
    }
}
