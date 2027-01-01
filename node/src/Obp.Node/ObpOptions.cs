using Obp.Node.Storage;

namespace Obp.Node;

public sealed record ObpOptions(string DataDir, bool Https, int Port)
{
    public static ObpOptions From(IConfiguration cfg) => new(
        Path.GetFullPath(cfg["Obp:DataDir"] ?? "data"),
        !string.Equals(cfg["Obp:Https"], "false", StringComparison.OrdinalIgnoreCase),
        int.TryParse(cfg["Obp:Port"], out var p) ? p : 8443);
}

public static class Cli
{
    public static int Run(string[] args)
    {
        // Configuratie-argumenten zijn de vorm --Sectie:Sleutel=waarde; andere vlaggen (--json, --van=…) horen bij de opdracht.
        var configArgs = args.Where(IsConfigArgument).ToArray();
        var cfg = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(configArgs).Build();
        var opt = ObpOptions.From(cfg);
        if (args is ["stempels", .. var stempelArgs])
        {
            return StempelCli.Run(stempelArgs.Where(a => !configArgs.Contains(a)).ToArray(), configArgs);
        }

        if (args is ["token", "nieuw", var device, ..])
        {
            if (device != TokenStore.AdminDevice && !Obp.Core.Records.V1.RecordCodecV1.IsValidDeviceId(device))
            {
                Console.Error.WriteLine($"Ongeldig device_id '{device}': verwacht 'obp-' plus 12 hex-tekens in kleine letters " +
                                        "(het wifi-MAC-adres van het meetkastje), bijvoorbeeld obp-0123456789ab, de v1-vorm soort:id " +
                                        "(bijvoorbeeld esp32:0123456789ab), of 'beheer'.");
                return 2;
            }

            var token = new TokenStore(opt.DataDir).Create(device);
            Console.WriteLine($"Token voor {device} (wordt maar één keer getoond):");
            Console.WriteLine(token);
            return 0;
        }

        if (args is ["token", "lezer", var name, ..])
        {
            var token = new TokenStore(opt.DataDir).Create(name, Role.Lezer);
            Console.WriteLine($"Lezer-token voor {name}, alleen lezen: GET /v1/devices*, /v1/beschrijvingen, /v1/installaties*, /v1/tijd (wordt maar één keer getoond):");
            Console.WriteLine(token);
            return 0;
        }

        if (args is ["installatie", .. var rest])
        {
            return Installatie(opt, rest.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray(), configArgs);
        }

        if (args is ["pin", ..])
        {
            using var cert = NodeCertificate.LoadOrCreate(opt.DataDir);
            Console.WriteLine(NodeCertificate.SpkiPin(cert));
            return 0;
        }

        Console.Error.WriteLine("Gebruik: obp-node token nieuw <device_id|beheer> | token lezer <naam> | pin | installatie … | stempels …  [--Obp:DataDir=<map>]");
        return 2;
    }

    /// <summary>
    /// Een configuratie-argument is <c>--Sectie:Sleutel=waarde</c>: een <c>:</c> in de sleutel vóór de <c>=</c> (review B12). Zo blijft
    /// <c>--van=2027-01-01T10:00:00Z</c> een vlag van de opdracht.
    /// </summary>
    public static bool IsConfigArgument(string a)
    {
        if (!a.StartsWith("--", StringComparison.Ordinal)) return false;
        var sleutel = a.IndexOf('=') is var i and >= 0 ? a[2..i] : a[2..];
        return sleutel.Contains(':');
    }

    private static readonly System.Text.Json.JsonSerializerOptions Uit = new(Obp.Node.Api.Endpoints.Json) { WriteIndented = true };

    /// <summary>
    /// <c>installatie nieuw &lt;id&gt;</c> | <c>koppel &lt;id&gt; &lt;device_id&gt;</c> | <c>beschrijving &lt;id&gt; &lt;bestand.json&gt;</c> |
    /// <c>registratie &lt;id&gt; &lt;bestand.json&gt;</c> | <c>toon [&lt;id&gt;]</c>. Schrijft rechtstreeks in de database van de datamap.
    /// </summary>
    private static int Installatie(ObpOptions opt, string[] a, string[] configArgs)
    {
        // Met stempels aan gelden de aanvaardingsregels van versies (ontwerp tijdstempels §7.3, §7.4), ook via de CLI.
        bool aan;
        try
        {
            aan = StempelCli.Configuratie(configArgs).Stempels.StaatAan;
        }
        catch (Obp.Node.Stempels.StempelConfigException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        var store = new RecordStore(opt.DataDir, TimeProvider.System) { StempelsAan = aan };
        var dienst = new InstallatieDienst(store);
        try
        {
            switch (a)
            {
                case ["nieuw", var id]:
                    store.NieuweInstallatie(id);
                    Console.WriteLine($"Installatie {id} aangemaakt.");
                    return 0;
                case ["koppel", var id, var dev]:
                    store.Koppel(id, dev);
                    Console.WriteLine($"{dev} gekoppeld aan {id}.");
                    return 0;
                case ["beschrijving" or "registratie", var id, var bestand]:
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(bestand));
                    var v = a[0] == "beschrijving" ? dienst.BeschrijvingUitJson(id, doc.RootElement) : dienst.RegistratieUitJson(id, doc.RootElement);
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(v, Uit));
                    return 0;
                }

                case ["toon"]:
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { installaties = dienst.Lijst() }, Uit));
                    return 0;
                case ["toon", var id]:
                    if (dienst.Detail(id) is not { } d)
                    {
                        Console.Error.WriteLine($"Installatie '{id}' bestaat niet.");
                        return 1;
                    }

                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(d, Uit));
                    return 0;
            }
        }
        catch (BeheerException e)
        {
            foreach (var f in e.Fouten) Console.Error.WriteLine(f);
            return 1;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        Console.Error.WriteLine("Gebruik: obp-node installatie nieuw <id> | koppel <id> <device_id> | beschrijving <id> <bestand.json> | " +
                                "registratie <id> <bestand.json> | toon [<id>]  [--Obp:DataDir=<map>]");
        return 2;
    }
}
