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
        var cfg = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToArray()).Build();
        var opt = ObpOptions.From(cfg);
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
            return Installatie(opt, rest.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray());
        }

        if (args is ["pin", ..])
        {
            using var cert = NodeCertificate.LoadOrCreate(opt.DataDir);
            Console.WriteLine(NodeCertificate.SpkiPin(cert));
            return 0;
        }

        Console.Error.WriteLine("Gebruik: obp-node token nieuw <device_id|beheer> | token lezer <naam> | pin | installatie …  [--Obp:DataDir=<map>]");
        return 2;
    }

    private static readonly System.Text.Json.JsonSerializerOptions Uit = new(Obp.Node.Api.Endpoints.Json) { WriteIndented = true };

    /// <summary>
    /// <c>installatie nieuw &lt;id&gt;</c> | <c>koppel &lt;id&gt; &lt;device_id&gt;</c> | <c>beschrijving &lt;id&gt; &lt;bestand.json&gt;</c> |
    /// <c>registratie &lt;id&gt; &lt;bestand.json&gt;</c> | <c>toon [&lt;id&gt;]</c>. Schrijft rechtstreeks in de database van de datamap.
    /// </summary>
    private static int Installatie(ObpOptions opt, string[] a)
    {
        var store = new RecordStore(opt.DataDir, TimeProvider.System);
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
