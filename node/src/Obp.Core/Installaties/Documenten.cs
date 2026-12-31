using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Rekenen;

namespace Obp.Core.Installaties;

/// <summary>Een kanaal van een meetapparaat: <c>[device_id, kanaal-id]</c>.</summary>
public sealed record KanaalRef(string Apparaat, ulong Kanaal)
{
    public override string ToString() => $"{Apparaat}#{Kanaal.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>Accurol: laden, ontladen en SoC uit precies één batterij (ontwerp v1 §6).</summary>
public sealed record AccuRol(ulong Instantie, Koppeling Koppeling, KanaalRef Laden, KanaalRef Ontladen, KanaalRef Soc);

/// <summary>PV-veld; <see cref="Kanaal"/> null = veld zonder kanaal (nominaal × 0,25 h).</summary>
public sealed record PvRol(ulong Instantie, Koppeling Koppeling, KanaalRef? Kanaal);

/// <summary>Hulpkanaal: controle, nooit kritiek.</summary>
public sealed record HulpRol(KanaalRef Kanaal, string Rol);

/// <summary>
/// Installatiebeschrijving (ontwerp v1 §6). <see cref="Versie"/> 1 = gewone beschrijving; 0 = de ingebouwde impliciete
/// beschrijving voor één v0-apparaat (<see cref="ImplicieteV0"/>). <c>geldig_vanaf</c> staat er niet in: dat is een
/// eigenschap van de versie op het knooppunt (zo heeft de impliciete beschrijving één vaste hash).
/// </summary>
public sealed record InstallatieBeschrijving
{
    public ulong Versie { get; init; } = 1;
    public string? Ean { get; init; }
    public string? MeterId { get; init; }
    public required IReadOnlyList<string> Apparaten { get; init; }
    public required string P1Apparaat { get; init; }
    public required KanaalRef NetAfname { get; init; }
    public required KanaalRef NetTeruglevering { get; init; }
    public IReadOnlyList<AccuRol> Accus { get; init; } = [];
    public IReadOnlyList<PvRol> Pv { get; init; } = [];
    public IReadOnlyList<HulpRol> Hulp { get; init; } = [];

    public bool Impliciet => Versie == 0;

    /// <summary>Accu's in de volgorde van de registratie (oplopende instantie).</summary>
    public IReadOnlyList<AccuRol> AccusGeordend => Accus.OrderBy(a => a.Instantie).ToList();

    /// <summary>PV-velden in de volgorde van de registratie (oplopende instantie).</summary>
    public IReadOnlyList<PvRol> PvGeordend => Pv.OrderBy(p => p.Instantie).ToList();

    /// <summary>Vervangt een apparaat-id overal (voor de plaatshouder van de impliciete v0-beschrijving).</summary>
    public InstallatieBeschrijving Vervang(string van, string naar)
    {
        KanaalRef R(KanaalRef r) => r.Apparaat == van ? r with { Apparaat = naar } : r;
        return this with
        {
            Apparaten = Apparaten.Select(a => a == van ? naar : a).ToList(),
            P1Apparaat = P1Apparaat == van ? naar : P1Apparaat,
            NetAfname = R(NetAfname),
            NetTeruglevering = R(NetTeruglevering),
            Accus = Accus.Select(a => a with { Laden = R(a.Laden), Ontladen = R(a.Ontladen), Soc = R(a.Soc) }).ToList(),
            Pv = Pv.Select(p => p with { Kanaal = p.Kanaal is { } k ? R(k) : null }).ToList(),
            Hulp = Hulp.Select(h => h with { Kanaal = R(h.Kanaal) }).ToList(),
        };
    }
}

/// <summary>Registratiegegevens van één accu (kopie op het knooppunt; de leverancier gebruikt zijn eigen).</summary>
public sealed record AccuGegevens(
    Koppeling Koppeling,
    decimal CapaciteitWh,
    decimal ReservePct,
    decimal ResSocPct,
    decimal POntlaadW,
    decimal PLaadW,
    string? Merk = null,
    string? Model = null);

/// <summary>Registratiegegevens van één PV-veld.</summary>
public sealed record PvGegevens(Koppeling Koppeling, decimal NominaalW);

/// <summary>
/// Het registratieblok van een installatie (ontwerp v1 §6): aantal accu's en PV-velden met koppeling, capaciteit,
/// reserve, vermogens, PV-nominaal, aansluitwaarde en meter-id. Bij verschil met de beschrijving wint de registratie.
/// </summary>
public sealed record RegistratieBlok
{
    public ulong Versie { get; init; } = 1;
    public string? MeterId { get; init; }
    public decimal? AansluitwaardeW { get; init; }
    public decimal? KlokMaxMs { get; init; }
    public IReadOnlyList<AccuGegevens> Accus { get; init; } = [];
    public IReadOnlyList<PvGegevens> Pv { get; init; } = [];

    /// <summary>Registratie voor de rekenbibliotheek, met η per accu uit de η-tabel (§8.3).</summary>
    public InstallatieRegistratie VoorPot(EtaTabel eta) => new(
        Accus.Select(a =>
        {
            var r = eta.Voor(a.Koppeling, a.Merk, a.Model);
            return new AccuRegistratie(a.Koppeling, a.CapaciteitWh, a.ReservePct, a.ResSocPct, a.POntlaadW, a.PLaadW, r.Eta, r.EtaD);
        }).ToList(),
        Pv.Select(p => new PvVeldRegistratie(p.Koppeling, p.NominaalW)).ToList(),
        AansluitwaardeW,
        KlokMaxMs ?? Klokmodel.KlokMaxMs);

    /// <summary>
    /// Parameters van de v0-regels (§8.6) voor de ene accu. <c>scan_s</c>, <c>stap_wh</c> en <c>dc_factor</c> blijven de
    /// v0-standaardwaarden. Null als de registratie niet past (geen of meer dan één accu, of geen aansluitwaarde).
    /// </summary>
    public V0Params? VoorV0()
    {
        if (Accus.Count != 1 || AansluitwaardeW is not { } net)
        {
            return null;
        }

        var a = Accus[0];
        return new V0Params(a.CapaciteitWh, a.ReservePct / 100m, a.POntlaadW, a.PLaadW, net);
    }
}

/// <summary>
/// De ingebouwde impliciete beschrijving voor één v0-apparaat (ontwerp v1 §6). Vaste kanaal-ids voor de v0-namen; de
/// plaatshouder <see cref="Plaatshouder"/> staat voor het ene gekoppelde v0-apparaat van de installatie.
/// </summary>
public static class ImplicieteV0
{
    /// <summary>Staat in de beschrijving voor "het v0-apparaat van deze installatie". Geen geldig device_id.</summary>
    public const string Plaatshouder = "v0";

    /// <summary>v0-kanaalnaam → vast kanaal-id.</summary>
    public static readonly IReadOnlyDictionary<string, ulong> Kanalen = new Dictionary<string, ulong>
    {
        ["p1_import"] = 1,
        ["p1_export"] = 2,
        ["bat_charge_dc"] = 3,
        ["bat_discharge_dc"] = 4,
        ["soc"] = 5,
        ["pv_dc"] = 6,
        ["pv_ac"] = 7,
        ["inv_ac_out"] = 8,
        ["inv_ac_in"] = 9,
        ["inv_grid_import"] = 10,
        ["inv_grid_export"] = 11,
    };

    /// <summary>Vertraging en verversing van <c>pv_ac</c> (Envoy, v0 §6.2), voor de PV-grens en de definitieve termijn.</summary>
    public const long PvAcVertragingS = 1200, PvAcVerversingS = 900;

    /// <summary>v0-status → v1-status (§6): <c>geen-data</c> → <c>ontbreekt</c>, <c>token-verlopen</c> → <c>auth</c>.</summary>
    public static string Status(string v0) => v0 switch
    {
        "geen-data" => "ontbreekt",
        "token-verlopen" => "auth",
        _ => v0,
    };

    private static KanaalRef K(string naam) => new(Plaatshouder, Kanalen[naam]);

    public static readonly InstallatieBeschrijving Beschrijving = new()
    {
        Versie = 0,
        Apparaten = [Plaatshouder],
        P1Apparaat = Plaatshouder,
        NetAfname = K("p1_import"),
        NetTeruglevering = K("p1_export"),
        Accus = [new AccuRol(0, Koppeling.Dc, K("bat_charge_dc"), K("bat_discharge_dc"), K("soc"))],
        Pv = [new PvRol(0, Koppeling.Dc, K("pv_dc")), new PvRol(1, Koppeling.Ac, K("pv_ac"))],
        Hulp =
        [
            new HulpRol(K("inv_ac_out"), "omvormer-ac-uit"),
            new HulpRol(K("inv_ac_in"), "omvormer-ac-in"),
            new HulpRol(K("inv_grid_import"), "omvormer-net-afname"),
            new HulpRol(K("inv_grid_export"), "omvormer-net-teruglevering"),
        ],
    };

    public static readonly byte[] Bytes = BeschrijvingCodec.Encode(Beschrijving);

    /// <summary>De vaste hash van de impliciete beschrijving (SHA-256 over <see cref="Bytes"/>).</summary>
    public static readonly byte[] Hash = SHA256.HashData(Bytes);
}

/// <summary>Fout in een installatiebeschrijving of registratie (CBOR of JSON).</summary>
public sealed class DocumentException(string message) : Exception(message);

/// <summary>Gedeelde CBOR-hulpjes voor de documenten van het knooppunt (deterministisch, geen floats).</summary>
internal static class Cb
{
    public static CUInt U(ulong v) => new(v);

    public static CText T(string v) => new(v);

    public static CMap Map(params (ulong K, CborNode? V)[] e) =>
        new(e.Where(x => x.V is not null).Select(x => new KeyValuePair<CborNode, CborNode>(new CUInt(x.K), x.V!)).ToList());

    /// <summary>Decimaal getal ≥ 0: uint als het geheel is, anders <c>[teller, noemer]</c> met ggd 1.</summary>
    public static CborNode Getal(decimal x)
    {
        if (x < 0) throw new DocumentException($"negatief getal {x}");
        x = Getallen.Normaal(x);
        if (x == decimal.Truncate(x)) return new CUInt((ulong)x);
        var schaal = x.Scale;
        var noemer = BigInteger.Pow(10, schaal);
        var macht = 1m;
        for (var i = 0; i < schaal; i++) macht *= 10m;
        var teller = new BigInteger(x * macht);
        var g = BigInteger.GreatestCommonDivisor(teller, noemer);
        return new CArray([new CUInt((ulong)(teller / g)), new CUInt((ulong)(noemer / g))]);
    }

    public static decimal LeesGetal(CborNode n, string naam) => n switch
    {
        CUInt u => u.Value,
        CArray { Items: [CUInt t, CUInt d] } when d.Value > 1 && BigInteger.GreatestCommonDivisor(t.Value, d.Value) == 1 =>
            (decimal)t.Value / d.Value,
        _ => throw new DocumentException($"{naam}: verwacht een uint of [teller, noemer]"),
    };

    public static Dictionary<ulong, CborNode> Velden(CborNode n, string naam, params ulong[] toegestaan)
    {
        if (n is not CMap m) throw new DocumentException($"{naam}: verwacht een map");
        var d = new Dictionary<ulong, CborNode>();
        foreach (var (k, v) in m.Entries)
        {
            if (k is not CUInt u) throw new DocumentException($"{naam}: sleutels moeten uint zijn");
            if (!toegestaan.Contains(u.Value)) throw new DocumentException($"{naam}: onbekende sleutel {u.Value}");
            d[u.Value] = v;
        }

        return d;
    }

    public static string Tekst(CborNode n, string naam) =>
        n is CText { Value.Length: > 0 } t ? t.Value : throw new DocumentException($"{naam}: verwacht niet-lege tekst");

    public static ulong UInt(CborNode n, string naam) =>
        n is CUInt u ? u.Value : throw new DocumentException($"{naam}: verwacht een uint");

    public static IReadOnlyList<CborNode> Lijst(CborNode n, string naam) =>
        n is CArray a ? a.Items : throw new DocumentException($"{naam}: verwacht een array");

    public static string Koppeling(Koppeling k) => k == Rekenen.Koppeling.Dc ? "dc" : "ac";

    public static Koppeling LeesKoppeling(string s, string naam) => s switch
    {
        "dc" => Rekenen.Koppeling.Dc,
        "ac" => Rekenen.Koppeling.Ac,
        _ => throw new DocumentException($"{naam}: koppeling moet 'dc' of 'ac' zijn"),
    };

    /// <summary>Leest deterministische CBOR en eist dat opnieuw schrijven dezelfde bytes geeft.</summary>
    public static CborNode LeesCanoniek(ReadOnlyMemory<byte> bytes)
    {
        CborNode root;
        try
        {
            root = CborTree.Read(bytes);
        }
        catch (CborRejectException e)
        {
            throw new DocumentException($"geen geldige CBOR: {e.Message}");
        }

        return root;
    }

    // ---- JSON

    public static JsonElement? Veld(JsonElement e, string naam) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(naam, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static string JTekst(JsonElement e, string naam) =>
        Veld(e, naam) is { ValueKind: JsonValueKind.String } v && v.GetString() is { Length: > 0 } s
            ? s
            : throw new DocumentException($"'{naam}' ontbreekt of is geen tekst");

    public static string? JTekstOpt(JsonElement e, string naam) =>
        Veld(e, naam) is { } v ? (v.ValueKind == JsonValueKind.String ? v.GetString() : throw new DocumentException($"'{naam}' is geen tekst")) : null;

    public static decimal JGetal(JsonElement e, string naam) =>
        Veld(e, naam) is { ValueKind: JsonValueKind.Number } v ? Decimaal(v, naam) : throw new DocumentException($"'{naam}' ontbreekt of is geen getal");

    public static decimal? JGetalOpt(JsonElement e, string naam) =>
        Veld(e, naam) is { } v ? (v.ValueKind == JsonValueKind.Number ? Decimaal(v, naam) : throw new DocumentException($"'{naam}' is geen getal")) : null;

    private static decimal Decimaal(JsonElement v, string naam) =>
        v.TryGetDecimal(out var d) ? d : throw new DocumentException($"'{naam}' is te groot of te nauwkeurig");

    /// <summary><c>geldig_vanaf</c> (Unix-seconden): een geheel getal in [0, 2^53].</summary>
    public static long? JVanaf(JsonElement e) => JGetalOpt(e, "geldig_vanaf") switch
    {
        null => null,
        { } g when g == decimal.Truncate(g) && g is >= 0 and <= 9_007_199_254_740_992m => (long)g,
        _ => throw new DocumentException("'geldig_vanaf' moet een geheel aantal seconden ≥ 0 zijn"),
    };

    public static IEnumerable<JsonElement> JLijst(JsonElement e, string naam) =>
        Veld(e, naam) is { } v
            ? (v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : throw new DocumentException($"'{naam}' is geen lijst"))
            : [];

    public static void AlleenBekend(JsonElement e, string waar, params string[] namen)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new DocumentException($"{waar}: verwacht een object");
        foreach (var p in e.EnumerateObject())
        {
            if (!namen.Contains(p.Name)) throw new DocumentException($"{waar}: onbekend veld '{p.Name}'");
        }
    }
}

/// <summary>
/// Deterministische CBOR voor de installatiebeschrijving. Sleutels: zie <c>site/docs/protocol/installatie.md</c>.
/// Lijsten zonder betekenisvolle volgorde worden bij het schrijven gesorteerd, zodat dezelfde inhoud altijd dezelfde
/// bytes en hash geeft.
/// </summary>
public static class BeschrijvingCodec
{
    public static class K
    {
        public const ulong Versie = 0, Ean = 2, MeterId = 3, Apparaten = 4, P1Apparaat = 5, Net = 6, Accus = 7, Pv = 8, Hulp = 9;
    }

    private static CArray Ref(KanaalRef r) => new([Cb.T(r.Apparaat), Cb.U(r.Kanaal)]);

    public static CborNode ToNode(InstallatieBeschrijving b) => Cb.Map(
        (K.Versie, Cb.U(b.Versie)),
        (K.Ean, b.Ean is { } ean ? Cb.T(ean) : null),
        (K.MeterId, b.MeterId is { } m ? Cb.T(m) : null),
        (K.Apparaten, new CArray(b.Apparaten.Order(StringComparer.Ordinal).Select(a => (CborNode)Cb.T(a)).ToList())),
        (K.P1Apparaat, Cb.T(b.P1Apparaat)),
        (K.Net, Cb.Map((0, Ref(b.NetAfname)), (1, Ref(b.NetTeruglevering)))),
        (K.Accus, new CArray(b.AccusGeordend.Select(a => (CborNode)Cb.Map(
            (0, Cb.U(a.Instantie)), (1, Cb.T(Cb.Koppeling(a.Koppeling))), (2, Ref(a.Laden)), (3, Ref(a.Ontladen)), (4, Ref(a.Soc)))).ToList())),
        (K.Pv, new CArray(b.PvGeordend.Select(p => (CborNode)Cb.Map(
            (0, Cb.U(p.Instantie)), (1, Cb.T(Cb.Koppeling(p.Koppeling))), (2, p.Kanaal is { } k ? Ref(k) : CNull.Instance))).ToList())),
        (K.Hulp, new CArray(b.Hulp
            .OrderBy(h => h.Kanaal.Apparaat, StringComparer.Ordinal).ThenBy(h => h.Kanaal.Kanaal).ThenBy(h => h.Rol, StringComparer.Ordinal)
            .Select(h => (CborNode)Cb.Map((0, Ref(h.Kanaal)), (1, Cb.T(h.Rol)))).ToList())));

    public static byte[] Encode(InstallatieBeschrijving b) => CborTree.Write(ToNode(b));

    /// <summary>Leest een opgeslagen beschrijving. Eist canonieke bytes (opnieuw schrijven geeft dezelfde bytes).</summary>
    public static InstallatieBeschrijving Decode(ReadOnlyMemory<byte> bytes)
    {
        var b = FromNode(Cb.LeesCanoniek(bytes));
        if (!Encode(b).AsSpan().SequenceEqual(bytes.Span)) throw new DocumentException("beschrijving is niet canoniek");
        return b;
    }

    private static KanaalRef LeesRef(CborNode n, string naam)
    {
        var a = Cb.Lijst(n, naam);
        if (a.Count != 2) throw new DocumentException($"{naam}: verwacht [device_id, kanaal]");
        return new KanaalRef(Cb.Tekst(a[0], naam), Cb.UInt(a[1], naam));
    }

    public static InstallatieBeschrijving FromNode(CborNode root)
    {
        var f = Cb.Velden(root, "beschrijving", K.Versie, K.Ean, K.MeterId, K.Apparaten, K.P1Apparaat, K.Net, K.Accus, K.Pv, K.Hulp);
        foreach (var k in new[] { K.Versie, K.Apparaten, K.P1Apparaat, K.Net })
        {
            if (!f.ContainsKey(k)) throw new DocumentException($"beschrijving: sleutel {k} ontbreekt");
        }

        var versie = Cb.UInt(f[K.Versie], "versie");
        if (versie > 1) throw new DocumentException($"beschrijving: versie {versie} is onbekend");
        var net = Cb.Velden(f[K.Net], "net", 0, 1);
        if (!net.ContainsKey(0) || !net.ContainsKey(1)) throw new DocumentException("net: afname en teruglevering zijn verplicht");
        return new InstallatieBeschrijving
        {
            Versie = versie,
            Ean = f.TryGetValue(K.Ean, out var e) ? Cb.Tekst(e, "ean") : null,
            MeterId = f.TryGetValue(K.MeterId, out var m) ? Cb.Tekst(m, "meter_id") : null,
            Apparaten = Cb.Lijst(f[K.Apparaten], "apparaten").Select(a => Cb.Tekst(a, "apparaten")).ToList(),
            P1Apparaat = Cb.Tekst(f[K.P1Apparaat], "p1_apparaat"),
            NetAfname = LeesRef(net[0], "net.afname"),
            NetTeruglevering = LeesRef(net[1], "net.teruglevering"),
            Accus = f.TryGetValue(K.Accus, out var acc)
                ? Cb.Lijst(acc, "accus").Select(a =>
                {
                    var x = Cb.Velden(a, "accu", 0, 1, 2, 3, 4);
                    if (x.Count != 5) throw new DocumentException("accu: alle sleutels 0–4 zijn verplicht");
                    return new AccuRol(Cb.UInt(x[0], "instantie"), Cb.LeesKoppeling(Cb.Tekst(x[1], "koppeling"), "accu"),
                        LeesRef(x[2], "laden"), LeesRef(x[3], "ontladen"), LeesRef(x[4], "soc"));
                }).ToList()
                : [],
            Pv = f.TryGetValue(K.Pv, out var pv)
                ? Cb.Lijst(pv, "pv").Select(p =>
                {
                    var x = Cb.Velden(p, "pv", 0, 1, 2);
                    if (x.Count != 3) throw new DocumentException("pv: alle sleutels 0–2 zijn verplicht");
                    return new PvRol(Cb.UInt(x[0], "instantie"), Cb.LeesKoppeling(Cb.Tekst(x[1], "koppeling"), "pv"),
                        x[2] is CNull ? null : LeesRef(x[2], "pv.kanaal"));
                }).ToList()
                : [],
            Hulp = f.TryGetValue(K.Hulp, out var h)
                ? Cb.Lijst(h, "hulp").Select(x =>
                {
                    var y = Cb.Velden(x, "hulp", 0, 1);
                    if (y.Count != 2) throw new DocumentException("hulp: sleutels 0 en 1 zijn verplicht");
                    return new HulpRol(LeesRef(y[0], "hulp.kanaal"), Cb.Tekst(y[1], "hulp.rol"));
                }).ToList()
                : [],
        };
    }

    // ---- JSON (CLI en schrijf-API)

    private static KanaalRef JRef(JsonElement e, string naam)
    {
        Cb.AlleenBekend(e, naam, "apparaat", "kanaal");
        return new KanaalRef(Cb.JTekst(e, "apparaat"),
            Cb.Veld(e, "kanaal") is { ValueKind: JsonValueKind.Number } k && k.TryGetUInt64(out var u)
                ? u
                : throw new DocumentException($"{naam}: 'kanaal' moet een geheel getal ≥ 0 zijn"));
    }

    private static ulong JInstantie(JsonElement e) =>
        Cb.Veld(e, "instantie") is { ValueKind: JsonValueKind.Number } k && k.TryGetUInt64(out var u)
            ? u
            : throw new DocumentException("'instantie' moet een geheel getal ≥ 0 zijn");

    /// <summary>
    /// Leest een beschrijving uit JSON (zie <c>installatie.md</c>). <c>geldig_vanaf</c> (Unix-seconden) wordt apart
    /// teruggegeven. <c>"impliciet_v0": true</c> geeft de impliciete v0-beschrijving.
    /// </summary>
    public static (InstallatieBeschrijving Beschrijving, long? GeldigVanaf) FromJson(JsonElement e)
    {
        var vanaf = Cb.JVanaf(e);
        if (Cb.Veld(e, "impliciet_v0") is { ValueKind: JsonValueKind.True })
        {
            Cb.AlleenBekend(e, "beschrijving", "impliciet_v0", "geldig_vanaf");
            return (ImplicieteV0.Beschrijving, vanaf);
        }

        Cb.AlleenBekend(e, "beschrijving", "geldig_vanaf", "ean", "meter_id", "apparaten", "p1_apparaat", "net", "accus", "pv", "hulp");
        var net = Cb.Veld(e, "net") ?? throw new DocumentException("'net' ontbreekt");
        Cb.AlleenBekend(net, "net", "afname", "teruglevering");
        var b = new InstallatieBeschrijving
        {
            Ean = Cb.JTekstOpt(e, "ean"),
            MeterId = Cb.JTekstOpt(e, "meter_id"),
            Apparaten = Cb.JLijst(e, "apparaten").Select(a => a.ValueKind == JsonValueKind.String ? a.GetString()! : throw new DocumentException("'apparaten' bevat geen tekst")).ToList(),
            P1Apparaat = Cb.JTekst(e, "p1_apparaat"),
            NetAfname = JRef(Cb.Veld(net, "afname") ?? throw new DocumentException("'net.afname' ontbreekt"), "net.afname"),
            NetTeruglevering = JRef(Cb.Veld(net, "teruglevering") ?? throw new DocumentException("'net.teruglevering' ontbreekt"), "net.teruglevering"),
            Accus = Cb.JLijst(e, "accus").Select(a =>
            {
                Cb.AlleenBekend(a, "accu", "instantie", "koppeling", "laden", "ontladen", "soc");
                return new AccuRol(JInstantie(a), Cb.LeesKoppeling(Cb.JTekst(a, "koppeling"), "accu"),
                    JRef(Cb.Veld(a, "laden") ?? throw new DocumentException("'laden' ontbreekt"), "laden"),
                    JRef(Cb.Veld(a, "ontladen") ?? throw new DocumentException("'ontladen' ontbreekt"), "ontladen"),
                    JRef(Cb.Veld(a, "soc") ?? throw new DocumentException("'soc' ontbreekt"), "soc"));
            }).ToList(),
            Pv = Cb.JLijst(e, "pv").Select(p =>
            {
                Cb.AlleenBekend(p, "pv", "instantie", "koppeling", "kanaal");
                return new PvRol(JInstantie(p), Cb.LeesKoppeling(Cb.JTekst(p, "koppeling"), "pv"),
                    Cb.Veld(p, "kanaal") is { } k ? JRef(k, "pv.kanaal") : null);
            }).ToList(),
            Hulp = Cb.JLijst(e, "hulp").Select(h =>
            {
                Cb.AlleenBekend(h, "hulp", "apparaat", "kanaal", "rol");
                return new HulpRol(new KanaalRef(Cb.JTekst(h, "apparaat"),
                    Cb.Veld(h, "kanaal") is { ValueKind: JsonValueKind.Number } k && k.TryGetUInt64(out var u)
                        ? u
                        : throw new DocumentException("hulp: 'kanaal' moet een geheel getal ≥ 0 zijn")), Cb.JTekst(h, "rol"));
            }).ToList(),
        };
        return (b, vanaf);
    }

    private static object JRefUit(KanaalRef r) => new Dictionary<string, object> { ["apparaat"] = r.Apparaat, ["kanaal"] = r.Kanaal };

    /// <summary>JSON-weergave (informatief; de CBOR is normatief).</summary>
    public static Dictionary<string, object?> ToJson(InstallatieBeschrijving b)
    {
        if (b.Impliciet)
        {
            return new Dictionary<string, object?>
            {
                ["impliciet_v0"] = true,
                ["kanalen"] = ImplicieteV0.Kanalen.OrderBy(k => k.Value).ToDictionary(k => k.Key, k => (object?)k.Value),
            };
        }

        return new Dictionary<string, object?>
        {
            ["ean"] = b.Ean,
            ["meter_id"] = b.MeterId,
            ["apparaten"] = b.Apparaten.Order(StringComparer.Ordinal).ToList(),
            ["p1_apparaat"] = b.P1Apparaat,
            ["net"] = new Dictionary<string, object> { ["afname"] = JRefUit(b.NetAfname), ["teruglevering"] = JRefUit(b.NetTeruglevering) },
            ["accus"] = b.AccusGeordend.Select(a => new Dictionary<string, object>
            {
                ["instantie"] = a.Instantie, ["koppeling"] = Cb.Koppeling(a.Koppeling),
                ["laden"] = JRefUit(a.Laden), ["ontladen"] = JRefUit(a.Ontladen), ["soc"] = JRefUit(a.Soc),
            }).ToList(),
            ["pv"] = b.PvGeordend.Select(p => new Dictionary<string, object?>
            {
                ["instantie"] = p.Instantie, ["koppeling"] = Cb.Koppeling(p.Koppeling), ["kanaal"] = p.Kanaal is { } k ? JRefUit(k) : null,
            }).ToList(),
            ["hulp"] = b.Hulp.Select(h => new Dictionary<string, object>
            {
                ["apparaat"] = h.Kanaal.Apparaat, ["kanaal"] = h.Kanaal.Kanaal, ["rol"] = h.Rol,
            }).ToList(),
        };
    }

    /// <summary>
    /// Structurele controle bij het schrijven (ontwerp v1 §6). Wat alleen met de apparaatbeschrijvingen (<c>d</c>) te
    /// toetsen is (betekenis van de kanalen, P1-bron, meter-id, V13), controleert de combinator per kwartier
    /// (<c>config</c>). <paramref name="gekoppeld"/>: de apparaten die aan de installatie gekoppeld zijn.
    /// </summary>
    public static List<string> Controleer(InstallatieBeschrijving b, IReadOnlyCollection<string> gekoppeld)
    {
        var f = new List<string>();
        if (b.Impliciet)
        {
            if (gekoppeld.Count != 1) f.Add("de impliciete v0-beschrijving vraagt precies één gekoppeld apparaat");
            else if (!Records.RecordCodec.IsValidDeviceId(gekoppeld.First())) f.Add("de impliciete v0-beschrijving vraagt een v0-apparaat (obp-…)");
            return f;
        }

        if (b.Apparaten.Count == 0) f.Add("geen apparaten");
        if (b.Apparaten.Distinct().Count() != b.Apparaten.Count) f.Add("een apparaat staat dubbel in 'apparaten'");
        foreach (var a in b.Apparaten)
        {
            if (!Records.V1.RecordCodecV1.IsValidDeviceId(a)) f.Add($"'{a}' is geen geldig device_id");
            else if (!gekoppeld.Contains(a)) f.Add($"'{a}' is niet aan deze installatie gekoppeld");
        }

        if (!b.Apparaten.Contains(b.P1Apparaat)) f.Add("p1_apparaat staat niet in 'apparaten' (een installatie zonder P1-apparaat is ongeldig)");
        if (b.NetAfname.Apparaat != b.P1Apparaat || b.NetTeruglevering.Apparaat != b.P1Apparaat)
        {
            f.Add("de netrol komt van het P1-apparaat");
        }

        if (b.NetAfname == b.NetTeruglevering) f.Add("afname en teruglevering zijn hetzelfde kanaal");
        if (b.Accus.Select(a => a.Instantie).Distinct().Count() != b.Accus.Count) f.Add("een accu-instantie staat dubbel");
        if (b.Accus.Count > Pot.MaxAccus) f.Add($"meer dan {Pot.MaxAccus} accu's");
        foreach (var a in b.Accus)
        {
            if (a.Laden.Apparaat != a.Ontladen.Apparaat || a.Laden.Apparaat != a.Soc.Apparaat)
            {
                f.Add($"accu {a.Instantie}: laden, ontladen en SoC komen uit één batterij, dus van één apparaat");
            }
        }

        if (b.Pv.Select(p => p.Instantie).Distinct().Count() != b.Pv.Count) f.Add("een PV-instantie staat dubbel");
        var rollen = new List<KanaalRef> { b.NetAfname, b.NetTeruglevering };
        rollen.AddRange(b.Accus.SelectMany(a => new[] { a.Laden, a.Ontladen, a.Soc }));
        rollen.AddRange(b.Pv.Where(p => p.Kanaal is not null).Select(p => p.Kanaal!));
        foreach (var r in rollen.Concat(b.Hulp.Select(h => h.Kanaal)))
        {
            if (!b.Apparaten.Contains(r.Apparaat)) f.Add($"kanaal {r} hoort bij een apparaat buiten 'apparaten'");
        }

        foreach (var dubbel in rollen.GroupBy(r => r).Where(g => g.Count() > 1))
        {
            f.Add($"kanaal {dubbel.Key} heeft meer dan één rol (samengestelde of dubbele toewijzing)");
        }

        if (b.Ean is { } ean && ean.Length > 64) f.Add("ean is te lang");
        return f.Distinct().ToList();
    }
}

/// <summary>Deterministische CBOR voor het registratieblok. Sleutels: zie <c>site/docs/protocol/installatie.md</c>.</summary>
public static class RegistratieCodec
{
    public static class K
    {
        public const ulong Versie = 0, MeterId = 2, Aansluitwaarde = 3, Accus = 4, Pv = 5, KlokMax = 6;
    }

    public static CborNode ToNode(RegistratieBlok r) => Cb.Map(
        (K.Versie, Cb.U(r.Versie)),
        (K.MeterId, r.MeterId is { } m ? Cb.T(m) : null),
        (K.Aansluitwaarde, r.AansluitwaardeW is { } a ? Cb.Getal(a) : null),
        (K.Accus, new CArray(r.Accus.Select(a => (CborNode)Cb.Map(
            (0, Cb.T(Cb.Koppeling(a.Koppeling))), (1, Cb.Getal(a.CapaciteitWh)), (2, Cb.Getal(a.ReservePct)), (3, Cb.Getal(a.ResSocPct)),
            (4, Cb.Getal(a.POntlaadW)), (5, Cb.Getal(a.PLaadW)), (6, a.Merk is { } me ? Cb.T(me) : null),
            (7, a.Model is { } mo ? Cb.T(mo) : null))).ToList())),
        (K.Pv, new CArray(r.Pv.Select(p => (CborNode)Cb.Map((0, Cb.T(Cb.Koppeling(p.Koppeling))), (1, Cb.Getal(p.NominaalW)))).ToList())),
        (K.KlokMax, r.KlokMaxMs is { } k ? Cb.Getal(k) : null));

    public static byte[] Encode(RegistratieBlok r) => CborTree.Write(ToNode(r));

    public static RegistratieBlok Decode(ReadOnlyMemory<byte> bytes)
    {
        var f = Cb.Velden(Cb.LeesCanoniek(bytes), "registratie", K.Versie, K.MeterId, K.Aansluitwaarde, K.Accus, K.Pv, K.KlokMax);
        if (!f.TryGetValue(K.Versie, out var v) || Cb.UInt(v, "versie") != 1) throw new DocumentException("registratie: versie moet 1 zijn");
        var r = new RegistratieBlok
        {
            MeterId = f.TryGetValue(K.MeterId, out var m) ? Cb.Tekst(m, "meter_id") : null,
            AansluitwaardeW = f.TryGetValue(K.Aansluitwaarde, out var a) ? Cb.LeesGetal(a, "aansluitwaarde_w") : null,
            KlokMaxMs = f.TryGetValue(K.KlokMax, out var k) ? Cb.LeesGetal(k, "klok_max_ms") : null,
            Accus = f.TryGetValue(K.Accus, out var acc)
                ? Cb.Lijst(acc, "accus").Select(x =>
                {
                    var y = Cb.Velden(x, "accu", 0, 1, 2, 3, 4, 5, 6, 7);
                    foreach (var s in new ulong[] { 0, 1, 2, 3, 4, 5 })
                    {
                        if (!y.ContainsKey(s)) throw new DocumentException($"accu: sleutel {s} ontbreekt");
                    }

                    return new AccuGegevens(Cb.LeesKoppeling(Cb.Tekst(y[0], "koppeling"), "accu"), Cb.LeesGetal(y[1], "capaciteit_wh"),
                        Cb.LeesGetal(y[2], "reserve_pct"), Cb.LeesGetal(y[3], "res_soc_pct"), Cb.LeesGetal(y[4], "p_ontlaad_w"),
                        Cb.LeesGetal(y[5], "p_laad_w"), y.TryGetValue(6, out var me) ? Cb.Tekst(me, "merk") : null,
                        y.TryGetValue(7, out var mo) ? Cb.Tekst(mo, "model") : null);
                }).ToList()
                : [],
            Pv = f.TryGetValue(K.Pv, out var pv)
                ? Cb.Lijst(pv, "pv").Select(x =>
                {
                    var y = Cb.Velden(x, "pv", 0, 1);
                    if (y.Count != 2) throw new DocumentException("pv: sleutels 0 en 1 zijn verplicht");
                    return new PvGegevens(Cb.LeesKoppeling(Cb.Tekst(y[0], "koppeling"), "pv"), Cb.LeesGetal(y[1], "nominaal_w"));
                }).ToList()
                : [],
        };
        if (!Encode(r).AsSpan().SequenceEqual(bytes.Span)) throw new DocumentException("registratie is niet canoniek");
        return r;
    }

    public static (RegistratieBlok Registratie, long? GeldigVanaf) FromJson(JsonElement e)
    {
        Cb.AlleenBekend(e, "registratie", "geldig_vanaf", "meter_id", "aansluitwaarde_w", "klok_max_ms", "accus", "pv");
        var vanaf = Cb.JVanaf(e);
        var r = new RegistratieBlok
        {
            MeterId = Cb.JTekstOpt(e, "meter_id"),
            AansluitwaardeW = Cb.JGetalOpt(e, "aansluitwaarde_w"),
            KlokMaxMs = Cb.JGetalOpt(e, "klok_max_ms"),
            Accus = Cb.JLijst(e, "accus").Select(a =>
            {
                Cb.AlleenBekend(a, "accu", "koppeling", "capaciteit_wh", "reserve_pct", "res_soc_pct", "p_ontlaad_w", "p_laad_w", "merk", "model");
                return new AccuGegevens(Cb.LeesKoppeling(Cb.JTekst(a, "koppeling"), "accu"), Cb.JGetal(a, "capaciteit_wh"),
                    Cb.JGetal(a, "reserve_pct"), Cb.JGetal(a, "res_soc_pct"), Cb.JGetal(a, "p_ontlaad_w"), Cb.JGetal(a, "p_laad_w"),
                    Cb.JTekstOpt(a, "merk"), Cb.JTekstOpt(a, "model"));
            }).ToList(),
            Pv = Cb.JLijst(e, "pv").Select(p =>
            {
                Cb.AlleenBekend(p, "pv", "koppeling", "nominaal_w");
                return new PvGegevens(Cb.LeesKoppeling(Cb.JTekst(p, "koppeling"), "pv"), Cb.JGetal(p, "nominaal_w"));
            }).ToList(),
        };
        return (r, vanaf);
    }

    public static Dictionary<string, object?> ToJson(RegistratieBlok r) => new()
    {
        ["meter_id"] = r.MeterId,
        ["aansluitwaarde_w"] = r.AansluitwaardeW is { } a ? Getallen.Normaal(a) : null,
        ["klok_max_ms"] = r.KlokMaxMs is { } k ? Getallen.Normaal(k) : null,
        ["accus"] = r.Accus.Select(a => new Dictionary<string, object?>
        {
            ["koppeling"] = Cb.Koppeling(a.Koppeling), ["capaciteit_wh"] = Getallen.Normaal(a.CapaciteitWh),
            ["reserve_pct"] = Getallen.Normaal(a.ReservePct), ["res_soc_pct"] = Getallen.Normaal(a.ResSocPct),
            ["p_ontlaad_w"] = Getallen.Normaal(a.POntlaadW), ["p_laad_w"] = Getallen.Normaal(a.PLaadW), ["merk"] = a.Merk, ["model"] = a.Model,
        }).ToList(),
        ["pv"] = r.Pv.Select(p => new Dictionary<string, object?>
        {
            ["koppeling"] = Cb.Koppeling(p.Koppeling), ["nominaal_w"] = Getallen.Normaal(p.NominaalW),
        }).ToList(),
    };

    /// <summary>Bovengrenzen van de registratie: ruim boven elke woning, en klein genoeg om nooit over te lopen.</summary>
    public const decimal MaxCapaciteitWh = 1_000_000m; // 1 MWh

    public const decimal MaxVermogenW = 1_000_000m; // 1 MW

    public const decimal MaxKlokMs = 3_600_000m; // 1 h

    /// <summary>Hoogstens zoveel decimalen per getal (de CBOR-breuk blijft zo klein).</summary>
    public const int MaxDecimalen = 6;

    public static List<string> Controleer(RegistratieBlok r)
    {
        var f = new List<string>();
        void Getal(decimal x, string naam, decimal min, decimal max, bool nulMag = false)
        {
            if (x < min || (!nulMag && x == min) || x > max) f.Add($"{naam} moet {(nulMag ? "≥" : ">")} {Getallen.Normaal(min)} en ≤ {Getallen.Normaal(max)} zijn");
            else if (Getallen.Normaal(x).Scale > MaxDecimalen) f.Add($"{naam}: hoogstens {MaxDecimalen} decimalen");
        }

        if (r.Accus.Count > Pot.MaxAccus) f.Add($"meer dan {Pot.MaxAccus} accu's");
        for (var i = 0; i < r.Accus.Count; i++)
        {
            var a = r.Accus[i];
            Getal(a.CapaciteitWh, $"accu {i}: capaciteit_wh", 0, MaxCapaciteitWh);
            Getal(a.ReservePct, $"accu {i}: reserve_pct", 0, 100, nulMag: true);
            Getal(a.ResSocPct, $"accu {i}: res_soc_pct", 0, 100, nulMag: true);
            Getal(a.POntlaadW, $"accu {i}: p_ontlaad_w", 0, MaxVermogenW);
            Getal(a.PLaadW, $"accu {i}: p_laad_w", 0, MaxVermogenW);
        }

        for (var j = 0; j < r.Pv.Count; j++)
        {
            Getal(r.Pv[j].NominaalW, $"pv {j}: nominaal_w", 0, MaxVermogenW);
        }

        if (r.AansluitwaardeW is { } aw) Getal(aw, "aansluitwaarde_w", 0, MaxVermogenW);
        if (r.KlokMaxMs is { } km) Getal(km, "klok_max_ms", 0, MaxKlokMs, nulMag: true);
        return f;
    }
}
