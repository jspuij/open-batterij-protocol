using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Cbor;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Records.V1;
using Obp.Core.Rekenen;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>
/// Fase K2: installaties, de combinator (ontwerp v1 §7) en finaliteit, via de opslag en de API van het knooppunt.
/// Alle kwartieren liggen in de winternacht van 2027-01-01 (UTC), behalve waar anders vermeld: dan is geen PV-kanaal kritiek.
/// </summary>
public sealed partial class InstallatieTests : IDisposable
{
    internal const string P1 = "esp32:0123456789ab";
    internal const string Inv = "esp32:0000000000bb";
    internal const string V0Dev = "obp-0123456789ab";
    internal const string Meter = "E0000000000000001";
    internal const long T0 = 1798761600; // 2027-01-01 00:00Z
    internal const long Q = 900;

    private readonly string _dir = Directory.CreateTempSubdirectory("obp-inst-").FullName;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.FromUnixTimeSeconds(T0 - 3600));
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RecordStore _store;
    private readonly InstallatieDienst _dienst;
    private readonly string _lezer;
    private readonly string _beheer;

    public InstallatieTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Obp:DataDir", _dir);
            b.UseSetting("Obp:Https", "false");
            b.ConfigureServices(s => s.AddSingleton<TimeProvider>(_clock));
        });
        var tokens = _factory.Services.GetRequiredService<TokenStore>();
        _store = _factory.Services.GetRequiredService<RecordStore>();
        _dienst = new InstallatieDienst(_store);
        _lezer = tokens.Create("lezer", Role.Lezer);
        _beheer = tokens.Create("beheer");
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

    private void Klok(long unixS) => _clock.SetUtcNow(DateTimeOffset.FromUnixTimeSeconds(unixS));

    // ================================================================================================ records bouwen

    /// <summary>Bouwt de keten van één apparaat (d, q, gap) met kloppende prev_hash.</summary>
    internal sealed class Apparaat(string dev, uint epoch)
    {
        public string Dev { get; } = dev;
        public uint Epoch { get; } = epoch;
        private ulong _seq;
        private byte[] _prev = [];
        public byte[] DHash { get; private set; } = [];

        public byte[] D(DeviceDescription d)
        {
            var b = RecordCodecV1.Encode(new RecordV1 { DeviceId = Dev, Epoch = Epoch, Seq = ++_seq, PrevHash = _prev, Description = d });
            _prev = DHash = SHA256.HashData(b);
            return b;
        }

        public byte[] Q(long ps, IReadOnlyDictionary<ulong, ChannelQuarter> kanalen, ClockInfo klok)
        {
            var b = RecordCodecV1.Encode(new RecordV1
            {
                DeviceId = Dev, Epoch = Epoch, Seq = ++_seq, PrevHash = _prev,
                Quarter = new QuarterV1 { PeriodStart = (ulong)ps, DescriptionHash = DHash, Channels = kanalen, Clock = klok },
            });
            _prev = SHA256.HashData(b);
            return b;
        }

        /// <summary>Na een met de hand gewijzigd record: de keten loopt verder vanaf diens hash.</summary>
        public void Na(byte[] record) => _prev = SHA256.HashData(record);
    }

    internal static DeviceDescription P1Beschrijving(string meter = Meter) => new()
    {
        Device = new DeviceInfo { Brand = "obp", Model = "esp32-c3", Firmware = "obp-fw 1.0.0" },
        Sources = new Dictionary<ulong, SourceInfo> { [1] = new() { Type = "dsmr5", MeterId = meter } },
        Channels = new Dictionary<ulong, ChannelInfo>
        {
            [1] = new() { Source = 1, Quantity = "energie", Direction = "afname", MeasuringPoint = "net", Unit = "Wh", Kind = "teller", Resolution = 1 },
            [2] = new() { Source = 1, Quantity = "energie", Direction = "teruglevering", MeasuringPoint = "net", Unit = "Wh", Kind = "teller", Resolution = 1 },
        },
    };

    internal static DeviceDescription InvBeschrijving(string serie = "AB00000001", string ontladenRichting = "ontladen", bool extraSoc = false)
    {
        var kanalen = new Dictionary<ulong, ChannelInfo>
        {
            [1] = new() { Source = 1, Quantity = "energie", Direction = "laden", MeasuringPoint = "accu-dc", Unit = "Wh", Kind = "teller", Resolution = 1 },
            [2] = new() { Source = 1, Quantity = "energie", Direction = ontladenRichting, MeasuringPoint = "accu-dc", Unit = "Wh", Kind = "teller", Resolution = 1 },
            [3] = new() { Source = 1, Quantity = "soc", MeasuringPoint = "accu-dc", Unit = "%", Kind = "momentwaarde", Resolution = 1 },
            [4] = new() { Source = 1, Quantity = "energie", Direction = "productie", MeasuringPoint = "pv-dc", Unit = "Wh", Kind = "teller", Resolution = 1 },
        };
        if (extraSoc)
        {
            kanalen[5] = new() { Source = 1, Quantity = "soc", MeasuringPoint = "accu-dc", Unit = "%", Kind = "momentwaarde", Resolution = 1, Label = "bms_soc" };
        }

        return new DeviceDescription
        {
            Device = new DeviceInfo { Brand = "obp", Model = "esp32-s3", Firmware = "obp-fw 1.0.0" },
            Sources = new Dictionary<ulong, SourceInfo>
            {
                [1] = new() { Type = "modbus:growatt-sph", Serials = [new SerialEntry("omvormer", serie)] },
            },
            Channels = kanalen,
        };
    }

    // Standen op grens k (k = 0 is T0). Twee kwartieren laden uit het net, twee ontladen naar het net, twee stil.
    internal static readonly long[] A = [10000, 11200, 12400, 12400, 12400, 12400, 12400, 12400];
    internal static readonly long[] T = [5000, 5000, 5000, 5300, 5600, 5600, 5600, 5600];
    internal static readonly long[] C = [2000, 3200, 4400, 4400, 4400, 4400, 4400, 4400];
    internal static readonly long[] D = [1000, 1000, 1000, 1300, 1600, 1600, 1600, 1600];
    internal static readonly long[] Pv = [700, 700, 700, 700, 700, 700, 700, 700];

    internal static ChannelQuarter Teller(long v, long eindMs) => new()
    {
        End = v, Status = "ok", Samples = 900,
        BoundarySamples = [new((ulong)(eindMs - 1000), v), new((ulong)(eindMs + 1000), v)],
    };

    /// <summary>Record van het P1-apparaat voor kwartier i (period_start T0 + i·900): grensmonsters rond de eindgrens i+1.</summary>
    internal static byte[] P1Q(Apparaat a, int i)
    {
        var e = (T0 + (i + 1) * Q) * 1000;
        return a.Q(T0 + i * Q, new Dictionary<ulong, ChannelQuarter> { [1] = Teller(A[i + 1], e), [2] = Teller(T[i + 1], e) },
            new ClockInfo { TimeSource = "p1", Measurements = [new ClockMeasurement("meter", (ulong)e, 0, 50)] });
    }

    /// <summary>
    /// Record van het omvormer-apparaat voor kwartier i. Zijn klok loopt <paramref name="afw"/> ms voor op het knooppunt
    /// (en de meter); de grensmonsters staan in zijn eigen klok.
    /// </summary>
    internal static byte[] InvQ(Apparaat a, int i, long afw = 1500, ulong onz = 100, bool extraSoc = false, string socStatus = "ok",
        long[]? pv = null)
    {
        var e = (T0 + (i + 1) * Q) * 1000;
        var k = new Dictionary<ulong, ChannelQuarter>
        {
            [1] = Teller(C[i + 1], e + afw),
            [2] = Teller(D[i + 1], e + afw),
            [3] = new() { End = 60, Status = socStatus, Samples = 90, Min = 60, Max = 60 },
            [4] = Teller((pv ?? Pv)[i + 1], e + afw),
        };
        if (extraSoc) k[5] = new() { End = 55, Status = "ok", Samples = 90, Min = 55, Max = 55 };
        return a.Q(T0 + i * Q, k, new ClockInfo { TimeSource = "ntp", Measurements = [new ClockMeasurement("apparaat", (ulong)(e + afw), afw, onz)] });
    }

    internal static InstallatieBeschrijving Beschrijving(KanaalRef? soc = null, IReadOnlyList<HulpRol>? hulp = null) => new()
    {
        Ean = "870000000000000001",
        MeterId = Meter,
        Apparaten = [P1, Inv],
        P1Apparaat = P1,
        NetAfname = new(P1, 1),
        NetTeruglevering = new(P1, 2),
        Accus = [new AccuRol(0, Koppeling.Dc, new(Inv, 1), new(Inv, 2), soc ?? new(Inv, 3))],
        Pv = [new PvRol(0, Koppeling.Dc, new(Inv, 4))],
        Hulp = hulp ?? [],
    };

    internal static readonly RegistratieBlok Registratie = new()
    {
        MeterId = Meter,
        AansluitwaardeW = 17250,
        Accus = [new AccuGegevens(Koppeling.Dc, 10000, 10, 1, 5000, 5000, "growatt", "sph")],
        Pv = [new PvGegevens(Koppeling.Dc, 4000)],
    };

    /// <summary>Installatie "huis" met P1-apparaat en omvormer-apparaat, beschrijving en registratie vanaf T0.</summary>
    private void Installatie(InstallatieBeschrijving? b = null)
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("huis");
        _store.Koppel("huis", P1);
        _store.Koppel("huis", Inv);
        _store.NieuweBeschrijving("huis", b ?? Beschrijving(), T0);
        _store.NieuweRegistratie("huis", Registratie, T0);
    }

    /// <summary>Levert een record af op tijdstip <paramref name="opS"/> (klok van het knooppunt).</summary>
    private void Lever(string dev, byte[] record, long opS)
    {
        Klok(opS);
        var r = _store.Store(dev, record);
        Assert.True(r is StoreOutcome.Stored, $"{dev}: {r}");
        _log.Add(new { device_id = dev, ontvangen = opS, hex = Convert.ToHexStringLower(record) });
    }

    /// <summary>Alle afgeleverde records in volgorde (voor de testvector).</summary>
    private readonly List<object> _log = [];

    /// <summary>Records die <see cref="Levering"/> (nog) niet afleverde: de keten loopt er wel doorheen.</summary>
    private readonly Dictionary<(string, int), byte[]> _achter = [];

    /// <summary>De beschrijvingen vooraf, en daarna kwartier −1 … n−1 van beide apparaten, elk een minuut na het einde.</summary>
    private (Apparaat P, Apparaat I) Levering(int n, long afw = 1500, ulong onz = 100, ISet<(string, int)>? overslaan = null)
    {
        var p = new Apparaat(P1, 11);
        var inv = new Apparaat(Inv, 21);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(Inv, inv.D(InvBeschrijving()), T0 - 3000);
        for (var i = -1; i < n; i++)
        {
            var op = T0 + (i + 1) * Q + 60;
            var pr = P1Q(p, i);
            if (overslaan?.Contains((P1, i)) == true) _achter[(P1, i)] = pr;
            else Lever(P1, pr, op);
            var ir = InvQ(inv, i, afw, onz);
            if (overslaan?.Contains((Inv, i)) == true) _achter[(Inv, i)] = ir;
            else Lever(Inv, ir, op);
        }

        return (p, inv);
    }

    /// <summary>Verwachte invoer van de rekenbibliotheek voor kwartier i, uit de standen (resolutie 1, intervallen [v, v+1]).</summary>
    internal static KwartierInvoer Verwacht(int i, decimal klokU)
    {
        TellerKwartier Tk(long[] s) => new(new Stand(s[i], s[i] + 1), new Stand(s[i + 1], s[i + 1] + 1));
        return new KwartierInvoer((T0 + i * Q) * 1000, Combinator.Maand(T0 + i * Q), Tk(A), Tk(T),
            [new AccuKwartier(Tk(C), Tk(D), 60)], [new PvKwartier(Dc: Tk(Pv))], klokU);
    }

    private List<KwartierUit> Lees(long van, long tot) => _dienst.Kwartieren("huis", van, tot)!.Kwartieren.ToList();

    // ================================================================================================ combinator

    [Fact]
    public void Twee_apparaten_met_bekende_klokafwijking_rekenen_als_de_bibliotheek()
    {
        Installatie();
        Levering(6);
        Klok(T0 + 6 * Q + 1600); // alle termijnen (einde + 25 min) voorbij
        var k = Lees(T0, T0 + 6 * Q);
        Assert.Equal(6, k.Count);
        Assert.All(k, x => Assert.Equal(("definitief", true, null), (x.Status, x.Geldig, x.Reden)));

        // De omvormer loopt 1 500 ms voor; meter − knooppunt = 0 ± 50, X − knooppunt = 1 500 ± 100 → u = 150 ms.
        // Zonder correctie zou S_lo(b) geen monster hebben (het eerste monster ligt op b + 500 in de meterklok).
        Assert.Equal(new KlokUit(1500m, 150m, true), k[0].Klok[Inv]);
        Assert.Equal(new KlokUit(0m, 0m, true), k[0].Klok[P1]);
        var ontladen = k[2].Rollen.Single(r => r.Rol == "accu.0.ontladen");
        Assert.Equal((new StandUit(1000, 1001), new StandUit(1300, 1301), new Herkomst(Inv, 21, 5)), (ontladen.Begin!, ontladen.Eind!, ontladen.Herkomst!));

        // Zelfde getallen als Rekenen.Pot op de met de hand opgestelde intervallen.
        var reg = Registratie.VoorPot(EtaTabel.Standaard);
        var (verwacht, _) = Pot.Bereken(reg, PotToestand.Begin(1), Enumerable.Range(0, 6).Select(i => Verwacht(i, 150m)));
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(verwacht[i].Correctie, k[i].Resultaat!.Correctie);
            Assert.Equal(verwacht[i].Accus[0].G, k[i].Resultaat!.Accus[0].G);
        }

        // Met de hand: q0 laadt 1 199 uit het net (C.laag = A.laag = 3 200 − 2 001). H = 1 001 − 1 000 = 1 maar G = 0:
        // afgekapt, M terug naar S_lo. G = 1 199. q1: H = 1 001 − 1 000 = 1 → G = 1 198 + 1 199 = 2 397.
        Assert.Equal((1199m, 2397m), (k[0].Resultaat!.Accus[0].G, k[1].Resultaat!.Accus[0].G));
        // q2 ontlaadt 299 naar het net (D.laag = T.laag = 1 300 − 1 001): correctie 299.
        Assert.Equal(299m, k[2].Resultaat!.Correctie);
    }

    [Fact]
    public void Te_grote_klokonzekerheid_maakt_het_kwartier_ongeldig()
    {
        Installatie();
        Levering(2, onz: 2500);
        Klok(T0 + 2 * Q + 1600);
        var k = Lees(T0, T0 + 2 * Q);
        Assert.All(k, x => Assert.Equal((false, "klok"), (x.Geldig, x.Reden)));
        Assert.Equal(2550m, k[0].Klok[Inv].OnzekerheidMs);
        // De combinator zelf meldt het (niet alleen de bibliotheek): details noemen de klokonzekerheid.
        Assert.Contains(k[0].Details, d => d.StartsWith("klok: klokonzekerheid 2550 ms > klok_max 2000 ms", StringComparison.Ordinal));
    }

    [Fact]
    public void Laat_apparaat_is_voorlopig_en_wordt_definitief_na_aanlevering()
    {
        Installatie();
        var (p, inv) = Levering(2);
        // Kwartier 2: het P1-apparaat levert op tijd, de omvormer (nog) niet.
        Lever(P1, P1Q(p, 2), T0 + 3 * Q + 60);
        Klok(T0 + 3 * Q + 600);
        var k = Lees(T0 + 2 * Q, T0 + 3 * Q).Single();
        Assert.Equal(("voorlopig", false, "ontbreekt"), (k.Status, k.Geldig, k.Reden));
        Assert.Equal([Inv], k.WachtOp);

        // De omvormer levert binnen de termijn: het kwartier wordt geldig en na de termijn (plus 5 s marge) definitief.
        Lever(Inv, InvQ(inv, 2), T0 + 3 * Q + 700);
        var k2 = Lees(T0 + 2 * Q, T0 + 3 * Q).Single();
        Assert.Equal(("voorlopig", true, 0), (k2.Status, k2.Geldig, k2.WachtOp.Count));
        Klok(T0 + 3 * Q + 1500);
        Assert.Equal("voorlopig", Lees(T0 + 2 * Q, T0 + 3 * Q).Single().Status);
        Assert.Empty(_dienst.BewaardeJson("huis", T0 + 2 * Q, T0 + 3 * Q));
        Klok(T0 + 3 * Q + 1505);
        var k3 = Lees(T0 + 2 * Q, T0 + 3 * Q).Single();
        Assert.Equal(("definitief", true), (k3.Status, k3.Geldig));
        Assert.Equal(299m, k3.Resultaat!.Correctie);
    }

    [Fact]
    public void Ontbrekend_apparaat_na_de_termijn_is_ongeldig_met_verval_en_blijft_dat()
    {
        Installatie();
        Levering(4, overslaan: new HashSet<(string, int)> { (Inv, 2) });
        Klok(T0 + 4 * Q + 1600);
        var k = Lees(T0, T0 + 4 * Q);
        Assert.Equal(("definitief", false, "ontbreekt"), (k[2].Status, k[2].Geldig, k[2].Reden));
        // Vervalregel: G = max(0, 2 397 − 5 000 × 1,1 / 4) = 2 397 − 1 375 = 1 022.
        Assert.Equal(1022m, k[2].Resultaat!.Accus[0].G);
        Assert.Equal(0m, k[2].Resultaat!.Correctie);
        // Kwartier 3 mist zijn begingrens (die stond in het record van kwartier 2): ook ongeldig, G = 0.
        Assert.Equal((false, 0m), (k[3].Geldig, k[3].Resultaat!.Accus[0].G));

        // Finaliteit: het record komt alsnog binnen (zelfde keten, seq 5). De bewaarde kwartieren veranderen niet.
        var voor = _dienst.BewaardeJson("huis", T0, T0 + 4 * Q);
        Assert.Equal(4, voor.Count);
        Lever(Inv, _achter[(Inv, 2)], T0 + 6 * Q);
        var na = Lees(T0, T0 + 4 * Q);
        Assert.Equal(voor, _dienst.BewaardeJson("huis", T0, T0 + 4 * Q));
        Assert.Equal(("definitief", false, "ontbreekt"), (na[2].Status, na[2].Geldig, na[2].Reden));
        Assert.Equal(JsonSerializer.Serialize(k, KwartierUit.Json), JsonSerializer.Serialize(na, KwartierUit.Json));
    }

    [Fact]
    public void Gat_record_houdt_een_kwartier_niet_langer_tegen()
    {
        Installatie();
        Levering(2, overslaan: new HashSet<(string, int)> { (Inv, 1) });
        // De omvormer meldt een tijd-gat voor kwartier 1 (seq van het gat-record: na kwartier 0).
        var g = RecordCodecV1.Encode(new RecordV1
        {
            DeviceId = Inv, Epoch = 22, Seq = 1, PrevHash = [],
            Gap = new GapV1(GapKind.Time, null, (ulong)(T0 + Q), (ulong)(T0 + 2 * Q - 1), "stroomuitval"),
        });
        Lever(Inv, g, T0 + 2 * Q + 120);
        Klok(T0 + 2 * Q + 300); // binnen de termijn
        var k = Lees(T0 + Q, T0 + 2 * Q).Single();
        Assert.Equal(("voorlopig", false, "gat"), (k.Status, k.Geldig, k.Reden));
        Assert.Empty(k.WachtOp);
    }

    [Fact]
    public void Conflict_tussen_epochs_maakt_het_kwartier_ongeldig()
    {
        Installatie();
        Levering(3);
        // Na een herstart levert de omvormer kwartier 1 opnieuw, in een nieuwe epoch.
        var nieuw = new Apparaat(Inv, 22);
        Lever(Inv, nieuw.D(InvBeschrijving()), T0 + 3 * Q + 100);
        Lever(Inv, InvQ(nieuw, 1), T0 + 3 * Q + 110);
        Klok(T0 + 3 * Q + 120);
        var k = Lees(T0, T0 + 3 * Q);
        Assert.Equal((false, "conflict"), (k[1].Geldig, k[1].Reden));
        Assert.Contains(k[1].Details, d => d.StartsWith("conflict:", StringComparison.Ordinal));
        Assert.True(k[0].Geldig);
    }

    [Fact]
    public void Beschrijvingswissel_zonder_kritieke_wijziging_blijft_geldig()
    {
        Installatie();
        _store.NieuweBeschrijving("huis", Beschrijving(hulp: [new HulpRol(new(Inv, 4), "pv-controle")]), T0 + 2 * Q);
        Levering(4);
        Klok(T0 + 4 * Q + 1600);
        var k = Lees(T0, T0 + 4 * Q);
        Assert.Equal((true, true, 2), (k[2].Wissel, k[2].Geldig, k[2].BeschrijvingVersie));
        Assert.All(k, x => Assert.True(x.Geldig));
        Assert.Contains(k[2].Rollen, r => r.Rol == "hulp.pv-controle" && !r.Kritiek);
    }

    [Fact]
    public void Beschrijvingswissel_met_kritieke_wijziging_is_ongeldig_en_de_pot_begint_opnieuw()
    {
        Installatie();
        _store.NieuweBeschrijving("huis", Beschrijving(soc: new(Inv, 5)), T0 + 2 * Q);
        var p = new Apparaat(P1, 11);
        var inv = new Apparaat(Inv, 21);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(Inv, inv.D(InvBeschrijving(extraSoc: true)), T0 - 3000);
        for (var i = -1; i < 4; i++)
        {
            Lever(P1, P1Q(p, i), T0 + (i + 1) * Q + 60);
            Lever(Inv, InvQ(inv, i, extraSoc: true), T0 + (i + 1) * Q + 60);
        }

        Klok(T0 + 4 * Q + 1600);
        var k = Lees(T0, T0 + 4 * Q);
        Assert.Equal((true, false, "wissel"), (k[2].Wissel, k[2].Geldig, k[2].Reden));
        // Pot opnieuw (G = 0): de nieuwe accurol kan een andere fysieke accu zijn.
        Assert.Equal(0m, k[2].Resultaat!.Accus[0].G);
        Assert.True(k[3].Geldig);
        Assert.Equal(55m, k[3].Rollen.Single(r => r.Rol == "accu.0.soc").SocMin);
    }

    [Fact]
    public void Nieuwe_d_met_andere_bronserie_of_richting_maakt_het_kanaal_config()
    {
        Installatie();
        var (p, inv) = Levering(1);
        // Nieuwe d met een ander serienummer van de omvormer: zelfde kanaal-ids, andere bron → config.
        Lever(Inv, inv.D(InvBeschrijving(serie: "AB00000002")), T0 + Q + 61);
        Lever(P1, P1Q(p, 1), T0 + 2 * Q + 60);
        Lever(Inv, InvQ(inv, 1), T0 + 2 * Q + 60);
        // Daarna een d waarin kanaal 2 'laden' heet: past niet meer bij de rol ontladen.
        Lever(Inv, inv.D(InvBeschrijving(serie: "AB00000002", ontladenRichting: "laden")), T0 + 2 * Q + 61);
        Lever(P1, P1Q(p, 2), T0 + 3 * Q + 60);
        Lever(Inv, InvQ(inv, 2), T0 + 3 * Q + 60);
        Klok(T0 + 3 * Q + 1600);
        var k = Lees(T0, T0 + 3 * Q);
        Assert.True(k[0].Geldig);
        Assert.Equal((false, "config"), (k[1].Geldig, k[1].Reden));
        Assert.Contains(k[1].Details, d => d.Contains("veranderde van betekenis", StringComparison.Ordinal));
        Assert.Equal((false, "config"), (k[2].Geldig, k[2].Reden));
        Assert.Contains(k[2].Details, d => d.Contains("richting 'laden'", StringComparison.Ordinal));
    }

    [Fact]
    public void Meter_id_en_registratie_worden_gecontroleerd()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("huis");
        _store.Koppel("huis", P1);
        _store.Koppel("huis", Inv);
        _store.NieuweBeschrijving("huis", Beschrijving(), T0);
        var w = _store.NieuweRegistratie("huis", Registratie with { Accus = [], MeterId = "E0000000000000009" }, T0);
        Assert.Contains(w.Waarschuwingen, x => x.Contains("accu's", StringComparison.Ordinal));
        Levering(1);
        Klok(T0 + Q + 1600);
        var k = Lees(T0, T0 + Q).Single();
        Assert.Equal((false, "config"), (k.Geldig, k.Reden));
        Assert.Contains(k.Details, d => d.Contains("registratie (aantal of koppeling)", StringComparison.Ordinal));
        Assert.Contains(k.Details, d => d.Contains("meter-id van de P1-bron", StringComparison.Ordinal));
    }

    [Fact]
    public void V13_een_serienummer_bij_twee_accus_is_config()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("huis");
        _store.Koppel("huis", P1);
        _store.Koppel("huis", Inv);
        // Twee accu's uit hetzelfde fysieke apparaat (zelfde serienummer): V13.
        _store.NieuweBeschrijving("huis", Beschrijving() with
        {
            Accus =
            [
                new AccuRol(0, Koppeling.Dc, new(Inv, 1), new(Inv, 2), new(Inv, 3)),
                new AccuRol(1, Koppeling.Dc, new(Inv, 11), new(Inv, 12), new(Inv, 13)),
            ],
        }, T0);
        _store.NieuweRegistratie("huis", Registratie with { Accus = [Registratie.Accus[0], Registratie.Accus[0]] }, T0);
        var inv = new Apparaat(Inv, 21);
        var d = InvBeschrijving();
        var kanalen = new Dictionary<ulong, ChannelInfo>(d.Channels)
        {
            [11] = d.Channels[1] with { Instance = 1 },
            [12] = d.Channels[2] with { Instance = 1 },
            [13] = d.Channels[3] with { Instance = 1 },
        };
        var p = new Apparaat(P1, 11);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(Inv, inv.D(d with { Channels = kanalen }), T0 - 3000);
        Lever(P1, P1Q(p, -1), T0 + 60);
        Lever(Inv, InvQ(inv, -1), T0 + 60);
        Lever(P1, P1Q(p, 0), T0 + Q + 60);
        Lever(Inv, InvQ(inv, 0), T0 + Q + 60);
        Klok(T0 + Q + 1600);
        var k = Lees(T0, T0 + Q).Single();
        Assert.Equal((false, "config"), (k.Geldig, k.Reden));
        Assert.Contains(k.Details, x => x.Contains("V13", StringComparison.Ordinal));
    }

    /// <summary>
    /// Testvector testvectors/v1/installatie-kwartieren.json: records (met ontvangsttijd), beschrijving, registratie en de
    /// verwachte gecombineerde kwartieren. Scenario: twee apparaten, omvormer 1 500 ± 100 ms voor; kwartier 2 van de
    /// omvormer komt niet (op tijd) binnen. Met OBP_WRITE_VECTORS=1 opnieuw schrijven.
    /// </summary>
    [Fact]
    public void Vector_gecombineerde_kwartieren()
    {
        Installatie();
        Levering(6, overslaan: new HashSet<(string, int)> { (Inv, 2) });
        var nu = T0 + 6 * Q + 1600;
        Klok(nu);
        var k = Lees(T0, T0 + 6 * Q);
        // Met de hand: q0 G = 1 199, q1 G = 2 397 (zie Twee_apparaten_…), q2 ontbreekt → verval naar 1 022, q3 mist zijn
        // begingrens → ongeldig, opnieuw verval: max(0, 1 022 − 1 375) = 0; q4 en q5 stil.
        Assert.Equal([true, true, false, false, true, true], k.Select(x => x.Geldig));
        Assert.Equal([1199m, 2397m, 1022m, 0m, 0m, 0m], k.Select(x => x.Resultaat!.Accus[0].G));
        var path = Path.Combine(RepoRoot(), "testvectors", "v1", "installatie-kwartieren.json");
        var json = JsonSerializer.Serialize(new
        {
            toelichting = "Twee apparaten (P1 en omvormer); de omvormerklok loopt 1 500 ± 100 ms voor op het knooppunt, de meter 0 ± 50. " +
                          "Kwartier 2 van de omvormer komt niet binnen. Records in ontvangstvolgorde met de ontvangsttijd (Unix-seconden, " +
                          "klok van het knooppunt); 'nu' is het moment van lezen. Elk kwartier is definitief.",
            beschrijving = new { geldig_vanaf = T0, hex = Convert.ToHexStringLower(BeschrijvingCodec.Encode(Beschrijving())) },
            registratie = new { geldig_vanaf = T0, hex = Convert.ToHexStringLower(RegistratieCodec.Encode(Registratie)) },
            eta_tabel = EtaTabel.Standaard.Versie,
            nu,
            records = _log,
            kwartieren = JsonSerializer.SerializeToElement(k, KwartierUit.Json),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1") File.WriteAllText(path, json);
        Assert.Equal(json, File.ReadAllText(path));
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, ".git"))) d = d.Parent;
        return d!.FullName;
    }

    // ================================================================================================ impliciete v0-beschrijving

    internal static byte[] V0Q(uint epoch, ulong seq, byte[] prev, long ps, IReadOnlyDictionary<string, ChannelValue> kanalen) =>
        RecordCodec.Encode(new ObpRecord
        {
            Kind = RecordKind.Quarter, DeviceId = V0Dev, Epoch = epoch, Seq = seq, PrevHash = prev, PeriodStart = (ulong)ps,
            TimeSource = "ntp", Firmware = "obp-fw 0.1.3", Channels = kanalen, Envoy = [],
            Blocks = new Dictionary<string, byte[]>(), Serials = new Dictionary<string, string>(),
        });

    internal static readonly RegistratieBlok V0Registratie = new()
    {
        AansluitwaardeW = 17250,
        Accus = [new AccuGegevens(Koppeling.Dc, 10000, 10, 1, 5000, 5000)],
        Pv = [new PvGegevens(Koppeling.Dc, 4000), new PvGegevens(Koppeling.Ac, 3800)],
    };

    internal static readonly long[] V0Soc = [70, 68, 66, 64, 62, 60, 58];

    internal static IReadOnlyDictionary<string, ChannelValue> V0Kanalen(int k, string importStatus = "ok") => new Dictionary<string, ChannelValue>
    {
        ["p1_import"] = new(A[k], importStatus, 60),
        ["p1_export"] = new(T[k], "ok", 60),
        ["bat_charge_dc"] = new(C[k], "ok", 60),
        ["bat_discharge_dc"] = new(D[k], "ok", 60),
        ["soc"] = new(V0Soc[k], "ok", 60),
        ["pv_dc"] = new(Pv[k], "ok", 60),
        ["pv_ac"] = new(0, "ok", 15),
    };

    [Fact]
    public void Impliciete_v0_beschrijving_rekent_als_V0Correctie()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("v0");
        _store.Koppel("v0", V0Dev);
        var b = _store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, T0);
        Assert.Equal(Convert.ToHexStringLower(ImplicieteV0.Hash), b.Hash);
        _store.NieuweRegistratie("v0", V0Registratie, T0);

        // Kwartier −1 … 4; in kwartier 4 meldt p1_import token-verlopen (→ auth).
        var prev = Array.Empty<byte>();
        for (var i = -1; i < 5; i++)
        {
            var r = V0Q(7, (ulong)(i + 2), prev, T0 + i * Q, V0Kanalen(i + 1, i == 4 ? "token-verlopen" : "ok"));
            Lever(V0Dev, r, T0 + (i + 1) * Q + 60);
            prev = SHA256.HashData(r);
        }

        Klok(T0 + 5 * Q + 1600);
        var k = new InstallatieDienst(_store).Kwartieren("v0", T0, T0 + 5 * Q)!.Kwartieren;
        Assert.Equal(5, k.Count);
        Assert.All(k, x => Assert.Equal(("v0", "definitief"), (x.Rekenwijze, x.Status)));

        // Dezelfde data met de hand naar V0Invoer: Δ uit eindstanden, laagste SoC uit begin, eind en tellers (I1).
        var par = V0Registratie.VoorV0()!;
        var invoer = Enumerable.Range(0, 5).Select(i => new V0Invoer(T0 + i * Q, A[i + 1] - A[i], T[i + 1] - T[i], C[i + 1] - C[i],
            D[i + 1] - D[i], Combinator.V0SocMin(V0Soc[i], V0Soc[i + 1], C[i + 1] - C[i], D[i + 1] - D[i], 10000m, 1m), 0m, true,
            i == 4 ? "auth" : null));
        var (verwacht, _) = V0Correctie.Bereken(invoer, new V0Toestand(), par, long.MinValue);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(verwacht[i].Geldig, k[i].Geldig);
            Assert.Equal(verwacht[i].Reden, k[i].Reden);
            Assert.Equal(verwacht[i].Correctie, k[i].Resultaat!.Correctie);
            Assert.Equal(verwacht[i].G, k[i].Resultaat!.Accus[0].G);
            Assert.Equal(verwacht[i].Eps, k[i].Resultaat!.Eps);
        }

        Assert.Equal((false, "auth"), (k[4].Geldig, k[4].Reden));
        Assert.True(verwacht.Take(4).Sum(x => x.Correctie) > 0);
        Assert.Equal("p1_import", k[0].Rollen.Single(r => r.Rol == "net.afname").KanaalNaam);
    }

    [Fact]
    public void Impliciete_beschrijving_vraagt_een_v0_apparaat_en_een_passende_registratie()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("v0");
        _store.Koppel("v0", P1);
        var e = Assert.Throws<BeheerException>(() => _store.NieuweBeschrijving("v0", ImplicieteV0.Beschrijving, T0));
        Assert.Contains(e.Fouten, f => f.Contains("v0-apparaat", StringComparison.Ordinal));
    }

    // ================================================================================================ opslag en migratie

    [Fact]
    public void Geldig_vanaf_nooit_met_terugwerkende_kracht()
    {
        Klok(T0 - 3600);
        _store.NieuweInstallatie("huis");
        _store.Koppel("huis", P1);
        _store.Koppel("huis", Inv);
        // Aanmaken om 23:00: vroegst 23:15 (aanmaken + 1 kwartier, op een kwartiergrens).
        Assert.Equal(T0 - 2700, _store.VroegsteGeldigVanaf());
        var e = Assert.Throws<BeheerException>(() => _store.NieuweBeschrijving("huis", Beschrijving(), T0 - 3600));
        Assert.Contains(e.Fouten, f => f.Contains("te vroeg", StringComparison.Ordinal));
        e = Assert.Throws<BeheerException>(() => _store.NieuweBeschrijving("huis", Beschrijving(), T0 + 1));
        Assert.Contains(e.Fouten, f => f.Contains("kwartiergrens", StringComparison.Ordinal));
        var v = _store.NieuweBeschrijving("huis", Beschrijving(), null);
        Assert.Equal((1, T0 - 2700), (v.Versie, v.GeldigVanaf));
        // Alleen toevoegen: de tabellen weigeren bijwerken en verwijderen.
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "obp.db") }.ToString());
        c.Open();
        foreach (var sql in new[] { "UPDATE installatie_versies SET geldig_vanaf = 0", "DELETE FROM installaties", "DELETE FROM apparaat_installatie" })
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
        }
    }

    [Fact]
    public void Structurele_fouten_in_de_beschrijving_worden_geweigerd()
    {
        Installatie();
        BeheerException F(InstallatieBeschrijving b) => Assert.Throws<BeheerException>(() => _store.NieuweBeschrijving("huis", b, T0 + Q));
        Assert.Contains(F(Beschrijving() with { P1Apparaat = "esp32:onbekend" }).Fouten, f => f.Contains("P1-apparaat", StringComparison.Ordinal));
        Assert.Contains(F(Beschrijving() with { NetAfname = new(Inv, 1) }).Fouten, f => f.Contains("netrol", StringComparison.Ordinal));
        Assert.Contains(F(Beschrijving() with { Accus = [new AccuRol(0, Koppeling.Dc, new(Inv, 1), new(Inv, 2), new(P1, 3))] }).Fouten,
            f => f.Contains("één batterij", StringComparison.Ordinal));
        Assert.Contains(F(Beschrijving() with { Pv = [new PvRol(0, Koppeling.Dc, new(Inv, 1))] }).Fouten,
            f => f.Contains("meer dan één rol", StringComparison.Ordinal));
        Assert.Contains(F(Beschrijving() with { Apparaten = [P1, Inv, "esp32:0000000000cc"] }).Fouten,
            f => f.Contains("niet aan deze installatie gekoppeld", StringComparison.Ordinal));
        Assert.Throws<BeheerException>(() => _store.Koppel("ander", P1));
        _store.NieuweInstallatie("ander");
        Assert.Equal(409, Assert.Throws<BeheerException>(() => _store.Koppel("ander", P1)).Status);
    }

    [Fact]
    public void Migratie_van_v2_met_v0_en_v1_records_voegt_alleen_tabellen_toe()
    {
        // Een database van schemaversie 2 met een v0- en een v1-keten, nagebootst door de nieuwe tabellen weg te halen.
        var p = new Apparaat(P1, 11);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(P1, P1Q(p, -1), T0 + 60);
        Lever(V0Dev, V0Q(7, 1, [], T0, V0Kanalen(1)), T0 + Q + 60);
        var dir2 = Directory.CreateTempSubdirectory("obp-mig3-").FullName;
        try
        {
            SqliteConnection.ClearAllPools();
            File.Copy(Path.Combine(_dir, "obp.db"), Path.Combine(dir2, "obp.db"));
            foreach (var ext in new[] { "-wal", "-shm" })
            {
                if (File.Exists(Path.Combine(_dir, "obp.db" + ext))) File.Copy(Path.Combine(_dir, "obp.db" + ext), Path.Combine(dir2, "obp.db" + ext));
            }

            var cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir2, "obp.db"), Pooling = false }.ToString();
            string Dump()
            {
                using var c = new SqliteConnection(cs);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT device_id, epoch, seq, kind, versie, hex(hash), hex(bytes), received_at FROM records ORDER BY device_id, epoch, seq";
                using var rd = q.ExecuteReader();
                var sb = new StringBuilder();
                while (rd.Read())
                {
                    for (var i = 0; i < rd.FieldCount; i++) sb.Append(rd.GetValue(i)).Append('|');
                    sb.AppendLine();
                }

                return sb.ToString();
            }

            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    DROP TABLE installaties; DROP TABLE installatie_versies; DROP TABLE registratie;
                    DROP TABLE apparaat_installatie; DROP TABLE installatie_kwartieren; PRAGMA user_version = 2;
                    """;
                cmd.ExecuteNonQuery();
            }

            var voor = Dump();
            Assert.Contains("obp-0123456789ab|7|1|q|0|", voor);
            Assert.Contains("esp32:0123456789ab|11|2|q|1|", voor);
            var store = new RecordStore(dir2, _clock);
            Assert.Equal(voor, Dump());
            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT (SELECT user_version FROM pragma_user_version) || ':' || (SELECT COUNT(*) FROM sqlite_master WHERE name IN " +
                                "('installaties','installatie_versies','registratie','apparaat_installatie','installatie_kwartieren'))";
                Assert.Equal("4:5", q.ExecuteScalar()); // migreert door tot schema 4 (tijdstempels, alleen nieuwe tabellen)
            }

            // v0-aanlevering werkt ongewijzigd na de migratie.
            Klok(T0 + 2 * Q + 60);
            Assert.IsType<StoreOutcome.Stored>(store.Store(V0Dev, V0Q(7, 2, SHA256.HashData(V0Q(7, 1, [], T0, V0Kanalen(1))), T0 + Q, V0Kanalen(2))));
            store.NieuweInstallatie("na-migratie");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir2, recursive: true);
        }
    }

    [Fact]
    public void Ongeldig_record_laat_geldige_buren_niet_weigeren()
    {
        // Een opgeslagen-ongeldig q-record met een te hoge period_start mag het volgende geldige record niet als
        // tijd-niet-oplopend laten weigeren (review K1).
        var p = new Apparaat(P1, 11);
        Lever(P1, p.D(P1Beschrijving()), T0 - 3000);
        Lever(P1, P1Q(p, 0), T0 + Q + 60);
        // Typefout in de klok (tekst in plaats van map): opgeslagen als ongeldig, met een period_start ver vooruit.
        var kapot = CborTree.Write(Met((CMap)CborTree.Read(P1Q(p, 5)), RecordCodecV1.K.Klok, new CText("ntp")));
        p.Na(kapot);
        Klok(T0 + 6 * Q + 60);
        Assert.Equal(StoreOutcome.OpgeslagenOngeldig, Assert.IsType<StoreOutcome.Stored>(_store.Store(P1, kapot)).Marker);
        var r = _store.Store(P1, P1Q(p, 1));
        Assert.True(r is StoreOutcome.Stored { Marker: null }, r.ToString());
    }

    private static CMap Met(CMap m, ulong k, CborNode v) =>
        new(m.Entries.Where(e => ((CUInt)e.Key).Value != k).Append(new(new CUInt(k), v)).ToList());

    // ================================================================================================ API

    [Fact]
    public async Task Schrijf_api_vraagt_een_beheertoken_en_lees_api_een_lezer()
    {
        Klok(T0 - 3600);
        using var lezer = Client(_lezer);
        using var beheer = Client(_beheer);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).PostAsJsonAsync("/v1/installaties", new { id = "huis" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lezer.PostAsJsonAsync("/v1/installaties", new { id = "huis" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await beheer.PostAsJsonAsync("/v1/installaties", new { id = "huis" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await beheer.PostAsJsonAsync("/v1/installaties", new { id = "huis" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await beheer.PostAsJsonAsync("/v1/installaties/huis/apparaten", new { device_id = P1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await beheer.PostAsJsonAsync("/v1/installaties/huis/apparaten", new { device_id = Inv })).StatusCode);

        var json = JsonSerializer.Serialize(BeschrijvingCodec.ToJson(Beschrijving())).TrimEnd('}') + $",\"geldig_vanaf\":{T0}}}";
        var r = await beheer.PostAsync("/v1/installaties/huis/beschrijvingen", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var v = JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
        Assert.Equal(1, (int)v["versie"]!);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(BeschrijvingCodec.Encode(Beschrijving()))), (string)v["hash"]!);

        var regJson = JsonSerializer.Serialize(RegistratieCodec.ToJson(Registratie)).TrimEnd('}') + $",\"geldig_vanaf\":{T0}}}";
        Assert.Equal(HttpStatusCode.Created,
            (await beheer.PostAsync("/v1/installaties/huis/registraties", new StringContent(regJson, Encoding.UTF8, "application/json"))).StatusCode);
        var fout = await beheer.PostAsync("/v1/installaties/huis/registraties", new StringContent("{\"onzin\":1}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, fout.StatusCode);

        var lijst = JsonNode.Parse(await lezer.GetStringAsync("/v1/installaties"))!;
        Assert.Equal("huis", (string)lijst["installaties"]![0]!["id"]!);
        var detail = JsonNode.Parse(await lezer.GetStringAsync("/v1/installaties/huis"))!;
        Assert.Equal(P1, (string)detail["beschrijvingen"]![0]!["inhoud"]!["p1_apparaat"]!);
        Assert.Equal(Convert.ToHexStringLower(ImplicieteV0.Hash), (string)detail["impliciete_v0_hash"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await lezer.GetAsync("/v1/installaties/bestaat-niet")).StatusCode);

        Levering(2);
        Klok(T0 + 2 * Q + 1600);
        var kw = JsonNode.Parse(await lezer.GetStringAsync($"/v1/installaties/huis/kwartieren?van={T0}&tot={T0 + 2 * Q}"))!;
        Assert.Equal(2, kw["kwartieren"]!.AsArray().Count);
        var q0 = kw["kwartieren"]![0]!;
        Assert.Equal("definitief", (string)q0["status"]!);
        Assert.Equal(1199m, (decimal)q0["resultaat"]!["accus"]![0]!["g"]!);
        Assert.Equal(2, (int)kw["totaal"]!["geldig"]!);
        Assert.NotNull(q0["rollen"]![0]!["herkomst"]!["seq"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await lezer.GetAsync("/v1/installaties/huis/kwartieren?van=0&tot=99999999")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await beheer.PostAsync("/v1/records", new ByteArrayContent([]))).StatusCode);
    }
}
