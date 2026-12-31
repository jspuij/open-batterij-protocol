using System.Text.Json;

namespace Obp.Core.Rekenen;

/// <summary>Koppeling van een accu of PV-veld.</summary>
public enum Koppeling
{
    Dc,
    Ac,
}

/// <summary>
/// Rendement van een accu: <see cref="Eta"/> op de bijschrijving (net → pot, AC in → AC uit) en <see cref="EtaD"/> op de
/// SoC-cap (opgeslagen energie → AC). <see cref="Bron"/> zegt waar het getal vandaan komt.
/// </summary>
public sealed record Rendement(decimal Eta, decimal EtaD, string Bron)
{
    /// <summary>DC-koppeling: η = η_d = 1 (omvormerverlies telt als huisdeel).</summary>
    public static readonly Rendement Dc = new(1m, 1m, "dc");
}

/// <summary>Eén regel van de η-tabel. Null = nog niet bekend (terugval).</summary>
public sealed record EtaRegel(string Merk, string Model, decimal? Eta, decimal? EtaD, string Bron, string Zekerheid);

/// <summary>
/// De η-tabel per merk/model (ontwerp v1 §8.3), ingebed uit <c>Rekenen/eta.json</c>. Versie staat in de tabel; elke
/// berekening noemt haar.
/// </summary>
public sealed class EtaTabel
{
    public string Versie { get; }

    public Rendement Terugval { get; }

    public IReadOnlyList<EtaRegel> Regels { get; }

    private EtaTabel(string versie, Rendement terugval, IReadOnlyList<EtaRegel> regels)
    {
        Versie = versie;
        Terugval = terugval;
        Regels = regels;
    }

    private static readonly Lazy<EtaTabel> Ingebed = new(() =>
    {
        using var s = typeof(EtaTabel).Assembly.GetManifestResourceStream("Obp.Core.Rekenen.eta.json")
                      ?? throw new InvalidOperationException("eta.json niet ingebed");
        using var r = new StreamReader(s);
        return Lees(r.ReadToEnd());
    });

    /// <summary>De tabel uit de repository.</summary>
    public static EtaTabel Standaard => Ingebed.Value;

    /// <summary>Leest een tabel in het formaat van <c>eta.json</c>.</summary>
    public static EtaTabel Lees(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tv = root.GetProperty("terugval");
        var terugval = new Rendement(Controleer(tv.GetProperty("eta").GetDecimal()), Controleer(tv.GetProperty("eta_d").GetDecimal()),
            "terugval");
        var regels = root.GetProperty("merken").EnumerateArray().Select(e => new EtaRegel(
            e.GetProperty("merk").GetString()!.ToLowerInvariant(),
            e.GetProperty("model").GetString()!.ToLowerInvariant(),
            Waarde(e.GetProperty("eta")),
            Waarde(e.GetProperty("eta_d")),
            e.GetProperty("bron").GetString() ?? "",
            e.GetProperty("zekerheid").GetString() ?? "")).ToList();
        return new EtaTabel(root.GetProperty("versie").GetString()!, terugval, regels);

        static decimal? Waarde(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : Controleer(e.GetDecimal());
    }

    private static decimal Controleer(decimal x) =>
        x is > 0m and <= 1m ? x : throw new FormatException($"rendement {x} buiten (0, 1]");

    /// <summary>
    /// Rendement voor een accu. DC: altijd 1/1. AC: regel (merk, model), anders (merk, *), anders de terugval; een
    /// ontbrekend getal in een regel valt apart terug. Een V14-meting (<paramref name="gemetenEta"/>) verlaagt η,
    /// nooit omhoog.
    /// </summary>
    public Rendement Voor(Koppeling koppeling, string? merk, string? model, decimal? gemetenEta = null)
    {
        if (koppeling == Koppeling.Dc)
        {
            return Rendement.Dc;
        }

        var m = (merk ?? "").ToLowerInvariant();
        var mo = (model ?? "").ToLowerInvariant();
        var regel = Regels.FirstOrDefault(r => r.Merk == m && r.Model == mo) ?? Regels.FirstOrDefault(r => r.Merk == m && r.Model == "*");
        var eta = regel?.Eta ?? Terugval.Eta;
        var etaD = regel?.EtaD ?? Terugval.EtaD;
        var bron = regel is null ? $"terugval ({Versie})" : $"{regel.Merk}/{regel.Model} ({Versie})";
        if (gemetenEta is { } g && g < eta)
        {
            eta = g;
            bron += ", V14";
        }

        return new Rendement(eta, etaD, bron);
    }

    /// <summary>
    /// V14: gemeten rendement van een AC-accu over een periode (ontwerp v1 §8.3), naar beneden afgerond op 0,001.
    /// <code>
    /// ΔE      = ΔSoC × capaciteit (SoC in procentpunt); conservatief: een stijging telt voor (ΔSoC − res_soc) × η_d,
    ///           een daling voor (|ΔSoC| + res_soc) zonder η_d
    /// gemeten = (ΣD + ΔE) / ΣC
    /// </code>
    /// Null als ΣC = 0.
    /// </summary>
    public static decimal? V14(decimal somOntladenWh, decimal somGeladenWh, decimal deltaSocPct, decimal resSocPct,
        decimal capaciteitWh, decimal etaD)
    {
        if (somGeladenWh <= 0)
        {
            return null;
        }

        var dE = deltaSocPct >= 0
            ? Math.Max(0m, deltaSocPct - resSocPct) / 100m * capaciteitWh * etaD
            : -(-deltaSocPct + resSocPct) / 100m * capaciteitWh;
        var g = Math.Max(0m, (somOntladenWh + dE) / somGeladenWh);
        return Math.Floor(g * 1000m) / 1000m;
    }
}
