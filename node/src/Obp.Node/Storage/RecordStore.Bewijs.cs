using System.Security.Cryptography;
using Obp.Core.Stempels;

namespace Obp.Node.Storage;

public sealed partial class RecordStore
{
    /// <summary>
    /// Het bewijs voor record (dev, epoch, seq) (ontwerp tijdstempels §9.1): per dienst met een geldig token over een
    /// dekkende stempel de vroegste zo'n stempel. Null als het record niet bestaat of nog door geen enkele stempel met een
    /// geldig token gedekt is.
    /// </summary>
    public Bewijs? RecordBewijs(string dev, uint epoch, ulong seq)
    {
        byte[] hash;
        using (var c = Open())
        using (var q = Cmd(c, "SELECT hash FROM records WHERE device_id=$d AND epoch=$e AND seq=$s", ("$d", dev), ("$e", (long)epoch), ("$s", (long)seq)))
        {
            if (q.ExecuteScalar() is not byte[] h) return null;
            hash = h;
        }

        var dekking = VroegsteDekkingen(dev, epoch, seq);
        var gekozen = dekking.GroupBy(d => d.Verbinding.Dienst)
            .Select(g => g.OrderBy(d => d.Verbinding.VerbintenisMs).ThenBy(d => d.Verbinding.Stempel).First())
            .Select(d => (d.Verbinding.Stempel, d.Top)).Distinct().OrderBy(x => x.Stempel).ToList();
        if (gekozen.Count == 0) return null;

        var stempels = new List<StempelBewijs>();
        var tokenIds = new List<long>();
        foreach (var (vn, top) in gekozen)
        {
            var keten = top > (long)seq ? RecordBytes(dev, epoch, (long)seq + 1, top) : [];
            var rij = Bladen(vn).Single(b => b.Soort == Blad.SoortKeten && Blad.Decode(b.Blad) is KetenBlad k && k.DeviceId == dev && k.Epoch == epoch && (long)k.Seq == top);
            stempels.Add(StempelBewijsVan(vn, rij, keten, tokenIds));
        }

        var (certs, crls) = Validatie(tokenIds);
        return new Bewijs(BewijsOnderwerp.VanRecord(dev, epoch, seq, hash), stempels, certs, crls);
    }

    /// <summary>Het bewijs voor een versie (<c>beschrijving</c> of <c>registratie</c>), of null zonder dekkende stempel met een geldig token.</summary>
    public Bewijs? VersieBewijs(string inst, string soort, int versie)
    {
        var lijst = VersieVerbindingen(inst, soort, versie);
        var gekozen = lijst.GroupBy(v => v.Dienst).Select(g => g.OrderBy(v => v.VerbintenisMs).ThenBy(v => v.Stempel).First().Stempel).Distinct().Order().ToList();
        if (gekozen.Count == 0) return null;
        var stempels = new List<StempelBewijs>();
        var tokenIds = new List<long>();
        VersieBlad? onderwerp = null;
        foreach (var vn in gekozen)
        {
            var rij = Bladen(vn).First(b => b.Soort == Blad.SoortVersie && Blad.Decode(b.Blad) is VersieBlad v && v.InstallatieId == inst && v.Versiesoort == soort &&
                (long)v.Versie == versie);
            onderwerp ??= (VersieBlad)Blad.Decode(rij.Blad);
            stempels.Add(StempelBewijsVan(vn, rij, [], tokenIds));
        }

        var (certs, crls) = Validatie(tokenIds);
        return new Bewijs(BewijsOnderwerp.VanVersie(onderwerp!), stempels, certs, crls);
    }

    private StempelBewijs StempelBewijsVan(long vn, BladRij rij, IReadOnlyList<byte[]> keten, List<long> tokenIds)
    {
        var s = Stempel(vn)!;
        var boom = Boom(vn)!;
        var deelbladen = boom.Bomen[rij.Deel];
        var deelblad = boom.Deelblad(rij.Deel);
        var boven = boom.Bomen[StempelBoom.Boven];
        BladMetPad MetPad(byte[] b) => new(b, boom.Pad(StempelBoom.Boven, boom.Index(StempelBoom.Boven, b)));
        var kop = boven.First(b => Blad.Decode(b) is KopBlad);
        var vorige = boven.FirstOrDefault(b => Blad.Decode(b) is VorigeBlad);
        var tokens = Tokens(vn).Where(t => t.Geldig).OrderBy(t => t.Id).ToList();
        tokenIds.AddRange(tokens.Select(t => t.Id));
        return new StempelBewijs(keten, rij.Blad, rij.Deel, deelbladen, boom.Pad(rij.Deel, rij.Idx), boom.Pad(StempelBoom.Boven, boom.Index(StempelBoom.Boven, deelblad)),
            MetPad(kop), vorige is null ? null : MetPad(vorige), vn, s.Kwartier, s.Wortel,
            tokens.Select(t => new BewijsToken(t.Dienst, t.Url, t.Token, t.Ontvangen)).ToList());
    }

    /// <summary>Certificaten van de tokens en per certificaat de nieuwste bewaarde CRL (uitgegeven door de uitgever ervan).</summary>
    private (IReadOnlyList<byte[]> Certificaten, IReadOnlyList<byte[]> Crls) Validatie(IEnumerable<long> tokenIds)
    {
        var certs = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var id in tokenIds.Distinct())
        {
            foreach (var der in TokenCertificaten(id)) certs.TryAdd(Convert.ToHexStringLower(SHA256.HashData(der)), der);
        }

        var crls = new List<byte[]>();
        foreach (var (hash, _) in certs)
        {
            if (Crls(Convert.FromHexString(hash)).FirstOrDefault() is { } crl && !crls.Any(x => x.AsSpan().SequenceEqual(crl))) crls.Add(crl);
        }

        return (certs.Values.ToList(), crls);
    }

    private List<byte[]> RecordBytes(string dev, uint epoch, long van, long tot)
    {
        using var c = Open();
        using var q = Cmd(c, "SELECT bytes FROM records WHERE device_id=$d AND epoch=$e AND seq BETWEEN $a AND $b ORDER BY seq",
            ("$d", dev), ("$e", (long)epoch), ("$a", van), ("$b", tot));
        using var rd = q.ExecuteReader();
        var l = new List<byte[]>();
        while (rd.Read()) l.Add((byte[])rd[0]);
        return l;
    }
}
