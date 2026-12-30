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
        var bytes = await resp.Content.ReadAsByteArrayAsync();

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
        List<(uint, ulong, string, int)> Later);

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
                    case 2: ack.Later.Add((r.ReadUInt32(), r.ReadUInt64(), r.ReadTextString(), r.ReadInt32())); break;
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
