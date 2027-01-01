using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Obp.Core.Stempels;
using Obp.Node.Storage;
using Obp.Tests.Gedeeld;
using static Obp.Node.Tests.InstallatieTests;

namespace Obp.Node.Tests;

/// <summary>
/// Stap 7 van de bouwvolgorde (ontwerp tijdstempels §9): bewijs per record en per versie (CBOR en JSON), de
/// referentieverifier met de controles over meer stempels, de lees-API, export en de openssl-stappen (alleen als
/// OpenSSL 3 op de bouwmachine staat).
/// </summary>
public sealed class BewijsTests : IDisposable
{
    private readonly List<VerbintenisTests.Omgeving> _omgevingen = [];

    public void Dispose()
    {
        foreach (var o in _omgevingen) o.Dispose();
        SqliteConnection.ClearAllPools();
    }

    private VerbintenisTests.Omgeving Nieuw()
    {
        var o = new VerbintenisTests.Omgeving();
        _omgevingen.Add(o);
        return o;
    }

    private static Dictionary<string, X509Certificate2> Vertrouwen(params string[] diensten) =>
        diensten.ToDictionary(d => d, d => TestPki.Gedeeld(d.ToUpperInvariant()).Root);

    /// <summary>Installatie met records van kwartier −1 … 4 en stempels vanaf het einde van kwartier 1.</summary>
    private VerbintenisTests.Omgeving MetStempels(Func<int, bool>? zonderTokens = null)
    {
        var o = Nieuw();
        o.Installatie();
        o.Levering(5, k => k >= 1, zonderTokens);
        return o;
    }

    [Fact]
    public void Recordbewijs_is_canoniek_en_de_verifier_rekent_dezelfde_verbintenis_als_het_knooppunt()
    {
        var o = MetStempels();
        // Seq 5 van P1 = kwartier 2; gedekt door de stempel van q_einde 3 (top seq 5).
        var b = o.Store.RecordBewijs(P1, 11, 5)!;
        var cbor = b.Encode();
        Assert.Equal(cbor, Bewijs.Decode(cbor).Encode());
        Assert.Equal(cbor, Bewijs.UitJson(JsonNode.Parse(b.NaarJson().ToJsonString())!).Encode());
        Assert.Equal(cbor, Bewijs.Lees(System.Text.Encoding.UTF8.GetBytes(b.NaarJson().ToJsonString())).Encode());
        var s = Assert.Single(b.Stempels);
        Assert.Empty(s.Keten);
        Assert.Equal(2, s.Tokens.Count);
        Assert.NotEmpty(b.Certificaten);

        var u = StempelVerifier.Verifieer([b], Vertrouwen("a", "b"));
        Assert.True(u.Geldig, string.Join("; ", u.Meldingen));
        var knoop = o.Store.VerbintenisBron()!.Record(P1, 11, 5, long.MaxValue);
        var oordeel = Assert.Single(u.Onderwerpen);
        Assert.Equal(knoop.GroupBy(v => v.Dienst).ToDictionary(g => g.Key, g => g.Min(v => v.VerbintenisMs)), oordeel.VtPerDienst);
        Assert.Equal(oordeel.VtPerDienst.Values.Max(), oordeel.VtV);
        Assert.All(u.Tokens, t => Assert.Equal("geldig", t.Status));
        Assert.Contains(u.Meldingen, m => m.Contains("intrekking niet gecontroleerd", StringComparison.Ordinal)); // geen CRL bewaard

        // Eén vertrouwde dienst volstaat voor een controleur die alleen die vertrouwt; een onbekende dienst niet.
        Assert.True(StempelVerifier.Verifieer([b], Vertrouwen("a")).Geldig);
        Assert.False(StempelVerifier.Verifieer([b], new Dictionary<string, X509Certificate2> { ["c"] = TestPki.Gedeeld("A").Root }).Geldig);
        // Verkeerd anker voor b: token van b ongeldig, dus vt_V ontbreekt.
        var fout = StempelVerifier.Verifieer([b], new Dictionary<string, X509Certificate2> { ["a"] = TestPki.Gedeeld("A").Root, ["b"] = TestPki.Gedeeld("A").Root });
        Assert.False(fout.Geldig);
        Assert.Contains(fout.Tokens, t => t.Dienst == "b" && t.Status == "ongeldig");
    }

    [Fact]
    public void Bewijs_via_een_latere_top_bevat_de_keten_en_een_gewijzigd_record_valt_door()
    {
        var o = MetStempels(k => k == 3); // de stempel van q_einde 3 krijgt geen token: seq 5 wordt gedekt via top 6
        var b = o.Store.RecordBewijs(P1, 11, 5)!;
        var s = Assert.Single(b.Stempels);
        Assert.Single(s.Keten);
        Assert.True(StempelVerifier.Verifieer([b], Vertrouwen("a", "b")).Geldig);

        var kapot = s.Keten[0].ToArray();
        kapot[^1] ^= 1;
        var mis = b with { Stempels = [s with { Keten = [kapot] }] };
        var u = StempelVerifier.Verifieer([mis], Vertrouwen("a", "b"));
        Assert.False(u.Geldig);
        Assert.Contains(u.Meldingen, m => m.Contains("ketenblad past niet", StringComparison.Ordinal) || m.Contains("onleesbaar", StringComparison.Ordinal));

        var anderPad = b with { Stempels = [s with { PadBoven = s.PadBoven with { LeafIndex = s.PadBoven.LeafIndex == 0 ? 1 : 0 } }] };
        Assert.False(StempelVerifier.Verifieer([anderPad], Vertrouwen("a", "b")).Geldig);
    }

    [Fact]
    public void Versiebewijs_en_aansluiting_over_meer_stempels()
    {
        var o = MetStempels();
        var v = o.Store.VersieBewijs("huis", VersieBlad.Registratie, 1)!;
        Assert.Equal(1, Assert.Single(v.Stempels).Volgnummer); // in de eerste stempel
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var r2 = o.Store.RecordBewijs(P1, 11, 5)!;
        var u = StempelVerifier.Verifieer([v, r1, r2], Vertrouwen("a", "b"));
        Assert.True(u.Geldig, string.Join("; ", u.Meldingen));
        Assert.Equal(3, u.Onderwerpen.Count);
        Assert.DoesNotContain(u.Meldingen, m => m.Contains("sluit niet aan", StringComparison.Ordinal) || m.Contains("staat niet in", StringComparison.Ordinal));

        // Een vervalste vorige-wortel in de latere stempel valt op bij aansluiting (maar breekt eerst het pad).
        var s2 = r2.Stempels[0];
        var vb = (VorigeBlad)Blad.Decode(s2.Vorige!.Blad);
        var vals = r2 with { Stempels = [s2 with { Vorige = s2.Vorige with { Blad = (vb with { Wortel = new byte[32] }).Encode() } }] };
        Assert.False(StempelVerifier.Verifieer([r1, vals], Vertrouwen("a", "b")).Geldig);
    }

    [Fact]
    public void Vertakking_over_twee_knooppunten_maakt_het_apparaat_vanaf_dat_punt_ongeldig()
    {
        var a = Nieuw();
        var b = Nieuw();
        foreach (var (o, afw) in new[] { (a, 1500L), (b, 1700L) })
        {
            var inv = new Apparaat(Inv, 21);
            o.Lever(Inv, inv.D(InvBeschrijving()), T0 - 3000);
            for (var i = -1; i < 3; i++) o.Lever(Inv, InvQ(inv, i, afw: i < 1 ? 1500 : afw), T0 + (i + 1) * Q + 60);
            o.Stempel(T0 + 3 * Q, T0 + 3 * Q + 150, "a", "b");
        }

        // Seq 2 en 3 (kwartier −1 en 0) zijn gelijk; seq 4 verschilt.
        var u = StempelVerifier.Verifieer([a.Store.RecordBewijs(Inv, 21, 3)!, a.Store.RecordBewijs(Inv, 21, 4)!, b.Store.RecordBewijs(Inv, 21, 4)!],
            Vertrouwen("a", "b"));
        Assert.False(u.Geldig);
        Assert.Contains(u.Meldingen, m => m.StartsWith("vertakking", StringComparison.Ordinal));
        Assert.Contains(u.Meldingen, m => m.Contains("meer dan één store_id", StringComparison.Ordinal));
        Assert.True(u.Onderwerpen[0].Geldig);  // seq 3 ligt vóór de vertakking
        Assert.False(u.Onderwerpen[1].Geldig);
    }

    [Fact]
    public void Ingetrokken_sleutel_maakt_tokens_onbetrouwbaar_behalve_met_verankering()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!; // stempel van q_einde 2
        var r2 = o.Store.RecordBewijs(P1, 11, 5)!; // stempel van q_einde 3: vorige-blad noemt de tokens van de eerste
        var pkiB = TestPki.Gedeeld("B");
        var compromis = pkiB.CrlMetIntrekking(X509RevocationReason.KeyCompromise, DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q),
            DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));
        var leeg = TestPki.Gedeeld("A").CrlMetIntrekking(null, DateTimeOffset.FromUnixTimeSeconds(T0), DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));

        // Alleen r1: de tokens van b zijn onbetrouwbaar (intrekking na genTime telt bij compromittering toch).
        var los = StempelVerifier.Verifieer([r1 with { Crls = [compromis, leeg] }], Vertrouwen("a", "b"));
        Assert.False(los.Geldig);
        Assert.Contains(los.Tokens, t => t.Dienst == "b" && t.Status == "ongeldig" && t.Reden!.Contains("KeyCompromise", StringComparison.Ordinal));
        Assert.DoesNotContain(los.Meldingen, m => m.Contains(", a: intrekking niet gecontroleerd", StringComparison.Ordinal)); // a is gecontroleerd

        // Met de latere stempel erbij: het token van b op stempel 2 staat in het vorige-blad van stempel 3, met een geldig token van a.
        var samen = StempelVerifier.Verifieer([r1 with { Crls = [compromis] }, r2], Vertrouwen("a", "b"));
        var verankerd = samen.Tokens.Single(t => t.Dienst == "b" && t.Stempel == r1.Stempels[0].Volgnummer);
        Assert.Equal("verankerd", verankerd.Status);
        var anker = samen.Tokens.Single(t => t.Dienst == "a" && t.Stempel == r2.Stempels[0].Volgnummer);
        Assert.Equal(anker.VerbintenisMs, verankerd.VerbintenisMs);
        Assert.Equal(anker.VerbintenisMs, samen.Onderwerpen[0].VtPerDienst["b"]);

        // Intrekking zonder compromittering ná genTime: het token blijft geldig; vóór genTime niet.
        var later = pkiB.CrlMetIntrekking(X509RevocationReason.Superseded, DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q), DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));
        Assert.True(StempelVerifier.Verifieer([r1 with { Crls = [later] }], Vertrouwen("a", "b")).Geldig);
        var eerder = pkiB.CrlMetIntrekking(X509RevocationReason.Superseded, DateTimeOffset.FromUnixTimeSeconds(T0), DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));
        Assert.False(StempelVerifier.Verifieer([r1 with { Crls = [eerder] }], Vertrouwen("a", "b")).Geldig);
    }

    [Fact]
    public void Review_A2a_intrekking_volgt_de_gevalideerde_keten_niet_een_nagemaakte_uitgever_in_het_bewijs()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var pkiB = TestPki.Gedeeld("B");
        var echt = pkiB.CrlMetIntrekking(X509RevocationReason.KeyCompromise, DateTimeOffset.FromUnixTimeSeconds(T0), DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));

        // Een nagemaakte "root" met dezelfde naam als het anker van B en een eigen, lege CRL, beide vooraan in het bewijs.
        using var nepKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(pkiB.Root.SubjectName, nepKey, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var nep = req.CreateSelfSigned(DateTimeOffset.FromUnixTimeSeconds(T0 - 86400), DateTimeOffset.FromUnixTimeSeconds(T0 + 86400 * 365));
        var nepCrl = TestCrl.Bouw(nep, DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));

        var u = StempelVerifier.Verifieer([r1 with { Certificaten = [nep.RawData, .. r1.Certificaten], Crls = [nepCrl, echt] }], Vertrouwen("a", "b"));
        Assert.Contains(u.Tokens, t => t.Dienst == "b" && t.Status == "ongeldig" && t.Reden!.Contains("KeyCompromise", StringComparison.Ordinal));
        Assert.False(u.Geldig);
    }

    [Fact]
    public void Review_A2b_intrekking_is_alleen_gecontroleerd_met_een_crl_van_na_gentime()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        byte[] Leeg(string pki, long t) => TestPki.Gedeeld(pki).CrlMetIntrekking(null, DateTimeOffset.FromUnixTimeSeconds(t), DateTimeOffset.FromUnixTimeSeconds(t));

        var oud = StempelVerifier.Verifieer([r1 with { Crls = [Leeg("A", T0), Leeg("B", T0)] }], Vertrouwen("a", "b"));
        Assert.All(oud.Tokens, t => Assert.Equal(StempelVerifier.NietGecontroleerd, t.Intrekking));

        var vers = StempelVerifier.Verifieer([r1 with { Crls = [Leeg("A", T0 + 10 * Q), Leeg("B", T0 + 10 * Q)] }], Vertrouwen("a", "b"));
        var tot = DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        Assert.All(vers.Tokens, t => Assert.Equal($"gecontroleerd tot {tot}", t.Intrekking));
        Assert.True(vers.Geldig);
    }

    [Fact]
    public void Review_A2c_delta_crl_telt_niet_en_de_controleur_kan_zelf_crls_meegeven()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var pkiB = TestPki.Gedeeld("B");
        var t = DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q);
        var delta = TestCrl.Bouw(pkiB.Root, t, [new TestIntrekking(pkiB.Tsa, t, X509RevocationReason.KeyCompromise)], delta: true);
        var u = StempelVerifier.Verifieer([r1 with { Crls = [delta] }], Vertrouwen("a", "b"));
        Assert.True(u.Geldig, string.Join("; ", u.Meldingen));
        Assert.All(u.Tokens, x => Assert.Equal(StempelVerifier.NietGecontroleerd, x.Intrekking));

        // Dezelfde intrekking als volledige CRL, door de controleur zelf opgehaald (niet in het bewijs).
        var volledig = TestCrl.Bouw(pkiB.Root, t, [new TestIntrekking(pkiB.Tsa, t, X509RevocationReason.KeyCompromise)]);
        var zelf = StempelVerifier.Verifieer([r1], Vertrouwen("a", "b"), new VerifierOpties(ExtraCrls: [volledig]));
        Assert.Contains(zelf.Tokens, x => x.Dienst == "b" && x.Status == "ongeldig");
        Assert.False(zelf.Geldig);
    }

    [Fact]
    public void Review_A3_kopblad_moet_als_laatste_in_de_bovenboom_staan()
    {
        var o = MetStempels();
        var v = o.Store.VersieBewijs("huis", VersieBlad.Registratie, 1)!;
        var s = Assert.Single(v.Stempels);
        Assert.Null(s.Vorige);
        var deel = new DeelBlad(s.Deelsleutel, MerkleBoom.WortelVanBladen(s.Deelbladen)).Encode();
        var kop = (KopBlad)Blad.Decode(s.Kop.Blad);
        // Twee kopbladen onder één wortel (kop2a/kop2b): zelfde volgnummer en kwartier, andere store.
        var bladen = new List<byte[]> { deel, kop.Encode(), (kop with { StoreId = new byte[kop.StoreId.Length] }).Encode() };
        bladen.Sort((x, y) => x.AsSpan().SequenceCompareTo(y));
        Assert.Equal(deel, bladen[0]);
        var hashes = bladen.Select(b => MerkleBoom.BladHash(b)).ToList();
        StempelBewijs Met(int kopIndex) => s with
        {
            Wortel = MerkleBoom.Wortel(hashes), PadBoven = MerkleBoom.Pad(hashes, 0), Kop = new BladMetPad(bladen[kopIndex], MerkleBoom.Pad(hashes, kopIndex)), Tokens = [],
        };

        var midden = StempelVerifier.Verifieer([v with { Stempels = [Met(1)] }], Vertrouwen("a", "b"));
        Assert.Contains(midden.Meldingen, m => m.Contains("kopblad staat niet als laatste", StringComparison.Ordinal));
        var laatst = StempelVerifier.Verifieer([v with { Stempels = [Met(2)] }], Vertrouwen("a", "b"));
        Assert.DoesNotContain(laatst.Meldingen, m => m.Contains("bovenboom", StringComparison.Ordinal) || m.Contains("laatste", StringComparison.Ordinal));
    }

    [Fact]
    public void Review_A5_een_verzonnen_onderwerp_met_kapotte_stempel_maakt_een_echt_bewijs_niet_ongeldig()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var s = r1.Stempels[0];
        var vals = r1 with
        {
            Onderwerp = r1.Onderwerp with { Hash = RandomNumberGenerator.GetBytes(32) },
            Stempels = [s with { Wortel = new byte[32] }],
        };
        var u = StempelVerifier.Verifieer([r1, vals], Vertrouwen("a", "b"));
        Assert.DoesNotContain(u.Meldingen, m => m.StartsWith("vertakking", StringComparison.Ordinal));
        Assert.True(u.Onderwerpen[0].Geldig, string.Join("; ", u.Meldingen));
        Assert.False(u.Onderwerpen[1].Geldig);
    }

    [Fact]
    public void Review_A5_tokens_van_dezelfde_stempel_uit_twee_bewijzen_worden_verenigd()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var s = r1.Stempels[0];
        var alleenA = r1 with { Stempels = [s with { Tokens = [.. s.Tokens.Where(t => t.Dienst == "a")] }] };
        var alleenB = r1 with { Stempels = [s with { Tokens = [.. s.Tokens.Where(t => t.Dienst == "b")] }] };
        Assert.False(StempelVerifier.Verifieer([alleenA], Vertrouwen("a", "b")).Geldig);
        var samen = StempelVerifier.Verifieer([alleenA, alleenB], Vertrouwen("a", "b"));
        Assert.True(samen.Geldig, string.Join("; ", samen.Meldingen));
    }

    [Fact]
    public void Review_A5_een_token_dat_de_volgorde_schendt_verankert_niets()
    {
        var o = Nieuw();
        o.Installatie();
        o.Levering(4, _ => false, na: k =>
        {
            if (k == 1) o.Stempel(T0 + Q, T0 + Q + 150, "a", "b");
            if (k != 2) return;
            var s = o.Stempel(T0 + 2 * Q, T0 + 2 * Q + 150)!;
            o.Token(s, "a", new TsaGedrag { Klokfout = TimeSpan.FromMinutes(-30) }); // vóór de tokens van stempel 1
        });
        var r1 = o.Store.RecordBewijs(P1, 11, 3)!;
        var r2 = o.Store.RecordBewijs(P1, 11, 4)!;
        Assert.Equal(r1.Stempels[0].Volgnummer + 1, r2.Stempels[0].Volgnummer);
        var compromis = TestPki.Gedeeld("B").CrlMetIntrekking(X509RevocationReason.KeyCompromise, DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q),
            DateTimeOffset.FromUnixTimeSeconds(T0 + 10 * Q));
        var u = StempelVerifier.Verifieer([r1 with { Crls = [compromis] }, r2], Vertrouwen("a", "b"));
        Assert.Contains(u.Tokens, t => t.Dienst == "a" && t.Stempel == r2.Stempels[0].Volgnummer && t.Reden == "volgorde");
        Assert.Equal("ongeldig", u.Tokens.Single(t => t.Dienst == "b" && t.Stempel == r1.Stempels[0].Volgnummer).Status);
    }

    [Fact]
    public void Review_A6_oordeel_noemt_de_hash_en_de_controleur_kan_een_hash_verwachten()
    {
        var o = MetStempels();
        var r1 = o.Store.RecordBewijs(P1, 11, 4)!;
        var u = StempelVerifier.Verifieer([r1], Vertrouwen("a", "b"));
        Assert.Equal(Convert.ToHexStringLower(r1.Onderwerp.Hash), u.Onderwerpen[0].Hash);
        Assert.True(StempelVerifier.Verifieer([r1], Vertrouwen("a", "b"),
            new VerifierOpties(VerwachteHashes: new Dictionary<string, byte[]> { [r1.Onderwerp.Sleutel] = r1.Onderwerp.Hash })).Geldig);
        var anders = StempelVerifier.Verifieer([r1], Vertrouwen("a", "b"),
            new VerifierOpties(VerwachteHashes: new Dictionary<string, byte[]> { [r1.Onderwerp.Sleutel] = new byte[32] }));
        Assert.False(anders.Geldig);
        Assert.Contains(anders.Meldingen, m => m.Contains("verwachte hash", StringComparison.Ordinal));
    }

    [Fact]
    public void Review_A4_controleer_haalt_opgeslagen_stempels_en_tokens_opnieuw_door_de_controle()
    {
        var o = MetStempels();
        TsaVertrouwen? V(string d) => d switch { "a" => TsaVertrouwen.AlleenAnker(TestPki.Gedeeld("A").Root), "b" => TsaVertrouwen.AlleenAnker(TestPki.Gedeeld("B").Root), _ => null };
        var goed = o.Store.Controleer(V);
        Assert.Empty(goed.Fouten);
        Assert.True(goed.Stempels >= 3 && goed.Tokens == 2 * goed.Stempels, $"{goed.Stempels} / {goed.Tokens}");

        // Een token over een andere hash, als "geldig" bij stempel 2 gezet (zoals na een fout of geknoei in de database).
        var andere = SHA256.HashData("iets anders"u8.ToArray());
        var vals = TokenControle.Controleer(o.A.Token(andere, null, TsaGedrag.Goed), andere, TestPki.Gedeeld("A").Root).Gegevens!;
        o.Store.BewaarToken(2, "a", "primair", "http://a", vals, o.Clock.GetUtcNow().ToUnixTimeMilliseconds(), "geldig");
        var fout = o.Store.Controleer(V);
        Assert.Contains(fout.Fouten, f => f.StartsWith("stempel 2", StringComparison.Ordinal) && f.Contains("imprint", StringComparison.Ordinal));
        Assert.Empty(o.Store.Controleer(_ => null).Fouten); // zonder vertrouwen: alleen meldingen
        // De CLI controleert met de geconfigureerde diensten; de test-TSA's staan daar niet in, dus alleen meldingen.
        Assert.Equal(0, Cli.Run(["stempels", "controleer", "--Obp:DataDir=" + o.Dir]));
    }

    [Fact]
    public void Gekwalificeerd_alleen_met_qcstatement_en_trusted_list_nooit_uit_het_bewijs()
    {
        var o = MetStempels();
        var b = o.Store.RecordBewijs(P1, 11, 5)!;
        var signers = b.Certificaten.Select(c => Convert.ToHexStringLower(SHA256.HashData(c))).ToHashSet();
        // De test-TSA zet geen qcStatement: ook met de signer op de lijst is niets gekwalificeerd.
        var u = StempelVerifier.Verifieer([b], Vertrouwen("a", "b"), new VerifierOpties(signers));
        Assert.All(u.Tokens, t => Assert.False(t.Gekwalificeerd));
    }

    [Fact]
    public void Onbekende_sleutels_en_niet_canonieke_cbor_worden_geweigerd()
    {
        var o = MetStempels();
        var cbor = o.Store.RecordBewijs(P1, 11, 5)!.Encode();
        var json = JsonNode.Parse(o.Store.RecordBewijs(P1, 11, 5)!.NaarJson().ToJsonString())!;
        json["formaat"] = "obp-bewijs/2";
        Assert.Throws<StempelFormaatException>(() => Bewijs.UitJson(json));
        Assert.Throws<StempelFormaatException>(() => Bewijs.Decode(cbor.AsMemory(0, cbor.Length - 1)));
        Assert.Null(o.Store.RecordBewijs(P1, 11, 99));
    }

    // ================================================================================================ lees-API en CLI

    private sealed class Knooppunt : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("obp-bewijs-api-").FullName;
        public readonly FakeTimeProvider Clock = new(DateTimeOffset.FromUnixTimeSeconds(T0 - 3600));
        public readonly WebApplicationFactory<Program> Factory;
        public readonly RecordStore Store;
        public readonly string Lezer;
        public readonly string Apparaat;

        public Knooppunt(params (string Sleutel, string Waarde)[] extra)
        {
            Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("Obp:DataDir", Dir);
                b.UseSetting("Obp:Https", "false");
                foreach (var (k, v) in extra) b.UseSetting(k, v);
                b.ConfigureServices(s => s.AddSingleton<TimeProvider>(Clock));
            });
            var tokens = Factory.Services.GetRequiredService<TokenStore>();
            Store = Factory.Services.GetRequiredService<RecordStore>();
            Lezer = tokens.Create("lezer", Role.Lezer);
            Apparaat = tokens.Create(P1);
        }

        public HttpClient Client(string? token)
        {
            var c = Factory.CreateClient();
            if (token is not null) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }

        public void Dispose()
        {
            Factory.Dispose();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Dir, recursive: true);
        }
    }

    [Fact]
    public async Task Review_B10_configuratiefout_zonder_aan_start_het_knooppunt_met_de_fout_in_de_status()
    {
        using var k = new Knooppunt(("Obp:Stempels:Vertraging", "60"));
        var status = JsonDocument.Parse(await k.Client(k.Lezer).GetStringAsync("/v1/stempels/status")).RootElement;
        Assert.False(status.GetProperty("aan").GetBoolean());
        Assert.Contains("configuratiefout", status.GetProperty("melding").GetString());
    }

    [Fact]
    public async Task Lees_api_geeft_stempels_status_tokens_bewijzen_en_certificaten()
    {
        using var k = new Knooppunt();
        var tsaA = new TestTsa(TestPki.Gedeeld("A"), () => k.Clock.GetUtcNow());
        var p = new Apparaat(P1, 11);
        void Lever(byte[] r, long op)
        {
            k.Clock.SetUtcNow(DateTimeOffset.FromUnixTimeSeconds(op));
            Assert.IsType<StoreOutcome.Stored>(k.Store.Store(P1, r));
        }

        Lever(p.D(P1Beschrijving()), T0 - 3000);
        Lever(P1Q(p, -1), T0 + 60);
        var c = k.Client(k.Lezer);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/v1/devices/{P1}/records/11/2/bewijs")).StatusCode);

        k.Clock.SetUtcNow(DateTimeOffset.FromUnixTimeSeconds(T0 + 150));
        var s = k.Store.BouwStempel(T0, ["freetsa"])!;
        var token = tsaA.Token(s.Wortel, null, TsaGedrag.Goed);
        var g = TokenControle.Controleer(token, s.Wortel, tsaA.Pki.Root).Gegevens!;
        var id = k.Store.BewaarToken(s.Volgnummer, "freetsa", "primair", "http://tsa-a.test", g, (T0 + 151) * 1000, "geldig");

        Assert.Equal(HttpStatusCode.Unauthorized, (await k.Client(null).GetAsync("/v1/stempels")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await k.Client(k.Apparaat).GetAsync("/v1/stempels")).StatusCode);
        var lijst = JsonDocument.Parse(await c.GetStringAsync($"/v1/stempels?van={T0 - 900}&tot={T0 + 900}")).RootElement;
        var st = lijst.GetProperty("stempels")[0];
        Assert.Equal((1, "geslaagd", false), (st.GetProperty("volgnummer").GetInt64(), st.GetProperty("status").GetString(), st.GetProperty("gedeeltelijk").GetBoolean()));
        Assert.Equal(g.GenTimeMs, st.GetProperty("tokens")[0].GetProperty("gen_time").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/v1/stempels?van={T0}&tot={T0 + 9 * 86400}")).StatusCode);
        // Review B13: t − v loopt niet over (zonder grens werd het verschil negatief en de vraag aanvaard).
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/v1/stempels?van={long.MinValue}&tot={long.MaxValue}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/v1/stempels?van={long.MinValue + 1}&tot=1")).StatusCode);

        var een = JsonDocument.Parse(await c.GetStringAsync("/v1/stempels/1")).RootElement;
        Assert.True(een.GetProperty("bladen").TryGetProperty("", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/v1/stempels/9")).StatusCode);

        var tsr = await c.GetAsync($"/v1/stempels/1/tokens/{id}");
        Assert.Equal("application/timestamp-reply", tsr.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TokenControle.Antwoord(g.TokenZonderCertificaten), await tsr.Content.ReadAsByteArrayAsync());

        var status = JsonDocument.Parse(await c.GetStringAsync("/v1/stempels/status")).RootElement;
        Assert.False(status.GetProperty("aan").GetBoolean()); // upgrade: Aan ontbreekt
        Assert.Contains("stempels aan", status.GetProperty("melding").GetString());
        Assert.True(status.GetProperty("ooit_geslaagd").GetBoolean());

        var cbor = await c.GetAsync($"/v1/devices/{P1}/records/11/2/bewijs");
        Assert.Equal("application/cbor", cbor.Content.Headers.ContentType!.MediaType);
        var bewijs = Bewijs.Decode(await cbor.Content.ReadAsByteArrayAsync());
        var verzoek = new HttpRequestMessage(HttpMethod.Get, $"/v1/devices/{P1}/records/11/2/bewijs");
        verzoek.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var json = await (await c.SendAsync(verzoek)).Content.ReadAsStringAsync();
        Assert.Equal(bewijs.Encode(), Bewijs.UitJson(JsonNode.Parse(json)!).Encode());
        var vertrouwen = new Dictionary<string, X509Certificate2> { ["freetsa"] = tsaA.Pki.Root };
        Assert.True(StempelVerifier.Verifieer([bewijs], vertrouwen).Geldig);

        var certHash = Convert.ToHexStringLower(SHA256.HashData(bewijs.Certificaten[0]));
        Assert.Equal(bewijs.Certificaten[0], await c.GetByteArrayAsync($"/v1/certificaten/{certHash}"));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/v1/certificaten/{new string('0', 64)}")).StatusCode);
    }

    [Fact]
    public void Export_schrijft_tokens_kettingen_en_leesmij_en_openssl_3_verifieert_ze()
    {
        var o = MetStempels();
        var map = Path.Combine(o.Dir, "export");
        var n = StempelCli.Export(o.Store, T0, T0 + 3 * Q, map);
        Assert.Equal(2, n); // stempels van q_einde 1 en 2
        Assert.True(File.Exists(Path.Combine(map, "LEESMIJ.txt")));
        Assert.True(File.Exists(Path.Combine(map, "1-a.tst")));
        Assert.True(File.Exists(Path.Combine(map, "1-a.tsr")));
        Assert.True(File.Exists(Path.Combine(map, "anker-freetsa.pem")));

        if (OpenSsl3() is not { } openssl) return; // alleen met OpenSSL 3 op de bouwmachine
        var wortel = Convert.ToHexStringLower(o.Store.Stempel(1)!.Wortel);
        File.WriteAllText(Path.Combine(map, "a-root.pem"), TestPki.Gedeeld("A").Root.ExportCertificatePem());
        var (code, uit) = Draai(openssl, "ts", "-verify", "-token_in", "-in", Path.Combine(map, "1-a.tst"), "-digest", wortel,
            "-CAfile", Path.Combine(map, "a-root.pem"), "-untrusted", Path.Combine(map, "1-a-ketting.pem"));
        Assert.True(code == 0 && uit.Contains("Verification: OK", StringComparison.Ordinal), uit);
        (code, uit) = Draai(openssl, "ts", "-verify", "-in", Path.Combine(map, "1-a.tsr"), "-digest", wortel,
            "-CAfile", Path.Combine(map, "a-root.pem"), "-untrusted", Path.Combine(map, "1-a-ketting.pem"));
        Assert.True(code == 0 && uit.Contains("Verification: OK", StringComparison.Ordinal), uit);
        // Een andere wortel: openssl weigert.
        (code, _) = Draai(openssl, "ts", "-verify", "-token_in", "-in", Path.Combine(map, "1-a.tst"), "-digest", new string('0', 64),
            "-CAfile", Path.Combine(map, "a-root.pem"), "-untrusted", Path.Combine(map, "1-a-ketting.pem"));
        Assert.NotEqual(0, code);
    }

    [Fact]
    public void Cli_stempels_aan_uit_en_verifieer()
    {
        var o = MetStempels();
        var dataDir = "--Obp:DataDir=" + o.Dir;
        Assert.Null(StempelCli.Configuratie([dataDir]).Stempels.Aan); // upgrade: geen keuze
        Assert.Equal(0, Cli.Run(["stempels", "aan", dataDir]));
        Assert.True(StempelCli.Configuratie([dataDir]).Stempels.StaatAan);
        Assert.Equal(0, Cli.Run(["stempels", "uit", dataDir]));
        Assert.Equal(false, StempelCli.Configuratie([dataDir]).Stempels.Aan);

        // verifieer met de primaire diensten uit de configuratie (FreeTSA, DigiCert): tokens van de test-TSA tellen daar niet.
        var bestand = Path.Combine(o.Dir, "bewijs.cbor");
        File.WriteAllBytes(bestand, o.Store.RecordBewijs(P1, 11, 5)!.Encode());
        Assert.Equal(1, Cli.Run(["stempels", "verifieer", bestand, dataDir]));
        // Eigen CRL's van de controleur (review A2): PEM of DER.
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(repo.FullName, ".git"))) repo = repo.Parent!;
        var crl = Path.Combine(repo.FullName, "testvectors", "stempels", "freetsa-root.crl.pem");
        Assert.Equal(1, Cli.Run(["stempels", "verifieer", bestand, "--crl=" + crl, dataDir]));
        Assert.Equal(2, Cli.Run(["stempels", "onzin", dataDir]));
    }

    [Fact]
    public void Echte_tokens_uit_de_testvectoren_verifieren_met_openssl_3()
    {
        if (File.Exists("/opt/homebrew/opt/openssl@3/bin/openssl")) Assert.NotNull(OpenSsl3()); // de detectie zelf werkt
        if (OpenSsl3() is not { } openssl) return;
        var dir = Path.Combine(RepoRootVanTests(), "testvectors", "stempels");
        foreach (var (tst, anker, ketting) in new[]
                 {
                     ("freetsa.tst", "freetsa-cacert.pem", new[] { "freetsa-tsa.pem" }),
                     ("digicert.tst", "digicert-trusted-root-g4.pem", new[] { "digicert-signer.pem", "digicert-ca.pem" }),
                     ("globalsign.tst", "globalsign-root-r6.pem", new[] { "globalsign-signer.pem", "globalsign-ca.pem", "globalsign-timestamping-root-r45.pem" }),
                 })
        {
            var untrusted = Path.Combine(Path.GetTempPath(), $"obp-ketting-{Guid.NewGuid():N}.pem");
            File.WriteAllText(untrusted, string.Concat(ketting.Select(f => File.ReadAllText(Path.Combine(dir, f)))));
            try
            {
                var imprint = File.ReadAllText(Path.Combine(dir, Path.ChangeExtension(tst, ".imprint"))).Trim();
                var (code, uit) = Draai(openssl, "ts", "-verify", "-token_in", "-in", Path.Combine(dir, tst), "-digest", imprint,
                    "-CAfile", Path.Combine(dir, anker), "-untrusted", untrusted);
                Assert.True(code == 0 && uit.Contains("Verification: OK", StringComparison.Ordinal), $"{tst}: {uit}");
            }
            finally
            {
                File.Delete(untrusted);
            }
        }
    }

    /// <summary>Het pad naar OpenSSL ≥ 3 (Homebrew, of <c>openssl</c> op het pad), of null. De LibreSSL van macOS telt niet.</summary>
    internal static string? OpenSsl3()
    {
        foreach (var kandidaat in new[] { "/opt/homebrew/opt/openssl@3/bin/openssl", "/usr/local/opt/openssl@3/bin/openssl", "/usr/bin/openssl", "openssl" })
        {
            try
            {
                if (kandidaat.StartsWith('/') && !File.Exists(kandidaat)) continue;
                var (code, uit) = Draai(kandidaat, "version");
                if (code == 0 && uit.StartsWith("OpenSSL ", StringComparison.Ordinal) && int.TryParse(uit[8..uit.IndexOf('.')], out var hoofd) && hoofd >= 3) return kandidaat;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // niet aanwezig
            }
        }

        return null;
    }

    private static (int Code, string Uit) Draai(string programma, params string[] args)
    {
        var psi = new ProcessStartInfo(programma) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var uit = p.StandardOutput.ReadToEndAsync();
        var fout = p.StandardError.ReadToEndAsync();
        p.WaitForExit(30_000);
        return (p.ExitCode, uit.Result + fout.Result);
    }

    private static string RepoRootVanTests()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, ".git"))) d = d.Parent;
        return d!.FullName;
    }
}
