using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Installaties;
using Obp.Core.Rekenen;

namespace Obp.Core.Tests;

/// <summary>
/// Installatiebeschrijving en registratie als deterministische CBOR (ontwerp v1 §6, fase K2), plus de testvectoren in
/// testvectors/v1/installatie.json (met OBP_WRITE_VECTORS=1 opnieuw geschreven).
/// </summary>
public class InstallatieDocumentTests
{
    private const string P1 = "esp32:0123456789ab";
    private const string Inv = "esp32:0000000000bb";

    private const string BeschrijvingJson = """
        {
          "geldig_vanaf": 1798761600,
          "ean": "870000000000000001",
          "meter_id": "E0000000000000001",
          "apparaten": ["esp32:0123456789ab", "esp32:0000000000bb"],
          "p1_apparaat": "esp32:0123456789ab",
          "net": {
            "afname": { "apparaat": "esp32:0123456789ab", "kanaal": 1 },
            "teruglevering": { "apparaat": "esp32:0123456789ab", "kanaal": 2 }
          },
          "accus": [
            { "instantie": 0, "koppeling": "dc",
              "laden": { "apparaat": "esp32:0000000000bb", "kanaal": 1 },
              "ontladen": { "apparaat": "esp32:0000000000bb", "kanaal": 2 },
              "soc": { "apparaat": "esp32:0000000000bb", "kanaal": 3 } }
          ],
          "pv": [
            { "instantie": 1, "koppeling": "ac", "kanaal": null },
            { "instantie": 0, "koppeling": "dc", "kanaal": { "apparaat": "esp32:0000000000bb", "kanaal": 4 } }
          ],
          "hulp": [
            { "apparaat": "esp32:0000000000bb", "kanaal": 9, "rol": "omvormer-ac-uit" }
          ]
        }
        """;

    private const string RegistratieJson = """
        {
          "geldig_vanaf": 1798761600,
          "meter_id": "E0000000000000001",
          "aansluitwaarde_w": 17250,
          "klok_max_ms": 2000,
          "accus": [
            { "koppeling": "dc", "capaciteit_wh": 10000, "reserve_pct": 10, "res_soc_pct": 1,
              "p_ontlaad_w": 5000, "p_laad_w": 5000, "merk": "growatt", "model": "sph" }
          ],
          "pv": [
            { "koppeling": "dc", "nominaal_w": 4000 },
            { "koppeling": "ac", "nominaal_w": 2500.5 }
          ]
        }
        """;

    private static InstallatieBeschrijving Beschrijving() => BeschrijvingCodec.FromJson(JsonDocument.Parse(BeschrijvingJson).RootElement).Beschrijving;

    private static RegistratieBlok Registratie() => RegistratieCodec.FromJson(JsonDocument.Parse(RegistratieJson).RootElement).Registratie;

    [Fact]
    public void Beschrijving_uit_json_wordt_deterministische_cbor()
    {
        var (b, vanaf) = BeschrijvingCodec.FromJson(JsonDocument.Parse(BeschrijvingJson).RootElement);
        Assert.Equal(1798761600, vanaf);
        var bytes = BeschrijvingCodec.Encode(b);

        // Volgorde in de invoer doet er niet toe: apparaten, accu's, PV en hulp worden gesorteerd.
        var omgekeerd = b with
        {
            Apparaten = b.Apparaten.Reverse().ToList(),
            Pv = b.Pv.Reverse().ToList(),
        };
        Assert.Equal(bytes, BeschrijvingCodec.Encode(omgekeerd));
        Assert.Equal(bytes, BeschrijvingCodec.Encode(BeschrijvingCodec.Decode(bytes)));

        // JSON → CBOR → JSON → CBOR geeft dezelfde bytes.
        var terug = JsonDocument.Parse(JsonSerializer.Serialize(BeschrijvingCodec.ToJson(b))).RootElement;
        Assert.Equal(bytes, BeschrijvingCodec.Encode(BeschrijvingCodec.FromJson(terug).Beschrijving));

        // geldig_vanaf staat niet in de CBOR.
        Assert.DoesNotContain("geldig", CborDiag.Format(CborTree.Read(bytes)), StringComparison.Ordinal);
        Assert.Empty(BeschrijvingCodec.Controleer(b, [P1, Inv]));
    }

    [Fact]
    public void Niet_canonieke_of_onbekende_cbor_wordt_geweigerd()
    {
        var root = (CMap)BeschrijvingCodec.ToNode(Beschrijving());
        // Apparaten in omgekeerde volgorde: zelfde inhoud, maar niet de canonieke vorm.
        var omgekeerd = new CMap(root.Entries.Select(e => ((CUInt)e.Key).Value == BeschrijvingCodec.K.Apparaten
            ? new KeyValuePair<CborNode, CborNode>(e.Key, new CArray(((CArray)e.Value).Items.Reverse().ToList()))
            : e).ToList());
        Assert.Contains("canoniek", Assert.Throws<DocumentException>(() => BeschrijvingCodec.Decode(CborTree.Write(omgekeerd))).Message);

        var extra = new CMap(root.Entries.Append(new KeyValuePair<CborNode, CborNode>(new CUInt(99), new CUInt(1))).ToList());
        Assert.Throws<DocumentException>(() => BeschrijvingCodec.Decode(CborTree.Write(extra)));

        var versie2 = new CMap(root.Entries.Select(e => ((CUInt)e.Key).Value == 0 ? new KeyValuePair<CborNode, CborNode>(e.Key, new CUInt(2)) : e).ToList());
        Assert.Contains("onbekend", Assert.Throws<DocumentException>(() => BeschrijvingCodec.Decode(CborTree.Write(versie2))).Message);
    }

    [Fact]
    public void Json_met_onbekende_of_foute_velden_wordt_geweigerd()
    {
        DocumentException Fout(string json) =>
            Assert.Throws<DocumentException>(() => BeschrijvingCodec.FromJson(JsonDocument.Parse(json).RootElement));

        Assert.Contains("onbekend", Fout(BeschrijvingJson.Replace("\"ean\"", "\"eann\"")).Message);
        Fout(BeschrijvingJson.Replace("\"koppeling\": \"dc\"", "\"koppeling\": \"hybride\""));
        Fout(BeschrijvingJson.Replace("\"kanaal\": 4", "\"kanaal\": -4"));
        Assert.Throws<DocumentException>(() =>
            RegistratieCodec.FromJson(JsonDocument.Parse(RegistratieJson.Replace("\"merk\"", "\"merkk\"")).RootElement));
    }

    [Fact]
    public void Structuurregels_van_de_beschrijving()
    {
        var b = Beschrijving();
        Assert.Contains(BeschrijvingCodec.Controleer(b, [P1]), f => f.Contains(Inv, StringComparison.Ordinal));
        var dubbel = b with { Pv = [.. b.Pv, new PvRol(0, Koppeling.Ac, null)] };
        Assert.NotEmpty(BeschrijvingCodec.Controleer(dubbel, [P1, Inv]));
        var socElders = b with { Accus = [b.Accus[0] with { Soc = new(P1, 3) }] };
        Assert.Contains(BeschrijvingCodec.Controleer(socElders, [P1, Inv]), f => f.Contains("één batterij", StringComparison.Ordinal));
    }

    [Fact]
    public void Registratie_met_breuken_rondt_niet_af()
    {
        var r = Registratie();
        Assert.Equal(2500.5m, r.Pv[1].NominaalW);
        var bytes = RegistratieCodec.Encode(r);
        // 2500,5 staat als [5001, 2] in de CBOR: geen floats.
        Assert.Contains("[5001, 2]", CborDiag.Format(CborTree.Read(bytes)), StringComparison.Ordinal);
        Assert.Equal(bytes, RegistratieCodec.Encode(RegistratieCodec.Decode(bytes)));
        var terug = RegistratieCodec.Decode(bytes);
        Assert.Equal(r.Accus, terug.Accus);
        Assert.Equal(r.Pv, terug.Pv);
        Assert.Equal((r.MeterId, r.AansluitwaardeW, r.KlokMaxMs), (terug.MeterId, terug.AansluitwaardeW, terug.KlokMaxMs));
        Assert.Empty(RegistratieCodec.Controleer(r));
        Assert.NotEmpty(RegistratieCodec.Controleer(r with { Accus = [r.Accus[0] with { ReservePct = 120 }] }));

        var pot = r.VoorPot(EtaTabel.Standaard);
        Assert.Equal((2000m, 17250m), (pot.KlokMaxMs, pot.PNetMaxW!.Value));
    }

    [Fact]
    public void Impliciete_v0_beschrijving_heeft_een_vaste_hash()
    {
        // Vast: verandert deze hash, dan verandert de betekenis van alle v0-installaties. Alleen met een nieuwe versie.
        Assert.Equal("0", CborDiag.Format(((CMap)CborTree.Read(ImplicieteV0.Bytes)).Entries[0].Value));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(ImplicieteV0.Bytes)), Convert.ToHexStringLower(ImplicieteV0.Hash));
        Assert.Equal(ImplicieteV0.Bytes, BeschrijvingCodec.Encode(BeschrijvingCodec.Decode(ImplicieteV0.Bytes)));
        Assert.Equal(VasteV0Hash, Convert.ToHexStringLower(ImplicieteV0.Hash));
        var (b, _) = BeschrijvingCodec.FromJson(JsonDocument.Parse("""{"impliciet_v0": true}""").RootElement);
        Assert.True(b.Impliciet);
        Assert.Equal(("ontbreekt", "auth", "ok"), (ImplicieteV0.Status("geen-data"), ImplicieteV0.Status("token-verlopen"), ImplicieteV0.Status("ok")));
    }

    /// <summary>De vastgelegde hash van de impliciete v0-beschrijving (ook in installatie.md en de testvectoren).</summary>
    public const string VasteV0Hash = "72a8c20ea9209e6b139fa731e00371c7da7803ba4dea8e16b1c0e8f025305ce4";

    [Fact]
    public void Combinatortoestand_overleeft_json()
    {
        var t = new CombinatorToestand
        {
            LaatstePs = 1798761600,
            BeschrijvingHash = [0xab],
            BeschrijvingVersie = 2,
            Pot = new PotToestand([new AccuToestand(1022.5m, 7400m)], true),
            V0 = new V0Toestand(),
            Tellers = new Dictionary<string, TellerStaat>
            {
                ["esp32:0000000000bb#1"] = new(1798761600, 21, new TellerToestand(10m, [new OntvouwenMonster(1798762599000, 7400, 7400, 7401, 200)], 200m), new GrensUitkomst(new Stand(7400, 7600, 0, 200), null)),
            },
            Handtekeningen = new Dictionary<string, string> { ["accu.0.laden"] = "energie|laden|accu-dc" },
            Epochs = new Dictionary<string, uint> { [Inv] = 21 },
        };
        var json = t.NaarJson();
        Assert.Equal(json, CombinatorToestand.UitJson(json).NaarJson());
    }

    // ================================================================================================ vectoren

    private sealed record Geval(string Name, string Soort, byte[] Bytes, string Verwacht, string Note);

    private static IEnumerable<Geval> Gevallen()
    {
        var b = BeschrijvingCodec.Encode(Beschrijving());
        var r = RegistratieCodec.Encode(Registratie());
        yield return new("beschrijving", "beschrijving", b, "geldig",
            "P1-apparaat met net.afname/teruglevering, omvormer-apparaat met één DC-accu, een DC-PV-veld met kanaal, een AC-PV-veld zonder kanaal en een hulpkanaal");
        yield return new("registratie", "registratie", r, "geldig", "één DC-accu, twee PV-velden (2 500,5 W als breuk [5001, 2]), aansluitwaarde en klok_max_ms");
        yield return new("impliciet-v0", "beschrijving", ImplicieteV0.Bytes, "geldig",
            "de ingebouwde impliciete beschrijving voor één v0-apparaat (versie 0, plaatshouder \"v0\"); de hash is vast");

        var root = (CMap)CborTree.Read(b);
        yield return new("niet-canoniek", "beschrijving", CborTree.Write(new CMap(root.Entries.Select(e =>
                ((CUInt)e.Key).Value == BeschrijvingCodec.K.Apparaten ? new KeyValuePair<CborNode, CborNode>(e.Key, new CArray(((CArray)e.Value).Items.Reverse().ToList())) : e).ToList())),
            "ongeldig", "apparaten niet gesorteerd: zelfde inhoud, andere bytes, dus een andere hash; geweigerd");
        yield return new("onbekende-sleutel", "beschrijving", CborTree.Write(new CMap(root.Entries.Append(new KeyValuePair<CborNode, CborNode>(new CUInt(1), new CUInt(0))).ToList())),
            "ongeldig", "sleutel 1 is (nog) niet gedefinieerd");
        var reg = (CMap)CborTree.Read(r);
        yield return new("float", "registratie", CborTree.Write(new CMap(reg.Entries.Select(e =>
                ((CUInt)e.Key).Value == RegistratieCodec.K.Aansluitwaarde ? new KeyValuePair<CborNode, CborNode>(e.Key, new CText("17250")) : e).ToList())),
            "ongeldig", "aansluitwaarde als tekst: getallen zijn een geheel getal of [teller, noemer]");
    }

    private static string Uitkomst(Geval g)
    {
        try
        {
            if (g.Soort == "beschrijving") BeschrijvingCodec.Decode(g.Bytes);
            else RegistratieCodec.Decode(g.Bytes);
            return "geldig";
        }
        catch (DocumentException)
        {
            return "ongeldig";
        }
    }

    [Fact]
    public void Vectoren_zijn_actueel()
    {
        var gevallen = Gevallen().ToList();
        Assert.All(gevallen, g => Assert.Equal(g.Verwacht, Uitkomst(g)));
        var path = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "v1", "installatie.json");
        var json = JsonSerializer.Serialize(new
        {
            beschrijving_json = JsonDocument.Parse(BeschrijvingJson).RootElement,
            registratie_json = JsonDocument.Parse(RegistratieJson).RootElement,
            documenten = gevallen.Select(g => new
            {
                name = g.Name,
                soort = g.Soort,
                verwacht = g.Verwacht,
                toelichting = g.Note,
                hex = Convert.ToHexStringLower(g.Bytes),
                sha256 = Convert.ToHexStringLower(SHA256.HashData(g.Bytes)),
                diag = CborDiag.Format(CborTree.Read(g.Bytes)),
            }),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";

        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            File.WriteAllText(path, json);
        }

        Assert.Equal(json, File.ReadAllText(path));
    }
}
