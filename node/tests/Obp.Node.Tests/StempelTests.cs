using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Installaties;
using Obp.Core.Stempels;
using Obp.Node.Stempels;
using Obp.Node.Storage;
using Obp.Tests.Gedeeld;

namespace Obp.Node.Tests;

/// <summary>
/// Stappen 3–5 van de bouwvolgorde (ontwerp tijdstempels §17): client en controle met de test-TSA, schema 4 en opslag,
/// en de achtergronddienst met een nepklok. Geen enkel verzoek gaat naar een echte dienst: alles loopt via
/// <see cref="NepHandler"/>.
/// </summary>
public sealed class StempelTests : IDisposable
{
    internal const long T0 = InstallatieTests.T0; // 2027-01-01 00:00Z
    internal const long Q = 900;
    internal const string UrlA = "http://tsa-a.test/tsr", UrlB = "http://tsa-b.test/tsr", UrlX = "http://tsa-x.test/tsr", UrlR = "http://tsa-r.test/tsr";

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-stempel-").FullName;
    private readonly VerstelbareKlok _clock = new(DateTimeOffset.FromUnixTimeSeconds(T0 - 3600));

    /// <summary>Een nepklok die ook terug kan (een klok die verspringt, review B2); timers lopen op de onderliggende nepklok.</summary>
    internal sealed class VerstelbareKlok(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private TimeSpan _verschuiving;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _verschuiving;

        public void Zet(DateTimeOffset doel)
        {
            var basis = doel - _verschuiving;
            if (basis < base.GetUtcNow()) _verschuiving = doel - base.GetUtcNow();
            else SetUtcNow(basis);
        }
    }
    private readonly RecordStore _store;
    private readonly NepHandler _http = new();
    private readonly TestPki _pkiA = TestPki.Gedeeld("A"), _pkiB = TestPki.Gedeeld("B"), _pkiX = TestPki.Gedeeld("X"), _pkiR = TestPki.Gedeeld("R");
    private readonly TestTsa _a, _b, _x, _r;

    public StempelTests()
    {
        _store = new RecordStore(_dir, _clock);
        _a = new TestTsa(_pkiA, () => _clock.GetUtcNow());
        _b = new TestTsa(_pkiB, () => _clock.GetUtcNow());
        _x = new TestTsa(_pkiX, () => _clock.GetUtcNow());
        _r = new TestTsa(_pkiR, () => _clock.GetUtcNow());
        _http.Zet(UrlA, _a);
        _http.Zet(UrlB, _b);
        _http.Zet(UrlX, _x);
        _http.Zet(UrlR, _r);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private void Klok(long unixS) => _clock.Zet(DateTimeOffset.FromUnixTimeSeconds(unixS));

    internal static StempelOpties Opties(TestPki a, TestPki b, TestPki? x = null, TestPki? r = null, bool? aan = true)
    {
        var d = new List<StempelDienstConfig>
        {
            new("a", UrlA, a.Root, TimeSpan.FromSeconds(1), DienstRol.Primair),
            new("b", UrlB, b.Root, TimeSpan.FromSeconds(15), DienstRol.Primair),
        };
        if (x is not null) d.Add(new("x", UrlX, x.Root, TimeSpan.FromSeconds(15), DienstRol.Extra));
        if (r is not null) d.Add(new("r", UrlR, r.Root, TimeSpan.FromSeconds(15), DienstRol.Reserve));
        return new StempelOpties(aan, 120, 300, 30, d, []);
    }

    private StempelPlanner Planner(StempelOpties? o = null) =>
        new(_store, o ?? Opties(_pkiA, _pkiB, _pkiX, _pkiR), new TsaVerbinding(_http), _clock, NullLogger.Instance);

    /// <summary>Levert v0-records 1..n van één apparaat (period_start T0 + (i−1)·900), elk een minuut na het eigen kwartier.</summary>
    private List<byte[]> V0Keten(int n, uint epoch = 7, string dev = InstallatieTests.V0Dev, int vanaf = 1, List<byte[]>? bestaand = null,
        ISet<int>? overslaan = null)
    {
        var l = bestaand ?? [];
        var prev = l.Count == 0 ? [] : SHA256.HashData(l[^1]);
        for (var i = l.Count + 1; i <= n; i++)
        {
            var r = Obp.Core.Records.RecordCodec.Encode(new Obp.Core.Records.ObpRecord
            {
                Kind = Obp.Core.Records.RecordKind.Quarter, DeviceId = dev, Epoch = epoch, Seq = (ulong)i, PrevHash = prev,
                PeriodStart = (ulong)(T0 + (i - 1) * Q), TimeSource = "ntp", Firmware = "test", Channels = InstallatieTests.V0Kanalen(1), Envoy = [],
                Blocks = new Dictionary<string, byte[]>(), Serials = new Dictionary<string, string>(),
            });
            l.Add(r);
            prev = SHA256.HashData(r);
        }

        for (var i = vanaf; i <= n; i++)
        {
            if (overslaan?.Contains(i) == true) continue;
            Klok(Math.Max(_clock.GetUtcNow().ToUnixTimeSeconds(), T0 + i * Q + 60));
            Assert.IsType<StoreOutcome.Stored>(_store.Store(dev, l[i - 1]));
        }

        return l;
    }

    // ================================================================================================ stap 3: client

    private TsaClient Client(TimeSpan? marge = null) => new(_http, _clock, TimeSpan.FromSeconds(30), marge ?? TimeSpan.FromSeconds(300));

    private static readonly byte[] Wortel = SHA256.HashData("wortel"u8.ToArray());

    private StempelDienstConfig DienstA => new("a", UrlA, _pkiA.Root, TimeSpan.FromSeconds(1), DienstRol.Primair);

    [Fact]
    public async Task Client_geldig_token_met_generieke_user_agent()
    {
        Klok(T0);
        var p = await Client().Vraag(DienstA, Wortel, default);
        Assert.Equal(TsaPoging.Geldig, p.Uitkomst);
        Assert.Equal(200, p.Http);
        Assert.Equal(T0 * 1000, p.Token!.GenTimeMs);
        Assert.Equal(_pkiA.Tsa.RawData, p.Token.Signer.RawData);
        var (url, ua, ct) = Assert.Single(_http.Verzoeken);
        Assert.Equal((UrlA, "Mozilla/5.0", "application/timestamp-query"), (url, ua, ct));
        Assert.DoesNotContain("obp", ua, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("nonce", TsaPoging.Ongeldig)]
    [InlineData("imprint", TsaPoging.Ongeldig)]
    [InlineData("rejection", TsaPoging.Geweigerd)]
    [InlineData("500", TsaPoging.Fout)]
    [InlineData("timeout", TsaPoging.Fout)]
    [InlineData("ess", TsaPoging.Ongeldig)]
    [InlineData("marge", TsaPoging.Afwijkend)]
    [InlineData("zonder-accuracy", TsaPoging.Geldig)]
    public async Task Client_varianten(string variant, string verwacht)
    {
        Klok(T0);
        _a.Volgende.Enqueue(variant switch
        {
            "nonce" => new TsaGedrag { VerkeerdeNonce = true },
            "imprint" => new TsaGedrag { VerkeerdeImprint = true },
            "rejection" => new TsaGedrag { Rejection = true },
            "500" => new TsaGedrag { Http500 = true },
            "timeout" => new TsaGedrag { TimeOut = true },
            "ess" => new TsaGedrag { GeenEss = true },
            "marge" => new TsaGedrag { Klokfout = TimeSpan.FromSeconds(301) },
            _ => new TsaGedrag { ZonderAccuracy = true },
        });
        var p = await Client().Vraag(DienstA, Wortel, default);
        Assert.Equal(verwacht, p.Uitkomst);
        if (variant == "zonder-accuracy") Assert.Null(p.Token!.AccuracyUs);
        if (variant == "marge") Assert.NotNull(p.Token);
        if (variant is "nonce" or "imprint" or "rejection" or "500" or "timeout" or "ess") Assert.Null(p.Token);
    }

    [Theory]
    [InlineData(TsaCert.EkuNietKritiek)]
    [InlineData(TsaCert.EkuMetCodeSigning)]
    public async Task Client_weigert_verkeerde_eku(TsaCert soort)
    {
        Klok(T0);
        using var pki = new TestPki("E", soort);
        _http.Zet(UrlA, new TestTsa(pki, () => _clock.GetUtcNow()));
        var p = await Client().Vraag(DienstA with { Anker = pki.Root }, Wortel, default);
        Assert.Equal(TsaPoging.Ongeldig, p.Uitkomst);
    }

    [Fact]
    public async Task Client_onbekend_anker_en_retry_after()
    {
        Klok(T0);
        Assert.Equal(TsaPoging.Ongeldig, (await Client().Vraag(DienstA with { Anker = _pkiB.Root }, Wortel, default)).Uitkomst);
        _a.Volgende.Enqueue(new TsaGedrag { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(90) });
        var p = await Client().Vraag(DienstA, Wortel, default);
        Assert.Equal((TsaPoging.Fout, 429, TimeSpan.FromSeconds(90)), (p.Uitkomst, p.Http, p.RetryAfter));
    }

    /// <summary>Een groot antwoord dat telt hoeveel er gelezen is.</summary>
    private sealed class TelStroom(long lengte) : Stream
    {
        public long Gelezen;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, lengte - Gelezen);
            Gelezen += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Gelezen; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Review_B8_een_te_groot_antwoord_wordt_niet_helemaal_gelezen()
    {
        Klok(T0);
        var stroom = new TelStroom(64L * 1024 * 1024);
        _http.Zet(UrlA, (_, _) =>
        {
            var c = new StreamContent(stroom);
            c.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/timestamp-reply");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = c });
        });
        var p = await Client().Vraag(DienstA, Wortel, default);
        Assert.Equal(TsaPoging.Fout, p.Uitkomst);
        Assert.True(stroom.Gelezen < 1024 * 1024, $"{stroom.Gelezen} bytes gelezen");
    }

    // ================================================================================================ stap 4: schema en opslag

    [Fact]
    public void Migratie_van_schema_3_naar_4_laat_alles_staan()
    {
        V0Keten(3);
        _store.NieuweInstallatie("huis");
        var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db"), Pooling = false }.ToString();
        string Dump()
        {
            using var c = new SqliteConnection(cs);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT group_concat(device_id || epoch || seq || hex(hash) || received_at, ';') FROM records";
            var r = (string)q.ExecuteScalar()!;
            q.CommandText = "SELECT value FROM meta WHERE key = 'store_id'";
            return r + "|" + q.ExecuteScalar();
        }

        // Terug naar schema 3: stempeltabellen en de store_id-trigger weg.
        using (var c = new SqliteConnection(cs))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                DROP TABLE stempels; DROP TABLE stempel_bladen; DROP TABLE stempel_pogingen; DROP TABLE stempel_tokens;
                DROP TABLE certificaten; DROP TABLE token_certificaten; DROP TABLE intrekking; DROP TRIGGER meta_store_id_vast;
                PRAGMA user_version = 3;
                """;
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var voor = Dump();
        var store = new RecordStore(_dir, _clock);
        Assert.Equal(voor, Dump());
        using (var c = new SqliteConnection(cs))
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT (SELECT user_version FROM pragma_user_version) || ':' || (SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN " +
                            "('stempels','stempel_bladen','stempel_pogingen','stempel_tokens','certificaten','token_certificaten','intrekking'))";
            Assert.Equal("4:7", q.ExecuteScalar());

            // store_id: UPDATE geweigerd; alleen-toevoegen op de stempeltabellen.
            q.CommandText = "UPDATE meta SET value = 'x' WHERE key = 'store_id'";
            Assert.Throws<SqliteException>(() => q.ExecuteNonQuery());
            q.CommandText = "INSERT INTO stempel_pogingen(volgnummer, dienst, url, tijd, uitkomst) VALUES (1, 'a', 'u', 1, 'fout')";
            q.ExecuteNonQuery();
            q.CommandText = "UPDATE stempel_pogingen SET uitkomst = 'geldig'";
            Assert.Throws<SqliteException>(() => q.ExecuteNonQuery());
            q.CommandText = "DELETE FROM stempel_pogingen";
            Assert.Throws<SqliteException>(() => q.ExecuteNonQuery());
        }

        Assert.Equal(_store.StoreId, store.StoreId);
        Assert.Null(store.LaatsteStempel());
        Assert.False(store.OoitGeslaagd());
    }

    [Fact]
    public void Store_id_mag_verwijderd_worden_voor_herstel()
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db"), Pooling = false }.ToString();
        using (var c = new SqliteConnection(cs))
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "DELETE FROM meta WHERE key = 'store_id'";
            q.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var nieuw = new RecordStore(_dir, _clock);
        Assert.NotEqual(_store.StoreId, nieuw.StoreId);
    }

    [Fact]
    public void Bouwen_eilandtoppen_versies_deelbomen_en_dekking_per_primaire_dienst()
    {
        // Installatie met de impliciete beschrijving; een v0-apparaat met twee eilanden (seq 1–3 en 5–6; 4 ontbreekt) en
        // een ongekoppeld tweede apparaat.
        _store.NieuweInstallatie("huis");
        _store.Koppel("huis", InstallatieTests.V0Dev);
        _store.NieuweBeschrijving("huis", ImplicieteV0.Beschrijving, null);
        _store.NieuweRegistratie("huis", InstallatieTests.V0Registratie, null);
        var keten = V0Keten(6, overslaan: new HashSet<int> { 4 });
        Assert.Null(_store.LaatsteStempel());
        var ander = "obp-00000000000a";
        V0Keten(5, epoch: 3, dev: ander);

        Klok(T0 + 7 * Q + 150);
        var s1 = _store.BouwStempel(T0 + 7 * Q, ["a", "b"])!;
        Assert.Equal(1, s1.Volgnummer);
        Assert.Null(s1.Vorige);
        var bladen = _store.Bladen(1);
        Assert.Equal(["apparaat:obp-00000000000a", "huis"], bladen.Where(b => b.Deel != "").Select(b => b.Deel).Distinct().Order(StringComparer.Ordinal));
        var ketens = bladen.Where(b => b.Soort == "keten").Select(b => (KetenBlad)Blad.Decode(b.Blad)).ToList();
        Assert.Equal([(ander, 5ul), (InstallatieTests.V0Dev, 3ul), (InstallatieTests.V0Dev, 6ul)],
            ketens.Select(k => (k.DeviceId, k.Seq)).OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item2));
        var versies = bladen.Where(b => b.Soort == "versie").Select(b => (VersieBlad)Blad.Decode(b.Blad)).ToList();
        Assert.Equal(2, versies.Count);
        // De impliciete beschrijving draagt het device_id van het enige v0-apparaat (§7.4).
        Assert.Equal(InstallatieTests.V0Dev, versies.Single(v => v.Versiesoort == "beschrijving").DeviceId);
        Assert.Null(versies.Single(v => v.Versiesoort == "registratie").DeviceId);
        var kop = (KopBlad)Blad.Decode(bladen.Single(b => b.Soort == "kop").Blad);
        Assert.Equal((1ul, (ulong)(T0 + 7 * Q)), (kop.Volgnummer, kop.Kwartier));
        Assert.Equal(_store.StoreIdBytes, kop.StoreId);
        Assert.Equal(["a", "b"], kop.Primair);
        Assert.Equal(s1.Wortel, _store.Boom(1)!.Wortel);

        // Zonder tokens blijft alles ongedekt: de tweede stempel heeft dezelfde bladen plus een vorige.
        var s2 = _store.BouwStempel(T0 + 8 * Q, ["a", "b"])!;
        Assert.Equal(1, s2.Vorige);
        Assert.Equal(s1.Aantal + 1, s2.Aantal);

        // Een token van alleen dienst a dekt nog niets (gedekt = elke primaire dienst, §3.1).
        Token(2, "a", _a);
        var s3 = _store.BouwStempel(T0 + 9 * Q, ["a", "b"])!;
        Assert.Equal(5, _store.Bladen(3).Count(b => b.Soort is "keten" or "versie"));
        var vorige = (VorigeBlad)Blad.Decode(_store.Bladen(3).Single(b => b.Soort == "vorige").Blad);
        Assert.Equal(_store.Tokens(2).Select(t => t.Tokenhash), vorige.Tokenhashes);

        // Met tokens van a en b op dezelfde stempel: gedekt, geen nieuw blad → geen stempel, geen volgnummer.
        Token(3, "a", _a);
        Token(3, "b", _b);
        Assert.Null(_store.BouwStempel(T0 + 10 * Q, ["a", "b"]));
        Assert.Equal(3, _store.LaatsteStempel()!.Volgnummer);

        // Een nieuw record maakt een nieuwe top: alleen die wordt een blad.
        V0Keten(7, vanaf: 7, bestaand: keten);
        var s4 = _store.BouwStempel(T0 + 11 * Q, ["a", "b"])!;
        var b4 = _store.Bladen(s4.Volgnummer).Where(b => b.Soort is "keten" or "versie").Select(b => Blad.Decode(b.Blad)).ToList();
        Assert.Equal(7ul, ((KetenBlad)Assert.Single(b4)).Seq);
        // Een andere lijst primaire diensten in de configuratie maakt de oude dekking onvoldoende voor de nieuwe dienst.
        Token(s4.Volgnummer, "a", _a);
        Token(s4.Volgnummer, "b", _b);
        var s5 = _store.BouwStempel(T0 + 12 * Q, ["a", "x"])!;
        Assert.Equal(5, _store.Bladen(s5.Volgnummer).Count(b => b.Soort is "keten" or "versie")); // toppen 3, 7, ander 5 en twee versies
    }

    private void Token(long volgnummer, string dienst, TestTsa tsa, string status = "geldig")
    {
        var s = _store.Stempel(volgnummer)!;
        var token = tsa.Token(s.Wortel, null, TsaGedrag.Goed);
        var g = TokenControle.Controleer(token, s.Wortel, tsa.Pki.Root).Gegevens!;
        _store.BewaarToken(volgnummer, dienst, "primair", "http://" + dienst, g, _clock.GetUtcNow().ToUnixTimeMilliseconds(), status);
    }

    [Fact]
    public void Bouwen_gebeurt_onder_BEGIN_IMMEDIATE()
    {
        V0Keten(2);
        var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db"), Pooling = false, DefaultTimeout = 1 }.ToString();
        var geblokkeerd = false;
        _store.NaVergrendeling = () =>
        {
            using var c = new SqliteConnection(cs);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "BEGIN IMMEDIATE;"; // in één opdracht met een PRAGMA ervoor voert Microsoft.Data.Sqlite de BEGIN niet uit
            try
            {
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 5)
            {
                geblokkeerd = true;
            }

        };
        Klok(T0 + 3 * Q);
        Assert.NotNull(_store.BouwStempel(T0 + 2 * Q, ["a", "b"]));
        Assert.True(geblokkeerd, "een tweede schrijver moet tijdens het bouwen wachten");
    }

    [Fact]
    public void Certificaten_eenmalig_en_token_zonder_certificaten()
    {
        V0Keten(1);
        Klok(T0 + 2 * Q);
        _store.BouwStempel(T0 + Q, ["a", "b"]);
        Token(1, "a", _a);
        Token(1, "a", _a); // tweede token van dezelfde dienst (na een afwijkend token mag dat, §8.1)
        var tokens = _store.Tokens(1);
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t => Assert.Empty(new System.Security.Cryptography.Pkcs.SignedCms().Also(c => c.Decode(t.Token)).Certificates));
        Assert.Equal(_pkiA.Tsa.RawData, Assert.Single(_store.TokenCertificaten(tokens[0].Id)));
        Assert.Equal(_pkiA.Tsa.RawData, _store.Certificaat(SHA256.HashData(_pkiA.Tsa.RawData)));
        // Het token met de bewaarde certificaten is weer volledig te controleren.
        var extra = _store.TokenCertificaten(tokens[0].Id).Select(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate);
        Assert.True(TokenControle.Controleer(tokens[0].Token, _store.Stempel(1)!.Wortel, _pkiA.Root, extra).Geldig);
    }

    // ================================================================================================ stap 5: planner

    [Fact]
    public void Spreiding_is_vast_per_store_id_en_tussen_0_en_60()
    {
        var p = Planner();
        Assert.InRange(p.Spreiding, 0, 60);
        Assert.Equal(StempelPlanner.SpreidingVan(_store.StoreIdBytes), p.Spreiding);
        var h = SHA256.HashData(_store.StoreIdBytes);
        Assert.Equal(((h[0] << 8) | h[1]) % 61, p.Spreiding);
        Assert.Equal([0L, 30, 90, 210, 450, 690, 930], Enumerable.Range(0, 7).Select(StempelPlanner.Offset));
    }

    [Fact]
    public async Task Uit_geen_verkeer_en_geen_stempels()
    {
        V0Keten(2);
        foreach (var aan in new bool?[] { null, false })
        {
            var p = Planner(Opties(_pkiA, _pkiB, aan: aan));
            Klok(T0 + 4 * Q);
            var volgende = await p.Stap(default);
            Assert.Equal(_clock.GetUtcNow().AddMinutes(15), volgende);
        }

        Assert.Empty(_http.Verzoeken);
        Assert.Null(_store.LaatsteStempel());
        Assert.Contains("upgrade", Opties(_pkiA, _pkiB, aan: null).Melding);
    }

    [Fact]
    public async Task Normaal_verloop_een_verzoek_per_dienst_per_kwartier()
    {
        V0Keten(2);
        var p = Planner();
        var k = T0 + 2 * Q;
        Klok(p.Moment(k));
        var volgende = await p.Stap(default);
        var s = _store.LaatsteStempel()!;
        Assert.Equal(k, s.Kwartier);
        Assert.Equal(["a", "b", "x"], _store.Tokens(1).Select(t => t.Dienst));
        Assert.All(_store.Tokens(1), t => Assert.Equal("geldig", t.Status));
        Assert.Equal(3, _http.Verzoeken.Count); // geen reserve
        Assert.Equal(p.Moment(k + Q), volgende.ToUnixTimeSeconds());

        // Volgende kwartier zonder nieuwe records: alles gedekt, geen stempel, geen verkeer.
        Klok(p.Moment(k + Q));
        await p.Stap(default);
        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);
        Assert.Equal(3, _http.Verzoeken.Count);
    }

    [Fact]
    public async Task Herpogingen_reserve_afwijkend_en_opgeven()
    {
        V0Keten(2);
        var p = Planner();
        var k = T0 + 2 * Q;
        var t0 = p.Moment(k);
        // Dienst b valt volledig uit; dienst a geeft eerst een afwijkend token (klokfout), daarna een geldig.
        _b.Standaard = new TsaGedrag { Http500 = true };
        _a.Volgende.Enqueue(new TsaGedrag { Klokfout = TimeSpan.FromMinutes(10) });
        Klok(t0);
        var tijden = new List<long>();
        for (var i = 0; i < 40; i++)
        {
            var v = await p.Stap(default);
            tijden.Add(_clock.GetUtcNow().ToUnixTimeSeconds() - t0);
            if (v.ToUnixTimeSeconds() >= p.Moment(k + Q)) break;
            _clock.Zet(v);
        }

        var pog = _store.Pogingen(1);
        // b: pogingen op 0; 0,5; 1,5; 3,5; 7,5; 11,5 min (6 per kwartier, §5.3).
        Assert.Equal([0L, 30, 90, 210, 450, 690], pog.Where(x => x.Dienst == "b").Select(x => x.Tijd / 1000 - t0));
        // a: afwijkend op 0 en daarna voor deze stempel niet meer gevraagd (review B3: de klok van het knooppunt is verdacht).
        Assert.Equal([("afwijkend", 0L)], pog.Where(x => x.Dienst == "a").Select(x => (x.Uitkomst, x.Tijd / 1000 - t0)));
        Assert.Equal(["afwijkend"], _store.Tokens(1).Where(t => t.Dienst == "a").Select(t => t.Status));
        // Reserve vanaf 5 min (b ontbrak): 300; 330; 390; 510 … zodra r een geldig token gaf, stopt hij.
        Assert.Equal([300L], pog.Where(x => x.Dienst == "r").Select(x => x.Tijd / 1000 - t0));
        Assert.Contains(_store.Tokens(1), t => t is { Dienst: "r", Status: "geldig", Rol: "reserve" });
        var (status, gedeeltelijk) = RecordStore.StempelStatus(_store.Stempel(1)!, _store.Tokens(1), _clock.GetUtcNow().ToUnixTimeMilliseconds(), p.DeadlineMs(_store.Stempel(1)!));
        Assert.Equal(("geslaagd", true), (status, gedeeltelijk));

        // Na het volgende stempelmoment wordt stempel 1 niet meer aangevuld; nieuwe records gaan in stempel 2.
        _b.Standaard = TsaGedrag.Goed;
        V0Keten(3, vanaf: 3, bestaand: null);
        Klok(p.Moment(k + Q));
        await p.Stap(default);
        Assert.Equal(2, _store.LaatsteStempel()!.Volgnummer);
        Assert.Equal(6, _store.Pogingen(1).Count(x => x.Dienst == "b"));
        // De ongedekte top van stempel 1 (b gaf geen token) staat ook in stempel 2.
        Assert.Contains(_store.Bladen(2), x => x.Soort == "keten");
    }

    [Fact]
    public async Task Herstart_gaat_door_met_dezelfde_wortel_tot_het_volgende_stempelmoment()
    {
        V0Keten(2);
        var p1 = Planner();
        var k = T0 + 2 * Q;
        _b.Standaard = new TsaGedrag { Http500 = true };
        Klok(p1.Moment(k));
        await p1.Stap(default);
        var wortel = _store.LaatsteStempel()!.Wortel;

        // "Herstart": een nieuwe planner, b werkt weer. Hij bouwt niets nieuws maar vraagt b over dezelfde wortel.
        _b.Standaard = TsaGedrag.Goed;
        var p2 = Planner();
        Klok(p1.Moment(k) + 60);
        await p2.Stap(default);
        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);
        var tb = Assert.Single(_store.Tokens(1), t => t.Dienst == "b");
        Assert.Equal(TokenControle.Tokenhash(tb.Token), tb.Tokenhash);
        Assert.True(TokenControle.Controleer(tb.Token, wortel, _pkiB.Root, _store.TokenCertificaten(tb.Id).Select(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate)).Geldig);

        // Herstart ná het volgende stempelmoment: stempel 1 is opgegeven, een nieuwe stempel krijgt de ongedekte bladen.
        _b.Standaard = new TsaGedrag { Http500 = true };
        V0Keten(3, vanaf: 3);
        var p3 = Planner();
        Klok(p1.Moment(k + Q));
        await p3.Stap(default);
        Klok(p1.Moment(k + 2 * Q) + 5);
        var p4 = Planner();
        await p4.Stap(default);
        Assert.Equal(3, _store.LaatsteStempel()!.Volgnummer);
        Assert.All(_store.Pogingen(2), x => Assert.True(x.Tijd < p1.Moment(k + 2 * Q) * 1000));
    }

    [Fact]
    public async Task Een_dag_storing_bij_een_dienst_blijft_binnen_576_verzoeken()
    {
        var p = Planner(Opties(_pkiA, _pkiB));
        _b.Standaard = new TsaGedrag { Http500 = true };
        var keten = new List<byte[]>();
        var start = T0 + Q;
        for (var i = 0; i < 96; i++)
        {
            // Elk kwartier een nieuw record, zodat elk kwartier een stempel nodig heeft.
            V0Keten(i + 1, vanaf: i + 1, bestaand: keten);
            var k = start + i * Q;
            Klok(p.Moment(k));
            for (var j = 0; j < 20; j++)
            {
                var v = await p.Stap(default);
                if (v.ToUnixTimeSeconds() >= p.Moment(k + Q)) break;
                _clock.Zet(v);
            }
        }

        var b = _http.Verzoeken.Count(v => v.Url == UrlB);
        var a = _http.Verzoeken.Count(v => v.Url == UrlA);
        Assert.Equal(96, a);
        Assert.Equal(576, b);
    }

    [Fact]
    public async Task Achtergronddienst_met_nepklok()
    {
        static async Task Wacht(Func<bool> klaar)
        {
            for (var i = 0; i < 500 && !klaar(); i++) await Task.Delay(10);
            Assert.True(klaar());
        }

        V0Keten(2);
        var p = Planner();
        using var dienst = new StempelAchtergrond(p, _clock, NullLogger<StempelAchtergrond>.Instance);
        Klok(T0 + 2 * Q + 61); // vóór het stempelmoment van T0 + 2Q: de laatste voorbije is T0 + Q
        await dienst.StartAsync(default);
        await Wacht(() => p.Stappen >= 1);
        Assert.Equal(T0 + Q, _store.LaatsteStempel()!.Kwartier);
        Assert.Equal(3, _store.Tokens(1).Count);

        // Op het volgende stempelmoment: niets nieuws, dus geen stempel.
        Klok(p.Moment(T0 + 2 * Q));
        await Wacht(() => p.Stappen >= 2);
        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);

        // Een nieuw record, dan het stempelmoment daarna: stempel 2.
        V0Keten(3, vanaf: 3);
        Klok(p.Moment(T0 + 3 * Q));
        await Wacht(() => p.Stappen >= 3);
        await dienst.StopAsync(default);
        Assert.Equal((2L, T0 + 3 * Q), (_store.LaatsteStempel()!.Volgnummer, _store.LaatsteStempel()!.Kwartier));
    }

    private static async Task WachtOp(Func<bool> klaar)
    {
        for (var i = 0; i < 500 && !klaar(); i++) await Task.Delay(10);
        Assert.True(klaar());
    }

    [Fact]
    public async Task Review_B1_lus_wacht_hoogstens_een_minuut_en_overleeft_een_moment_ver_weg()
    {
        var stappen = 0;
        Klok(T0);
        using var dienst = new StempelAchtergrond(_ =>
        {
            Interlocked.Increment(ref stappen);
            return Task.FromResult(_clock.GetUtcNow().AddYears(100)); // voorbij de grens van Task.Delay
        }, _clock, NullLogger.Instance);
        await dienst.StartAsync(default);
        await WachtOp(() => Volatile.Read(ref stappen) >= 1);
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref stappen)); // de lus wacht echt (geen fout-en-opnieuw-lus)
        _clock.Advance(StempelAchtergrond.MaxWacht + TimeSpan.FromSeconds(1));
        await WachtOp(() => Volatile.Read(ref stappen) >= 2);
        _clock.Advance(StempelAchtergrond.MaxWacht + TimeSpan.FromSeconds(1));
        await WachtOp(() => Volatile.Read(ref stappen) >= 3);
        await dienst.StopAsync(default);
    }

    [Fact]
    public async Task Review_B2_B3_klok_vooruit_een_stempel_een_afwijkend_token_per_dienst_dan_pauze_en_herstel()
    {
        V0Keten(2);
        var p = Planner();
        var echt = p.Moment(T0 + 2 * Q);
        var sprong = TimeSpan.FromDays(3650);
        foreach (var t in new[] { _a, _b, _x, _r }) t.Standaard = new TsaGedrag { Klokfout = -sprong }; // de diensten kennen de echte tijd

        // De klok van het knooppunt springt tien jaar vooruit: één stempel, elk primair en extra één afwijkend token, geen reserve.
        Klok(echt + (long)sprong.TotalSeconds);
        for (var i = 0; i < 12; i++)
        {
            var v = await p.Stap(default);
            _clock.Zet(v);
        }

        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);
        Assert.Equal(["a", "b", "x"], _store.Tokens(1).Select(t => t.Dienst).Order());
        Assert.All(_store.Tokens(1), t => Assert.Equal("afwijkend", t.Status));
        Assert.Contains("klokafwijking", p.Fout);
        Assert.Contains("klokafwijking", StempelStatusBerekening.Bereken(_store, Opties(_pkiA, _pkiB, _pkiX, _pkiR), [], _clock.GetUtcNow().ToUnixTimeMilliseconds(), p.Fout).Melding);
        var verzoeken = _http.Verzoeken.Count;

        // De klok wordt hersteld: stempel 1 ligt "later" zonder geldig token, is opgegeven; na een klokcontrole komt stempel 2.
        foreach (var t in new[] { _a, _b, _x, _r }) t.Standaard = TsaGedrag.Goed;
        V0Keten(3, vanaf: 3);
        Klok(p.Moment(T0 + 3 * Q));
        await p.Stap(default);
        var s2 = _store.LaatsteStempel()!;
        Assert.Equal((2L, T0 + 3 * Q), (s2.Volgnummer, s2.Kwartier));
        Assert.All(_store.Tokens(2), t => Assert.Equal("geldig", t.Status));
        Assert.Null(p.Fout);
        Assert.Equal(verzoeken + 4, _http.Verzoeken.Count); // klokcontrole bij a, dan a, b en x
        Assert.Contains(_store.Bladen(2), b => b.Soort == "keten");
    }

    [Fact]
    public async Task Review_B2_klok_achter_de_laatste_geldige_stempel_doet_niets()
    {
        V0Keten(2);
        var p = Planner();
        Klok(p.Moment(T0 + 2 * Q));
        await p.Stap(default);
        Assert.All(_store.Tokens(1), t => Assert.Equal("geldig", t.Status));
        var verzoeken = _http.Verzoeken.Count;

        V0Keten(3, vanaf: 3);
        Klok(p.Moment(T0 + 2 * Q) - 7200);
        await p.Stap(default);
        Assert.Contains("vóór de bouwtijd", p.Fout);
        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);
        Assert.Equal(verzoeken, _http.Verzoeken.Count);
    }

    [Fact]
    public void Review_B2_deadline_hoogstens_een_kwartier_plus_spreiding_na_het_bouwen()
    {
        var p = Planner();
        var k = T0 + 8 * Q;
        var s = new StempelInfo(1, k, (k - 3600) * 1000, new byte[32], null, 1, ["a", "b"], _store.StoreIdBytes);
        Assert.Equal((k - 3600 + 900 + p.Spreiding) * 1000, p.DeadlineMs(s));
        Assert.Equal(p.DeadlineMs(s), StempelStatusBerekening.DeadlineMs(s, 120));
    }

    [Fact]
    public async Task Review_B4_zonder_primaire_dienst_geen_stempel_en_een_fout_in_de_status()
    {
        V0Keten(2);
        var alleenExtra = new StempelOpties(true, 120, 300, 30, [new("x", UrlX, _pkiX.Root, TimeSpan.FromSeconds(15), DienstRol.Extra)], []);
        var p = Planner(alleenExtra);
        Klok(p.Moment(T0 + 2 * Q));
        await p.Stap(default);
        Assert.Null(_store.LaatsteStempel());
        Assert.Empty(_http.Verzoeken);
        Assert.Contains("primaire", p.Fout);
        Assert.Throws<ArgumentException>(() => _store.BouwStempel(T0 + 2 * Q, []));
    }

    [Fact]
    public void Review_B14_een_tweede_bouwer_voor_hetzelfde_kwartier_bouwt_niets()
    {
        V0Keten(2);
        Klok(T0 + 2 * Q + 150);
        Assert.NotNull(_store.BouwStempel(T0 + 2 * Q, ["a", "b"]));
        Assert.Null(_store.BouwStempel(T0 + 2 * Q, ["a", "b"]));
        Assert.Null(_store.BouwStempel(T0 + Q, ["a", "b"]));
        Assert.Equal(1, _store.LaatsteStempel()!.Volgnummer);
    }

    [Fact]
    public void Review_A4_bladen_liggen_vast_zodra_de_stempel_is_opgeslagen()
    {
        V0Keten(2);
        Klok(T0 + 2 * Q + 150);
        var s = _store.BouwStempel(T0 + 2 * Q, ["a", "b"])!;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        using var ins = c.CreateCommand();
        ins.CommandText = "INSERT INTO stempel_bladen(volgnummer, deel, idx, soort, blad) VALUES ($v, 'extra', 0, 'keten', x'00')";
        ins.Parameters.AddWithValue("$v", s.Volgnummer);
        var e = Assert.Throws<SqliteException>(() => ins.ExecuteNonQuery());
        Assert.Contains("liggen vast", e.Message);
    }

    [Fact]
    public void Review_B9_een_database_van_een_nieuwere_versie_wordt_niet_geopend()
    {
        var map = Directory.CreateDirectory(Path.Combine(_dir, "nieuwer")).FullName;
        _ = new RecordStore(map, _clock).StoreId;
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(map, "obp.db") }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {Schema.Version + 1}";
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var e = Assert.ThrowsAny<Exception>(() => new RecordStore(map, _clock).StoreId);
        Assert.Contains("schemaversie", e.Message);
    }

    [Fact]
    public void Review_B16_klokafwijking_in_de_status_tegen_het_eigen_verzendmoment()
    {
        V0Keten(2);
        Klok(T0 + 2 * Q + 150);
        var s = _store.BouwStempel(T0 + 2 * Q, ["a", "b"])!;
        // Een herpoging vier minuten na het bouwen: genTime ligt tussen verzenden en ontvangen, dus geen afwijking.
        Klok(T0 + 2 * Q + 150 + 240);
        var token = _a.Token(s.Wortel, null, TsaGedrag.Goed);
        var g = TokenControle.Controleer(token, s.Wortel, _pkiA.Root).Gegevens!;
        var nu = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        _store.BewaarToken(s.Volgnummer, "a", "primair", UrlA, g, nu + 200, "geldig", nu - 200);
        var st = StempelStatusBerekening.Bereken(_store, Opties(_pkiA, _pkiB), [], nu + 1000);
        Assert.Equal(0, st.Diensten.Single(d => d.Naam == "a").KlokAfwijkingMs);
        Assert.DoesNotContain(st.Waarschuwingen, w => w.Contains("klok", StringComparison.Ordinal));
        Assert.Equal(-5000, StempelStatusBerekening.Afwijking(1000, 6000, 7000));
        Assert.Equal(3000, StempelStatusBerekening.Afwijking(10000, 6000, 7000));
    }

    [Fact]
    public void Review_B15_dezelfde_crl_wordt_niet_opnieuw_bewaard()
    {
        var hash = new byte[32];
        Klok(T0);
        var crl = _pkiA.CrlMetIntrekking(null, DateTimeOffset.FromUnixTimeSeconds(T0), DateTimeOffset.FromUnixTimeSeconds(T0));
        Assert.True(_store.BewaarCrl(hash, "http://crl.test/a", crl, T0 * 1000, null));
        Assert.False(_store.CrlNodig(hash));
        Klok(T0 + 86_400);
        Assert.True(_store.CrlNodig(hash));
        Assert.False(_store.BewaarCrl(hash, "http://crl.test/a", crl, T0 * 1000, null));           // dezelfde bytes
        Assert.False(_store.CrlNodig(hash));                                                        // maar het ophalen telt
        var anders = _pkiA.CrlMetIntrekking(X509RevocationReason.Superseded, DateTimeOffset.FromUnixTimeSeconds(T0), DateTimeOffset.FromUnixTimeSeconds(T0));
        Assert.False(_store.BewaarCrl(hash, "http://crl.test/a", anders, T0 * 1000, null));        // zelfde thisUpdate
        var nieuw = _pkiA.CrlMetIntrekking(null, DateTimeOffset.FromUnixTimeSeconds(T0 + 86_400), DateTimeOffset.FromUnixTimeSeconds(T0 + 86_400));
        Assert.True(_store.BewaarCrl(hash, "http://crl.test/a", nieuw, (T0 + 86_400) * 1000, null));
        Assert.Equal(2, _store.Crls(hash).Count);
    }

    [Fact]
    public void Review_B6_dekking_leest_alleen_de_bladen_van_stempels_in_het_venster()
    {
        // Het queryplan gebruikt de primaire sleutel van stempel_bladen (volgnummerbereik), niet de index op (device_id, epoch,
        // seq) die alle latere ketenbladen van het apparaat zou langslopen (gemeten: 11 → 0,13 ms per record na een jaar).
        _ = _store.StoreId;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "EXPLAIN QUERY PLAN " + RecordStore.DekkingSql;
        foreach (var p in new[] { "$van", "$vtot", "$min", "$tot", "$e", "$s" }) q.Parameters.AddWithValue(p, 1L);
        q.Parameters.AddWithValue("$d", "esp32:000000000001");
        var plan = new List<string>();
        using (var rd = q.ExecuteReader())
        {
            while (rd.Read()) plan.Add(rd.GetString(3));
        }

        var bladen = plan.Single(r => r.StartsWith("SEARCH b ", StringComparison.Ordinal) || r.StartsWith("SCAN b", StringComparison.Ordinal));
        Assert.StartsWith("SEARCH b USING PRIMARY KEY (volgnummer>? AND volgnummer<?)", bladen);
    }

    [Fact]
    public void Hergebruikte_dienstnaam_met_andere_url_wordt_niet_gebruikt()
    {
        V0Keten(1);
        Klok(T0 + 2 * Q);
        _store.BouwStempel(T0 + Q, ["a", "b"]);
        Token(1, "b", _b); // bewaard onder url http://b
        var p = Planner();
        Assert.DoesNotContain(p.Diensten, d => d.Naam == "b");
        Assert.Contains(p.Waarschuwingen, w => w.Contains("'b'"));
    }

    [Fact]
    public void Configuratie_standaardvoorstel_en_fouten()
    {
        var leeg = new ConfigurationBuilder().Build();
        var o = StempelOpties.From(leeg);
        Assert.Null(o.Aan);
        Assert.False(o.StaatAan);
        Assert.Equal((120, 300, 30), (o.VertragingS, o.KlokMargeS, o.TimeOutS));
        Assert.Equal(["digicert", "freetsa"], o.Primair);
        Assert.Equal(DienstRol.Extra, o.Diensten.Single(d => d.Naam == "globalsign").Rol);
        // Sectigo heeft een algemene root en geen geverifieerde tussen-CA-pin: uit, met een waarschuwing (review A1).
        Assert.DoesNotContain(o.Diensten, d => d.Naam == "sectigo");
        Assert.Contains(o.Waarschuwingen, w => w.Contains("sectigo"));
        Assert.Equal(["6806f8c7f9c356a294a28796c4db6425d132ca877bf4fded0c2bb00e38807c28"], o.Diensten.Single(d => d.Naam == "digicert").Vertrouwen.TussenPins);
        Assert.DoesNotContain(o.Diensten, d => d.Url.Contains("qualified"));

        // appsettings.json van het knooppunt heeft hetzelfde voorstel, zonder Aan (upgrade: uit).
        var app = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();
        var oa = StempelOpties.From(app);
        Assert.Null(oa.Aan);
        Assert.Equal(o.Diensten.Select(d => (d.Naam, d.Url, d.Rol, d.Anker.Thumbprint, d.MinTussentijd)),
            oa.Diensten.Select(d => (d.Naam, d.Url, d.Rol, d.Anker.Thumbprint, d.MinTussentijd)));

        IConfiguration Cfg(params (string, string)[] kv) => new ConfigurationBuilder().AddInMemoryCollection(kv.Select(x => new KeyValuePair<string, string?>(x.Item1, x.Item2))).Build();
        Assert.True(StempelOpties.From(Cfg(("Obp:Stempels:Aan", "true"))).StaatAan);
        Assert.Throws<StempelConfigException>(() => StempelOpties.From(Cfg(("Obp:Stempels:Vertraging", "60"))));
        Assert.Throws<StempelConfigException>(() => StempelOpties.From(Cfg(("Obp:Stempels:Aan", "ja"))));
        // Een anker uit een bestand moet de opgegeven vingerafdruk hebben.
        var pem = Path.Combine(_dir, "anker.pem");
        File.WriteAllText(pem, _pkiA.Root.ExportCertificatePem());
        var goed = Convert.ToHexStringLower(SHA256.HashData(_pkiA.Root.RawData));
        var basis = new[] { ("Obp:Stempels:Diensten:0:Naam", "eigen"), ("Obp:Stempels:Diensten:0:Url", "http://eigen.test/tsr"), ("Obp:Stempels:Diensten:0:Anker", pem),
            ("Obp:Stempels:Diensten:0:AnkerTsaSpecifiek", "true") };
        Assert.Equal("eigen", StempelOpties.From(Cfg([.. basis, ("Obp:Stempels:Diensten:0:AnkerSha256", goed)])).Primair.Single());
        Assert.Throws<StempelConfigException>(() => StempelOpties.From(Cfg([.. basis, ("Obp:Stempels:Diensten:0:AnkerSha256", new string('0', 64))])));
        Assert.Throws<StempelConfigException>(() => StempelOpties.From(Cfg(basis)));
        // Een algemene root zonder TSA-specifieke tussen-CA-pin is niet bruikbaar (review A1): geen primaire dienst over.
        var algemeen = basis.Where(x => !x.Item1.EndsWith("AnkerTsaSpecifiek")).Append(("Obp:Stempels:Diensten:0:AnkerSha256", goed)).ToArray();
        Assert.Throws<StempelConfigException>(() => StempelOpties.From(Cfg(algemeen)));
        Assert.Equal("eigen", StempelOpties.From(Cfg([.. algemeen, ("Obp:Stempels:Diensten:0:TussenPins:0", new string('a', 64))])).Primair.Single());
        // Review B10: een configuratiefout zonder Aan = true stopt het knooppunt niet; stempels staan dan uit met de fout in de status.
        var uit = StempelOpties.Laad(Cfg(algemeen), _dir);
        Assert.False(uit.StaatAan);
        Assert.Empty(uit.Diensten);
        Assert.Contains("primaire", uit.ConfigFout);
        Assert.Throws<StempelConfigException>(() => StempelOpties.Laad(Cfg([.. algemeen, ("Obp:Stempels:Aan", "true")]), _dir));
        // De ingebouwde ankers kloppen met hun vingerafdruk in de code.
        foreach (var naam in StempelOpties.Ingebouwd.Keys) Assert.NotNull(StempelOpties.IngebouwdAnker(naam));
    }

    [Fact]
    public void Review_B10_B11_configuratiefout_in_de_melding_en_relatief_anker_naast_het_programma()
    {
        // B11: een relatief ankerpad wordt gezocht naast het programma (de basis), voor dienst en CLI gelijk.
        var basisMap = Directory.CreateDirectory(Path.Combine(_dir, "programma")).FullName;
        File.WriteAllText(Path.Combine(basisMap, "eigen-anker.pem"), _pkiA.Root.ExportCertificatePem());
        var kv = new Dictionary<string, string?>
        {
            ["Obp:Stempels:Diensten:0:Naam"] = "eigen", ["Obp:Stempels:Diensten:0:Url"] = "http://eigen.test/tsr",
            ["Obp:Stempels:Diensten:0:Anker"] = "eigen-anker.pem", ["Obp:Stempels:Diensten:0:AnkerTsaSpecifiek"] = "true",
            ["Obp:Stempels:Diensten:0:AnkerSha256"] = Convert.ToHexStringLower(SHA256.HashData(_pkiA.Root.RawData)),
        };
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(kv).Build();
        Assert.Equal("eigen", StempelOpties.Laad(cfg, basisMap).Primair.Single());

        // B10: elders gezocht is het bestand er niet; zonder Aan = true blijft het knooppunt draaien met de fout in de melding.
        var fout = StempelOpties.Laad(cfg, _dir);
        Assert.NotNull(fout.ConfigFout);
        Assert.StartsWith("Tijdstempels staan uit: configuratiefout", fout.Melding);
        Assert.Contains(fout.Waarschuwingen, w => w.StartsWith("configuratiefout", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--Obp:DataDir=/x", true)]
    [InlineData("--Obp:Stempels:Aan=true", true)]
    [InlineData("--van=2027-01-01T10:00:00Z", false)]  // review B12: de waarde bevat ':' maar de sleutel niet
    [InlineData("--tot=1798794000", false)]
    [InlineData("--json", false)]
    public void Review_B12_alleen_sleutels_met_dubbele_punt_zijn_configuratie(string arg, bool config) =>
        Assert.Equal(config, Cli.IsConfigArgument(arg));

    [Fact]
    public void Review_B12_export_met_iso_tijden_op_de_opdrachtregel()
    {
        var map = Path.Combine(_dir, "export-b12");
        var code = Cli.Run(["stempels", "export", "--van=2027-01-01T10:00:00Z", "--tot=2027-01-01T11:00:00Z", map, $"--Obp:DataDir={Path.Combine(_dir, "b12")}"]);
        Assert.Equal(0, code);
        Assert.True(File.Exists(Path.Combine(map, "stempels.txt")));
    }

    [Fact]
    public void Keuze_in_de_datamap_wint()
    {
        StempelOpties.SchrijfKeuze(_dir, true);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection([new("Obp:Stempels:Aan", "false")])
            .AddJsonFile(Path.Combine(_dir, StempelOpties.KeuzeBestand), optional: true).Build();
        Assert.True(StempelOpties.From(cfg).StaatAan);
        StempelOpties.SchrijfKeuze(_dir, false);
        cfg = new ConfigurationBuilder().AddJsonFile(Path.Combine(_dir, StempelOpties.KeuzeBestand), optional: true).Build();
        Assert.False(StempelOpties.From(cfg).StaatAan);
    }
}

internal static class TestUitbreidingen
{
    public static T Also<T>(this T x, Action<T> a)
    {
        a(x);
        return x;
    }
}
