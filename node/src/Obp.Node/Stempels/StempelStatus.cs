using Obp.Node.Storage;

namespace Obp.Node.Stempels;

/// <summary>Per dienst: laatste geldige token, foutreeks en klokafwijking (ontwerp tijdstempels §6.4, §9.2).</summary>
/// <param name="LaatsteGeldig">genTime (Unix-ms) van het laatste geldige token, of null.</param>
/// <param name="Foutreeks">Aantal laatste stempels op rij zonder geldig token van deze dienst.</param>
/// <param name="KlokAfwijkingMs">
/// Mediaan over de laatste 24 h van de afstand van genTime tot het venster [eigen verzendmoment, ontvangst] (review B16), of null.
/// </param>
public sealed record DienstStatus(string Naam, string Rol, string Url, long? LaatsteGeldig, long? LaatsteStempel, int Foutreeks, long? KlokAfwijkingMs);

/// <summary>Stempels per dag (UTC).</summary>
public sealed record DagStatus(string Dag, int Stempels, int Geslaagd, int Mislukt, int Gedeeltelijk);

/// <summary>Antwoord van <c>GET /v1/stempels/status</c> en <c>stempels status</c>.</summary>
/// <param name="Fout">Waarom er niet gestempeld wordt terwijl stempels aan staan (geen primaire dienst, klokafwijking), of null.</param>
public sealed record StempelStatusUit(bool Aan, string? Melding, bool OoitGeslaagd, long? LaatsteVolgnummer, IReadOnlyList<DienstStatus> Diensten,
    IReadOnlyList<DagStatus> Dagen, IReadOnlyList<string> Waarschuwingen, string? Fout = null);

/// <summary>Een aantoonbare klokafwijking (review B2, B3).</summary>
/// <param name="Achter">De klok staat vóór de laatste stempel of het laatste geldige token: niets doen tot hij voorbij is.</param>
public sealed record KlokPauze(bool Achter, string Reden);

public static class StempelStatusBerekening
{
    /// <summary>Tot wanneer (Unix-ms) een stempel loopt (zoals <see cref="StempelPlanner.DeadlineMs"/>).</summary>
    public static long DeadlineMs(StempelInfo s, int vertragingS)
    {
        var spreiding = StempelPlanner.SpreidingVan(s.StoreId);
        return Math.Min((s.Kwartier + 900 + vertragingS + spreiding) * 1000, s.GebouwdOp + (900 + spreiding) * 1000);
    }

    /// <summary>
    /// Afstand (ms, met teken) van genTime tot het venster [<paramref name="verzondenMs"/>, <paramref name="ontvangenMs"/>]: 0 als
    /// genTime erin ligt, negatief als genTime vóór het verzenden ligt (review B16).
    /// </summary>
    public static long Afwijking(long genTimeMs, long verzondenMs, long ontvangenMs) =>
        genTimeMs < verzondenMs ? genTimeMs - verzondenMs : genTimeMs > ontvangenMs ? genTimeMs - ontvangenMs : 0;

    /// <summary>
    /// Is er een aantoonbare klokafwijking (review B2, B3)? De klok staat vóór de bouwtijd van de laatste stempel of meer dan de
    /// klokmarge vóór het laatste geldige token (<see cref="KlokPauze.Achter"/>), of het laatst ontvangen token is afwijkend
    /// en er is sindsdien (<paramref name="hersteldOpMs"/>) geen klokcontrole geslaagd.
    /// </summary>
    public static KlokPauze? KlokPauze(RecordStore store, StempelOpties opties, long nuMs, long hersteldOpMs)
    {
        if (store.LaatsteStempel() is { } l && nuMs < l.GebouwdOp)
        {
            // Met een geldig token was de bouwtijd echt (binnen de klokmarge): de klok staat nu achter. Zonder geldig token is
            // de stempel waarschijnlijk gebouwd terwijl de klok vooruit stond; die is opgegeven en een klokcontrole beslist.
            if (store.Tokens(l.Volgnummer).Any(t => t.Geldig))
            {
                return new KlokPauze(true, $"de klok van het knooppunt staat vóór de bouwtijd van stempel {l.Volgnummer} " +
                                           $"({DateTimeOffset.FromUnixTimeMilliseconds(l.GebouwdOp):u}); stempelen gepauzeerd tot de klok daar voorbij is");
            }

            return new KlokPauze(false, $"stempel {l.Volgnummer} is gebouwd op {DateTimeOffset.FromUnixTimeMilliseconds(l.GebouwdOp):u}, later dan de klok nu " +
                                        "aangeeft, en heeft geen geldig token; hij is opgegeven en er komt een nieuwe stempel zodra een klokcontrole klopt");
        }

        if (store.LaatsteToken(alleenGeldig: true) is { } g && nuMs < g.GenTime - opties.KlokMargeS * 1000L)
        {
            return new KlokPauze(true, $"de klok van het knooppunt staat meer dan {opties.KlokMargeS} s vóór het laatste geldige token van {g.Dienst} " +
                                       $"({DateTimeOffset.FromUnixTimeMilliseconds(g.GenTime):u}); stempelen gepauzeerd");
        }

        if (store.LaatsteToken(alleenGeldig: false) is { Status: "afwijkend" } a && a.Ontvangen > hersteldOpMs)
        {
            var ms = Afwijking(a.GenTime, a.Verzonden, a.Ontvangen);
            return new KlokPauze(false, $"klokafwijking: {a.Dienst} gaf op stempel {a.Volgnummer} een genTime die {ms / 1000} s afwijkt van de klok van het " +
                                        "knooppunt; geen nieuwe stempels tot een klokcontrole klopt (controleer NTP)");
        }

        return null;
    }

    public static StempelStatusUit Bereken(RecordStore store, StempelOpties opties, IReadOnlyList<string> extraWaarschuwingen, long nuMs, string? fout = null)
    {
        var dag = 86_400L;
        var nuS = nuMs / 1000;
        var stempels = store.Stempels(nuS - 7 * dag - 900, nuS + 900);
        var tokens = stempels.ToDictionary(s => s.Volgnummer, s => store.Tokens(s.Volgnummer));
        var waarschuwingen = new List<string>(extraWaarschuwingen);

        var diensten = new List<DienstStatus>();
        foreach (var d in opties.Diensten)
        {
            long? laatste = null, laatsteVn = null;
            var reeks = 0;
            var reeksKlaar = false;
            var afwijkingen = new List<long>();
            foreach (var s in stempels.OrderByDescending(s => s.Volgnummer))
            {
                var eigen = tokens[s.Volgnummer].Where(t => t.Dienst == d.Naam && t.Geldig).ToList();
                if (eigen.Count == 0)
                {
                    if (!reeksKlaar && d.Rol is DienstRol.Primair or DienstRol.Extra) reeks++;
                    continue;
                }

                reeksKlaar = true;
                laatste ??= eigen.Max(t => t.GenTime);
                laatsteVn ??= s.Volgnummer;
                if (s.GebouwdOp >= nuMs - dag * 1000) afwijkingen.AddRange(eigen.Select(t => Afwijking(t.GenTime, t.Verzonden, t.Ontvangen)));
            }

            long? mediaan = afwijkingen.Count == 0 ? null : afwijkingen.Order().ElementAt(afwijkingen.Count / 2);
            if (mediaan is { } m && Math.Abs(m) > 2000)
            {
                waarschuwingen.Add($"{d.Naam}: genTime ligt {m} ms buiten [verzonden, ontvangen] (mediaan 24 h); controleer de klok van het knooppunt");
            }

            diensten.Add(new DienstStatus(d.Naam, d.RolNaam, d.Url, laatste, laatsteVn, reeks, mediaan));
        }

        var dagen = stempels.GroupBy(s => DateTimeOffset.FromUnixTimeSeconds(s.Kwartier).UtcDateTime.ToString("yyyy-MM-dd"))
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var st = g.Select(s => RecordStore.StempelStatus(s, tokens[s.Volgnummer], nuMs, DeadlineMs(s, opties.VertragingS))).ToList();
                return new DagStatus(g.Key, st.Count, st.Count(x => x.Status == "geslaagd"), st.Count(x => x.Status == "mislukt"),
                    st.Count(x => x.Gedeeltelijk && x.Status != "bezig"));
            }).ToList();

        return new StempelStatusUit(opties.StaatAan, fout ?? opties.Melding, store.OoitGeslaagd(), store.LaatsteStempel()?.Volgnummer, diensten, dagen,
            waarschuwingen, fout);
    }
}
