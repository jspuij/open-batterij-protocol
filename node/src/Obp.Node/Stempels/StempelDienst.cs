using System.Security.Cryptography;
using Obp.Core.Stempels;
using Obp.Node.Storage;

namespace Obp.Node.Stempels;

/// <summary>De HTTP-verbinding naar de diensten; in tests vervangen door een nep-handler.</summary>
public sealed class TsaVerbinding(HttpMessageHandler handler)
{
    public HttpMessageHandler Handler { get; } = handler;
}

/// <summary>
/// Planning en uitvoering van de kwartierstempels (ontwerp tijdstempels §5): elk kwartier op
/// <c>q_einde + Vertraging + spreiding</c> één stempel, strikt opeenvolgend. Een stempel loopt tot elke primaire en extra
/// dienst een geldig token gaf, of tot het volgende stempelmoment; daarna wordt hij niet meer aangevuld. Herpogingen per
/// dienst met backoff (30 s, 1, 2, 4, 4, … min), reserve na 5 minuten. De toestand komt uit de database (logboek en tokens),
/// zodat een herstart doorgaat met dezelfde wortel.
/// </summary>
public sealed class StempelPlanner
{
    /// <summary>Tussentijden van de backoff (s); daarna steeds de laatste.</summary>
    public static readonly long[] Backoff = [30, 60, 120, 240];

    /// <summary>Na zoveel seconden zonder geldig token van een primaire dienst gaat ook de reserve mee (§5.3).</summary>
    public const long ReserveNaS = 300;

    private readonly RecordStore _store;
    private readonly StempelOpties _opties;
    private readonly TsaClient _client;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;
    private readonly Dictionary<string, long> _retryAfter = [];
    private bool _uitGemeld;
    private string? _gemeld;

    /// <summary>Moment (Unix-ms) van de laatste geslaagde klokcontrole; een afwijkend token van daarvoor pauzeert niet meer (review B3).</summary>
    private long _hersteldOp;

    /// <summary>Moment (Unix-ms) van de laatste klokcontrole, of null.</summary>
    private long? _laatsteControle;

    public StempelPlanner(RecordStore store, StempelOpties opties, TsaVerbinding verbinding, TimeProvider clock, ILogger log)
    {
        _store = store;
        _opties = opties;
        _clock = clock;
        _log = log;
        _client = new TsaClient(verbinding.Handler, clock, TimeSpan.FromSeconds(opties.TimeOutS), TimeSpan.FromSeconds(opties.KlokMargeS));
        Spreiding = SpreidingVan(store.StoreIdBytes);

        // Een naam hergebruiken voor een andere dienst is een configuratiefout (§10): andere url bij dezelfde naam.
        var bekend = store.DienstUrls();
        var bruikbaar = new List<StempelDienstConfig>();
        var waarschuwingen = new List<string>(opties.Waarschuwingen);
        foreach (var d in opties.Diensten)
        {
            if (bekend.TryGetValue(d.Naam, out var urls) && urls.Any(u => u != d.Url))
            {
                waarschuwingen.Add($"dienst '{d.Naam}': er zijn tokens onder deze naam met een andere url ({string.Join(", ", urls)}); dienst niet gebruikt");
                continue;
            }

            bruikbaar.Add(d);
        }

        Diensten = bruikbaar;
        Waarschuwingen = waarschuwingen;
        foreach (var w in waarschuwingen) _log.LogWarning("Stempels: {Waarschuwing}", w);
    }

    /// <summary>Vaste spreiding per knooppunt (s, 0–60): eerste twee bytes van SHA-256(<c>store_id</c>) mod 61 (§5.1).</summary>
    public static long SpreidingVan(byte[] storeId)
    {
        var h = SHA256.HashData(storeId);
        return ((h[0] << 8) | h[1]) % 61;
    }

    public long Spreiding { get; }

    public IReadOnlyList<StempelDienstConfig> Diensten { get; }

    public IReadOnlyList<string> Waarschuwingen { get; }

    public IReadOnlyList<string> Primair => Diensten.Where(d => d.Rol == DienstRol.Primair).Select(d => d.Naam).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Waarom er nu niet gestempeld wordt terwijl stempels aan staan (review B2, B3, B4): geen primaire dienst, of een
    /// aantoonbare klokafwijking. Null als alles loopt. Staat vooraan in de status.
    /// </summary>
    public string? Fout { get; private set; }

    /// <summary>Stempelmoment (Unix-s) van het kwartier dat eindigt op <paramref name="qEinde"/>.</summary>
    public long Moment(long qEinde) => qEinde + _opties.VertragingS + Spreiding;

    /// <summary>Het laatste kwartier (<c>q_einde</c>) waarvan het stempelmoment op <paramref name="nuS"/> voorbij is.</summary>
    public long HuidigKwartier(long nuS)
    {
        var q = nuS - (nuS % 900 + 900) % 900;
        return Moment(q) <= nuS ? q : q - 900;
    }

    /// <summary>
    /// Tot wanneer (Unix-ms) een stempel loopt: het volgende stempelmoment, en nooit later dan een kwartier plus spreiding na
    /// het bouwen (review B2).
    /// </summary>
    public long DeadlineMs(StempelInfo s) => Math.Min(Moment(s.Kwartier + 900) * 1000, s.GebouwdOp + (900 + Spreiding) * 1000);

    /// <summary>Begin van de pogingen (Unix-ms): het stempelmoment, of het bouwen als dat later was.</summary>
    private long StartMs(StempelInfo s) => Math.Max(Moment(s.Kwartier) * 1000, s.GebouwdOp);

    /// <summary>
    /// Eén stap: bouwt zo nodig een stempel, doet de pogingen die nu aan de beurt zijn, en geeft het moment van de volgende
    /// stap. Alles wat ertoe doet staat in de database; de planner kan op elk moment opnieuw beginnen.
    /// </summary>
    public async Task<DateTimeOffset> Stap(CancellationToken ct)
    {
        try
        {
            return await StapIntern(ct);
        }
        finally
        {
            Interlocked.Increment(ref _stappen);
        }
    }

    private int _stappen;

    /// <summary>Aantal afgeronde stappen (voor tests).</summary>
    internal int Stappen => Volatile.Read(ref _stappen);

    private async Task<DateTimeOffset> StapIntern(CancellationToken ct)
    {
        var nu = _clock.GetUtcNow();
        if (!_opties.StaatAan)
        {
            if (!_uitGemeld) _log.LogWarning("{Melding}", _opties.Melding);
            _uitGemeld = true;
            return nu.AddMinutes(15);
        }

        // Review B4: zonder primaire dienst geen stempel (het kopblad zou niets dekken); hard en zichtbaar.
        if (Primair.Count == 0)
        {
            Meld("geen bruikbare primaire dienst (zie de waarschuwingen); er wordt niet gestempeld");
            return nu.AddMinutes(15);
        }

        var nuS = nu.ToUnixTimeSeconds();
        var nuMs = nu.ToUnixTimeMilliseconds();
        var k = HuidigKwartier(nuS);
        var laatste = _store.LaatsteStempel();

        // Review B2: een klok die aantoonbaar achterloopt (vóór de bouwtijd van de laatste stempel, of vóór het laatste
        // geldige token) bouwt niets en werkt de laatste stempel niet verder af.
        var pauze = StempelStatusBerekening.KlokPauze(_store, _opties, nuMs, _hersteldOp);
        if (pauze is { Achter: true })
        {
            Meld(pauze.Reden);
            return nu.AddMinutes(1);
        }

        // Een stempel van "later" zonder geldig token (gebouwd met een vooruitlopende klok) is opgegeven (review B2).
        var opgegeven = laatste is not null && nuMs < laatste.GebouwdOp;
        if (laatste is not null && !opgegeven && nuMs < DeadlineMs(laatste))
        {
            await Werk(laatste, ct);
            Meld(StempelStatusBerekening.KlokPauze(_store, _opties, _clock.GetUtcNow().ToUnixTimeMilliseconds(), _hersteldOp)?.Reden);
            return Volgende(laatste);
        }

        if (laatste is null || laatste.Kwartier < k || opgegeven)
        {
            // Review B3: na een afwijkend token geen nieuwe stempel tot een klokcontrole (een verzoek over een willekeurige
            // hash, niet bewaard) klopt; hoogstens één controle per stempelmoment.
            if (pauze is not null)
            {
                // Een controle per kwartier; meteen opnieuw als de klok sinds de vorige controle terugsprong (hersteld?).
                var magControleren = _laatsteControle is not { } lc || nuMs >= lc + 900_000 || nuMs < lc;
                if (!magControleren || !await ControleerKlok(nuMs, ct))
                {
                    Meld(pauze.Reden);
                    return DateTimeOffset.FromUnixTimeMilliseconds(Math.Max((_laatsteControle ?? nuMs) + 900_000, nuMs + 1000));
                }

                _hersteldOp = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                _log.LogInformation("Stempels: klokcontrole klopt weer; stempelen gaat door");
            }

            Meld(null);
            // Een stempel die zijn volgende stempelmoment niet haalde, is opgegeven; zijn ongedekte bladen gaan mee.
            var s = _store.BouwStempel(k, Primair);
            if (s is null)
            {
                _log.LogDebug("Stempels: kwartier {Kwartier} zonder nieuwe bladen, overgeslagen", k);
                return DateTimeOffset.FromUnixTimeSeconds(Moment(k + 900));
            }

            _log.LogInformation("Stempels: stempel {Volgnummer} gebouwd voor kwartier {Kwartier} ({Aantal} bladen)", s.Volgnummer, s.Kwartier, s.Aantal);
            await Werk(s, ct);
            return Volgende(s);
        }

        return DateTimeOffset.FromUnixTimeSeconds(Moment(Math.Max(k, laatste.Kwartier) + 900));
    }

    /// <summary>Zet <see cref="Fout"/> en logt een nieuwe melding één keer.</summary>
    private void Meld(string? melding)
    {
        Fout = melding;
        if (melding is not null && melding != _gemeld) _log.LogError("Stempels: {Melding}", melding);
        _gemeld = melding;
    }

    /// <summary>Klokcontrole: vraagt de primaire diensten om een stempel over een willekeurige hash tot er één antwoordt.</summary>
    private async Task<bool> ControleerKlok(long nuMs, CancellationToken ct)
    {
        _laatsteControle = nuMs;
        foreach (var d in Diensten.Where(d => d.Rol == DienstRol.Primair))
        {
            var p = await _client.Vraag(d, RandomNumberGenerator.GetBytes(32), ct);
            _log.LogInformation("Stempels: klokcontrole bij {Dienst}: {Uitkomst} {Detail}", d.Naam, p.Uitkomst, p.Detail);
            if (p.Uitkomst == TsaPoging.Geldig) return true;
            if (p.Uitkomst == TsaPoging.Afwijkend) return false;
        }

        return false;
    }

    /// <summary>Volgende poging per dienst (Unix-ms), of null als die dienst klaar is of niet (meer) aan de beurt komt.</summary>
    internal Dictionary<string, long> Plan(StempelInfo s)
    {
        var tokens = _store.Tokens(s.Volgnummer);
        var pogingen = _store.Pogingen(s.Volgnummer);
        var start = StartMs(s);
        var deadline = DeadlineMs(s);
        var plan = new Dictionary<string, long>();
        var geldig = tokens.Where(t => t.Geldig).ToList();
        if (Klaar(geldig)) return plan;

        // Review B3: een dienst die een afwijkend token gaf, wordt voor deze stempel niet opnieuw gevraagd (de klok van het
        // knooppunt is dan verdacht, niet de dienst), en zijn afwijking haalt de reserve er niet bij.
        var afwijkend = tokens.Where(t => t.Status == TsaPoging.Afwijkend).Select(t => t.Dienst).ToHashSet();

        // Reserve als een primaire dienst 5 minuten na het stempelmoment nog geen geldig token gaf (§5.3).
        var reserveVanaf = start + ReserveNaS * 1000;
        var primairOntbrak = Diensten.Where(d => d.Rol == DienstRol.Primair && !afwijkend.Contains(d.Naam))
            .Any(d => !geldig.Any(t => t.Dienst == d.Naam && t.Ontvangen <= reserveVanaf));

        foreach (var d in Diensten)
        {
            if (geldig.Any(t => t.Dienst == d.Naam) || afwijkend.Contains(d.Naam)) continue;
            long t0;
            if (d.Rol is DienstRol.Primair or DienstRol.Extra) t0 = start;
            else if (d.Rol == DienstRol.Reserve && primairOntbrak) t0 = reserveVanaf;
            else continue;

            var eigen = pogingen.Where(p => p.Dienst == d.Naam).Select(p => p.Tijd).Order().ToList();
            var volgende = t0 + Offset(eigen.Count) * 1000;
            if (eigen.Count > 0) volgende = Math.Max(volgende, eigen[^1] + (long)d.MinTussentijd.TotalMilliseconds);
            if (_retryAfter.TryGetValue(d.Naam, out var ra)) volgende = Math.Max(volgende, ra);
            if (volgende < deadline) plan[d.Naam] = volgende;
        }

        return plan;
    }

    /// <summary>Tijd (s) van poging <paramref name="n"/> (0 = de eerste) na het begin: 0; 30; 90; 210; 450; 690; …</summary>
    public static long Offset(int n)
    {
        long t = 0;
        for (var i = 0; i < n; i++) t += Backoff[Math.Min(i, Backoff.Length - 1)];
        return t;
    }

    /// <summary>Heeft elke primaire en extra dienst een geldig token?</summary>
    private bool Klaar(IReadOnlyList<TokenRij> geldig) =>
        Diensten.Where(d => d.Rol is DienstRol.Primair or DienstRol.Extra).All(d => geldig.Any(t => t.Dienst == d.Naam));

    private DateTimeOffset Volgende(StempelInfo s)
    {
        var deadline = DeadlineMs(s);
        var plan = Plan(s);
        var volgende = plan.Count == 0 ? deadline : Math.Min(deadline, plan.Values.Min());
        // De reserve kan pas later in beeld komen; zolang er nog primaire pogingen zijn, valt dat moment ook in het plan.
        return DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(volgende, _clock.GetUtcNow().ToUnixTimeMilliseconds()));
    }

    /// <summary>Doet de pogingen die nu aan de beurt zijn, één voor één.</summary>
    private async Task Werk(StempelInfo s, CancellationToken ct)
    {
        foreach (var (naam, wanneer) in Plan(s).OrderBy(p => Diensten.ToList().FindIndex(d => d.Naam == p.Key)))
        {
            if (wanneer > _clock.GetUtcNow().ToUnixTimeMilliseconds()) continue;
            var d = Diensten.First(x => x.Naam == naam);
            var poging = await _client.Vraag(d, s.Wortel, ct);
            var nu = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            _store.BewaarPoging(s.Volgnummer, d.Naam, d.Url, nu, poging.Http, poging.Uitkomst, poging.Detail);
            if (poging.RetryAfter is { } ra) _retryAfter[d.Naam] = nu + (long)Math.Clamp(ra.TotalMilliseconds, 0, 3_600_000);
            else _retryAfter.Remove(d.Naam);

            if (poging.Token is { } g && poging.Uitkomst is TsaPoging.Geldig or TsaPoging.Afwijkend)
            {
                _store.BewaarToken(s.Volgnummer, d.Naam, d.RolNaam, d.Url, g, nu, poging.Uitkomst, poging.Verzonden?.ToUnixTimeMilliseconds());
                if (poging.Uitkomst == TsaPoging.Afwijkend)
                {
                    _log.LogWarning("Stempels: token van {Dienst} voor stempel {Volgnummer} is afwijkend: {Detail}", d.Naam, s.Volgnummer, poging.Detail);
                }

                await HaalCrls(g, ct);
            }
            else
            {
                _log.LogInformation("Stempels: {Dienst} voor stempel {Volgnummer}: {Uitkomst} {Detail}", d.Naam, s.Volgnummer, poging.Uitkomst, poging.Detail);
            }
        }
    }

    /// <summary>CRL's eerst (§8.2): voor elk nieuw signer- en tussencertificaat, daarna dagelijks zolang er tokens bijkomen.</summary>
    private async Task HaalCrls(TokenGegevens g, CancellationToken ct)
    {
        foreach (var cert in g.Certificaten)
        {
            var hash = SHA256.HashData(cert.RawData);
            if (!_store.CrlNodig(hash)) continue;
            foreach (var url in Crl.Distributiepunten(cert))
            {
                if (await _client.HaalCrl(url, ct) is not { } bytes || Crl.Lees(bytes) is not { } crl)
                {
                    _log.LogInformation("Stempels: CRL {Url} niet opgehaald of niet leesbaar", url);
                    continue;
                }

                _store.BewaarCrl(hash, url, bytes, crl.ThisUpdate.ToUnixTimeMilliseconds(), crl.NextUpdate?.ToUnixTimeMilliseconds());
            }
        }
    }
}

/// <summary>
/// De achtergronddienst: roept <see cref="StempelPlanner.Stap"/> aan en wacht tot het volgende moment, hoogstens een minuut
/// (review B1): een klok die verspringt of een moment ver weg laat de lus nooit lang of voorgoed stilstaan, en elke fout,
/// ook in het wachten, wordt gelogd waarna de lus doorgaat.
/// </summary>
public sealed class StempelAchtergrond : BackgroundService
{
    /// <summary>Langste wachttijd tussen twee stappen.</summary>
    public static readonly TimeSpan MaxWacht = TimeSpan.FromSeconds(60);

    private readonly Func<CancellationToken, Task<DateTimeOffset>> _stap;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;

    public StempelAchtergrond(StempelPlanner planner, TimeProvider clock, ILogger<StempelAchtergrond> log) : this(planner.Stap, clock, log)
    {
    }

    internal StempelAchtergrond(Func<CancellationToken, Task<DateTimeOffset>> stap, TimeProvider clock, ILogger log)
    {
        _stap = stap;
        _clock = clock;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                DateTimeOffset volgende;
                try
                {
                    volgende = await _stap(ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Een databasefout of iets onverwachts: loggen en het over een minuut opnieuw proberen.
                    _log.LogError(e, "Stempels: stap mislukt");
                    volgende = _clock.GetUtcNow() + MaxWacht;
                }

                var wacht = volgende - _clock.GetUtcNow();
                if (wacht > MaxWacht) wacht = MaxWacht;
                if (wacht < TimeSpan.FromSeconds(1)) wacht = TimeSpan.FromSeconds(1);
                await Task.Delay(wacht, _clock, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _log.LogError(e, "Stempels: fout in de planningslus");
            }
        }
    }
}
