namespace Obp.Core.Rekenen;

/// <summary>
/// Dag en nacht volgens ontwerp v1 §8.4: nacht = de zon staat aan begin, midden en eind van het kwartier lager dan
/// −6° op <b>elk punt van Nederland</b>, of de KNMI-instraling is ≈ 0.
/// <para><b>Methode.</b> Nederland wordt omsloten door een vast vak: breedte 50,75–53,55° N, lengte 3,35–7,25° O
/// (iets ruimer dan het land, dus meer dag en minder nacht: de veilige kant). De zonnestand komt uit het
/// NOAA-algoritme (Meeus, <i>Astronomical Algorithms</i>; declinatie en tijdsvereffening per tijdstip). Op één tijdstip
/// zijn declinatie δ en tijdsvereffening voor het hele vak gelijk; dan is
/// <c>sin h = sin φ sin δ + cos φ cos δ cos H</c> met uurhoek H, die met 1° per lengtegraad verloopt. Omdat
/// cos φ cos δ &gt; 0, is de hoogte voor elke φ het grootst bij de lengte in het vak met de kleinste |H|, en daarna
/// is <c>A sin φ + B cos φ</c> (A = sin δ, B = cos δ cos H) unimodaal in φ: maximum bij φ* = atan2(A, B) als die in
/// het vak ligt, anders op een rand. Het maximum over het vak is dus exact (op de nauwkeurigheid van het algoritme na),
/// zonder raster.</para>
/// <para><b>Nauwkeurigheid.</b> Het NOAA-algoritme geeft de zonnehoogte binnen ongeveer 0,01° voor 1800–2100;
/// breking door de atmosfeer speelt bij −6° geen rol en wordt niet toegepast. De bibliotheek eist daarom een marge:
/// nacht alleen als het maximum lager is dan −6° − <see cref="MargeGraden"/> (0,1°). Dat dekt de algoritmefout en
/// verschillen in de laatste bits van <c>Math.Sin</c> tussen platforms ruim af; vlak bij de drempel valt de uitkomst
/// zo altijd naar dag (minder correctie).</para>
/// </summary>
public static class Nacht
{
    public const double BreedteMin = 50.75;
    public const double BreedteMax = 53.55;
    public const double LengteMin = 3.35;
    public const double LengteMax = 7.25;
    public const double DrempelGraden = -6.0;
    public const double MargeGraden = 0.1;

    /// <summary>Nacht voor het kwartier dat begint op <paramref name="periodStartMs"/> (UTC, ms)?</summary>
    /// <param name="knmiInstralingNul">De KNMI-instraling was het hele kwartier ≈ 0 (optioneel). Maakt het kwartier
    /// alleen nacht als de zon aan begin, midden en eind overal in Nederland onder de horizon staat (hoogste
    /// zonnehoogte &lt; 0°); een bewolkte dag wordt zo nooit nacht (review K3, bevinding 4).</param>
    public static bool IsNacht(long periodStartMs, bool knmiInstralingNul = false)
    {
        var nacht = true;
        var onderHorizon = true;
        for (var i = 0; i <= 2; i++)
        {
            var h = MaxHoogte(periodStartMs + i * Getallen.KwartierMs / 2);
            if (h >= DrempelGraden - MargeGraden)
            {
                nacht = false;
            }

            if (h >= 0)
            {
                onderHorizon = false;
            }
        }

        return nacht || (knmiInstralingNul && onderHorizon);
    }

    /// <summary>De zon staat ergens in Nederland boven de horizon, aan begin, midden of eind van het kwartier?</summary>
    public static bool ZonOp(long periodStartMs)
    {
        for (var i = 0; i <= 2; i++)
        {
            if (MaxHoogte(periodStartMs + i * Getallen.KwartierMs / 2) > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Hoogste zonnehoogte (graden) over het vak rond Nederland op tijdstip <paramref name="tMs"/> (UTC).</summary>
    public static double MaxHoogte(long tMs)
    {
        var (decl, uurhoekBijLengte0) = Zonnestand(tMs);
        // H(λ) = H(0) + λ; zoek de lengte in het vak met de kleinste |H| (H in (−180, 180]).
        var hMin = Wikkel(uurhoekBijLengte0 + LengteMin);
        var hMax = hMin + (LengteMax - LengteMin);
        double h;
        if (hMin <= 0 && hMax >= 0)
        {
            h = 0;
        }
        else if (hMin > 0)
        {
            // H = 0 ligt westelijk van het vak; of, na omwikkeling, oostelijk (H = 360).
            h = Math.Min(hMin, Math.Abs(hMax - 360));
        }
        else
        {
            h = Math.Abs(hMax);
        }

        var d = Rad(decl);
        var a = Math.Sin(d);
        var b = Math.Cos(d) * Math.Cos(Rad(h));
        var phiStar = Graden(Math.Atan2(a, b));
        var best = double.NegativeInfinity;
        foreach (var phi in new[] { BreedteMin, BreedteMax, Math.Clamp(phiStar, BreedteMin, BreedteMax) })
        {
            var p = Rad(phi);
            best = Math.Max(best, a * Math.Sin(p) + b * Math.Cos(p));
        }

        return Graden(Math.Asin(Math.Clamp(best, -1, 1)));
    }

    /// <summary>Zonnehoogte (graden) op één punt; voor tests en controle.</summary>
    public static double Hoogte(long tMs, double breedte, double lengte)
    {
        var (decl, h0) = Zonnestand(tMs);
        var d = Rad(decl);
        var p = Rad(breedte);
        var s = Math.Sin(p) * Math.Sin(d) + Math.Cos(p) * Math.Cos(d) * Math.Cos(Rad(Wikkel(h0 + lengte)));
        return Graden(Math.Asin(Math.Clamp(s, -1, 1)));
    }

    /// <summary>Declinatie en uurhoek op lengte 0 (graden), NOAA-algoritme.</summary>
    private static (double Declinatie, double UurhoekLengte0) Zonnestand(long tMs)
    {
        var jd = tMs / 86_400_000.0 + 2440587.5;
        var t = (jd - 2451545.0) / 36525.0;
        var l0 = Mod360(280.46646 + t * (36000.76983 + t * 0.0003032));
        var m = 357.52911 + t * (35999.05029 - 0.0001537 * t);
        var e = 0.016708634 - t * (0.000042037 + 0.0000001267 * t);
        var mr = Rad(m);
        var c = Math.Sin(mr) * (1.914602 - t * (0.004817 + 0.000014 * t))
                + Math.Sin(2 * mr) * (0.019993 - 0.000101 * t)
                + Math.Sin(3 * mr) * 0.000289;
        var omega = Rad(125.04 - 1934.136 * t);
        var lambda = Rad(l0 + c - 0.00569 - 0.00478 * Math.Sin(omega));
        var eps0 = 23 + (26 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60) / 60;
        var eps = Rad(eps0 + 0.00256 * Math.Cos(omega));
        var decl = Graden(Math.Asin(Math.Sin(eps) * Math.Sin(lambda)));
        var y = Math.Tan(eps / 2) * Math.Tan(eps / 2);
        var l0r = Rad(l0);
        var eotMin = 4 * Graden(
            y * Math.Sin(2 * l0r) - 2 * e * Math.Sin(mr) + 4 * e * y * Math.Sin(mr) * Math.Cos(2 * l0r)
            - 0.5 * y * y * Math.Sin(4 * l0r) - 1.25 * e * e * Math.Sin(2 * mr));
        var minutenUtc = (tMs % 86_400_000 + 86_400_000) % 86_400_000 / 60_000.0;
        var wareZonnetijd = minutenUtc + eotMin; // op lengte 0
        return (decl, Wikkel(wareZonnetijd / 4 - 180));
    }

    private static double Rad(double g) => g * Math.PI / 180;

    private static double Graden(double r) => r * 180 / Math.PI;

    private static double Mod360(double x) => (x % 360 + 360) % 360;

    /// <summary>Naar (−180, 180].</summary>
    private static double Wikkel(double x)
    {
        var w = Mod360(x);
        return w > 180 ? w - 360 : w;
    }
}
