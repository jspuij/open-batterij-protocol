namespace Obp.Core.Stempels;

/// <summary>
/// De boom van één stempel (ontwerp tijdstempels §3.3): per deelsleutel een deelboom van keten- en versiebladen, en een
/// bovenboom met kop, vorige en één deelblad per niet-lege deelboom. Bladen per (deel)boom gesorteerd op hun gecodeerde
/// bytes (bytewise); een lege deelboom wordt weggelaten.
/// </summary>
public sealed class StempelBoom
{
    /// <summary>Deelsleutel van de bovenboom in <c>stempel_bladen.deel</c>.</summary>
    public const string Boven = "";

    private readonly Dictionary<string, List<byte[]>> _delen;
    private readonly Dictionary<string, List<byte[]>> _hashes;

    private StempelBoom(Dictionary<string, List<byte[]>> delen)
    {
        _delen = delen;
        _hashes = delen.ToDictionary(d => d.Key, d => d.Value.Select(b => MerkleBoom.BladHash(b)).ToList());
        Wortel = MerkleBoom.Wortel(_hashes[Boven]);
    }

    public byte[] Wortel { get; }

    /// <summary>Alle (deel)bomen: <see cref="Boven"/> en de deelsleutels, elk met de bladen in volgorde.</summary>
    public IReadOnlyDictionary<string, List<byte[]>> Bomen => _delen;

    /// <summary>Aantal bladen over alle niveaus (kolom <c>stempels.aantal</c>).</summary>
    public int Aantal => _delen.Values.Sum(l => l.Count);

    /// <summary>
    /// Bouwt de boom. <paramref name="bladen"/> zijn de keten- en versiebladen met hun deelsleutel; dubbele bladen worden
    /// samengevoegd (bladen zijn uniek in de boom).
    /// </summary>
    public static StempelBoom Bouw(KopBlad kop, VorigeBlad? vorige, IEnumerable<(string Deel, Blad Blad)> bladen)
    {
        var delen = new Dictionary<string, List<byte[]>>(StringComparer.Ordinal);
        foreach (var (deel, blad) in bladen)
        {
            if (deel.Length == 0) throw new ArgumentException("een deelsleutel is niet leeg");
            if (blad is not (KetenBlad or VersieBlad)) throw new ArgumentException("in een deelboom horen alleen keten- en versiebladen");
            if (!delen.TryGetValue(deel, out var l)) delen[deel] = l = [];
            l.Add(blad.Encode());
        }

        var boven = new List<byte[]> { kop.Encode() };
        if (vorige is not null) boven.Add(vorige.Encode());
        foreach (var (deel, l) in delen)
        {
            Sorteer(l);
            boven.Add(new DeelBlad(deel, MerkleBoom.WortelVanBladen(l)).Encode());
        }

        Sorteer(boven);
        delen[Boven] = boven;
        return new StempelBoom(delen);
    }

    /// <summary>Uit opgeslagen bladen (per deelsleutel, al in volgorde): voor bewijzen en controle.</summary>
    public static StempelBoom UitBladen(IReadOnlyDictionary<string, List<byte[]>> bomen) =>
        new(bomen.ToDictionary(b => b.Key, b => b.Value.ToList(), StringComparer.Ordinal));

    /// <summary>Sorteert op gecodeerde bytes en verwijdert dubbelen.</summary>
    public static void Sorteer(List<byte[]> l)
    {
        l.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
        for (var i = l.Count - 1; i > 0; i--)
        {
            if (l[i].AsSpan().SequenceEqual(l[i - 1])) l.RemoveAt(i);
        }
    }

    /// <summary>Is de lijst strikt oplopend gesorteerd (bytewise, zonder dubbelen)?</summary>
    public static bool IsGesorteerd(IReadOnlyList<byte[]> l)
    {
        for (var i = 1; i < l.Count; i++)
        {
            if (l[i - 1].AsSpan().SequenceCompareTo(l[i]) >= 0) return false;
        }

        return true;
    }

    public byte[] DeelWortel(string deel) => MerkleBoom.Wortel(_hashes[deel]);

    /// <summary>Pad van blad <paramref name="index"/> in (deel)boom <paramref name="deel"/> naar diens wortel.</summary>
    public InclusieBewijs Pad(string deel, int index) => MerkleBoom.Pad(_hashes[deel], index);

    /// <summary>Positie van een blad in een (deel)boom, of −1.</summary>
    public int Index(string deel, byte[] blad) =>
        _delen.TryGetValue(deel, out var l) ? l.FindIndex(b => b.AsSpan().SequenceEqual(blad)) : -1;

    /// <summary>Het deelblad van een deelboom in de bovenboom.</summary>
    public byte[] Deelblad(string deel) => new DeelBlad(deel, DeelWortel(deel)).Encode();
}
