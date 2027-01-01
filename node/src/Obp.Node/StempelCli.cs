using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Obp.Core.Stempels;
using Obp.Node.Stempels;
using Obp.Node.Storage;

namespace Obp.Node;

/// <summary>
/// <c>obp-node stempels status | aan | uit | controleer | bewijs &lt;device_id&gt; &lt;epoch&gt; &lt;seq&gt; [--json] | verifieer &lt;bestand&gt;… |
/// export --van=&lt;t&gt; --tot=&lt;t&gt; &lt;map&gt;</c> (ontwerp tijdstempels §9.2). Leest de database van de datamap rechtstreeks.
/// </summary>
public static class StempelCli
{
    private static readonly JsonSerializerOptions Uit = new(Api.Endpoints.Json) { WriteIndented = true };

    public const string Gebruik = "Gebruik: obp-node stempels status | aan | uit | controleer | bewijs <device_id> <epoch> <seq> [--json] | verifieer <bestand>… [--crl=<bestand>]… | " +
                                  "export --van=<tijd> --tot=<tijd> <map>  [--Obp:DataDir=<map>]";

    /// <summary>De configuratie zoals de dienst die leest: appsettings, omgeving, opdrachtregel, en als laatste de keuze in de datamap.</summary>
    public static (ObpOptions Opt, StempelOpties Stempels) Configuratie(string[] configArgs)
    {
        var basis = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
            .AddEnvironmentVariables()
            .AddCommandLine(configArgs);
        var opt = ObpOptions.From(basis.Build());
        basis.AddJsonFile(Path.Combine(opt.DataDir, StempelOpties.KeuzeBestand), optional: true, reloadOnChange: false);
        return (opt, StempelOpties.Laad(basis.Build(), AppContext.BaseDirectory));
    }

    public static int Run(string[] a, string[] configArgs)
    {
        try
        {
            var (opt, opties) = Configuratie(configArgs);
            var vlaggen = a.Where(x => x.StartsWith("--", StringComparison.Ordinal)).ToList();
            var rest = a.Where(x => !x.StartsWith("--", StringComparison.Ordinal)).ToArray();
            switch (rest)
            {
                case ["status"]:
                {
                    var store = new RecordStore(opt.DataDir, TimeProvider.System) { StempelsAan = opties.StaatAan };
                    var nuMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var fout = opties.StaatAan ? StempelStatusBerekening.KlokPauze(store, opties, nuMs, 0)?.Reden : null;
                    var st = StempelStatusBerekening.Bereken(store, opties, opties.Waarschuwingen, nuMs, fout);
                    if (st.Melding is { } m) Console.Error.WriteLine(m);
                    Console.WriteLine(JsonSerializer.Serialize(st, Uit));
                    return 0;
                }

                case ["aan" or "uit"]:
                    StempelOpties.SchrijfKeuze(opt.DataDir, rest[0] == "aan");
                    Console.WriteLine(rest[0] == "aan"
                        ? $"Tijdstempels aan (vastgelegd in {Path.Combine(opt.DataDir, StempelOpties.KeuzeBestand)}). Herstart de dienst om het te laten ingaan."
                        : "Tijdstempels uit: na een herstart gaan er geen verzoeken meer naar diensten. Kwartieren na de eerste geslaagde stempel " +
                          "blijven de verbintenisregel volgen en worden dan onverbonden.");
                    return 0;

                case ["bewijs", var dev, var epoch, var seq]:
                {
                    if (!uint.TryParse(epoch, out var e) || !ulong.TryParse(seq, out var s))
                    {
                        Console.Error.WriteLine("epoch en seq moeten gehele getallen zijn");
                        return 2;
                    }

                    var store = new RecordStore(opt.DataDir, TimeProvider.System);
                    if (store.RecordBewijs(dev, e, s) is not { } b)
                    {
                        Console.Error.WriteLine("Geen bewijs: het record bestaat niet of is nog door geen stempel met een geldig token gedekt.");
                        return 1;
                    }

                    if (vlaggen.Contains("--json"))
                    {
                        Console.WriteLine(b.NaarJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    }
                    else
                    {
                        using var stdout = Console.OpenStandardOutput();
                        stdout.Write(b.Encode());
                    }

                    return 0;
                }

                case ["verifieer", .. var bestanden] when bestanden.Length > 0:
                {
                    var bewijzen = bestanden.Select(f => Bewijs.Lees(File.ReadAllBytes(f))).ToList();
                    var vertrouwen = opties.Diensten.Where(d => d.Rol == DienstRol.Primair).ToDictionary(d => d.Naam, d => d.Vertrouwen);
                    // Eigen CRL's van de controleur (review A2): --crl=<bestand>, DER of PEM, mag vaker.
                    var crls = vlaggen.Where(v => v.StartsWith("--crl=", StringComparison.Ordinal)).Select(v => CrlBytes(File.ReadAllBytes(v[6..]))).ToList();
                    var u = StempelVerifier.Verifieer(bewijzen, vertrouwen, new VerifierOpties(ExtraCrls: crls));
                    Console.WriteLine(JsonSerializer.Serialize(new { vertrouwd = vertrouwen.Keys.Order(StringComparer.Ordinal), uitkomst = u }, Uit));
                    return u.Geldig ? 0 : 1;
                }

                case ["controleer"]:
                {
                    // Review A4: de opgeslagen stempels en tokens opnieuw door de controle, tegen de configuratie van nu.
                    var store = new RecordStore(opt.DataDir, TimeProvider.System);
                    var u = store.Controleer(naam => opties.Diensten.FirstOrDefault(d => d.Naam == naam)?.Vertrouwen);
                    foreach (var m in u.Meldingen) Console.Error.WriteLine(m);
                    foreach (var f in u.Fouten) Console.WriteLine($"FOUT {f}");
                    Console.WriteLine($"{u.Stempels} stempels, {u.Tokens} tokens gecontroleerd; {u.Fouten.Count} fouten, {u.Meldingen.Count} niet gecontroleerd.");
                    return u.Fouten.Count == 0 ? 0 : 1;
                }

                case ["export", var map]:
                {
                    var van = Tijd(vlaggen, "--van");
                    var tot = Tijd(vlaggen, "--tot");
                    if (van is null || tot is null || tot <= van)
                    {
                        Console.Error.WriteLine("export vraagt --van=<tijd> en --tot=<tijd> (Unix-seconden of ISO 8601), met van < tot");
                        return 2;
                    }

                    var n = Export(new RecordStore(opt.DataDir, TimeProvider.System), van.Value, tot.Value, map);
                    Console.WriteLine($"{n} stempels geëxporteerd naar {map}.");
                    return 0;
                }
            }
        }
        catch (Exception e) when (e is StempelConfigException or StempelFormaatException or IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        Console.Error.WriteLine(Gebruik);
        return 2;
    }

    private static long? Tijd(IEnumerable<string> vlaggen, string naam)
    {
        var w = vlaggen.FirstOrDefault(v => v.StartsWith(naam + "=", StringComparison.Ordinal))?[(naam.Length + 1)..];
        if (w is null) return null;
        if (long.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var s)) return s;
        return DateTimeOffset.TryParse(w, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToUnixTimeSeconds() : null;
    }

    private static byte[] CrlBytes(byte[] b) =>
        b.Length > 0 && b[0] == 0x30 ? b : PemEncoding.TryFind(Encoding.ASCII.GetString(b), out var f)
            ? Convert.FromBase64String(Encoding.ASCII.GetString(b)[f.Base64Data])
            : throw new IOException("CRL is geen DER of PEM");

    private static string Pem(string label, byte[] der) => new string(PemEncoding.Write(label, der)) + "\n";

    /// <summary>
    /// Tokens als <c>.tst</c> (token) en <c>.tsr</c> (opnieuw opgebouwd antwoord), certificaten en CRL's als PEM, de wortels
    /// in <c>stempels.txt</c>, en een leesmij met de openssl-opdrachten (§9.3). Geeft het aantal stempels.
    /// </summary>
    public static int Export(RecordStore store, long van, long tot, string map)
    {
        Directory.CreateDirectory(map);
        var stempels = store.Stempels(van, tot);
        var regels = new StringBuilder();
        var certs = new Dictionary<string, byte[]>();
        foreach (var s in stempels)
        {
            foreach (var t in store.Tokens(s.Volgnummer).Where(t => t.Geldig))
            {
                var naam = $"{s.Volgnummer}-{t.Dienst}";
                File.WriteAllBytes(Path.Combine(map, naam + ".tst"), t.Token);
                File.WriteAllBytes(Path.Combine(map, naam + ".tsr"), TokenControle.Antwoord(t.Token));
                var ketting = new StringBuilder();
                foreach (var der in store.TokenCertificaten(t.Id))
                {
                    var hash = Convert.ToHexStringLower(SHA256.HashData(der));
                    certs[hash] = der;
                    ketting.Append(Pem("CERTIFICATE", der));
                }

                File.WriteAllText(Path.Combine(map, naam + "-ketting.pem"), ketting.ToString());
                regels.AppendLine(CultureInfo.InvariantCulture,
                    $"{s.Volgnummer}\t{s.Kwartier}\t{Convert.ToHexStringLower(s.Wortel)}\t{t.Dienst}\t{t.GenTime}\t{naam}.tst");
            }
        }

        foreach (var (hash, der) in certs)
        {
            File.WriteAllText(Path.Combine(map, $"cert-{hash[..16]}.pem"), Pem("CERTIFICATE", der));
            var i = 0;
            foreach (var crl in store.Crls(Convert.FromHexString(hash)).Take(1))
            {
                File.WriteAllText(Path.Combine(map, $"crl-{hash[..16]}-{i++}.pem"), Pem("X509 CRL", crl));
            }
        }

        foreach (var naam in StempelOpties.Ingebouwd.Keys)
        {
            File.WriteAllText(Path.Combine(map, $"anker-{naam}.pem"), Pem("CERTIFICATE", StempelOpties.IngebouwdAnker(naam).RawData));
        }

        File.WriteAllText(Path.Combine(map, "stempels.txt"), "# volgnummer\tkwartier\twortel\tdienst\tgen_time_ms\ttoken\n" + regels);
        File.WriteAllText(Path.Combine(map, "LEESMIJ.txt"), $"""
            Tijdstempels van een OBP-knooppunt, kwartieren {van} … {tot} (Unix-s).

            stempels.txt noemt per token de stempel, de wortel (de hash die getekend is) en het bestand.
            Per token: <volgnummer>-<dienst>.tst (token zonder certificaten), .tsr (antwoord), -ketting.pem (signer en tussen-CA's).
            anker-*.pem zijn de ingebouwde ankers; crl-*.pem de laatst opgehaalde CRL per certificaat.

            Controleren met OpenSSL 3 of nieuwer (de LibreSSL van macOS weigert sommige tokens):

              openssl ts -reply -token_in -in 1-freetsa.tst -text
              openssl ts -verify -token_in -in 1-freetsa.tst -digest <wortel-hex> \
                      -CAfile anker-freetsa.pem -untrusted 1-freetsa-ketting.pem

            Met -attime <genTime in Unix-s> voor de toestand op het tekenmoment, en -crl_check -CRLfile <crl.pem> voor intrekking.
            Dat de wortel een record dekt, laat het bewijs per record zien ('obp-node stempels bewijs').

            """);
        return stempels.Count;
    }
}
