namespace Obp.Core.Rekenen;

/// <summary>
/// Getallen in de rekenregels. Alle energie is in Wh als <see cref="decimal"/>: decimaal exact (0,12; 257,5;
/// 2 598,75 uit de v0-vectoren), deterministisch op elk platform en zonder afrondingsdrift bij optellen.
/// Vermenigvuldigen met η (0,85) en procenten blijft exact. Alleen een deling (verdeling naar rato, klokinterpolatie)
/// kan een oneindige breuk geven; die wordt waar ze in de pot terechtkomt naar beneden afgerond op 1 mWh
/// (<see cref="OmlaagMilli"/>), zodat afronding nooit meer correctie geeft.
/// </summary>
public static class Getallen
{
    /// <summary>Bibliotheekversie; elke berekening noemt haar (ontwerp v1 §7.5).</summary>
    public const string Versie = "1.0.0";

    /// <summary>Kwartier in ms.</summary>
    public const long KwartierMs = 900_000;

    /// <summary>Rond naar beneden af op 0,001 Wh.</summary>
    public static decimal OmlaagMilli(decimal x) => Math.Floor(x * 1000m) / 1000m;

    /// <summary>Haalt overbodige nullen achter de komma weg (1,10 → 1,1), voor stabiele JSON.</summary>
    public static decimal Normaal(decimal x) => x / 1.000000000000000000000000000000000m;

    /// <summary>Energie in Wh bij vermogen <paramref name="w"/> gedurende <paramref name="ms"/> milliseconden.</summary>
    public static decimal Wh(decimal w, decimal ms) => w * ms / 3_600_000m;
}
