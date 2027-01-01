using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Obp.Core.Records;

namespace Obp.Core.Stempels;

/// <summary>Opties van de referentieverifier.</summary>
/// <param name="GekwalificeerdeSigners">
/// Momentopname van de EU Trusted List: SHA-256 (hex, kleine letters) van TSA-certificaten met de status "granted" voor
/// gekwalificeerde tijdstempels. Null: niets is gekwalificeerd (§4.3: nooit uit een vlag in het bewijs).
/// </param>
/// <param name="ExtraCrls">CRL's die de controleur zelf heeft opgehaald (DER), naast die in de bewijzen (review A2).</param>
/// <param name="VerwachteHashes">
/// Per onderwerpsleutel (<see cref="BewijsOnderwerp.Sleutel"/>) de hash die de controleur verwacht, bijvoorbeeld van het
/// record dat hij zelf heeft; een onderwerp met een andere hash is ongeldig (review A6).
/// </param>
public sealed record VerifierOpties(IReadOnlySet<string>? GekwalificeerdeSigners = null, IReadOnlyList<byte[]>? ExtraCrls = null,
    IReadOnlyDictionary<string, byte[]>? VerwachteHashes = null);

/// <summary>Het oordeel over één token.</summary>
/// <param name="Status"><c>geldig</c>, <c>verankerd</c> (gecompromitteerde sleutel, telt met de tijd van het anker), of <c>ongeldig</c>.</param>
/// <param name="VerbintenisMs">De tijd waarmee het token telt (<c>genTime + accuracy</c>, of die van het anker), of null.</param>
/// <param name="Intrekking">
/// <c>gecontroleerd tot T</c> als voor elk certificaat onder het anker een passende CRL met <c>thisUpdate ≥ genTime</c> is
/// gezien (T is de oudste van die thisUpdates), anders <c>niet gecontroleerd</c> (review A2).
/// </param>
public sealed record TokenOordeel(long Stempel, string Dienst, DateTimeOffset? GenTime, long? AccuracyUs, string Status, string? Reden, bool Gekwalificeerd,
    long? VerbintenisMs, string Intrekking = StempelVerifier.NietGecontroleerd);

/// <summary>
/// Per onderwerp: <c>vt</c> per vertrouwde dienst en <c>vt_V</c> (null als een vertrouwde dienst ontbreekt), en de hash
/// (hex) waarover het oordeel gaat, zodat de controleur die met zijn eigen record kan vergelijken (review A6).
/// </summary>
public sealed record OnderwerpOordeel(string Onderwerp, IReadOnlyDictionary<string, long> VtPerDienst, long? VtV, bool Geldig, string Hash = "");

/// <summary>Uitkomst van <see cref="StempelVerifier.Verifieer"/>.</summary>
public sealed record VerifierUitkomst(bool Geldig, IReadOnlyList<OnderwerpOordeel> Onderwerpen, IReadOnlyList<TokenOordeel> Tokens, IReadOnlyList<string> Meldingen);

/// <summary>
/// De referentieverifier (ontwerp tijdstempels §9.4): controleert bewijzen zonder het knooppunt te vertrouwen. Per token alles
/// van §5.2 behalve de klokmarge, plus intrekking (§8.2) met de meegeleverde CRL's; per stempel keten, paden en wortel; over
/// alle stempels één hash per (device_id, epoch, seq), aansluiting van <c>vorige</c>, volgnummers, spreiding en volgorde.
/// </summary>
public static class StempelVerifier
{
    private sealed class Stempel
    {
        public required long Volgnummer;
        public required byte[] Wortel;
        public required KopBlad Kop;
        public VorigeBlad? Vorige;
        public required List<BewijsToken> Tokens;
    }

    private sealed class Tok
    {
        public required long Stempel;
        public required string StoreId;
        public required BewijsToken Bron;
        public TokenGegevens? G;
        public string Status = "ongeldig";
        public string? Reden;
        public bool Compromittering;
        public long? Vt;
        public bool Gekwalificeerd;
        public string Intrekking = NietGecontroleerd;
    }

    /// <summary>Waarde van <see cref="TokenOordeel.Intrekking"/> als niet elk certificaat met een verse CRL is gecontroleerd.</summary>
    public const string NietGecontroleerd = "niet gecontroleerd";

    /// <summary>Als hieronder, met per dienst alleen een anker (geen tussen-CA-pins).</summary>
    public static VerifierUitkomst Verifieer(IEnumerable<Bewijs> bewijzen, IReadOnlyDictionary<string, X509Certificate2> vertrouwen, VerifierOpties? opties = null) =>
        Verifieer(bewijzen, vertrouwen.ToDictionary(kv => kv.Key, kv => TsaVertrouwen.AlleenAnker(kv.Value)), opties);

    /// <param name="vertrouwen">Per dienstnaam het anker en de tussen-CA-pins die de controleur voor die dienst accepteert (<c>V</c>).</param>
    public static VerifierUitkomst Verifieer(IEnumerable<Bewijs> bewijzen, IReadOnlyDictionary<string, TsaVertrouwen> vertrouwen, VerifierOpties? opties = null)
    {
        opties ??= new VerifierOpties();
        var lijst = bewijzen.ToList();
        var meldingen = new List<string>();
        var fataal = false;

        var certs = new List<X509Certificate2>();
        var crls = new List<Crl>();
        var gezien = new HashSet<string>();
        foreach (var b in lijst)
        {
            foreach (var c in b.Certificaten)
            {
                if (!gezien.Add(Convert.ToHexString(SHA256.HashData(c)))) continue;
                try
                {
                    certs.Add(X509CertificateLoader.LoadCertificate(c));
                }
                catch (CryptographicException)
                {
                    meldingen.Add("validatie: onleesbaar certificaat overgeslagen");
                }
            }

            foreach (var c in b.Crls)
            {
                if (!gezien.Add(Convert.ToHexString(SHA256.HashData(c)))) continue;
                if (Crl.Lees(c) is { } crl) crls.Add(crl);
                else meldingen.Add("validatie: onleesbare CRL overgeslagen");
            }
        }

        foreach (var c in opties.ExtraCrls ?? [])
        {
            if (!gezien.Add(Convert.ToHexString(SHA256.HashData(c)))) continue;
            if (Crl.Lees(c) is { } crl) crls.Add(crl);
            else meldingen.Add("validatie: onleesbare CRL van de controleur overgeslagen");
        }

        // 1. Structuur per stempelbewijs; welke stempels per onderwerp tellen.
        var hashes = new Dictionary<(string, uint, ulong), byte[]>();
        var vertakt = new Dictionary<(string, uint), ulong>();
        var stempels = new Dictionary<(string, long), Stempel>();
        var perOnderwerp = new List<(Bewijs B, List<(string StoreId, long Vn)> Stempels)>();

        void Hash(string dev, uint epoch, ulong seq, byte[] h)
        {
            if (hashes.TryGetValue((dev, epoch, seq), out var oud))
            {
                if (oud.AsSpan().SequenceEqual(h)) return;
                meldingen.Add($"vertakking: twee hashes voor {dev}/{epoch}/{seq}");
                vertakt[(dev, epoch)] = Math.Min(vertakt.GetValueOrDefault((dev, epoch), ulong.MaxValue), seq);
                return;
            }

            hashes[(dev, epoch, seq)] = h;
        }

        foreach (var b in lijst)
        {
            var geteld = new List<(string, long)>();
            var o = b.Onderwerp;
            foreach (var s in b.Stempels)
            {
                // Hashes tellen voor vertakking pas als het stempelbewijs structureel klopt (review A5): een verzonnen
                // onderwerp met een kapotte stempel mag een echt bewijs niet ongeldig maken.
                var gezienHier = new List<(string, uint, ulong, byte[])>();
                var fout = Structuur(o, s, (d, e, q, h) => gezienHier.Add((d, e, q, h)), out var kop, out var vorige);
                if (fout is null)
                {
                    if (o.Soort == BewijsOnderwerp.Record) Hash(o.DeviceId!, o.Epoch, o.Seq, o.Hash);
                    foreach (var (d, e, q, h) in gezienHier) Hash(d, e, q, h);
                }

                if (fout is not null)
                {
                    meldingen.Add($"{o.Sleutel}, stempel {s.Volgnummer}: {fout}");
                    fataal = true;
                    continue;
                }

                var store = Convert.ToHexStringLower(kop!.StoreId);
                if (stempels.TryGetValue((store, s.Volgnummer), out var bestaand) && !bestaand.Wortel.AsSpan().SequenceEqual(s.Wortel))
                {
                    meldingen.Add($"stempel {s.Volgnummer} van {store}: twee verschillende wortels");
                    fataal = true;
                    continue;
                }

                if (bestaand is null)
                {
                    stempels[(store, s.Volgnummer)] = new Stempel { Volgnummer = s.Volgnummer, Wortel = s.Wortel, Kop = kop, Vorige = vorige, Tokens = [.. s.Tokens] };
                }
                else
                {
                    // Vereniging van de tokens uit alle bewijzen van dezelfde stempel (review A5).
                    foreach (var t in s.Tokens.Where(t => !bestaand.Tokens.Any(x => x.Token.AsSpan().SequenceEqual(t.Token)))) bestaand.Tokens.Add(t);
                }

                geteld.Add((store, s.Volgnummer));
            }

            perOnderwerp.Add((b, geteld));
        }

        // 2. Per token (één keer per tokenhash): §5.2 zonder klokmarge, en intrekking (§8.2).
        var tokens = new Dictionary<string, Tok>();
        foreach (var ((store, vn), s) in stempels)
        {
            foreach (var t in s.Tokens)
            {
                var tok = new Tok { Stempel = vn, StoreId = store, Bron = t };
                if (!vertrouwen.TryGetValue(t.Dienst, out var anker))
                {
                    tok.Reden = "dienst niet vertrouwd";
                    tokens[$"{store}/{vn}/{t.Dienst}/{tokens.Count}"] = tok;
                    continue;
                }

                var u = TokenControle.Controleer(t.Token, s.Wortel, anker, certs);
                if (u.Gegevens is not { } g)
                {
                    tok.Reden = u.Fout;
                    tokens[$"{store}/{vn}/{t.Dienst}/{tokens.Count}"] = tok;
                    continue;
                }

                tok.G = g;
                var sleutel = Convert.ToHexStringLower(g.Tokenhash);
                if (tokens.ContainsKey(sleutel)) continue;
                tokens[sleutel] = tok;
                var (intrek, compromis, tot) = Intrekking(g, crls);
                if (tot is { } gt) tok.Intrekking = $"gecontroleerd tot {gt.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
                else meldingen.Add($"stempel {vn}, {t.Dienst}: intrekking niet gecontroleerd (geen passende CRL van na genTime)");
                if (compromis)
                {
                    tok.Compromittering = true;
                    tok.Reden = intrek;
                }
                else if (intrek is not null)
                {
                    tok.Reden = intrek;
                }
                else
                {
                    tok.Status = "geldig";
                    tok.Vt = g.VerbintenisMs;
                }

                tok.Gekwalificeerd = g.QcStatement && opties.GekwalificeerdeSigners?.Contains(Convert.ToHexStringLower(g.SignerHash)) == true;
            }
        }

        // 2b. Volgorde, vóór de verankering (review A5): een token van n mag niet vóór genTime − accuracy van een token in
        //     zijn vorige-blad liggen. Zo'n token telt niet, en kan dus ook geen gecompromitteerd token verankeren.
        foreach (var ((store, vn), s) in stempels)
        {
            if (s.Vorige is null) continue;
            var vorigeTokens = tokens.Values.Where(x => x.StoreId == store && x.G is not null && s.Vorige.Tokenhashes.Any(h => h.AsSpan().SequenceEqual(x.G.Tokenhash))).ToList();
            foreach (var a in tokens.Values.Where(x => x.StoreId == store && x.Stempel == vn && x.G is not null && x.Status == "geldig"))
            {
                var eind = a.G!.VerbintenisMs;
                if (vorigeTokens.Any(p => eind < p.G!.GenTimeMs - StempelConstanten.AccuracyUs(p.G.AccuracyUs) / 1000))
                {
                    meldingen.Add($"stempel {vn}: token van {a.Bron.Dienst} ligt vóór een token van zijn voorganger; telt niet");
                    a.Status = "ongeldig";
                    a.Reden = "volgorde";
                    a.Vt = null;
                }
            }
        }

        // 3. Verankering van tokens met een gecompromitteerde sleutel: tokenhash in het vorige-blad van een latere stempel met een
        //    geldig token van een andere, niet gecompromitteerde dienst. Die tijd telt dan.
        foreach (var (sleutel, tok) in tokens.Where(x => x.Value.Compromittering))
        {
            var hash = tok.G!.Tokenhash;
            long? beste = null;
            foreach (var ((store, vn), s) in stempels)
            {
                if (store != tok.StoreId || vn <= tok.Stempel || s.Vorige is null || !s.Vorige.Tokenhashes.Any(h => h.AsSpan().SequenceEqual(hash))) continue;
                foreach (var a in tokens.Values.Where(x => x.StoreId == store && x.Stempel == vn && x.Status == "geldig" && x.Bron.Dienst != tok.Bron.Dienst))
                {
                    beste = beste is { } bb ? Math.Min(bb, a.Vt!.Value) : a.Vt;
                }
            }

            if (beste is { } v)
            {
                tok.Status = "verankerd";
                tok.Vt = v;
            }
        }

        // 4. Over alle stempels: aansluiting, volgnummers, spreiding, volgorde.
        foreach (var store in stempels.Keys.Select(k => k.Item1).Distinct())
        {
            var vns = stempels.Keys.Where(k => k.Item1 == store).Select(k => k.Item2).Order().ToList();
            for (var i = 1; i < vns.Count; i++)
            {
                if (vns[i] != vns[i - 1] + 1) meldingen.Add($"store {store}: stempels {vns[i - 1] + 1}…{vns[i] - 1} ontbreken in de bewijzen (geen fout bij een losse selectie)");
            }

            foreach (var vn in vns)
            {
                var s = stempels[(store, vn)];
                if (stempels.TryGetValue((store, vn - 1), out var voor))
                {
                    if (s.Vorige is null || !s.Vorige.Wortel.AsSpan().SequenceEqual(voor.Wortel))
                    {
                        meldingen.Add($"stempel {vn}: vorige-blad sluit niet aan op stempel {vn - 1}");
                        fataal = true;
                    }
                    else
                    {
                        foreach (var t in tokens.Values.Where(x => x.StoreId == store && x.Stempel == vn - 1 && x.G is not null))
                        {
                            if (!s.Vorige.Tokenhashes.Any(h => h.AsSpan().SequenceEqual(t.G!.Tokenhash)))
                            {
                                meldingen.Add($"stempel {vn}: token van {t.Bron.Dienst} op stempel {vn - 1} staat niet in het vorige-blad");
                            }
                        }
                    }
                }

                var eigen = tokens.Values.Where(x => x.StoreId == store && x.Stempel == vn && x.G is not null).ToList();
                foreach (var a in eigen)
                {
                    foreach (var b in eigen.Where(b => string.CompareOrdinal(b.Bron.Dienst, a.Bron.Dienst) > 0))
                    {
                        var venster = StempelConstanten.HerpogingMaxS * 1000 + (StempelConstanten.AccuracyUs(a.G!.AccuracyUs) + StempelConstanten.AccuracyUs(b.G!.AccuracyUs)) / 1000;
                        if (Math.Abs(a.G.GenTimeMs - b.G.GenTimeMs) > venster)
                        {
                            meldingen.Add($"stempel {vn}: genTime van {a.Bron.Dienst} en {b.Bron.Dienst} liggen verder uiteen dan HERPOGING_MAX plus accuracies");
                        }
                    }
                }

            }

            var stores = stempels.Keys.Select(k => k.Item1).Distinct().Count();
            if (stores > 1 && store == stempels.Keys.First().Item1) meldingen.Add($"meer dan één store_id ({stores}): herstel van het knooppunt (§8.1)");
        }

        // 5. Per onderwerp: vt per dienst en vt_V.
        var onderwerpen = new List<OnderwerpOordeel>();
        foreach (var (b, geteld) in perOnderwerp)
        {
            var vt = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (var t in tokens.Values.Where(x => x.Vt is not null && geteld.Contains((x.StoreId, x.Stempel))))
            {
                vt[t.Bron.Dienst] = vt.TryGetValue(t.Bron.Dienst, out var oud) ? Math.Min(oud, t.Vt!.Value) : t.Vt!.Value;
            }

            long? vtV = vertrouwen.Count > 0 && vertrouwen.Keys.All(vt.ContainsKey) ? vertrouwen.Keys.Max(d => vt[d]) : null;
            var o = b.Onderwerp;
            var takOk = o.Soort != BewijsOnderwerp.Record || !vertakt.TryGetValue((o.DeviceId!, o.Epoch), out var vanaf) || o.Seq < vanaf;
            if (!takOk) meldingen.Add($"{o.Sleutel}: ongeldig door een vertakking");
            var hashOk = opties.VerwachteHashes?.TryGetValue(o.Sleutel, out var verwacht) != true || verwacht!.AsSpan().SequenceEqual(o.Hash);
            if (!hashOk) meldingen.Add($"{o.Sleutel}: hash wijkt af van de verwachte hash");
            var ok = takOk && hashOk;
            onderwerpen.Add(new OnderwerpOordeel(o.Sleutel, vt, ok ? vtV : null, ok && vtV is not null, Convert.ToHexStringLower(o.Hash)));
        }

        var oordelen = tokens.Values.OrderBy(t => t.StoreId).ThenBy(t => t.Stempel).ThenBy(t => t.Bron.Dienst, StringComparer.Ordinal)
            .Select(t => new TokenOordeel(t.Stempel, t.Bron.Dienst, t.G?.GenTime, t.G?.AccuracyUs, t.Status, t.Reden, t.Gekwalificeerd, t.Vt, t.Intrekking)).ToList();
        return new VerifierUitkomst(!fataal && onderwerpen.Count > 0 && onderwerpen.All(o => o.Geldig), onderwerpen, oordelen, meldingen);
    }

    /// <summary>Keten, blad, deelboom, paden en kop/vorige van één stempelbewijs; null als alles klopt.</summary>
    private static string? Structuur(BewijsOnderwerp o, StempelBewijs s, Action<string, uint, ulong, byte[]> hash, out KopBlad? kop, out VorigeBlad? vorige)
    {
        kop = null;
        vorige = null;
        Blad blad;
        try
        {
            blad = Blad.Decode(s.Blad);
            kop = Blad.Decode(s.Kop.Blad) as KopBlad;
            vorige = s.Vorige is null ? null : Blad.Decode(s.Vorige.Blad) as VorigeBlad;
        }
        catch (StempelFormaatException e)
        {
            return e.Message;
        }

        if (kop is null) return "kopblad ontbreekt";
        if (s.Vorige is not null && vorige is null) return "vorige-blad heeft de verkeerde soort";
        if (kop.Volgnummer != (ulong)s.Volgnummer || kop.Kwartier != (ulong)s.Kwartier) return "kopblad past niet bij volgnummer of kwartier";
        if (kop.Formaat != StempelConstanten.KopFormaat) return $"onbekend kopformaat {kop.Formaat}";
        if (vorige is not null && vorige.Volgnummer + 1 != (ulong)s.Volgnummer) return "vorige-blad noemt niet het vorige volgnummer";
        if (vorige is null && s.Volgnummer != 1) return "vorige-blad ontbreekt";

        // Onderwerp → blad.
        if (o.Soort == BewijsOnderwerp.Record)
        {
            var h = o.Hash;
            var seq = o.Seq;
            foreach (var bytes in s.Keten)
            {
                var d = ObpDecoder.Decode(bytes);
                if (d.Envelope is not { } env) return "onleesbaar record in de keten";
                if (env.DeviceId != o.DeviceId || env.Epoch != o.Epoch || env.Seq != seq + 1) return "record in de keten hoort niet bij het onderwerp";
                if (!env.PrevHash.AsSpan().SequenceEqual(h)) return $"keten breekt bij seq {env.Seq}";
                seq = env.Seq;
                h = d.Hash;
                hash(env.DeviceId, env.Epoch, env.Seq, h);
            }

            if (blad is not KetenBlad kb || kb.DeviceId != o.DeviceId || kb.Epoch != o.Epoch || kb.Seq != seq || !kb.Recordhash.AsSpan().SequenceEqual(h))
            {
                return "ketenblad past niet bij de keten";
            }

            hash(kb.DeviceId, kb.Epoch, kb.Seq, kb.Recordhash);
        }
        else
        {
            if (s.Keten.Count > 0) return "een versiebewijs heeft geen keten";
            if (blad is not Obp.Core.Stempels.VersieBlad || !s.Blad.AsSpan().SequenceEqual(VerwachtVersieblad(o).Encode())) return "versieblad past niet bij het onderwerp";
        }

        // Blad → deelwortel → wortel.
        if (!StempelBoom.IsGesorteerd(s.Deelbladen)) return "deelbladen niet gesorteerd";
        var idx = s.Deelbladen.ToList().FindIndex(x => x.AsSpan().SequenceEqual(s.Blad));
        if (idx < 0 || s.PadDeel.LeafIndex != idx || s.PadDeel.TreeSize != s.Deelbladen.Count) return "blad niet in de deelboom";
        var deelwortel = MerkleBoom.WortelVanBladen(s.Deelbladen);
        if (!MerkleBoom.Controleer(MerkleBoom.BladHash(s.Blad), s.PadDeel, deelwortel)) return "pad blad → deelwortel klopt niet";
        if (s.Deelsleutel == StempelBoom.Boven) return "blad in de bovenboom";
        if (o.Soort == BewijsOnderwerp.Versie && s.Deelsleutel != o.InstallatieId) return "versieblad in een andere deelboom";
        var deelblad = new DeelBlad(s.Deelsleutel, deelwortel).Encode();
        if (!MerkleBoom.Controleer(MerkleBoom.BladHash(deelblad), s.PadBoven, s.Wortel)) return "pad deelblad → wortel klopt niet";
        if (!MerkleBoom.Controleer(MerkleBoom.BladHash(s.Kop.Blad), s.Kop.Pad, s.Wortel)) return "pad kopblad → wortel klopt niet";
        if (s.Vorige is not null && !MerkleBoom.Controleer(MerkleBoom.BladHash(s.Vorige.Blad), s.Vorige.Pad, s.Wortel)) return "pad vorige-blad → wortel klopt niet";

        // Posities in de bovenboom (review A3): alle paden over dezelfde boom van n bladen; de bladen zijn bytegewijs
        // gesorteerd en door de CBOR-mapkoppen (deel A3, vorige A4, kop A7) staat kop altijd op n−1, vorige op n−2 en elk
        // deelblad daarvoor. Zonder deze eis kan één wortel twee kopbladen dragen.
        var n = s.PadBoven.TreeSize;
        if (s.Kop.Pad.TreeSize != n || (s.Vorige is not null && s.Vorige.Pad.TreeSize != n)) return "paden in de bovenboom hebben verschillende boomgroottes";
        if (s.Kop.Pad.LeafIndex != n - 1) return "kopblad staat niet als laatste in de bovenboom";
        var deelGrens = n - 1;
        if (s.Vorige is not null)
        {
            if (s.Vorige.Pad.LeafIndex != n - 2) return "vorige-blad staat niet direct voor het kopblad";
            deelGrens = n - 2;
        }

        if (s.PadBoven.LeafIndex >= deelGrens) return "deelblad staat na vorige- of kopblad";
        return null;
    }

    private static VersieBlad VerwachtVersieblad(BewijsOnderwerp o) => new(o.InstallatieId!, o.Versiesoort!, o.VersieNummer, o.Hash, o.GeldigVanaf, o.DeviceId);

    /// <summary>
    /// Intrekking (§8.2, review A2) over de gevalideerde keten van het token: voor elk certificaat onder het anker tellen alleen
    /// CRL's die door het echte volgende ketenelement zijn ondertekend (naam én handtekening) en die passen (geen delta-CRL,
    /// passende issuingDistributionPoint, geen onbekende kritieke extensies). Een intrekking zonder compromittering telt alleen
    /// als ze op of vóór genTime ligt. Geeft (reden, compromittering, gecontroleerd tot): het laatste is de oudste van de
    /// nieuwste thisUpdates per certificaat, en alleen gezet als die voor elk certificaat op of na genTime ligt.
    /// </summary>
    private static (string? Reden, bool Compromittering, DateTimeOffset? GecontroleerdTot) Intrekking(TokenGegevens g, IReadOnlyList<Crl> crls)
    {
        DateTimeOffset? tot = DateTimeOffset.MaxValue;
        string? reden = null;
        for (var i = 0; i + 1 < g.Keten.Count; i++)
        {
            var c = g.Keten[i];
            var uitgever = g.Keten[i + 1];
            var passend = crls.Where(x => x.IsVan(uitgever) && x.PastNiet(c, isCa: i > 0) is null).ToList();
            var vers = passend.Where(x => x.ThisUpdate >= g.GenTime).Select(x => x.ThisUpdate).DefaultIfEmpty().Max();
            if (vers == default) tot = null;
            else if (tot is { } t && vers < t) tot = vers;

            foreach (var crl in passend)
            {
                if (crl.Van(c) is not { } r) continue;
                if (Crl.IsCompromittering(r.Reden)) return ($"sleutel ingetrokken ({r.Reden}) van {c.Subject}", true, null);
                if (r.Datum <= g.GenTime) reden ??= $"ingetrokken op {r.Datum:O}, vóór genTime ({r.Reden})";
            }
        }

        if (tot == DateTimeOffset.MaxValue) tot = null;
        return (reden, false, tot);
    }
}
