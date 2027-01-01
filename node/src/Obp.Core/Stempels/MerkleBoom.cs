using System.Security.Cryptography;

namespace Obp.Core.Stempels;

/// <summary>Een RFC 9162-inclusiebewijs: positie van het blad, aantal bladen en de broerhashes van onder naar boven.</summary>
public sealed record InclusieBewijs(long LeafIndex, long TreeSize, IReadOnlyList<byte[]> Pad);

/// <summary>
/// Merkle-boom volgens RFC 9162 §2.1 (ontwerp tijdstempels §3.3): <c>blad_hash = SHA-256(0x00 ‖ blad)</c>,
/// <c>knoop = SHA-256(0x01 ‖ links ‖ rechts)</c>, splitsing op de grootste macht van 2 kleiner dan n, geen verdubbeling van
/// het laatste blad. Geen eigen variant: wortel, pad en controle zijn de algoritmen uit §2.1.1, §2.1.3.1 en §2.1.3.2.
/// </summary>
public static class MerkleBoom
{
    public static byte[] BladHash(ReadOnlySpan<byte> blad)
    {
        var buf = new byte[blad.Length + 1];
        buf[0] = 0x00;
        blad.CopyTo(buf.AsSpan(1));
        return SHA256.HashData(buf);
    }

    public static byte[] KnoopHash(ReadOnlySpan<byte> links, ReadOnlySpan<byte> rechts)
    {
        Span<byte> buf = stackalloc byte[65];
        buf[0] = 0x01;
        links.CopyTo(buf[1..]);
        rechts.CopyTo(buf[33..]);
        return SHA256.HashData(buf);
    }

    /// <summary>Grootste macht van 2 strikt kleiner dan <paramref name="n"/> (n ≥ 2).</summary>
    private static int Splits(int n)
    {
        var k = 1;
        while (k << 1 < n) k <<= 1;
        return k;
    }

    /// <summary>MTH over de bladhashes. Een lege boom bestaat in OBP niet (er is altijd een kop).</summary>
    public static byte[] Wortel(IReadOnlyList<byte[]> bladHashes)
    {
        if (bladHashes.Count == 0) throw new ArgumentException("een lege boom bestaat niet", nameof(bladHashes));
        return Mth(bladHashes, 0, bladHashes.Count);
    }

    /// <summary>Wortel over de bladen zelf (gecodeerde bytes).</summary>
    public static byte[] WortelVanBladen(IReadOnlyList<byte[]> bladen) => Wortel(bladen.Select(b => BladHash(b)).ToList());

    private static byte[] Mth(IReadOnlyList<byte[]> h, int van, int n)
    {
        if (n == 1) return h[van];
        var k = Splits(n);
        return KnoopHash(Mth(h, van, k), Mth(h, van + k, n - k));
    }

    /// <summary>PATH(m, D[n]) uit RFC 9162 §2.1.3.1.</summary>
    public static InclusieBewijs Pad(IReadOnlyList<byte[]> bladHashes, int m)
    {
        if (m < 0 || m >= bladHashes.Count) throw new ArgumentOutOfRangeException(nameof(m));
        var pad = new List<byte[]>();
        PadRec(bladHashes, 0, bladHashes.Count, m, pad);
        return new InclusieBewijs(m, bladHashes.Count, pad);
    }

    private static void PadRec(IReadOnlyList<byte[]> h, int van, int n, int m, List<byte[]> pad)
    {
        if (n == 1) return;
        var k = Splits(n);
        if (m < k)
        {
            PadRec(h, van, k, m, pad);
            pad.Add(Mth(h, van + k, n - k));
        }
        else
        {
            PadRec(h, van + k, n - k, m - k, pad);
            pad.Add(Mth(h, van, k));
        }
    }

    /// <summary>
    /// Rekent de wortel uit een bladhash en een inclusiebewijs (RFC 9162 §2.1.3.2); null als het bewijs niet klopt
    /// (index buiten de boom, of een pad van de verkeerde lengte).
    /// </summary>
    public static byte[]? WortelUitPad(ReadOnlySpan<byte> bladHash, InclusieBewijs b)
    {
        if (b.LeafIndex < 0 || b.TreeSize < 1 || b.LeafIndex >= b.TreeSize) return null;
        var fn = b.LeafIndex;
        var sn = b.TreeSize - 1;
        var r = bladHash.ToArray();
        foreach (var p in b.Pad)
        {
            if (p.Length != 32 || sn == 0) return null;
            if ((fn & 1) == 1 || fn == sn)
            {
                r = KnoopHash(p, r);
                if ((fn & 1) == 0)
                {
                    while ((fn & 1) == 0 && fn != 0)
                    {
                        fn >>= 1;
                        sn >>= 1;
                    }
                }
            }
            else
            {
                r = KnoopHash(r, p);
            }

            fn >>= 1;
            sn >>= 1;
        }

        return sn == 0 ? r : null;
    }

    /// <summary>Klopt het inclusiebewijs van <paramref name="bladHash"/> tegen <paramref name="wortel"/>?</summary>
    public static bool Controleer(ReadOnlySpan<byte> bladHash, InclusieBewijs b, ReadOnlySpan<byte> wortel) =>
        WortelUitPad(bladHash, b) is { } r && r.AsSpan().SequenceEqual(wortel);
}
