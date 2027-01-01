using System.Security.Cryptography;
using Obp.Core.Cbor;

namespace Obp.Core.Stempels;

/// <summary>Fout in een blad of bewijs (verkeerde vorm, onbekende soort, niet-canonieke CBOR).</summary>
public sealed class StempelFormaatException(string message) : Exception(message);

/// <summary>
/// Een blad van de stempelboom (ontwerp tijdstempels §3.2): een deterministische CBOR-map met uint-sleutels, sleutel 0 is
/// de soort. De codering is het formaat; de C#-vorm is alleen een hulpmiddel.
/// </summary>
public abstract record Blad
{
    public const string SoortKop = "kop", SoortVorige = "vorige", SoortDeel = "deel", SoortKeten = "keten", SoortVersie = "versie";

    public abstract string Soort { get; }

    protected abstract IEnumerable<(ulong K, CborNode V)> Velden();

    /// <summary>Canonieke CBOR van het blad.</summary>
    public byte[] Encode()
    {
        var entries = new List<KeyValuePair<CborNode, CborNode>> { new(new CUInt(0), new CText(Soort)) };
        entries.AddRange(Velden().Select(v => new KeyValuePair<CborNode, CborNode>(new CUInt(v.K), v.V)));
        return CborTree.Write(new CMap(entries));
    }

    /// <summary><c>SHA-256(0x00 ‖ CBOR(blad))</c>.</summary>
    public byte[] BladHash() => MerkleBoom.BladHash(Encode());

    /// <summary>Leest een blad; gooit <see cref="StempelFormaatException"/> bij elke afwijking van het formaat.</summary>
    public static Blad Decode(ReadOnlyMemory<byte> bytes)
    {
        CborNode root;
        try
        {
            root = CborTree.Read(bytes);
        }
        catch (CborRejectException e)
        {
            throw new StempelFormaatException($"blad: {e.Message}");
        }

        if (root is not CMap m) throw new StempelFormaatException("blad is geen map");
        var v = new Dictionary<ulong, CborNode>();
        foreach (var (k, val) in m.Entries)
        {
            if (k is not CUInt u) throw new StempelFormaatException("bladsleutel is geen uint");
            v[u.Value] = val;
        }

        var soort = v.GetValueOrDefault(0ul) as CText ?? throw new StempelFormaatException("blad zonder soort");
        Blad b = soort.Value switch
        {
            SoortKop => new KopBlad(Bytes(v, 2, 16), U(v, 3), U(v, 4), U(v, 5), Lijst(v, 6).Select(x => Tekst(x)).ToList(), U(v, 1)),
            SoortVorige => new VorigeBlad(U(v, 1), Bytes(v, 2, 32), Lijst(v, 3).Select(x => BytesVan(x, 32)).ToList()),
            SoortDeel => new DeelBlad(Tekst(v, 1), Bytes(v, 2, 32)),
            SoortKeten => new KetenBlad(Tekst(v, 1), U(v, 2) <= uint.MaxValue ? (uint)U(v, 2) : throw new StempelFormaatException("blad: epoch te groot"),
                U(v, 3), Bytes(v, 4, 32)),
            SoortVersie => new VersieBlad(Tekst(v, 1), Tekst(v, 2), U(v, 3), Bytes(v, 4, 32), U(v, 5),
                v.ContainsKey(6) ? Tekst(v, 6) : null),
            _ => throw new StempelFormaatException($"onbekende bladsoort '{soort.Value}'"),
        };

        // Alleen de sleutels van de soort, en de codering moet exact terugkomen (gesorteerde lijsten, juiste vorm).
        if (!b.Encode().AsSpan().SequenceEqual(bytes.Span)) throw new StempelFormaatException($"blad {soort.Value}: onbekende sleutels of niet de canonieke vorm");
        return b;
    }

    private static ulong U(Dictionary<ulong, CborNode> v, ulong k) =>
        v.GetValueOrDefault(k) is CUInt u ? u.Value : throw new StempelFormaatException($"blad: sleutel {k} is geen uint");

    private static string Tekst(Dictionary<ulong, CborNode> v, ulong k) => Tekst(v.GetValueOrDefault(k));

    private static string Tekst(CborNode? n) => n is CText t ? t.Value : throw new StempelFormaatException("blad: tekst verwacht");

    private static byte[] Bytes(Dictionary<ulong, CborNode> v, ulong k, int len) => BytesVan(v.GetValueOrDefault(k), len);

    private static byte[] BytesVan(CborNode? n, int len) =>
        n is CBytes b && b.Value.Length == len ? b.Value : throw new StempelFormaatException($"blad: {len} bytes verwacht");

    private static IReadOnlyList<CborNode> Lijst(Dictionary<ulong, CborNode> v, ulong k) =>
        v.GetValueOrDefault(k) is CArray a ? a.Items : throw new StempelFormaatException($"blad: sleutel {k} is geen lijst");

    protected static int BytewiseVergelijk(byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b);
}

/// <summary>Kopblad: formaat, <c>store_id</c>, volgnummer, kwartier (<c>q_einde</c>, s), bouwtijd (ms) en de primaire diensten.</summary>
public sealed record KopBlad(byte[] StoreId, ulong Volgnummer, ulong Kwartier, ulong BouwtijdMs, IReadOnlyList<string> Primair, ulong Formaat = StempelConstanten.KopFormaat)
    : Blad
{
    public override string Soort => SoortKop;

    protected override IEnumerable<(ulong, CborNode)> Velden() =>
    [
        (1, new CUInt(Formaat)), (2, new CBytes(StoreId)), (3, new CUInt(Volgnummer)), (4, new CUInt(Kwartier)), (5, new CUInt(BouwtijdMs)),
        (6, new CArray(Primair.Order(StringComparer.Ordinal).Select(p => (CborNode)new CText(p)).ToList())),
    ];
}

/// <summary>Vorige: volgnummer en wortel van de direct voorafgaande stempel, en de hashes van al diens tokens (gesorteerd).</summary>
public sealed record VorigeBlad(ulong Volgnummer, byte[] Wortel, IReadOnlyList<byte[]> Tokenhashes) : Blad
{
    public override string Soort => SoortVorige;

    protected override IEnumerable<(ulong, CborNode)> Velden()
    {
        var gesorteerd = Tokenhashes.ToList();
        gesorteerd.Sort(BytewiseVergelijk);
        return [(1, new CUInt(Volgnummer)), (2, new CBytes(Wortel)), (3, new CArray(gesorteerd.Select(h => (CborNode)new CBytes(h)).ToList()))];
    }
}

/// <summary>Deelblad in de bovenboom: deelsleutel en deelwortel.</summary>
public sealed record DeelBlad(string Deelsleutel, byte[] Deelwortel) : Blad
{
    public override string Soort => SoortDeel;

    protected override IEnumerable<(ulong, CborNode)> Velden() => [(1, new CText(Deelsleutel)), (2, new CBytes(Deelwortel))];
}

/// <summary>Ketenblad: de top van een eiland (<c>device_id</c>, epoch, <c>seq</c>, recordhash).</summary>
public sealed record KetenBlad(string DeviceId, uint Epoch, ulong Seq, byte[] Recordhash) : Blad
{
    public override string Soort => SoortKeten;

    protected override IEnumerable<(ulong, CborNode)> Velden() =>
        [(1, new CText(DeviceId)), (2, new CUInt(Epoch)), (3, new CUInt(Seq)), (4, new CBytes(Recordhash))];
}

/// <summary>
/// Versieblad: installatie-id, <c>"beschrijving"</c> of <c>"registratie"</c>, versie, SHA-256 van de CBOR, <c>geldig_vanaf</c>
/// en, alleen bij de impliciete beschrijving, het <c>device_id</c> dat de plaatshouder vervangt (§7.4).
/// </summary>
public sealed record VersieBlad(string InstallatieId, string Versiesoort, ulong Versie, byte[] Hash, ulong GeldigVanaf, string? DeviceId = null) : Blad
{
    public const string Beschrijving = "beschrijving", Registratie = "registratie";

    public override string Soort => SoortVersie;

    protected override IEnumerable<(ulong, CborNode)> Velden()
    {
        var l = new List<(ulong, CborNode)>
        {
            (1, new CText(InstallatieId)), (2, new CText(Versiesoort)), (3, new CUInt(Versie)), (4, new CBytes(Hash)), (5, new CUInt(GeldigVanaf)),
        };
        if (DeviceId is not null) l.Add((6, new CText(DeviceId)));
        return l;
    }
}

/// <summary>Hulpjes rond tokens en stempelhashes.</summary>
public static class Stempelhash
{
    /// <summary>
    /// Stempelhash (§4.4): SHA-256 van het <c>vorige</c>-blad dat naar deze stempel zou wijzen (volgnummer, wortel,
    /// tokenhashes). Voor de daghaak; niet in de kwartierketen.
    /// </summary>
    public static byte[] Van(ulong volgnummer, byte[] wortel, IReadOnlyList<byte[]> tokenhashes) =>
        SHA256.HashData(new VorigeBlad(volgnummer, wortel, tokenhashes).Encode());
}
