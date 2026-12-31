using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Records;
using Obp.Core.Records.V1;
using static Obp.Core.Tests.RecordCodecV1Tests;

namespace Obp.Core.Tests;

/// <summary>
/// Testvectoren voor contract v1 (testvectors/v1/records.json): positieve en negatieve gevallen met de verwachte
/// uitkomst van de decoder. Normaal controleert deze test dat het bestand overeenkomt met wat de code nu maakt;
/// met OBP_WRITE_VECTORS=1 wordt het opnieuw geschreven.
/// </summary>
public class V1VectorTests
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed record Case(string Name, byte[] Bytes, string Expected, string? Reason, string Note);

    private static byte[] W(CborNode n) => CborTree.Write(n);

    private static IEnumerable<Case> Cases()
    {
        var d = RecordCodecV1.Encode(Beschrijving());
        var dh = SHA256.HashData(d);
        var q = Node(Kwartier(dh));
        ulong[] kw1 = [RecordCodecV1.K.Kanalen, 1];
        var vendor = new CMap([new(new CText("leverancier.veld"), new CText("vrij"))]);

        // Geldig
        yield return new("d", d, "geldig", null, "apparaatbeschrijving op seq 1 met twee bronnen en vijf kanalen");
        yield return new("d-vorige-epoch-hash", RecordCodecV1.Encode(Beschrijving() with { PrevEpochHash = H2 }), "geldig", null,
            "eerste record van een nieuwe epoch met vorige_epoch_hash (sleutel 9)");
        yield return new("d-v0-device-id", RecordCodecV1.Encode(Beschrijving(dev: "obp-0123456789ab")), "geldig", null,
            "v1-record met een device_id in de v0-vorm");
        yield return new("q", W(q), "geldig", null,
            "kwartier met grensmonsters (ook [t, laag, hoog]), aflezingen, min/max, eind null, blok, serienummer en klok");
        yield return new("seq-gat", RecordCodecV1.Encode(SeqGat()), "geldig", null, "seq-gat zoals v0");
        yield return new("tijd-gat", RecordCodecV1.Encode(TijdGat()), "geldig", null, "tijd-gat zoals v0");
        yield return new("q-onbekende-sleutels",
            W(Pas(Pas(Met(Met(q, 7, new CText("ntp")), 50, new CUInt(1)), kw1, m => Met(m, 6, new CArray([])))
                , [RecordCodecV1.K.Klok], m => Met(m, 9, CNull.Instance))),
            "geldig", null, "must-ignore: onbekende sleutels op elk niveau (ook v0-sleutel 7 en gereserveerde sleutel 6)");
        yield return new("q-extensies-en-leverancier",
            W(Pas(Met(Met(q, 64, new CText("ext")), RecordCodecV1.VendorKey, vendor), kw1,
                m => Met(Met(m, 100, new CUInt(1)), RecordCodecV1.VendorKey, vendor))),
            "geldig", null, "extensiesleutels ≥ 64 en sleutel 63 (map met tekstsleutels) worden genegeerd");
        yield return new("q-onbekende-status", W(Pas(q, kw1, m => Met(m, 1, new CText("nieuw-7")))), "geldig", null,
            "onbekende status volgens ^[a-z0-9-]{1,24}$: geldig record, kanaal niet ok");
        yield return new("d-onbekende-richting",
            W(Pas(Node(Beschrijving()), [RecordCodecV1.K.KanaalBeschrijvingen, 3], m => Met(m, 2, new CText("diagonaal")))),
            "geldig", null, "onbekende richting: geldig record, kanaal later niet toewijsbaar (config)");

        // Ongeldig: opslaan en bevestigen (opgeslagen-ongeldig)
        yield return new("q-typefout-status", W(Pas(q, kw1, m => Met(m, 1, new CUInt(1)))), "ongeldig", null,
            "status is een uint in plaats van tekst");
        yield return new("q-status-buiten-patroon", W(Pas(q, kw1, m => Met(m, 1, new CText("OK")))), "ongeldig", null,
            "status met hoofdletters");
        yield return new("q-period-start-geen-kwartiergrens", W(Met(q, RecordCodecV1.K.PeriodStart, new CUInt(1798761601))),
            "ongeldig", null, "period_start % 900 ≠ 0");
        yield return new("q-zonder-klok", W(Zonder(q, RecordCodecV1.K.Klok)), "ongeldig", null, "verplichte sleutel 26 ontbreekt");
        yield return new("q-vorige-epoch-hash-bij-seq-2", W(Met(q, RecordCodecV1.K.VorigeEpochHash, new CBytes(H2))), "ongeldig", null,
            "vorige_epoch_hash alleen bij seq 1");
        yield return new("q-leverancier-uint-sleutels",
            W(Met(q, RecordCodecV1.VendorKey, new CMap([new(new CUInt(1), new CUInt(1))]))), "ongeldig", null,
            "sleutel 63 moet tekstsleutels hebben");
        yield return new("d-kanaal-onbekende-bron",
            W(Pas(Node(Beschrijving()), [RecordCodecV1.K.KanaalBeschrijvingen, 3], m => Met(m, 0, new CUInt(7)))), "ongeldig", null,
            "kanaal 3 verwijst naar bron 7, die niet in de beschrijving staat");
        yield return new("d-factor-noemer-0",
            W(Pas(Node(Beschrijving()), [RecordCodecV1.K.KanaalBeschrijvingen, 5], m => Met(m, 7, new CArray([new CUInt(1), new CUInt(0)])))),
            "ongeldig", null, "breuk met noemer 0");
        yield return new("tijd-gat-met-gat-epoch", W(Met(Node(TijdGat()), RecordCodecV1.K.GatEpoch, new CUInt(1))), "ongeldig", null,
            "gat_epoch alleen bij gat_soort seq");

        // Onbekend: opslaan en bevestigen (opgeslagen-onbekend)
        yield return new("versie-2", W(Met(Zonder(Met(q, 0, new CUInt(2)), RecordCodecV1.K.Klok), 200, new CText("nieuw"))), "onbekend",
            null, "hogere hoofdversie: alleen de envelop wordt gecontroleerd");
        yield return new("soort-onbekend", W(Met(q, RecordCodecV1.K.Soort, new CText("m"))), "onbekend", null,
            "onbekende soort binnen v1");

        // Definitief geweigerd
        yield return new("envelop-epoch-0", W(Met(q, RecordCodecV1.K.StreamEpoch, new CUInt(0))), "geweigerd", "schema",
            "stream_epoch 0");
        yield return new("envelop-prev-hash-lengte", W(Met(q, RecordCodecV1.K.PrevHash, new CBytes([1, 2, 3]))), "geweigerd", "schema",
            "prev_hash moet 32 bytes zijn bij seq > 1");
        yield return new("envelop-device-id", W(Met(q, RecordCodecV1.K.DeviceId, new CText("ESP32:0123456789AB"))), "geweigerd",
            "schema", "device_id met hoofdletters");
        yield return new("versie-2-zonder-seq", W(Zonder(Met(q, 0, new CUInt(2)), RecordCodecV1.K.Seq)), "geweigerd", "schema",
            "ook bij een onbekende versie moet de envelop compleet zijn");
        var hex = Convert.ToHexString(W(q));
        yield return new("niet-canoniek", Convert.FromHexString(hex[..2] + "001801" + hex[6..]), "geweigerd", "niet-canoniek",
            "versie 1 gecodeerd als 18 01 in plaats van 01");
        yield return new("float", Convert.FromHexString("A3" + "0001" + "0161" + "71" + "18FFF93C00"), "geweigerd", "schema",
            "floats zijn in elke versie verboden (CBOR-regels zijn bevroren)");
    }

    private static string Verdict(Decoded d) => d.Status switch
    {
        DecodeStatus.Ok => "geldig",
        DecodeStatus.Invalid => "ongeldig",
        DecodeStatus.Unknown => "onbekend",
        _ => "geweigerd",
    };

    private static string? Diag(byte[] b)
    {
        try
        {
            return CborDiag.Format(CborTree.Read(b));
        }
        catch (CborRejectException)
        {
            return null;
        }
    }

    [Fact]
    public void Gevallen_hebben_de_verwachte_uitkomst()
    {
        foreach (var c in Cases())
        {
            var d = ObpDecoder.Decode(c.Bytes);
            Assert.True(c.Expected == Verdict(d), $"{c.Name}: verwacht {c.Expected}, kreeg {Verdict(d)} ({d.Detail})");
            Assert.Equal(c.Reason, d.WireReason);
        }
    }

    [Fact]
    public void Vectoren_zijn_actueel()
    {
        var path = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "v1", "records.json");
        var json = JsonSerializer.Serialize(Cases().Select(c => new
        {
            name = c.Name,
            verwacht = c.Expected,
            reden = c.Reason,
            toelichting = c.Note,
            hex = Convert.ToHexStringLower(c.Bytes),
            sha256 = Convert.ToHexStringLower(SHA256.HashData(c.Bytes)),
            diag = Diag(c.Bytes),
        }), Json) + "\n";

        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, json);
        }

        Assert.Equal(json, File.ReadAllText(path));
    }
}
