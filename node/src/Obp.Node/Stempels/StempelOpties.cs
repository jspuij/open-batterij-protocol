using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Obp.Core.Stempels;

namespace Obp.Node.Stempels;

/// <summary>Rol van een tijdstempeldienst (ontwerp tijdstempels §4.1).</summary>
public enum DienstRol
{
    Primair,
    Extra,
    Reserve,

    /// <summary>De optionele gekwalificeerde daghaak (§4.4); nog niet gebouwd, wordt genegeerd.</summary>
    Dag,
}

/// <summary>Eén geconfigureerde dienst. De naam is de sleutel in <c>stempel_tokens</c> en in het kopblad.</summary>
/// <param name="TussenPins">SPKI-SHA-256 van de TSA-specifieke tussen-CA's (§10, review A1); leeg als het anker zelf TSA-specifiek is.</param>
public sealed record StempelDienstConfig(string Naam, string Url, X509Certificate2 Anker, TimeSpan MinTussentijd, DienstRol Rol,
    IReadOnlyList<string>? TussenPins = null)
{
    public string RolNaam => Rol.ToString().ToLowerInvariant();

    /// <summary>Anker en pins zoals <see cref="TokenControle"/> ze gebruikt.</summary>
    public TsaVertrouwen Vertrouwen => new(Anker, TussenPins ?? []);
}

/// <summary>
/// Een ingebouwd anker: bestand, SHA-256-vingerafdruk (DER), of het anker zelf TSA-specifiek is, en de standaardpins van
/// de TSA-specifieke tussen-CA's (meer dan één voor rotatie: één ervan moet in de keten zitten).
/// </summary>
public sealed record IngebouwdAnkerInfo(string Bestand, string Sha256, bool TsaSpecifiek, IReadOnlyList<string> Pins);

/// <summary>Fout in de configuratie van de stempels: de dienst start niet.</summary>
public sealed class StempelConfigException(string message) : Exception(message);

/// <summary>
/// Configuratie onder <c>Obp:Stempels</c> (§10). <see cref="Aan"/> is null als de optie ontbreekt (upgrade van een
/// bestaand knooppunt): dan staan stempels uit en meldt het knooppunt dat tot de beheerder kiest.
/// </summary>
public sealed record StempelOpties(
    bool? Aan,
    int VertragingS,
    int KlokMargeS,
    int TimeOutS,
    IReadOnlyList<StempelDienstConfig> Diensten,
    IReadOnlyList<string> Waarschuwingen)
{
    /// <summary>Bestand in de datamap waarin <c>stempels aan|uit</c> de keuze vastlegt (wint van de overige configuratie).</summary>
    public const string KeuzeBestand = "stempels.json";

    /// <summary>
    /// Generieke User-Agent voor alle verzoeken aan diensten: zonder productnaam of versie, voor iedereen dezelfde (§5.2).
    /// </summary>
    public const string UserAgent = "Mozilla/5.0";

    public bool StaatAan => Aan == true;

    /// <summary>De melding voor status, CLI en log als stempels uit staan.</summary>
    /// <summary>Een configuratiefout terwijl stempels niet aan stonden (review B10): het knooppunt draait door, stempels uit.</summary>
    public string? ConfigFout { get; init; }

    public string? Melding => ConfigFout is { } f ? $"Tijdstempels staan uit: configuratiefout ({f})." : Aan switch
    {
        null => "Tijdstempels staan uit: de keuze is nog niet gemaakt (upgrade). Zet ze aan met 'obp-node stempels aan' of " +
                "Obp:Stempels:Aan=true; uit met 'stempels uit'.",
        false => "Tijdstempels staan uit (gekozen door de beheerder).",
        _ => null,
    };

    /// <summary>
    /// Ingebouwde ankers van het standaardvoorstel met hun SHA-256-vingerafdruk (DER). Bij de bouw buiten de dienst om te
    /// controleren (FreeTSA: <c>cacert.pem</c> van de site én via een tweede kanaal).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IngebouwdAnkerInfo> Ingebouwd = new Dictionary<string, IngebouwdAnkerInfo>
    {
        // FreeTSA: de root is zelf TSA-specifiek (alleen de TSA van freetsa.org eronder).
        ["freetsa"] = new("freetsa-cacert.pem", "a6379e7cecc05faa3cbf076013d745e327bbbaa38c0b9af22469d4701d18aabc", true, []),
        // DigiCert Trusted Root G4 is algemeen: pin "DigiCert Trusted G4 TimeStamping RSA4096 SHA256 2025 CA1".
        ["digicert-g4"] = new("digicert-trusted-root-g4.pem", "552f7bdcf1a7af9e6ce672017f4f12abf77240c78e761ac203d1d9d20ac89988", false,
            ["6806f8c7f9c356a294a28796c4db6425d132ca877bf4fded0c2bb00e38807c28"]),
        // GlobalSign Root R6 is algemeen: pin "GlobalSign Timestamping Root R45" (kruisgetekend onder R6, alleen
        // timeStamping) en "GlobalSign Offline R45 Timestamping CA 2025".
        ["globalsign-r6"] = new("globalsign-root-r6.pem", "2cabeafe37d06ca22aba7391c0033d25982952c453647349763a3ab5ad6ccf69", false,
            ["16b0d55042a7d9ceb2f1204aa64c65b3a9046e9ecf1bef5421f3d2be1bc5ffac", "e1bd80627d2bb6cc7d475f00356463890e0b0879bbbcfd74c83ef767e3027f11"]),
        // USERTrust RSA (Sectigo) is algemeen en de tussen-CA is niet geverifieerd: zonder geconfigureerde TussenPins niet bruikbaar.
        ["usertrust-rsa"] = new("usertrust-rsa.pem", "e793c9b02fd8aa13e21c31228accb08119643b749c898964b1746d46c3d4cbd2", false, []),
    };

    /// <summary>Het standaardvoorstel (§4.1); ook in <c>appsettings.json</c>.</summary>
    public static readonly IReadOnlyList<(string Naam, string Url, string Anker, int MinS, DienstRol Rol)> Voorstel =
    [
        ("freetsa", "https://freetsa.org/tsr", "freetsa", 1, DienstRol.Primair),
        ("digicert", "http://timestamp.digicert.com", "digicert-g4", 15, DienstRol.Primair),
        ("globalsign", "http://timestamp.globalsign.com/tsa/r6advanced1", "globalsign-r6", 15, DienstRol.Extra),
        ("sectigo", "http://timestamp.sectigo.com", "usertrust-rsa", 15, DienstRol.Reserve),
    ];

    /// <summary>Een ingebouwd anker, gecontroleerd tegen zijn vingerafdruk in de code.</summary>
    public static X509Certificate2 IngebouwdAnker(string naam)
    {
        if (!Ingebouwd.TryGetValue(naam, out var a)) throw new StempelConfigException($"onbekend ingebouwd anker '{naam}'");
        using var s = typeof(StempelOpties).Assembly.GetManifestResourceStream($"Obp.Node.Stempels.Ankers.{a.Bestand}")
                      ?? throw new StempelConfigException($"ingebouwd anker '{naam}' ontbreekt");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var cert = TokenControle.LaadCertificaat(ms.ToArray());
        if (Convert.ToHexStringLower(SHA256.HashData(cert.RawData)) != a.Sha256) throw new StempelConfigException($"ingebouwd anker '{naam}' heeft een andere vingerafdruk");
        return cert;
    }

    public static StempelOpties From(IConfiguration cfg, string? basisMap = null)
    {
        var s = cfg.GetSection("Obp:Stempels");
        bool? aan = s["Aan"] is { } a ? bool.TryParse(a, out var b) ? b : throw new StempelConfigException($"Obp:Stempels:Aan '{a}' is geen true/false") : null;
        var vertraging = Getal(s, "Vertraging", 120);
        if (vertraging is < 120 or > 600) throw new StempelConfigException("Obp:Stempels:Vertraging moet tussen 120 en 600 s liggen");
        var marge = Getal(s, "KlokMarge", 300);
        if (marge < 1) throw new StempelConfigException("Obp:Stempels:KlokMarge moet positief zijn");
        var timeout = Getal(s, "TimeOut", 30);
        if (timeout is < 1 or > 300) throw new StempelConfigException("Obp:Stempels:TimeOut moet tussen 1 en 300 s liggen");

        var diensten = new List<StempelDienstConfig>();
        var waarschuwingen = new List<string>();
        var secties = s.GetSection("Diensten").GetChildren().ToList();
        if (secties.Count == 0)
        {
            foreach (var v in Voorstel)
            {
                Voeg(diensten, waarschuwingen, v.Naam, v.Url, IngebouwdAnker(v.Anker), Ingebouwd[v.Anker], [], false, TimeSpan.FromSeconds(v.MinS), v.Rol);
            }
        }
        else
        {
            foreach (var d in secties)
            {
                var naam = d["Naam"] ?? throw new StempelConfigException("dienst zonder Naam");
                if (!System.Text.RegularExpressions.Regex.IsMatch(naam, "^[a-z0-9][a-z0-9._-]{0,31}$"))
                {
                    throw new StempelConfigException($"dienstnaam '{naam}': verwacht ^[a-z0-9][a-z0-9._-]{{0,31}}$");
                }

                if (diensten.Any(x => x.Naam == naam) || waarschuwingen.Any(w => w.StartsWith($"dienst '{naam}':", StringComparison.Ordinal)))
                {
                    throw new StempelConfigException($"dienst '{naam}' staat twee keer in de lijst");
                }

                var url = d["Url"] ?? throw new StempelConfigException($"dienst '{naam}' zonder Url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    throw new StempelConfigException($"dienst '{naam}': Url moet http(s) zijn");
                }

                var rol = (d["Rol"] ?? "primair").ToLowerInvariant() switch
                {
                    "primair" => DienstRol.Primair,
                    "extra" => DienstRol.Extra,
                    "reserve" => DienstRol.Reserve,
                    "dag" => DienstRol.Dag,
                    var r => throw new StempelConfigException($"dienst '{naam}': onbekende rol '{r}'"),
                };
                var ankerNaam = d["Anker"] ?? throw new StempelConfigException($"dienst '{naam}' zonder Anker");
                X509Certificate2 anker;
                IngebouwdAnkerInfo? info = null;
                if (Ingebouwd.TryGetValue(ankerNaam, out info))
                {
                    anker = IngebouwdAnker(ankerNaam);
                }
                else
                {
                    var pad = Path.IsPathRooted(ankerNaam) || basisMap is null ? ankerNaam : Path.Combine(basisMap, ankerNaam);
                    var verwacht = d["AnkerSha256"]?.ToLowerInvariant() ?? throw new StempelConfigException($"dienst '{naam}': een anker uit een bestand vraagt AnkerSha256");
                    try
                    {
                        anker = TokenControle.LaadCertificaat(File.ReadAllBytes(pad));
                    }
                    catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
                    {
                        throw new StempelConfigException($"dienst '{naam}': anker '{pad}' niet te lezen: {e.Message}");
                    }

                    if (Convert.ToHexStringLower(SHA256.HashData(anker.RawData)) != verwacht)
                    {
                        throw new StempelConfigException($"dienst '{naam}': anker '{pad}' heeft niet de opgegeven AnkerSha256");
                    }
                }

                var pins = d.GetSection("TussenPins").GetChildren().Select(c => (c.Value ?? "").ToLowerInvariant()).ToList();
                foreach (var pin in pins)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(pin, "^[0-9a-f]{64}$"))
                    {
                        throw new StempelConfigException($"dienst '{naam}': TussenPins verwacht SPKI-SHA-256 als 64 hex-tekens, niet '{pin}'");
                    }
                }

                var tsaSpecifiek = d["AnkerTsaSpecifiek"] is { } t && (bool.TryParse(t, out var ts) ? ts : throw new StempelConfigException($"dienst '{naam}': AnkerTsaSpecifiek is geen true/false"));
                var min = TimeSpan.FromSeconds(Getal(d, "MinTussentijd", 15));
                if (rol == DienstRol.Dag)
                {
                    waarschuwingen.Add($"dienst '{naam}': de rol 'dag' (daghaak) is nog niet gebouwd en wordt genegeerd");
                    continue;
                }

                Voeg(diensten, waarschuwingen, naam, url, anker, info, pins, tsaSpecifiek, min, rol);
            }
        }

        if (!diensten.Any(d => d.Rol == DienstRol.Primair))
        {
            throw new StempelConfigException("er is geen bruikbare primaire dienst" + (waarschuwingen.Count > 0 ? $" ({string.Join("; ", waarschuwingen)})" : ""));
        }

        return new StempelOpties(aan, vertraging, marge, timeout, diensten, waarschuwingen);
    }

    /// <summary>
    /// Voegt een dienst toe als zijn vertrouwen specifiek genoeg is (review A1): tussen-CA-pins (uit de configuratie, anders die van
    /// het ingebouwde anker), of een anker dat zelf TSA-specifiek is. Anders een waarschuwing en niet gebruikt.
    /// </summary>
    private static void Voeg(List<StempelDienstConfig> diensten, List<string> waarschuwingen, string naam, string url, X509Certificate2 anker,
        IngebouwdAnkerInfo? info, IReadOnlyList<string> pins, bool tsaSpecifiek, TimeSpan min, DienstRol rol)
    {
        var p = pins.Count > 0 ? pins : info?.Pins ?? [];
        if (p.Count == 0 && !tsaSpecifiek && info?.TsaSpecifiek != true)
        {
            waarschuwingen.Add($"dienst '{naam}': geen pin van een TSA-specifieke tussen-CA (TussenPins) en het anker is een algemene root; " +
                               "niet gebruikt tot de beheerder een pin configureert");
            return;
        }

        diensten.Add(new StempelDienstConfig(naam, url, anker, min, rol, p));
    }

    /// <summary>
    /// Als <see cref="From"/>, maar een configuratiefout houdt het knooppunt alleen tegen als stempels aan staan (review B10):
    /// anders gaat het door met stempels uit en een melding in status en log.
    /// </summary>
    public static StempelOpties Laad(IConfiguration cfg, string? basisMap = null)
    {
        try
        {
            return From(cfg, basisMap);
        }
        catch (StempelConfigException e)
        {
            var a = cfg["Obp:Stempels:Aan"];
            bool? aan = a is null ? null : bool.TryParse(a, out var b) ? b : null;
            if (aan == true) throw;
            return new StempelOpties(aan, 120, 300, 30, [], [$"configuratiefout: {e.Message}"]) { ConfigFout = e.Message };
        }
    }

    private static int Getal(IConfiguration s, string naam, int standaard) =>
        s[naam] is { } v ? int.TryParse(v, out var n) ? n : throw new StempelConfigException($"Obp:Stempels:{naam} '{v}' is geen geheel getal") : standaard;

    /// <summary>Primaire diensten, gesorteerd op naam (zoals in het kopblad).</summary>
    public IReadOnlyList<string> Primair => Diensten.Where(d => d.Rol == DienstRol.Primair).Select(d => d.Naam).Order(StringComparer.Ordinal).ToList();

    /// <summary>Schrijft de keuze aan/uit in de datamap (voor <c>stempels aan|uit</c>).</summary>
    public static void SchrijfKeuze(string dataDir, bool aan)
    {
        Directory.CreateDirectory(dataDir);
        var pad = Path.Combine(dataDir, KeuzeBestand);
        var tmp = pad + ".tmp";
        File.WriteAllText(tmp, $$"""{ "Obp": { "Stempels": { "Aan": {{(aan ? "true" : "false")}} } } }""" + "\n");
        File.Move(tmp, pad, overwrite: true);
    }
}
