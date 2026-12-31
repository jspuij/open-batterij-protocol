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
            if (device != TokenStore.AdminDevice && !Obp.Core.Records.RecordCodec.IsValidDeviceId(device))
            {
                Console.Error.WriteLine($"Ongeldig device_id '{device}': verwacht 'obp-' plus 12 hex-tekens in kleine letters " +
                                        "(het wifi-MAC-adres van het meetkastje), bijvoorbeeld obp-0123456789ab, of 'beheer'.");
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
            Console.WriteLine($"Lezer-token voor {name}, alleen GET /v1/devices* (wordt maar één keer getoond):");
            Console.WriteLine(token);
            return 0;
        }

        if (args is ["pin", ..])
        {
            using var cert = NodeCertificate.LoadOrCreate(opt.DataDir);
            Console.WriteLine(NodeCertificate.SpkiPin(cert));
            return 0;
        }

        Console.Error.WriteLine("Gebruik: obp-node token nieuw <device_id|beheer> | token lezer <naam> | pin  [--Obp:DataDir=<map>]");
        return 2;
    }
}
