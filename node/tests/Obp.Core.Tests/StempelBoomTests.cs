using System.Security.Cryptography;
using System.Text.Json;
using Obp.Core.Cbor;
using Obp.Core.Installaties;
using Obp.Core.Stempels;

namespace Obp.Core.Tests;

/// <summary>
/// Stap 1 van de bouwvolgorde (ontwerp tijdstempels §17): RFC 9162-boom, bladen en deelbomen. Testvector
/// testvectors/stempels/boom.json (met OBP_WRITE_VECTORS=1 opnieuw geschreven).
/// </summary>
public sealed class StempelBoomTests
{
    private static byte[] H(string s) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s));

    private static readonly byte[] StoreId = Convert.FromHexString("00112233445566778899aabbccddeeff");

    internal static IReadOnlyList<(string Naam, Blad Blad)> Voorbeeldbladen() =>
    [
        ("kop", new KopBlad(StoreId, 1, 1798762500, 1798762650123, ["freetsa", "digicert"])),
        ("vorige", new VorigeBlad(1, H("wortel 1"), [H("token b"), H("token a")])),
        ("vorige-zonder-tokens", new VorigeBlad(7, H("wortel 7"), [])),
        ("deel", new DeelBlad("thuis", H("deelwortel"))),
        ("deel-apparaat", new DeelBlad("apparaat:obp-0123456789ab", H("deelwortel 2"))),
        ("keten-v0", new KetenBlad("obp-0123456789ab", 7, 42, H("record 42"))),
        ("keten-v1", new KetenBlad("esp32:0123456789ab", 1, 3, H("record 3"))),
        ("versie-beschrijving", new VersieBlad("thuis", VersieBlad.Beschrijving, 2, H("beschrijving 2"), 1798763400)),
        ("versie-registratie", new VersieBlad("thuis", VersieBlad.Registratie, 1, H("registratie 1"), 1798761600)),
        ("versie-impliciet", new VersieBlad("thuis", VersieBlad.Beschrijving, 1, ImplicieteV0.Hash, 1798761600, "obp-0123456789ab")),
    ];

    [Fact]
    public void Wortel_en_paden_kloppen_voor_1_tot_17_bladen()
    {
        for (var n = 1; n <= 17; n++)
        {
            var bladen = Enumerable.Range(0, n).Select(i => new[] { (byte)i }).ToList();
            var hashes = bladen.Select(b => MerkleBoom.BladHash(b)).ToList();
            var wortel = MerkleBoom.Wortel(hashes);
            for (var m = 0; m < n; m++)
            {
                var p = MerkleBoom.Pad(hashes, m);
                Assert.True(MerkleBoom.Controleer(hashes[m], p, wortel), $"n={n} m={m}");
                // Verkeerd blad, verkeerde index, pad te kort of te lang: faalt.
                Assert.False(MerkleBoom.Controleer(MerkleBoom.BladHash([0xff]), p, wortel));
                if (n > 1) Assert.False(MerkleBoom.Controleer(hashes[m], p with { LeafIndex = (m + 1) % n }, wortel));
                if (p.Pad.Count > 0) Assert.False(MerkleBoom.Controleer(hashes[m], p with { Pad = p.Pad.Take(p.Pad.Count - 1).ToList() }, wortel));
                Assert.False(MerkleBoom.Controleer(hashes[m], p with { Pad = p.Pad.Append(new byte[32]).ToList() }, wortel));
                Assert.Null(MerkleBoom.WortelUitPad(hashes[m], p with { LeafIndex = n }));
            }
        }
    }

    [Fact]
    public void Geen_verdubbeling_van_het_laatste_blad()
    {
        // Bitcoin-valkuil: [a, b, c] en [a, b, c, c] mogen niet dezelfde wortel hebben.
        var h = new[] { "a", "b", "c" }.Select(s => MerkleBoom.BladHash(System.Text.Encoding.ASCII.GetBytes(s))).ToList();
        Assert.NotEqual(MerkleBoom.Wortel(h), MerkleBoom.Wortel([.. h, h[2]]));
        // Drie bladen: knoop(knoop(a, b), c), RFC 9162-splitsing.
        Assert.Equal(MerkleBoom.KnoopHash(MerkleBoom.KnoopHash(h[0], h[1]), h[2]), MerkleBoom.Wortel(h));
    }

    [Fact]
    public void Domeinscheiding_blad_is_geen_knoop()
    {
        var l = MerkleBoom.BladHash([1]);
        var r = MerkleBoom.BladHash([2]);
        var knoopAlsBlad = new byte[65];
        knoopAlsBlad[0] = 0x01;
        l.CopyTo(knoopAlsBlad, 1);
        r.CopyTo(knoopAlsBlad, 33);
        Assert.NotEqual(MerkleBoom.KnoopHash(l, r), MerkleBoom.BladHash(knoopAlsBlad));
        // Een blad van één byte: SHA-256(00 ‖ blad).
        Assert.Equal(SHA256.HashData([0x00, 0x07]), MerkleBoom.BladHash([0x07]));
    }

    [Fact]
    public void Bladen_coderen_en_decoderen_exact()
    {
        foreach (var (naam, blad) in Voorbeeldbladen())
        {
            var bytes = blad.Encode();
            var terug = Blad.Decode(bytes);
            Assert.Equal(bytes, terug.Encode());
            Assert.Equal(blad.Soort, terug.Soort);
            Assert.True(CborTree.Read(bytes) is CMap, naam);
        }

        // Gesorteerde lijsten: de volgorde van invoer doet er niet toe.
        Assert.Equal(new KopBlad(StoreId, 1, 2, 3, ["b", "a"]).Encode(), new KopBlad(StoreId, 1, 2, 3, ["a", "b"]).Encode());
        Assert.Equal(new VorigeBlad(1, H("w"), [H("x"), H("y")]).Encode(), new VorigeBlad(1, H("w"), [H("y"), H("x")]).Encode());
        // De impliciete beschrijving draagt het device_id in sleutel 6, andere versies niet.
        var imp = (VersieBlad)Blad.Decode(new VersieBlad("i", VersieBlad.Beschrijving, 1, ImplicieteV0.Hash, 0, "obp-0123456789ab").Encode());
        Assert.Equal("obp-0123456789ab", imp.DeviceId);
    }

    [Fact]
    public void Afwijkende_bladen_worden_geweigerd()
    {
        // Onbekende soort, extra sleutel, ongesorteerde lijst, verkeerde lengte.
        var onbekend = CborTree.Write(new CMap([new(new CUInt(0), new CText("raar"))]));
        Assert.Throws<StempelFormaatException>(() => Blad.Decode(onbekend));
        var keten = (CMap)CborTree.Read(new KetenBlad("obp-0123456789ab", 1, 2, H("x")).Encode());
        var extra = CborTree.Write(new CMap([.. keten.Entries, new(new CUInt(9), new CUInt(1))]));
        Assert.Throws<StempelFormaatException>(() => Blad.Decode(extra));
        var hashes = new List<byte[]> { H("x"), H("y") };
        hashes.Sort((a, b) => b.AsSpan().SequenceCompareTo(a));
        var ongesorteerd = CborTree.Write(new CMap(
        [
            new(new CUInt(0), new CText("vorige")), new(new CUInt(1), new CUInt(1)), new(new CUInt(2), new CBytes(H("w"))),
            new(new CUInt(3), new CArray(hashes.Select(h => (CborNode)new CBytes(h)).ToList())),
        ]));
        Assert.Throws<StempelFormaatException>(() => Blad.Decode(ongesorteerd));
        var kort = CborTree.Write(new CMap([new(new CUInt(0), new CText("deel")), new(new CUInt(1), new CText("a")), new(new CUInt(2), new CBytes([1, 2]))]));
        Assert.Throws<StempelFormaatException>(() => Blad.Decode(kort));
    }

    [Fact]
    public void Twee_niveaus_met_een_en_meer_deelbomen()
    {
        var kop = new KopBlad(StoreId, 2, 1798762500, 1798762650000, ["digicert", "freetsa"]);
        var vorige = new VorigeBlad(1, H("wortel 1"), [H("t1"), H("t2")]);
        foreach (var delen in new[] { new[] { "thuis" }, ["thuis", "buren", "apparaat:obp-00000000000a"] })
        {
            var bladen = new List<(string, Blad)>();
            foreach (var d in delen)
            {
                bladen.Add((d, new KetenBlad($"esp32:{Array.IndexOf(delen, d):x12}", 1, 5, H(d + "5"))));
                bladen.Add((d, new KetenBlad($"esp32:{Array.IndexOf(delen, d):x12}", 2, 9, H(d + "9"))));
                bladen.Add((d, new VersieBlad(d, VersieBlad.Beschrijving, 1, H(d + "v"), 0)));
            }

            var boom = StempelBoom.Bouw(kop, vorige, bladen);
            Assert.Equal(2 + delen.Length, boom.Bomen[StempelBoom.Boven].Count);
            Assert.Equal(2 + delen.Length + 3 * delen.Length, boom.Aantal);
            foreach (var d in delen)
            {
                var l = boom.Bomen[d];
                Assert.True(StempelBoom.IsGesorteerd(l));
                for (var i = 0; i < l.Count; i++)
                {
                    // blad → deelwortel → wortel
                    Assert.True(MerkleBoom.Controleer(MerkleBoom.BladHash(l[i]), boom.Pad(d, i), boom.DeelWortel(d)));
                    var deelblad = boom.Deelblad(d);
                    var j = boom.Index(StempelBoom.Boven, deelblad);
                    Assert.True(j >= 0);
                    Assert.True(MerkleBoom.Controleer(MerkleBoom.BladHash(deelblad), boom.Pad(StempelBoom.Boven, j), boom.Wortel));
                }
            }

            // Zelfde bladen in een andere volgorde: dezelfde wortel.
            var omgekeerd = StempelBoom.Bouw(kop, vorige, Enumerable.Reverse(bladen));
            Assert.Equal(boom.Wortel, omgekeerd.Wortel);
            // Uit opgeslagen bladen: dezelfde wortel.
            Assert.Equal(boom.Wortel, StempelBoom.UitBladen(boom.Bomen.ToDictionary(x => x.Key, x => x.Value)).Wortel);
        }

        // Eerste stempel: geen vorige; een boom met alleen een kop.
        var eerste = StempelBoom.Bouw(kop with { Volgnummer = 1 }, null, []);
        Assert.Equal(MerkleBoom.BladHash(eerste.Bomen[StempelBoom.Boven][0]), eerste.Wortel);
    }

    [Fact]
    public void Vectoren_zijn_actueel()
    {
        var bladen = Voorbeeldbladen().Select(b => new
        {
            naam = b.Naam,
            soort = b.Blad.Soort,
            hex = Convert.ToHexStringLower(b.Blad.Encode()),
            blad_hash = Convert.ToHexStringLower(b.Blad.BladHash()),
            diag = CborDiag.Format(CborTree.Read(b.Blad.Encode())),
        });

        var bomen = new[] { 1, 2, 3, 7 }.Select(n =>
        {
            var l = Enumerable.Range(0, n).Select(i => new KetenBlad("obp-0123456789ab", 7, (ulong)(i + 1), H($"record {i + 1}")).Encode()).ToList();
            StempelBoom.Sorteer(l);
            var h = l.Select(b => MerkleBoom.BladHash(b)).ToList();
            return new
            {
                naam = $"{n} bladen",
                bladen = l.Select(Convert.ToHexStringLower),
                wortel = Convert.ToHexStringLower(MerkleBoom.Wortel(h)),
                paden = Enumerable.Range(0, n).Select(m => MerkleBoom.Pad(h, m)).Select(p => new
                {
                    leaf_index = p.LeafIndex, tree_size = p.TreeSize, pad = p.Pad.Select(Convert.ToHexStringLower),
                }),
            };
        });

        var kop = new KopBlad(StoreId, 2, 1798762500, 1798762650000, ["digicert", "freetsa"]);
        var vorige = new VorigeBlad(1, H("wortel 1"), [H("t1")]);
        var stempel = StempelBoom.Bouw(kop, vorige,
        [
            ("thuis", new KetenBlad("esp32:0123456789ab", 1, 96, H("p1 96"))),
            ("thuis", new KetenBlad("esp32:0000000000bb", 1, 95, H("omvormer 95"))),
            ("thuis", new VersieBlad("thuis", VersieBlad.Beschrijving, 3, H("beschrijving 3"), 1798765200)),
            ("apparaat:obp-0123456789ab", new KetenBlad("obp-0123456789ab", 7, 12, H("v0 12"))),
        ]);

        var path = Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "stempels", "boom.json");
        var json = JsonSerializer.Serialize(new
        {
            toelichting = "Bladen (deterministische CBOR, ontwerp tijdstempels §3.2) met blad_hash = SHA-256(00 ‖ blad); RFC 9162-bomen " +
                          "over gesorteerde ketenbladen met wortel en inclusiepaden; en één stempel met twee deelbomen (§3.3).",
            bladen,
            bomen,
            stempel = new
            {
                wortel = Convert.ToHexStringLower(stempel.Wortel),
                bomen = stempel.Bomen.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => new
                {
                    deel = b.Key, bladen = b.Value.Select(Convert.ToHexStringLower),
                    deelwortel = b.Key.Length == 0 ? null : Convert.ToHexStringLower(stempel.DeelWortel(b.Key)),
                }),
            },
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";

        if (Environment.GetEnvironmentVariable("OBP_WRITE_VECTORS") == "1") File.WriteAllText(path, json);
        Assert.Equal(json, File.ReadAllText(path));
    }
}
