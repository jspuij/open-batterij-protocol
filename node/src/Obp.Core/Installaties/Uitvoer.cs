using System.Text.Json;
using System.Text.Json.Serialization;
using Obp.Core.Rekenen;

namespace Obp.Core.Installaties;

/// <summary>Toestand van één tellerkanaal tussen kwartieren: de teller-toestand en de uitkomst op de laatste grens.</summary>
/// <param name="Ps">Kwartier waarvan <see cref="Grens"/> de eindgrens is.</param>
public sealed record TellerStaat(long Ps, uint Epoch, TellerToestand Toestand, GrensUitkomst Grens);

/// <summary>
/// Toestand van de combinator na een kwartier. Wordt bij elk definitief kwartier bewaard, zodat het volgende kwartier
/// verder kan zonder iets opnieuw te rekenen.
/// </summary>
public sealed record CombinatorToestand
{
    public long? LaatstePs { get; init; }

    /// <summary>Effectieve definitieve termijn (Unix-ms) van kwartier <see cref="LaatstePs"/>; de volgende is nooit eerder (§7.3).</summary>
    public long? TermijnMs { get; init; }
    public byte[]? BeschrijvingHash { get; init; }
    public int? BeschrijvingVersie { get; init; }
    public byte[]? RegistratieHash { get; init; }
    public int? RegistratieVersie { get; init; }

    /// <summary>Pot per accu (v1); null = opnieuw beginnen bij de volgende registratie.</summary>
    public PotToestand? Pot { get; init; }

    /// <summary>Pot van de v0-regels; null = opnieuw beginnen.</summary>
    public V0Toestand? V0 { get; init; }

    /// <summary>Per kanaal (<c>device#kanaal</c>).</summary>
    public IReadOnlyDictionary<string, TellerStaat> Tellers { get; init; } = new Dictionary<string, TellerStaat>();

    /// <summary>Per rol de betekenis van het toegewezen kanaal bij de eerste waarneming onder de geldende versie.</summary>
    public IReadOnlyDictionary<string, string> Handtekeningen { get; init; } = new Dictionary<string, string>();

    /// <summary>Per apparaat de epoch van het laatste kwartierrecord.</summary>
    public IReadOnlyDictionary<string, uint> Epochs { get; init; } = new Dictionary<string, uint>();

    public static readonly CombinatorToestand Begin = new();

    private static readonly JsonSerializerOptions Opties = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string NaarJson() => JsonSerializer.Serialize(this, Opties);

    public static CombinatorToestand UitJson(string json) =>
        JsonSerializer.Deserialize<CombinatorToestand>(json, Opties) ?? throw new InvalidDataException("lege toestand");
}

/// <summary>Stand-interval [lo, hi] op een grens (Wh, of % bij SoC).</summary>
public sealed record StandUit(decimal Lo, decimal Hi);

/// <summary>Waar de waarde van een rol vandaan komt.</summary>
public sealed record Herkomst(string Apparaat, uint Epoch, ulong Seq)
{
    /// <summary>
    /// Onder de verbintenisregel (ontwerp tijdstempels §6.3): per vertrouwde dienst de stempel en de verbintenistijd van
    /// het record. Afwezig zolang de regel niet geldt.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, VerbondenUit>? Verbonden { get; init; }
}

/// <summary>Eén rol in een gecombineerd kwartier.</summary>
public sealed record RolUit
{
    public required string Rol { get; init; }
    public required string Apparaat { get; init; }
    public required ulong Kanaal { get; init; }

    /// <summary>v0-kanaalnaam bij de impliciete beschrijving.</summary>
    public string? KanaalNaam { get; init; }

    public required bool Kritiek { get; init; }

    /// <summary>Status van het kanaal in dit kwartier (<c>ok</c>, <c>ontbreekt</c>, <c>gat</c>, …).</summary>
    public required string Status { get; init; }

    public Herkomst? Herkomst { get; init; }
    public StandUit? Begin { get; init; }
    public StandUit? Eind { get; init; }
    public decimal? SocMin { get; init; }

    /// <summary>Waarom deze rol niet bruikbaar is (bijvoorbeeld <c>config: …</c>, <c>klok</c>, <c>reset</c>), of null.</summary>
    public string? Reden { get; init; }
}

/// <summary>Klok van een apparaat tegenover de meter op de eindgrens (ontwerp v1 §5).</summary>
public sealed record KlokUit(decimal AfwijkingMs, decimal OnzekerheidMs, bool Geldig);

/// <summary>Uitkomst per accu.</summary>
public sealed record AccuUit
{
    public decimal G { get; init; }
    public decimal Correctie { get; init; }
    public decimal? C { get; init; }
    public decimal? D { get; init; }
    public decimal? H { get; init; }
    public decimal? Cap { get; init; }
    public decimal? Deel { get; init; }
    public decimal? Netlading { get; init; }
    public decimal? M { get; init; }
}

/// <summary>De berekening van één kwartier (Rekenen.Pot of Rekenen.V0Correctie).</summary>
public sealed record ResultaatUit
{
    public decimal Correctie { get; init; }
    public decimal Netlading { get; init; }
    public decimal NaarNet { get; init; }
    public decimal Huisdeel { get; init; }
    public decimal? Overdracht { get; init; }
    public decimal? Pv { get; init; }
    public IReadOnlyList<string>? PvBronnen { get; init; }
    public decimal? Afname { get; init; }
    public decimal? Terug { get; init; }

    /// <summary>ε van de v0-regels.</summary>
    public decimal? Eps { get; init; }

    public decimal NlMaand { get; init; }
    public decimal BnMaand { get; init; }
    public IReadOnlyList<AccuUit> Accus { get; init; } = [];
}

/// <summary>Een gecombineerd kwartier (ontwerp v1 §7).</summary>
public sealed record KwartierUit
{
    public required long PeriodStart { get; init; }

    /// <summary><c>voorlopig</c> of <c>definitief</c>.</summary>
    public required string Status { get; init; }

    public required bool Geldig { get; init; }
    public string? Reden { get; init; }

    /// <summary>Alle gevonden problemen, ook die na de eerste reden.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Unix-s waarop het kwartier definitief wordt (of werd).</summary>
    public required long DefinitiefOp { get; init; }

    /// <summary><c>v1</c> (Rekenen.Pot) of <c>v0</c> (Rekenen.V0Correctie, impliciete beschrijving).</summary>
    public required string Rekenwijze { get; init; }

    public required int BeschrijvingVersie { get; init; }
    public required string BeschrijvingHash { get; init; }
    public int? RegistratieVersie { get; init; }
    public string? RegistratieHash { get; init; }
    public required string Bibliotheek { get; init; }
    public required string Combinator { get; init; }
    public required string EtaTabel { get; init; }
    public required bool Nacht { get; init; }

    /// <summary>Eerste kwartier onder een nieuwe beschrijvings- of registratieversie.</summary>
    public bool Wissel { get; init; }

    /// <summary>
    /// <c>true</c> als de verbintenisregel (ontwerp tijdstempels §6.3) voor dit kwartier gold. Afwezig (niet <c>false</c>)
    /// als hij niet gold, zodat kwartieren van vóór de eerste geslaagde stempel byte voor byte gelijk blijven.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Verbintenisregel { get; init; }

    public IReadOnlyList<RolUit> Rollen { get; init; } = [];
    public IReadOnlyDictionary<string, KlokUit> Klok { get; init; } = new Dictionary<string, KlokUit>();

    /// <summary>Apparaten waarop een voorlopig kwartier nog wacht.</summary>
    public IReadOnlyList<string> WachtOp { get; init; } = [];

    /// <summary>Null als er niet gerekend kon worden (geen registratie).</summary>
    public ResultaatUit? Resultaat { get; init; }

    /// <summary>JSON van de lees-API: snake_case.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
    };
}

/// <summary>Totalen over een reeks gecombineerde kwartieren.</summary>
public sealed record TotaalUit(
    decimal Correctie,
    decimal Nacht,
    decimal Dag,
    decimal Netlading,
    decimal NaarNet,
    int Kwartieren,
    int Geldig,
    int Ongeldig,
    int Voorlopig,
    int Definitief)
{
    public static TotaalUit Van(IEnumerable<KwartierUit> kwartieren)
    {
        decimal corr = 0, nacht = 0, dag = 0, nl = 0, nn = 0;
        int n = 0, geldig = 0, ongeldig = 0, voorlopig = 0, definitief = 0;
        foreach (var k in kwartieren)
        {
            n++;
            if (k.Status == "voorlopig") voorlopig++;
            else definitief++;
            if (!k.Geldig || k.Resultaat is not { } r)
            {
                ongeldig++;
                continue;
            }

            geldig++;
            corr += r.Correctie;
            if (k.Nacht) nacht += r.Correctie;
            else dag += r.Correctie;
            nl += r.Netlading;
            nn += r.NaarNet;
        }

        return new TotaalUit(Getallen.Normaal(corr), Getallen.Normaal(nacht), Getallen.Normaal(dag), Getallen.Normaal(nl),
            Getallen.Normaal(nn), n, geldig, ongeldig, voorlopig, definitief);
    }
}
