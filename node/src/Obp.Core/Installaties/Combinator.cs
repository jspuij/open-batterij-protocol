using System.Globalization;
using Obp.Core.Records;
using Obp.Core.Records.V1;
using Obp.Core.Rekenen;

namespace Obp.Core.Installaties;

/// <summary>
/// De combinator van ontwerp v1 §7: voor installatie I en kwartier q de records per apparaat, de rollen volgens de
/// geldende installatiebeschrijving, stand-intervallen met de klok van §5, de status (voorlopig/definitief, geldig of
/// ongeldig met reden) en de berekening (Rekenen.Pot voor v1, Rekenen.V0Correctie voor de impliciete v0-beschrijving).
/// <para>
/// Deterministisch: een kwartier gebruikt alleen records die vóór zijn definitieve termijn binnen waren
/// (<c>ontvangen ≤ min(nu, termijn)</c>). Zo geeft een definitief kwartier altijd dezelfde uitkomst, wanneer het ook
/// wordt uitgerekend; wat later binnenkomt, wordt bewaard maar telt niet meer (§7.3).
/// </para>
/// </summary>
public sealed class Combinator(InstallatieGegevens inst, IRecordBron recordBron, EtaTabel? eta = null, Action<string>? waarschuwing = null,
    IVerbintenisBron? verbintenis = null)
{
    /// <summary>Versie van de combinator; elke uitkomst noemt haar naast de bibliotheek en de η-tabel.</summary>
    public const string Versie = "1.0.0";

    /// <summary>
    /// Versie voor kwartieren onder de verbintenisregel (ontwerp tijdstempels §6.3). Kwartieren waarvoor de regel niet geldt,
    /// houden <see cref="Versie"/> en precies de uitkomst van vroeger.
    /// </summary>
    public const string VersieMetVerbintenis = "1.1.0";

    /// <summary>De recordbron; tijdens een kwartier onder de verbintenisregel een gefilterde (<see cref="VerbondenBron"/>).</summary>
    private IRecordBron bron = recordBron;

    /// <summary>De ongefilterde recordbron.</summary>
    private readonly IRecordBron _basis = recordBron;

    private readonly VerbintenisRegel? _regel = verbintenis is null ? null : new VerbintenisRegel(verbintenis);

    /// <summary>Geldt de verbintenisregel voor kwartier <paramref name="ps"/> met cutoff <paramref name="cutoffMs"/> (§6.3)?</summary>
    public bool RegelGeldt(long ps, long cutoffMs) => _regel?.Geldt(ps, cutoffMs) == true;

    /// <summary>Geldende beschrijving: onder de regel volgens §7.1, anders de hoogste <c>geldig_vanaf ≤ ps</c>.</summary>
    private DocumentVersie<InstallatieBeschrijving>? BeschrijvingOp(long ps, long cutoffMs) =>
        RegelGeldt(ps, cutoffMs) ? _regel!.Op(inst.Id, Stempels.VersieBlad.Beschrijving, inst.Beschrijvingen, ps, cutoffMs) : inst.BeschrijvingOp(ps);

    private DocumentVersie<RegistratieBlok>? RegistratieOp(long ps, long cutoffMs) =>
        RegelGeldt(ps, cutoffMs) ? _regel!.Op(inst.Id, Stempels.VersieBlad.Registratie, inst.Registraties, ps, cutoffMs) : inst.RegistratieOp(ps);

    /// <summary>Hoe ver de combinator naar klokmetingen van een apparaat zoekt (ook latere metingen tellen, §5).</summary>
    public const long KlokZoekS = 24 * 3600;

    /// <summary>Grootste toegestane tijdstempel en waarde in apparaatdata; daarbuiten is een monster onbruikbaar.</summary>
    public const long MaxTMs = 32503680000000; // jaar 3000

    public const long MaxWaarde = 1_000_000_000_000_000;

    private const long Kw = 900;

    private readonly EtaTabel _eta = eta ?? EtaTabel.Standaard;

    /// <summary>Bronnen die als P1-bron gelden (open lijst: ook <c>dsmr…</c> en <c>p1…</c>).</summary>
    public static bool IsP1Bron(string type) =>
        type is "emucs" || type.StartsWith("dsmr", StringComparison.Ordinal) || type.StartsWith("p1", StringComparison.Ordinal);

    // ================================================================================================ termijn

    /// <summary>
    /// Het knooppunt finaliseert een kwartier pas <see cref="MargeMs"/> na zijn termijn: een record met
    /// <c>ontvangen ≤ termijn</c> kan nog in een transactie zitten die net niet is vastgelegd.
    /// </summary>
    public const long MargeMs = 5000;

    /// <summary>
    /// Definitieve termijn van kwartier <paramref name="ps"/> op zichzelf, in Unix-ms: <c>q_einde + Termijn.DefinitiefNaS</c>
    /// over de kritieke kanalen (§7.3). Vertraging en verversing komen uit de <c>d</c> van het laatste kwartierrecord van
    /// elk kritiek apparaat met <c>period_start ≤ q</c>; zonder <c>d</c> telt het kanaal als direct.
    /// <para>
    /// Deterministisch: alleen records en beschrijvingen die vóór de termijn zelf binnen waren tellen. De termijn is het
    /// kleinste vaste punt van <c>T = f(records met ontvangen ≤ min(nu, T))</c>, vanaf de kortste termijn (25 min).
    /// Een record dat pas na de termijn binnenkomt, kan hem dus niet meer verlengen.
    /// </para>
    /// </summary>
    public long TermijnMs(long ps, long nuMs)
    {
        var t = (ps + Kw) * 1000 + Termijn.DefinitiefNaS([]) * 1000;
        for (var i = 0; i < 1000; i++)
        {
            var n = Math.Max(t, TermijnBij(ps, Math.Min(nuMs, t)));
            if (n == t) break;
            t = n;
        }

        return t;
    }

    /// <summary>
    /// Effectieve termijn: <c>max(termijn(q), termijn_eff(q − 1))</c>, met <paramref name="voor"/> de toestand na q − 1.
    /// Een kwartier rust op de pot van het vorige, dus het kan pas definitief zijn als dat vorige het is (B1: een
    /// nachtkwartier met een korte termijn na een voorlopig dagkwartier met een lange).
    /// </summary>
    public long EffectieveTermijnMs(long ps, CombinatorToestand voor, long nuMs) => Math.Max(TermijnMs(ps, nuMs), voor.TermijnMs ?? 0);

    private long TermijnBij(long ps, long cutoff)
    {
        var dv = BeschrijvingOp(ps, cutoff);
        var nacht = Nacht.IsNacht(ps * 1000);
        var kanalen = new List<(long, long)>();
        if (dv is not null)
        {
            if (dv.Inhoud.Impliciet)
            {
                if (!nacht) kanalen.Add((ImplicieteV0.PvAcVertragingS, ImplicieteV0.PvAcVerversingS));
            }
            else
            {
                var b = dv.Inhoud;
                var refs = new List<KanaalRef> { b.NetAfname, b.NetTeruglevering };
                refs.AddRange(b.Accus.SelectMany(a => new[] { a.Laden, a.Ontladen, a.Soc }));
                if (!nacht) refs.AddRange(b.Pv.Where(p => p.Kanaal is not null).Select(p => p.Kanaal!));
                foreach (var r in refs)
                {
                    var info = LaatsteBeschrijving(r.Apparaat, ps, cutoff)?.Channels.GetValueOrDefault(r.Kanaal);
                    kanalen.Add(((long)Math.Min(info?.DelayS ?? 0, (ulong)Termijn.MaxS), (long)Math.Min(info?.RefreshS ?? 0, (ulong)Termijn.MaxS)));
                }
            }
        }

        return (ps + Kw) * 1000 + Termijn.DefinitiefNaS(kanalen) * 1000;
    }

    private DeviceDescription? LaatsteBeschrijving(string dev, long ps, long cutoff)
    {
        foreach (var r in bron.Kwartieren(dev, ps - 2 * 86400, ps)
                     .Where(r => r.OntvangenMs <= cutoff && !r.Ongeldig)
                     .OrderByDescending(r => r.PeriodStart).ThenByDescending(r => r.Epoch))
        {
            if (r.V1?.Quarter?.DescriptionHash is { } h && bron.Beschrijving(h) is { } d && d.OntvangenMs <= cutoff) return d.Beschrijving;
        }

        return null;
    }

    /// <summary>
    /// Heeft kwartier <paramref name="ps"/> een geldende beschrijving (review B5)? Onder de verbintenisregel geldt een versie pas
    /// als ze vóór het kwartier verbonden was (§7.1); een installatie die na <c>S₁</c> is aangemaakt, begint daarom pas bij het
    /// eerste kwartier met een verbonden beschrijving, zoals een installatie zonder beschrijving vóór haar eerste
    /// <c>geldig_vanaf</c> nog niet begonnen is. Of dat zo is, hangt alleen af van wat vóór het begin van het kwartier binnen was.
    /// </summary>
    public bool Begonnen(long ps, CombinatorToestand voor, long nuMs)
    {
        var cutoff = Math.Min(nuMs, EffectieveTermijnMs(ps, voor, nuMs));
        return BeschrijvingOp(ps, cutoff) is not null;
    }

    // ================================================================================================ kwartier

    /// <summary>
    /// Combineert en berekent kwartier <paramref name="ps"/> (Unix-s) vanaf toestand <paramref name="voor"/> (die van het
    /// vorige kwartier). <paramref name="nuMs"/> is de klok van het knooppunt.
    /// <para>
    /// Gooit nooit door onverwachte data: elke fout in het combineren of rekenen maakt dit kwartier ongeldig met reden
    /// <c>intern</c> (met de vervalregel, zoals elk ongeldig kwartier), zodat de volgende kwartieren gewoon doorrekenen.
    /// Alleen databasefouten gaan door: die zijn tijdelijk en mogen geen definitief kwartier opleveren.
    /// </para>
    /// </summary>
    public (KwartierUit Uit, CombinatorToestand Na) Kwartier(long ps, CombinatorToestand voor, long nuMs)
    {
        var termijn = EffectieveTermijnMs(ps, voor, nuMs);
        try
        {
            return Bereken(ps, voor, nuMs, termijn);
        }
        catch (Exception e) when (e is not (System.Data.Common.DbException or OperationCanceledException or OutOfMemoryException))
        {
            waarschuwing?.Invoke($"installatie {inst.Id}, kwartier {ps}: interne fout, kwartier ongeldig (intern): {e}");
            return Intern(ps, voor, nuMs, termijn, e);
        }
    }

    private (KwartierUit Uit, CombinatorToestand Na) Bereken(long ps, CombinatorToestand voor, long nuMs, long termijn)
    {
        var cutoff = Math.Min(nuMs, termijn);
        var regel = RegelGeldt(ps, cutoff);
        if (!regel) return BerekenMet(ps, voor, nuMs, termijn, cutoff, false);
        bron = new VerbondenBron(_basis, _regel!, ps, cutoff);
        try
        {
            return BerekenMet(ps, voor, nuMs, termijn, cutoff, true);
        }
        finally
        {
            bron = _basis;
        }
    }

    private (KwartierUit Uit, CombinatorToestand Na) BerekenMet(long ps, CombinatorToestand voor, long nuMs, long termijn, long cutoff, bool regel)
    {
        var dv = BeschrijvingOp(ps, cutoff) ?? throw new InvalidOperationException($"geen beschrijving op {ps}");
        var rv = RegistratieOp(ps, cutoff);
        var k = new Context
        {
            Ps = ps,
            Q0 = ps * 1000,
            Q1 = (ps + Kw) * 1000,
            Cutoff = cutoff,
            Regel = regel,
            Definitief = nuMs >= termijn + MargeMs,
            TermijnS = termijn / 1000,
            Nacht = Nacht.IsNacht(ps * 1000),
            Dv = dv,
            Rv = rv,
            Voor = voor,
        };

        // Wissel van beschrijving of registratie (§6: ongeldig alleen bij een kritieke wijziging).
        var wissel = voor.BeschrijvingHash is not null &&
                     (!Gelijk(voor.BeschrijvingHash, dv.Hash) || voor.BeschrijvingVersie != dv.Nummer ||
                      !Gelijk(voor.RegistratieHash, rv?.Hash));
        var tellers = new Dictionary<string, TellerStaat>(voor.Tellers);
        var handtekeningen = new Dictionary<string, string>(voor.Handtekeningen);
        var pot = voor.Pot;
        var v0 = voor.V0;
        if (wissel)
        {
            var oudB = inst.Beschrijvingen.FirstOrDefault(v => v.Nummer == voor.BeschrijvingVersie)?.Inhoud;
            var oudR = voor.RegistratieVersie is { } rn ? inst.Registraties.FirstOrDefault(v => v.Nummer == rn)?.Inhoud : null;
            var (kritiek, potOpnieuw) = Vergelijk(oudB, dv.Inhoud, oudR, rv?.Inhoud, k.Nacht);
            if (kritiek) k.Reden("wissel", "nieuwe installatieversie met een kritieke wijziging");
            if (potOpnieuw)
            {
                pot = null;
                v0 = null;
            }

            handtekeningen.Clear();
        }

        k.Tellers = tellers;
        k.Handtekeningen = handtekeningen;
        var (resultaat, nieuwePot, nieuwV0, epochs) = dv.Inhoud.Impliciet ? V0Pad(k, v0) : V1Pad(k, pot);

        var uit = new KwartierUit
        {
            PeriodStart = ps,
            Status = k.Definitief ? "definitief" : "voorlopig",
            Geldig = k.Geldig,
            Reden = k.EersteReden,
            Details = k.Details.Distinct().ToList(),
            DefinitiefOp = k.TermijnS,
            Rekenwijze = dv.Inhoud.Impliciet ? "v0" : "v1",
            BeschrijvingVersie = dv.Nummer,
            BeschrijvingHash = Convert.ToHexStringLower(dv.Hash),
            RegistratieVersie = rv?.Nummer,
            RegistratieHash = rv is null ? null : Convert.ToHexStringLower(rv.Hash),
            Bibliotheek = Getallen.Versie,
            Combinator = regel ? VersieMetVerbintenis : Versie,
            EtaTabel = _eta.Versie,
            Nacht = k.Nacht,
            Wissel = wissel,
            Verbintenisregel = regel ? true : null,
            Rollen = k.Rollen,
            Klok = k.Klok,
            WachtOp = k.Definitief ? [] : k.WachtOp.Distinct().Order(StringComparer.Ordinal).ToList(),
            Resultaat = resultaat,
        };
        var na = new CombinatorToestand
        {
            LaatstePs = ps,
            TermijnMs = termijn,
            BeschrijvingHash = dv.Hash,
            BeschrijvingVersie = dv.Nummer,
            RegistratieHash = rv?.Hash,
            RegistratieVersie = rv?.Nummer,
            Pot = nieuwePot,
            V0 = nieuwV0,
            Tellers = tellers,
            Handtekeningen = handtekeningen,
            Epochs = epochs,
        };
        return (uit, na);
    }

    /// <summary>
    /// Kwartier na een interne fout: ongeldig met reden <c>intern</c>, geen correctie, de vervalregel op de pot (§8.5) en
    /// daarna cap na ongeldig. Lukt zelfs dat niet, dan begint de pot opnieuw (G = 0, de veilige kant). De tellertoestand
    /// vervalt: het volgende kwartier neemt zijn begingrens uit het record van dit kwartier.
    /// </summary>
    private (KwartierUit Uit, CombinatorToestand Na) Intern(long ps, CombinatorToestand voor, long nuMs, long termijn, Exception e)
    {
        var cutoff = Math.Min(nuMs, termijn);
        var regel = RegelGeldt(ps, cutoff);
        var dv = BeschrijvingOp(ps, cutoff);
        var rv = RegistratieOp(ps, cutoff);
        var impliciet = dv?.Inhoud.Impliciet ?? false;
        ResultaatUit? resultaat = null;
        PotToestand? pot = null;
        V0Toestand? v0 = null;
        try
        {
            if (rv?.Inhoud is { } reg && impliciet && reg.VoorV0() is { } par)
            {
                var (res, na0) = V0Correctie.Stap(new V0Invoer(ps, null, null, null, null, null, 0m, Nacht.IsNacht(ps * 1000), "intern"),
                    voor.V0 ?? new V0Toestand(), par);
                v0 = na0;
                resultaat = new ResultaatUit { Eps = 0m, Accus = [new AccuUit { G = Getallen.Normaal(res.G) }] };
            }
            else if (rv?.Inhoud is { } reg1 && !impliciet)
            {
                var potReg = reg1.VoorPot(_eta);
                var n = potReg.Accus.Count;
                var toestand = voor.Pot is { } p && p.Accus.Count == n ? p : PotToestand.Begin(n);
                var leeg = new TellerKwartier(null, null, "intern");
                var invoer = new KwartierInvoer(ps * 1000, Maand(ps), leeg, leeg,
                    Enumerable.Range(0, n).Select(_ => new AccuKwartier(leeg, leeg, null)).ToList(),
                    potReg.PvVelden.Select(_ => (PvKwartier?)null).ToList(), 0m, false, false, "intern");
                var (u, na) = Pot.Stap(potReg, toestand, invoer);
                pot = na;
                resultaat = Resultaat(u);
            }
        }
        catch (Exception e2) when (e2 is not (System.Data.Common.DbException or OperationCanceledException or OutOfMemoryException))
        {
            (resultaat, pot, v0) = (null, null, null);
        }

        var definitief = nuMs >= termijn + MargeMs;
        var uit = new KwartierUit
        {
            PeriodStart = ps,
            Status = definitief ? "definitief" : "voorlopig",
            Geldig = false,
            Reden = "intern",
            Details = [$"intern: {e.GetType().Name}: {e.Message}"],
            DefinitiefOp = termijn / 1000,
            Rekenwijze = impliciet ? "v0" : "v1",
            BeschrijvingVersie = dv?.Nummer ?? 0,
            BeschrijvingHash = dv is null ? "" : Convert.ToHexStringLower(dv.Hash),
            RegistratieVersie = rv?.Nummer,
            RegistratieHash = rv is null ? null : Convert.ToHexStringLower(rv.Hash),
            Bibliotheek = Getallen.Versie,
            Combinator = regel ? VersieMetVerbintenis : Versie,
            EtaTabel = _eta.Versie,
            Nacht = Nacht.IsNacht(ps * 1000),
            Verbintenisregel = regel ? true : null,
            Resultaat = resultaat,
        };
        var naT = voor with
        {
            LaatstePs = ps,
            TermijnMs = termijn,
            BeschrijvingHash = dv?.Hash ?? voor.BeschrijvingHash,
            BeschrijvingVersie = dv?.Nummer ?? voor.BeschrijvingVersie,
            RegistratieHash = rv?.Hash,
            RegistratieVersie = rv?.Nummer,
            Pot = pot,
            V0 = v0,
            Tellers = new Dictionary<string, TellerStaat>(),
        };
        return (uit, naT);
    }

    /// <summary>
    /// Is de wissel kritiek voor dit kwartier (§6), en moet de pot opnieuw beginnen? Kritiek: netrol, P1-apparaat, ean,
    /// meter-id, alle accurollen en registratiewaarden van accu's en net, en overdag de PV-velden. De pot begint opnieuw
    /// (G = 0, de veilige kant) bij elke wijziging van een accurol of de accuregistratie, of van rekenwijze.
    /// </summary>
    private static (bool Kritiek, bool PotOpnieuw) Vergelijk(
        InstallatieBeschrijving? oudB, InstallatieBeschrijving nieuwB, RegistratieBlok? oudR, RegistratieBlok? nieuwR, bool nacht)
    {
        if (oudB is null) return (true, true);
        var accus = !oudB.AccusGeordend.SequenceEqual(nieuwB.AccusGeordend) || oudB.Impliciet != nieuwB.Impliciet;
        var regAccus = !(oudR?.Accus ?? []).SequenceEqual(nieuwR?.Accus ?? []) || (oudR is null) != (nieuwR is null);
        var net = oudB.NetAfname != nieuwB.NetAfname || oudB.NetTeruglevering != nieuwB.NetTeruglevering ||
                  oudB.P1Apparaat != nieuwB.P1Apparaat || oudB.Ean != nieuwB.Ean || oudB.MeterId != nieuwB.MeterId;
        var regNet = oudR?.AansluitwaardeW != nieuwR?.AansluitwaardeW || oudR?.MeterId != nieuwR?.MeterId ||
                     oudR?.KlokMaxMs != nieuwR?.KlokMaxMs;
        var pv = !oudB.PvGeordend.SequenceEqual(nieuwB.PvGeordend) || !(oudR?.Pv ?? []).SequenceEqual(nieuwR?.Pv ?? []);
        return (accus || regAccus || net || regNet || (pv && !nacht), accus || regAccus);
    }

    private static bool Gelijk(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    // ================================================================================================ context

    private sealed class Context
    {
        public long Ps;
        public long Q0;
        public long Q1;
        public long Cutoff;
        public bool Regel;
        public bool Definitief;
        public long TermijnS;
        public bool Nacht;
        public required DocumentVersie<InstallatieBeschrijving> Dv;
        public DocumentVersie<RegistratieBlok>? Rv;
        public required CombinatorToestand Voor;
        public Dictionary<string, TellerStaat> Tellers = [];
        public Dictionary<string, string> Handtekeningen = [];
        public readonly List<RolUit> Rollen = [];
        public readonly Dictionary<string, KlokUit> Klok = [];
        public readonly List<string> WachtOp = [];
        public readonly List<string> Details = [];

        // Redenen met voorrang (laag nummer wint).
        private readonly SortedDictionary<int, string> _redenen = [];

        private static readonly string[] Volgorde = ["conflict", "schema", "config", "wissel", "gat", "ontbreekt", "onverbonden", "klok"];

        public void Reden(string reden, string? detail = null)
        {
            var rang = Array.IndexOf(Volgorde, reden);
            if (rang < 0) rang = Volgorde.Length;
            _redenen.TryAdd(rang, reden);
            Details.Add(detail is null ? reden : $"{reden}: {detail}");
        }

        public string? EersteReden => ResultaatReden ?? (_redenen.Count > 0 ? _redenen.First().Value : null);

        /// <summary>Reden uit de rekenbibliotheek (stand-interval, te-groot, soc, …) als de combinator er zelf geen had.</summary>
        public string? ResultaatReden;

        public string? CombinatorReden => _redenen.Count > 0 ? _redenen.First().Value : null;

        public bool Geldig => EersteReden is null;
    }

    // ================================================================================================ records

    private IReadOnlyList<BronRecord> RecordsOp(string dev, long ps, long cutoff) =>
        bron.Kwartieren(dev, ps, ps).Where(r => r.OntvangenMs <= cutoff).ToList();

    /// <summary>
    /// Het record van apparaat <paramref name="dev"/> voor kwartier ps: null bij geen record of een conflict (records in
    /// verschillende epochs, §7.1). Een geldig record gaat voor een opgeslagen-ongeldig record met dezelfde
    /// <c>period_start</c> (de period_start van een ongeldig record is niet te vertrouwen); alleen twee verschillende
    /// geldige records zijn een conflict. Zijn er alleen ongeldige, dan telt het eerste (reden <c>schema</c>).
    /// </summary>
    private (BronRecord? Record, bool Conflict) Record(string dev, long ps, long cutoff)
    {
        var alle = RecordsOp(dev, ps, cutoff);
        var geldig = alle.Where(x => !x.Ongeldig).ToList();
        if (geldig.Count > 1) return (null, true);
        return (geldig.Count == 1 ? geldig[0] : alle.OrderBy(x => x.Epoch).ThenBy(x => x.Seq).FirstOrDefault(), false);
    }

    /// <summary>
    /// Heeft het apparaat verklaard dat q niet komt? Een <c>tijd</c>-gat dat q raakt, of in één epoch een record vóór en
    /// een record ná q waartussen elke ontbrekende seq door een <c>seq</c>-gat gedekt is.
    /// </summary>
    private bool Gedekt(string dev, long ps, long cutoff)
    {
        var gaten = bron.Gaten(dev).Where(g => g.OntvangenMs <= cutoff).ToList();
        if (gaten.Any(g => g.Soort == GapKind.Time && (long)g.Van <= ps + Kw - 1 && (long)g.Tot >= ps)) return true;
        var buren = bron.Kwartieren(dev, ps - 2 * 86400, ps + 2 * 86400).Where(r => r.OntvangenMs <= cutoff && !r.Ongeldig && r.PeriodStart != ps);
        foreach (var epoch in buren.GroupBy(r => r.Epoch))
        {
            var a = epoch.Where(r => r.PeriodStart < ps).MaxBy(r => r.Seq);
            var b = epoch.Where(r => r.PeriodStart > ps).MinBy(r => r.Seq);
            if (a is null || b is null || b.Seq <= a.Seq) continue;
            if (b.Seq == a.Seq + 1) return true;
            var aanwezig = bron.Seqs(dev, epoch.Key, a.Seq + 1, b.Seq - 1).Where(s => s.OntvangenMs <= cutoff).Select(s => s.Seq).ToHashSet();
            var alles = true;
            for (var s = a.Seq + 1; s < b.Seq && alles; s++)
            {
                alles = aanwezig.Contains(s) || gaten.Any(g => g.Soort == GapKind.Seq && g.GatEpoch == epoch.Key && g.Van <= s && g.Tot >= s);
            }

            if (alles) return true;
        }

        return false;
    }

    /// <summary>
    /// Reden voor een ontbrekend record: <c>gat</c> als het apparaat verklaarde dat q niet komt; <c>onverbonden</c> als het
    /// record wel binnen is maar onder de verbintenisregel niet tijdig verbonden (§6.3); anders <c>ontbreekt</c>.
    /// </summary>
    private string Ontbreekt(Context k, string dev)
    {
        if (Gedekt(dev, k.Ps, k.Cutoff)) return "gat";
        if (k.Regel && _basis.Kwartieren(dev, k.Ps, k.Ps).Any(r => r.OntvangenMs <= k.Cutoff && !r.Ongeldig)) return "onverbonden";
        return "ontbreekt";
    }

    /// <summary>Herkomst van een rol, onder de regel met de verbintenis per dienst (§6.3).</summary>
    private Herkomst? HerkomstVan(Context k, BronRecord? rec) => rec is null
        ? null
        : new Herkomst(rec.DeviceId, rec.Epoch, rec.Seq) { Verbonden = k.Regel ? _regel!.Verbonden(rec.DeviceId, rec.Epoch, rec.Seq, k.Ps, k.Cutoff) : null };

    // ================================================================================================ klok

    /// <summary>Klokmetingen van één soort uit de records van een apparaat in één epoch rond ps (§5).</summary>
    private KlokSchatting Schat(string dev, uint epoch, string soort, long tMs, long ps, long cutoff)
    {
        var recs = bron.Kwartieren(dev, ps - KlokZoekS, ps + KlokZoekS)
            .Where(r => r.Epoch == epoch && r.OntvangenMs <= cutoff && r.V1?.Quarter is not null)
            .Select(r => r.V1!.Quarter!)
            .ToList();
        var stappen = recs.SelectMany(q => q.Clock.SntpSteps).Select(s => (long)Math.Min(s.TimeMs, (ulong)MaxTMs)).Distinct().Order().ToList();
        int Segment(long t) => stappen.Count(s => s <= t);
        var metingen = recs.SelectMany(q => q.Clock.Measurements)
            .Where(m => m.Clock == soort && m.TimeMs <= (ulong)MaxTMs && Math.Abs(m.OffsetMs) < MaxTMs && m.UncertaintyMs < (ulong)MaxTMs)
            .Distinct()
            .Select(m => new KlokMeting((long)m.TimeMs - m.OffsetMs, m.OffsetMs, m.UncertaintyMs, Segment((long)m.TimeMs)))
            .ToList();
        return Klokmodel.Schat(metingen, tMs, Segment(tMs));
    }

    /// <summary>
    /// Klok van kanaal <paramref name="info"/> van apparaat <paramref name="dev"/> tegenover de meter op <paramref name="bMs"/>.
    /// Eén apparaat: geen klokterm. Het P1-apparaat knipt op de meterklok: afwijking 0. Andere apparaten:
    /// (X − knooppunt) − (meter − knooppunt). Tijdsoort <c>bron</c>: de bronklok met <c>bron_klok_onzeker_s</c>.
    /// </summary>
    private KlokSchatting KanaalKlok(Context k, string dev, BronRecord? rec, ChannelInfo? info, long bMs)
    {
        var meerdere = k.Dv.Inhoud.Apparaten.Count > 1;
        if (info?.TimeKind == "bron")
        {
            if (info.SourceClockUncertaintyS is not { } onz || onz > (ulong)Termijn.MaxS) return KlokSchatting.Onbekend;
            if (!meerdere) return new KlokSchatting(0m, onz * 1000m);
            var meter = MeterKlok(k, bMs);
            return meter.Geldig ? new KlokSchatting(-meter.AfwijkingMs, onz * 1000m + meter.OnzekerheidMs) : KlokSchatting.Onbekend;
        }

        return ApparaatKlok(k, dev, rec, bMs);
    }

    /// <summary>Cache per (apparaat, grens, cutoff, kwartier onder de regel of −1): onder de regel ziet elk kwartier zijn eigen records.</summary>
    private readonly Dictionary<(string, long, long, long), KlokSchatting> _klokCache = [];

    private KlokSchatting ApparaatKlok(Context k, string dev, BronRecord? rec, long bMs)
    {
        if (k.Dv.Inhoud.Apparaten.Count <= 1 || dev == k.Dv.Inhoud.P1Apparaat) return KlokSchatting.Nul;
        if (rec is null) return KlokSchatting.Onbekend;
        var sleutel = (dev, bMs, k.Cutoff, k.Regel ? k.Ps : -1);
        if (_klokCache.TryGetValue(sleutel, out var s)) return s;
        var x = Schat(dev, rec.Epoch, "apparaat", bMs, k.Ps, k.Cutoff);
        s = Klokmodel.TegenoverMeter(x, MeterKlok(k, bMs));
        _klokCache[sleutel] = s;
        return s;
    }

    private KlokSchatting MeterKlok(Context k, long bMs)
    {
        var p1 = k.Dv.Inhoud.P1Apparaat;
        var sleutel = (p1 + "#meter", bMs, k.Cutoff, k.Regel ? k.Ps : -1);
        if (_klokCache.TryGetValue(sleutel, out var s)) return s;
        // Epoch van het P1-record van dit kwartier, of anders van het dichtstbijzijnde P1-record (uitval: interpoleren).
        var buren = bron.Kwartieren(p1, k.Ps - KlokZoekS, k.Ps + KlokZoekS).Where(r => r.OntvangenMs <= k.Cutoff).ToList();
        var dichtst = buren.OrderBy(r => Math.Abs(r.PeriodStart - k.Ps)).ThenByDescending(r => r.Epoch).FirstOrDefault();
        s = dichtst is null ? KlokSchatting.Onbekend : Schat(p1, dichtst.Epoch, "meter", bMs, k.Ps, k.Cutoff);
        _klokCache[sleutel] = s;
        return s;
    }

    // ================================================================================================ v1

    private sealed record RolDef(string Naam, KanaalRef Ref, string Soort, bool Kritiek, decimal? MaxW,
        string? Richting = null, string? Meetpunt = null, ulong? Instantie = null);

    private sealed class RolWaarde
    {
        public TellerKwartier Teller = new(null, null, "ontbreekt");
        public decimal? SocMin;
        public PvAcKwartier? PvAc;
        public ChannelInfo? Info;
        public DeviceDescription? D;
    }

    private (ResultaatUit?, PotToestand?, V0Toestand?, IReadOnlyDictionary<string, uint>) V1Pad(Context k, PotToestand? pot)
    {
        var b = k.Dv.Inhoud;
        var reg = k.Rv?.Inhoud;
        var p1 = b.P1Apparaat;

        // Records per apparaat (§7.1).
        var recs = new Dictionary<string, BronRecord?>();
        var conflicten = new HashSet<string>();
        foreach (var dev in b.Apparaten)
        {
            var (r, conflict) = Record(dev, k.Ps, k.Cutoff);
            recs[dev] = r;
            if (conflict) conflicten.Add(dev);
        }

        var accus = b.AccusGeordend;
        var velden = b.PvGeordend;
        var rollen = new List<RolDef>
        {
            new("net.afname", b.NetAfname, "teller", true, reg?.AansluitwaardeW, "afname", "net"),
            new("net.teruglevering", b.NetTeruglevering, "teller", true, reg?.AansluitwaardeW, "teruglevering", "net"),
        };
        for (var i = 0; i < accus.Count; i++)
        {
            var a = accus[i];
            var ra = reg is not null && i < reg.Accus.Count ? reg.Accus[i] : null;
            var factor = a.Koppeling == Koppeling.Dc ? 1.1m : 1.0m;
            var mp = a.Koppeling == Koppeling.Dc ? "accu-dc" : "accu-ac";
            rollen.Add(new($"accu.{a.Instantie}.laden", a.Laden, "teller", true, ra?.PLaadW * factor, "laden", mp, a.Instantie));
            rollen.Add(new($"accu.{a.Instantie}.ontladen", a.Ontladen, "teller", true, ra?.POntlaadW * factor, "ontladen", mp, a.Instantie));
            rollen.Add(new($"accu.{a.Instantie}.soc", a.Soc, "soc", true, null, null, mp, a.Instantie));
        }

        for (var j = 0; j < velden.Count; j++)
        {
            var p = velden[j];
            if (p.Kanaal is null) continue;
            var rp = reg is not null && j < reg.Pv.Count ? reg.Pv[j] : null;
            rollen.Add(new($"pv.{p.Instantie}", p.Kanaal, p.Koppeling == Koppeling.Dc ? "pvdc" : "pvac", !k.Nacht, rp?.NominaalW,
                "productie", p.Koppeling == Koppeling.Dc ? "pv-dc" : "pv-ac", p.Instantie));
        }

        foreach (var h in b.Hulp)
        {
            rollen.Add(new($"hulp.{h.Rol}", h.Kanaal, "hulp", false, null));
        }

        var kritiekeApparaten = rollen.Where(r => r.Kritiek).Select(r => r.Ref.Apparaat).ToHashSet();

        // Apparaten: conflict, schema, ontbreken, klok.
        foreach (var dev in b.Apparaten)
        {
            var kritiek = kritiekeApparaten.Contains(dev);
            if (conflicten.Contains(dev))
            {
                if (kritiek) k.Reden("conflict", $"{dev} heeft records in verschillende epochs voor dit kwartier");
                else k.Details.Add($"vlag: conflict bij hulpapparaat {dev}");
                continue;
            }

            var r = recs[dev];
            if (r is null)
            {
                if (!kritiek) continue;
                switch (Ontbreekt(k, dev))
                {
                    case "gat":
                        k.Reden("gat", $"{dev} meldt een gat");
                        break;
                    case "onverbonden":
                        k.Reden("onverbonden", $"{dev}: record is binnen maar niet tijdig verbonden");
                        k.WachtOp.Add(dev);
                        break;
                    default:
                        k.Reden("ontbreekt", $"{dev} heeft (nog) niet geleverd");
                        k.WachtOp.Add(dev);
                        break;
                }

                continue;
            }

            if (r.Ongeldig)
            {
                if (kritiek) k.Reden("schema", $"{dev} seq {r.Seq}: {r.Detail}");
                continue;
            }

            if (r.V1?.Quarter is null && kritiek)
            {
                k.Reden("config", $"{dev} levert geen v1-kwartierrecord (een v0-apparaat hoort bij de impliciete beschrijving)");
            }
        }

        // Klok per apparaat (eindgrens; voor de tolerantie ook de begingrens).
        decimal klokU = 0;
        foreach (var dev in b.Apparaten)
        {
            var r = recs[dev];
            var s1 = ApparaatKlok(k, dev, r, k.Q1);
            var s0 = ApparaatKlok(k, dev, r, k.Q0);
            if (r is not null) k.Klok[dev] = new KlokUit(Getallen.Normaal(Math.Round(s1.AfwijkingMs, 3)), Getallen.Normaal(Math.Round(s1.OnzekerheidMs, 3)), s1.Geldig);
            if (kritiekeApparaten.Contains(dev) && r is not null)
            {
                if (!s0.Geldig || !s1.Geldig) k.Reden("klok", $"{dev}: geen bruikbare klokmeting");
                else klokU = Math.Max(klokU, Math.Max(s0.OnzekerheidMs, s1.OnzekerheidMs));
            }
        }

        var klokMax = reg?.KlokMaxMs ?? Klokmodel.KlokMaxMs;
        if (klokU > klokMax) k.Reden("klok", $"klokonzekerheid {Getallen.Normaal(Math.Round(klokU, 3))} ms > klok_max {Getallen.Normaal(klokMax)} ms");

        // Registratie tegen beschrijving (§6: de registratie wint; afwijking = config).
        if (reg is null)
        {
            k.Reden("config", "geen registratie");
        }
        else
        {
            if (reg.Accus.Count != accus.Count || reg.Accus.Zip(accus).Any(x => x.First.Koppeling != x.Second.Koppeling))
            {
                k.Reden("config", "accu's in de beschrijving passen niet bij de registratie (aantal of koppeling)");
            }

            if (reg.Pv.Count != velden.Count || reg.Pv.Zip(velden).Any(x => x.First.Koppeling != x.Second.Koppeling))
            {
                k.Reden("config", "PV-velden in de beschrijving passen niet bij de registratie (aantal of koppeling)");
            }

            if (reg.MeterId is null) k.Reden("config", "registratie zonder meter_id");
            else if (b.MeterId is { } bm && bm != reg.MeterId) k.Reden("config", "meter_id van de beschrijving wijkt af van de registratie");
        }

        // Rollen.
        var waarden = new Dictionary<string, RolWaarde>();
        var epochs = new Dictionary<string, uint>(k.Voor.Epochs);
        foreach (var rol in rollen)
        {
            waarden[rol.Naam] = Rol(k, rol, recs.GetValueOrDefault(rol.Ref.Apparaat), conflicten.Contains(rol.Ref.Apparaat), reg);
        }

        // P1-bron en meter-id (§6).
        if (waarden["net.afname"].D is { } dp1 && waarden["net.afname"].Info is { } ip1 && dp1.Sources.TryGetValue(ip1.Source, out var bronP1))
        {
            if (!IsP1Bron(bronP1.Type)) k.Reden("config", $"netrol komt niet uit een P1-bron (type '{bronP1.Type}')");
            if (reg?.MeterId is { } mid && bronP1.MeterId != mid) k.Reden("config", "meter-id van de P1-bron wijkt af van de registratie");
        }

        // V13 (§6): één fysiek serienummer bij ten hoogste één instantie per roltype.
        V13(k, accus.Select(a => (a.Instantie, new[] { $"accu.{a.Instantie}.laden", $"accu.{a.Instantie}.ontladen", $"accu.{a.Instantie}.soc" })), waarden, "accu");
        V13(k, velden.Where(p => p.Kanaal is not null).Select(p => (p.Instantie, new[] { $"pv.{p.Instantie}" })), waarden, "PV-veld");

        // Nieuwe epoch van een apparaat met een accurol: M_i opnieuw zetten (§8.1).
        var nieuweEpoch = false;
        foreach (var dev in b.Apparaten)
        {
            if (recs[dev] is not { } r) continue;
            if (accus.Any(a => a.Laden.Apparaat == dev) && epochs.TryGetValue(dev, out var oud) && oud != r.Epoch) nieuweEpoch = true;
            epochs[dev] = r.Epoch;
        }

        if (reg is null)
        {
            return (null, null, null, epochs);
        }

        var potReg = reg.VoorPot(_eta);
        var toestand = pot is not null && pot.Accus.Count == potReg.Accus.Count ? pot : PotToestand.Begin(potReg.Accus.Count);
        var accuInvoer = new List<AccuKwartier>();
        for (var i = 0; i < potReg.Accus.Count; i++)
        {
            if (i < accus.Count)
            {
                var a = accus[i];
                accuInvoer.Add(new AccuKwartier(waarden[$"accu.{a.Instantie}.laden"].Teller, waarden[$"accu.{a.Instantie}.ontladen"].Teller,
                    waarden[$"accu.{a.Instantie}.soc"].SocMin));
            }
            else
            {
                accuInvoer.Add(new AccuKwartier(new TellerKwartier(null, null, "config"), new TellerKwartier(null, null, "config"), null));
            }
        }

        var pvInvoer = new List<PvKwartier?>();
        for (var j = 0; j < potReg.PvVelden.Count; j++)
        {
            var p = j < velden.Count ? velden[j] : null;
            if (p?.Kanaal is null)
            {
                pvInvoer.Add(null);
                continue;
            }

            var w = waarden[$"pv.{p.Instantie}"];
            pvInvoer.Add(p.Koppeling == Koppeling.Dc ? new PvKwartier(Dc: w.Teller) : new PvKwartier(Ac: w.PvAc));
        }

        var invoer = new KwartierInvoer(k.Q0, Maand(k.Ps), waarden["net.afname"].Teller, waarden["net.teruglevering"].Teller,
            accuInvoer, pvInvoer, klokU, false, nieuweEpoch, k.CombinatorReden);
        KwartierUitkomst u;
        PotToestand na;
        try
        {
            (u, na) = Pot.Stap(potReg, toestand, invoer);
        }
        catch (Exception e) when (e is ArgumentException or NullReferenceException or InvalidOperationException or OverflowException)
        {
            // Onvolledige invoer die de combinator niet als reden had: ongeldig, met vervalregel.
            k.Reden("config", e.Message);
            (u, na) = Pot.Stap(potReg, toestand, invoer with { Reden = "config" });
        }

        if (!u.Geldig && k.CombinatorReden is null) k.ResultaatReden = u.Reden;
        return (Resultaat(u), na, null, epochs);
    }

    private static void V13(Context k, IEnumerable<(ulong Instantie, string[] Rollen)> groepen, Dictionary<string, RolWaarde> waarden, string soort)
    {
        var eigenaar = new Dictionary<string, ulong>();
        foreach (var (instantie, rollen) in groepen)
        {
            var series = new HashSet<string>();
            foreach (var rol in rollen)
            {
                if (waarden.GetValueOrDefault(rol) is { D: { } d, Info: { } info } && d.Sources.TryGetValue(info.Source, out var src))
                {
                    foreach (var s in src.Serials) series.Add(s.Serial);
                }
            }

            foreach (var s in series)
            {
                if (eigenaar.TryGetValue(s, out var ander) && ander != instantie)
                {
                    k.Reden("config", $"V13: serienummer {s} hoort bij {soort} {ander} én {soort} {instantie}");
                }
                else
                {
                    eigenaar[s] = instantie;
                }
            }
        }
    }

    /// <summary>Eén rol: toewijzing controleren (§6), status, stand-intervallen (§8.1), SoC of PV-aflezingen.</summary>
    private RolWaarde Rol(Context k, RolDef rol, BronRecord? rec, bool conflict, RegistratieBlok? reg)
    {
        var w = new RolWaarde();
        var dev = rol.Ref.Apparaat;
        var sleutel = rol.Ref.ToString();
        string status;
        string? reden = null;
        StandUit? begin = null, eind = null;
        var herkomst = HerkomstVan(k, rec);
        ChannelQuarter? chq = null;
        DeviceDescription? d = null;

        if (conflict) status = "conflict";
        else if (rec is null) status = Ontbreekt(k, dev);
        else if (rec.Ongeldig) status = "schema";
        else if (rec.V1?.Quarter is not { } q) status = "config";
        else
        {
            d = bron.Beschrijving(q.DescriptionHash) is { } bd && bd.OntvangenMs <= k.Cutoff ? bd.Beschrijving : null;
            if (d is null)
            {
                status = "config";
                reden = "beschrijving (d) van het record is onbekend";
            }
            else if (!d.Channels.TryGetValue(rol.Ref.Kanaal, out var info))
            {
                status = "config";
                reden = $"kanaal {rol.Ref.Kanaal} staat niet in de beschrijving";
            }
            else
            {
                w.Info = info;
                w.D = d;
                reden = Toewijzing(rol, info, d);
                if (reden is null && rol.Soort != "hulp")
                {
                    // Betekenis van het kanaal gelijk gebleven sinds de eerste waarneming onder deze versie (§6)?
                    var h = Handtekening(info, d);
                    if (k.Handtekeningen.TryGetValue(rol.Naam, out var oud) && oud != h)
                    {
                        reden = $"kanaal {rol.Ref} veranderde van betekenis of bron ({oud} → {h})";
                    }
                    else
                    {
                        k.Handtekeningen[rol.Naam] = h;
                    }
                }

                if (reden is not null) status = "config";
                else if (!q.Channels.TryGetValue(rol.Ref.Kanaal, out chq)) status = "ontbreekt";
                else status = chq.Status;
            }
        }

        if (rol.Kritiek)
        {
            // Conflict, schema, gat en een ontbrekend record zijn al per apparaat gemeld.
            if (status == "config") k.Reden("config", $"{rol.Naam}: {reden ?? "geen v1-record"}");
            else if (status == "ontbreekt" && rec is not null) k.Reden("ontbreekt", $"{rol.Naam}: kanaal ontbreekt in het record");
            else if (status is not ("ok" or "conflict" or "schema" or "gat" or "ontbreekt" or "onverbonden")) k.Reden(status, $"{rol.Naam}: status {status}");
        }

        // Stand-intervallen en waarden.
        if (rol.Soort is "teller" or "pvdc")
        {
            var eig = Eigenschappen(w.Info, rol.MaxW);
            var monsters = chq is not null && w.Info is not null ? Monsters(chq.BoundarySamples, w.Info) : null;
            var klok1 = KanaalKlok(k, dev, rec, w.Info, k.Q1);
            var vorig = k.Tellers.GetValueOrDefault(sleutel);
            TellerToestand start;
            GrensUitkomst b0;
            if (vorig is not null && vorig.Ps == k.Ps - Kw)
            {
                (start, b0) = (vorig.Toestand, vorig.Grens);
            }
            else
            {
                // Geen toestand van het vorige kwartier (eerste kwartier, of een kanaal dat net een rol kreeg): de
                // begingrens uit de grensmonsters van het record van q−1 zelf.
                (start, b0) = (TellerToestand.Leeg, new GrensUitkomst(null, "ontbreekt"));
                var (pr, _) = Record(dev, k.Ps - Kw, k.Cutoff);
                if (eig is not null && w.Info is not null && pr?.V1?.Quarter?.Channels.GetValueOrDefault(rol.Ref.Kanaal) is { } pq &&
                    Monsters(pq.BoundarySamples, w.Info) is { } pm)
                {
                    (b0, start) = StandInterval.Grens(TellerToestand.Leeg, eig, k.Q0, KanaalKlok(k, dev, pr, w.Info, k.Q0), pm);
                }
            }
            GrensUitkomst b1;
            TellerToestand nieuw;
            if (monsters is null || eig is null)
            {
                (b1, nieuw) = (new GrensUitkomst(null, monsters is null && chq is not null ? "monsters" : "ontbreekt"), TellerToestand.Leeg);
            }
            else
            {
                (b1, nieuw) = StandInterval.Grens(start, eig, k.Q1, klok1, monsters);
            }

            k.Tellers[sleutel] = new TellerStaat(k.Ps, rec?.Epoch ?? 0, nieuw, b1);
            w.Teller = rol.Kritiek && status != "ok" ? new TellerKwartier(b0.Stand, b1.Stand, status) : TellerKwartier.Uit(b0, b1);
            begin = b0.Stand is { } s0 ? new StandUit(Getallen.Normaal(s0.Lo), Getallen.Normaal(s0.Hi)) : null;
            eind = b1.Stand is { } s1 ? new StandUit(Getallen.Normaal(s1.Lo), Getallen.Normaal(s1.Hi)) : null;
            if (status == "ok" && w.Teller.Fout() is { } f) reden ??= f;
        }
        else if (rol.Soort == "soc" && chq is not null && w.Info is not null)
        {
            // De rekenregels gebruiken de laagste SoC in het kwartier: sleutel 4 (min). Zonder min: ontbreekt.
            if (chq.Min is { } min && Schaal(w.Info) is { } sch && Math.Abs(min) < MaxWaarde && Maal(min, sch) is { } sm) w.SocMin = Getallen.Normaal(sm);
            else reden ??= "SoC zonder minimum (sleutel 4)";
        }
        else if (rol.Soort == "pvac" && w.Info is not null)
        {
            w.PvAc = PvAc(k, rol, w.Info, rec);
        }

        k.Rollen.Add(new RolUit
        {
            Rol = rol.Naam,
            Apparaat = dev,
            Kanaal = rol.Ref.Kanaal,
            Kritiek = rol.Kritiek,
            Status = status,
            Herkomst = herkomst,
            Begin = begin,
            Eind = eind,
            SocMin = w.SocMin,
            Reden = reden,
        });
        return w;
    }

    /// <summary>
    /// Past het kanaal bij de rol (§3, §6)? Grootheid, richting, meetpunt, instantie, soort en eenheid moeten kloppen;
    /// een onbekende waarde maakt het kanaal niet toewijsbaar.
    /// </summary>
    private static string? Toewijzing(RolDef rol, ChannelInfo c, DeviceDescription d)
    {
        if (!d.Sources.ContainsKey(c.Source)) return $"kanaal {rol.Ref}: bron {c.Source} bestaat niet";
        if (rol.Soort == "hulp") return null;
        if (rol.Soort == "soc")
        {
            if (c.Quantity != "soc") return $"kanaal {rol.Ref}: grootheid '{c.Quantity}' is geen soc";
            if (c.Unit != "%") return $"kanaal {rol.Ref}: eenheid '{c.Unit}' is geen %";
            if (c.Kind != "momentwaarde") return $"kanaal {rol.Ref}: soort '{c.Kind}' is geen momentwaarde";
            if (c.MeasuringPoint is { } mp && mp != rol.Meetpunt) return $"kanaal {rol.Ref}: meetpunt '{mp}' past niet bij de koppeling";
            if (c.Instance != rol.Instantie) return $"kanaal {rol.Ref}: instantie {c.Instance} ≠ {rol.Instantie}";
            return SchaalFout(c) is { } sfSoc ? $"kanaal {rol.Ref}: {sfSoc}" : null;
        }

        if (c.Quantity != "energie") return $"kanaal {rol.Ref}: grootheid '{c.Quantity}' is geen energie";
        if (c.Direction != rol.Richting) return $"kanaal {rol.Ref}: richting '{c.Direction}' past niet bij {rol.Naam}";
        if (c.MeasuringPoint != rol.Meetpunt) return $"kanaal {rol.Ref}: meetpunt '{c.MeasuringPoint}' past niet bij {rol.Naam}";
        if (rol.Instantie is { } i && c.Instance != i) return $"kanaal {rol.Ref}: instantie {c.Instance} ≠ {i}";
        if (rol.Soort == "pvac")
        {
            if (c.Kind is not ("teller" or "teller-geintegreerd")) return $"kanaal {rol.Ref}: soort '{c.Kind}' is geen teller";
        }
        else if (c.Kind is not ("teller" or "teller-geintegreerd"))
        {
            return $"kanaal {rol.Ref}: soort '{c.Kind}' is geen teller";
        }

        if (c.Reset is not (null or "geen" or "periodiek" or "onbekend")) return $"kanaal {rol.Ref}: reset '{c.Reset}' is onbekend";
        return SchaalFout(c) is { } sf ? $"kanaal {rol.Ref}: eenheid '{c.Unit}': {sf}" : null;
    }

    private static string Handtekening(ChannelInfo c, DeviceDescription d)
    {
        var src = d.Sources[c.Source];
        var series = string.Join(",", src.Serials.Select(s => $"{s.Role}={s.Serial}").Order(StringComparer.Ordinal));
        return string.Join("|", c.Quantity, c.Direction ?? "", c.MeasuringPoint ?? "", c.Instance.ToString(CultureInfo.InvariantCulture),
            series, src.MeterId ?? "");
    }

    /// <summary>Grootste |exponent| in een kanaalbeschrijving.</summary>
    public const int MaxExponent = 9;

    /// <summary>Grenzen van de schaal (Wh of % per ruwe eenheid); daarbuiten is het kanaal onbruikbaar (<c>config</c>).</summary>
    public const decimal SchaalMax = 1_000_000_000_000m;

    public const decimal SchaalMin = 0.000_000_000_001m;

    /// <summary>Grootste geschaalde waarde (Wh of %); een monster, resolutie of wrap daarboven is onbruikbaar.</summary>
    public const decimal MaxGeschaald = 1_000_000_000_000_000m;

    /// <summary>
    /// Schaal van ruwe waarden naar Wh (energie) of procent (soc): 10^exponent × factor × eenheid. Null = onbruikbaar:
    /// onbekende eenheid, |exponent| &gt; 9, een factor met teller of noemer buiten [1, 10^15], of een schaal buiten
    /// [10^-12, 10^12]. Zo kan geen vermenigvuldiging met een geschaalde waarde overlopen (fail closed, B2).
    /// </summary>
    private static decimal? Schaal(ChannelInfo c)
    {
        decimal eenheid = c.Unit switch { "Wh" => 1m, "kWh" => 1000m, "%" => 1m, _ => 0m };
        if (eenheid == 0 || c.Exponent is < -MaxExponent or > MaxExponent) return null;
        var s = eenheid;
        for (var i = 0; i < Math.Abs(c.Exponent); i++) s = c.Exponent > 0 ? s * 10m : s / 10m;
        if (c.Factor is { } f)
        {
            const long maxF = 1_000_000_000_000_000;
            if (f.Numerator <= 0 || f.Denominator == 0 || f.Numerator > maxF || f.Denominator > maxF) return null;
            s = s * f.Numerator / f.Denominator; // ≤ 10^12 × 10^15: past ruim in decimal
        }

        return s is < SchaalMin or > SchaalMax ? null : s;
    }

    /// <summary>Ruwe waarde × schaal, of null als de uitkomst boven <see cref="MaxGeschaald"/> komt (zonder overloop).</summary>
    private static decimal? Maal(decimal ruw, decimal s)
    {
        // Ruwe waarden zijn hooguit ~1,8·10^19 en s ≤ 10^12; bij s ≤ 1 past het product altijd.
        var ok = s <= 1m ? Math.Abs(ruw * s) <= MaxGeschaald : Math.Abs(ruw) <= MaxGeschaald / s;
        return ok ? ruw * s : null;
    }

    /// <summary>Is het kanaal bruikbaar te schalen, met resolutie, wrap en vertraging binnen bereik? Null = ja.</summary>
    private static string? SchaalFout(ChannelInfo c)
    {
        if (Schaal(c) is not { } s) return "eenheid, exponent of factor is onbruikbaar";
        if (c.DelayS > (ulong)Termijn.MaxS || c.RefreshS > (ulong)Termijn.MaxS) return "vertraging of verversing is te groot";
        if (Maal(c.Resolution ?? 1, s) is null || (c.Wrap is { } w && Maal(w, s) is null)) return "resolutie of wrap is te groot";
        return null;
    }

    private static KanaalEigenschappen? Eigenschappen(ChannelInfo? c, decimal? maxW)
    {
        if (c is null || SchaalFout(c) is not null || Schaal(c) is not { } s) return null;
        return new KanaalEigenschappen(
            (long)(c.DelayS ?? 0) * 1000,
            Maal(c.Resolution ?? 1, s)!.Value,
            c.Wrap is { } wr ? Maal(wr, s) : null,
            c.Reset switch { "periodiek" => ResetSoort.Periodiek, null or "geen" => ResetSoort.Geen, _ => ResetSoort.Onbekend },
            maxW);
    }

    /// <summary>Grensmonsters geschaald naar Wh; null als een tijd of waarde buiten bereik ligt (<c>monsters</c>).</summary>
    private static IReadOnlyList<Monster>? Monsters(IReadOnlyList<BoundarySample>? bs, ChannelInfo c)
    {
        if (Schaal(c) is not { } s) return null;
        if (bs is null) return [];
        var uit = new List<Monster>(bs.Count);
        foreach (var m in bs)
        {
            if (m.TimeMs > (ulong)MaxTMs || Math.Abs(m.Value) > MaxWaarde || (m.High is { } h && Math.Abs(h) > MaxWaarde)) return null;
            if (Maal(m.Value, s) is not { } lo || Maal(m.High ?? m.Value, s) is not { } hi) return null;
            uit.Add(new Monster((long)m.TimeMs, lo, hi));
        }

        return uit;
    }

    /// <summary>AC-PV: aflezingen van naburige records van hetzelfde apparaat (§8.2, v0 §6.2).</summary>
    private PvAcKwartier? PvAc(Context k, RolDef rol, ChannelInfo info, BronRecord? rec)
    {
        if (Schaal(info) is not { } s || info.DelayS > (ulong)Termijn.MaxS || info.RefreshS > (ulong)Termijn.MaxS) return null;
        var vertraging = (long)(info.DelayS ?? 0);
        var vooruit = (vertraging + (long)(info.RefreshS ?? 0) + Kw - 1) / Kw;
        var aflezingen = bron.Kwartieren(rol.Ref.Apparaat, k.Ps - 4 * Kw, k.Ps + (vooruit + 1) * Kw)
            .Where(r => r.OntvangenMs <= k.Cutoff && r.V1?.Quarter is not null)
            .SelectMany(r => r.V1!.Quarter!.Channels.GetValueOrDefault(rol.Ref.Kanaal)?.Readings ?? [])
            .Where(a => a.TimeMs <= (ulong)MaxTMs && Math.Abs(a.Value) <= MaxWaarde && Maal(a.Value, s) is not null)
            .DistinctBy(a => a.TimeMs)
            .Select(a => new Monster((long)a.TimeMs, a.Value * s))
            .ToList();
        var klok = KanaalKlok(k, rol.Ref.Apparaat, rec, info, k.Q1);
        if (rol.Kritiek && !k.Definitief && klok.Geldig &&
            !aflezingen.Any(a => a.TMs >= k.Q1 + klok.AfwijkingMs + vertraging * 1000 + klok.OnzekerheidMs))
        {
            // Het record met de aflezing ná b₁ + L is er nog niet: wachten (§7.3).
            k.WachtOp.Add(rol.Ref.Apparaat);
        }

        if (Maal(info.Resolution ?? 1, s) is not { } res) return null;
        return new PvAcKwartier(aflezingen, vertraging * 1000, res, klok);
    }

    private static ResultaatUit Resultaat(KwartierUitkomst u) => new()
    {
        Correctie = Getallen.Normaal(u.Correctie),
        Netlading = Getallen.Normaal(u.Netlading),
        NaarNet = Getallen.Normaal(u.NaarNet),
        Huisdeel = Getallen.Normaal(u.Huisdeel),
        Overdracht = Getallen.Normaal(u.Overdracht),
        Pv = Getallen.Normaal(u.Pv),
        PvBronnen = u.PvBronnen,
        Afname = Getallen.Normaal(u.Afname),
        Terug = Getallen.Normaal(u.Terug),
        NlMaand = Getallen.Normaal(u.NlMaand),
        BnMaand = Getallen.Normaal(u.BnMaand),
        Accus = u.Accus.Select(a => new AccuUit
        {
            G = Getallen.Normaal(a.G),
            Correctie = Getallen.Normaal(a.Correctie),
            C = Getallen.Normaal(a.C),
            D = Getallen.Normaal(a.D),
            H = Getallen.Normaal(a.H),
            Cap = Getallen.Normaal(a.Cap),
            Deel = Getallen.Normaal(a.Deel),
            Netlading = Getallen.Normaal(a.Netlading),
            M = a.M is { } m ? Getallen.Normaal(m) : null,
        }).ToList(),
    };

    /// <summary>Kalendermaand (UTC) voor de maandmethode.</summary>
    public static string Maand(long ps) => DateTimeOffset.FromUnixTimeSeconds(ps).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // ================================================================================================ v0

    private static readonly HashSet<string> BruikbareVorige = ["ok", "deels", "reset"];

    /// <summary>
    /// Conservatieve laagste SoC (fractie) van een v0-kwartier zonder minimum: de SoC kan in het kwartier hooguit
    /// <c>ontladen/cap</c> onder het begin zakken, en lag hooguit <c>geladen/cap</c> onder het eind. Dus
    /// <c>soc_min = max(begin − ontladen/cap, eind − geladen/cap)</c>, ten hoogste <c>min(begin, eind)</c>, min één SoC-stap
    /// (de resolutie uit de registratie, onbekend: 1 procentpunt) en niet onder 0. Naar beneden afgerond op 10⁻⁶.
    /// </summary>
    /// <param name="beginPct">SoC (%) op het einde van q − 1.</param>
    /// <param name="eindPct">SoC (%) op het einde van q.</param>
    public static decimal V0SocMin(decimal beginPct, decimal eindPct, decimal geladenWh, decimal ontladenWh, decimal capaciteitWh, decimal resSocPct)
    {
        if (capaciteitWh <= 0) return 0m;
        decimal begin = beginPct / 100m, eind = eindPct / 100m;
        var ondergrens = Math.Max(begin - Math.Max(0m, ontladenWh) / capaciteitWh, eind - Math.Max(0m, geladenWh) / capaciteitWh);
        var stap = (resSocPct > 0 ? resSocPct : 1m) / 100m;
        var min = Math.Min(ondergrens, Math.Min(begin, eind)) - stap;
        return Math.Max(0m, Math.Round(min, 6, MidpointRounding.ToNegativeInfinity));
    }

    /// <summary>
    /// De impliciete v0-beschrijving (§6, §8.6): één v0-apparaat, v0-regels met ε via Rekenen.V0Correctie. Δ uit de
    /// eindstanden van q en q−1; de laagste SoC is een ondergrens uit begin, eind en de laad- en ontlaadtellers (v0-records
    /// hebben geen minimum, zie <see cref="V0SocMin"/>); AC-PV met de v0-grens uit de Envoy-aflezingen (sleutel 12) van
    /// naburige records. Het v0-apparaat is het ene apparaat in v0-formaat onder de koppelingen die op het einde van q al
    /// bestonden: een later gekoppeld apparaat verandert eerdere kwartieren niet.
    /// </summary>
    private (ResultaatUit?, PotToestand?, V0Toestand?, IReadOnlyDictionary<string, uint>) V0Pad(Context k, V0Toestand? v0)
    {
        var epochs = new Dictionary<string, uint>(k.Voor.Epochs);
        var reg = k.Rv?.Inhoud;
        // Onder de verbintenisregel het device_id van de versie zelf (§7.4); anders de koppelingen op het einde van q.
        string? dev;
        if (k.Regel)
        {
            dev = inst.ImplicietApparaat(k.Dv.AangemaaktMs);
        }
        else
        {
            var v0Apparaten = inst.ApparatenOp(k.Q1).Where(RecordCodec.IsValidDeviceId).ToList();
            dev = v0Apparaten.Count == 1 ? v0Apparaten[0] : null;
        }

        if (dev is null)
        {
            k.Reden("config", "de impliciete v0-beschrijving vraagt precies één gekoppeld v0-apparaat");
        }

        V0Params? par = null;
        if (reg is null) k.Reden("config", "geen registratie");
        else
        {
            par = reg.VoorV0();
            if (par is null) k.Reden("config", "v0-regels: de registratie moet precies één accu en een aansluitwaarde hebben");
            else if (reg.Accus[0].Koppeling != Koppeling.Dc) k.Reden("config", "v0-regels: de accu is DC-gekoppeld");
            var v = ImplicieteV0.Beschrijving.PvGeordend;
            if (reg.Pv.Count != v.Count || reg.Pv.Zip(v).Any(x => x.First.Koppeling != x.Second.Koppeling))
            {
                k.Reden("config", "v0-regels: de registratie moet de PV-velden [dc (pv_dc), ac (pv_ac)] hebben");
            }
        }

        BronRecord? rec = null, prev = null;
        if (dev is not null)
        {
            var (r, conflict) = Record(dev, k.Ps, k.Cutoff);
            if (conflict) k.Reden("conflict", $"{dev} heeft records in verschillende epochs voor dit kwartier");
            rec = r;
            if (rec is null && !conflict)
            {
                switch (Ontbreekt(k, dev))
                {
                    case "gat":
                        k.Reden("gat", $"{dev} meldt een gat");
                        break;
                    case "onverbonden":
                        k.Reden("onverbonden", $"{dev}: record is binnen maar niet tijdig verbonden");
                        k.WachtOp.Add(dev);
                        break;
                    default:
                        k.Reden("ontbreekt", $"{dev} heeft (nog) niet geleverd");
                        k.WachtOp.Add(dev);
                        break;
                }
            }
            else if (rec is not null && rec.V0 is null)
            {
                k.Reden("config", $"{dev} levert geen v0-record");
                rec = null;
            }

            var (p, pc) = Record(dev, k.Ps - Kw, k.Cutoff);
            prev = pc || p?.V0 is null ? null : p;
            if (rec is not null) epochs[dev] = rec.Epoch;
        }

        var b = ImplicieteV0.Beschrijving.Vervang(ImplicieteV0.Plaatshouder, dev ?? ImplicieteV0.Plaatshouder);
        var kritiek = new HashSet<string> { "p1_import", "p1_export", "bat_charge_dc", "bat_discharge_dc", "soc" };
        if (!k.Nacht)
        {
            kritiek.Add("pv_dc");
            kritiek.Add("pv_ac");
        }

        decimal? Delta(string naam, string rol, decimal? socMinUit = null)
        {
            ChannelValue? c = null, pc = null;
            rec?.V0?.Channels?.TryGetValue(naam, out c);
            prev?.V0?.Channels?.TryGetValue(naam, out pc);
            var status = rec is null ? "ontbreekt" : c is null ? "ontbreekt" : ImplicieteV0.Status(c.Status);
            var kr = kritiek.Contains(naam);
            if (kr && rec is not null && status != "ok") k.Reden(status == "ontbreekt" ? "ontbreekt" : status, $"{naam}: status {status}");
            decimal? d = c is not null && pc is not null && BruikbareVorige.Contains(pc.Status) ? c.EndWh - pc.EndWh : null;
            k.Rollen.Add(new RolUit
            {
                Rol = rol,
                Apparaat = dev ?? ImplicieteV0.Plaatshouder,
                Kanaal = ImplicieteV0.Kanalen[naam],
                KanaalNaam = naam,
                Kritiek = kr,
                Status = status,
                Herkomst = HerkomstVan(k, rec),
                Begin = pc is null ? null : new StandUit(pc.EndWh, pc.EndWh),
                Eind = c is null ? null : new StandUit(c.EndWh, c.EndWh),
                SocMin = socMinUit,
                Reden = status != "ok" ? status : d is null ? "ontbreekt (vorig kwartier)" : null,
            });
            return status == "ok" ? d : null;
        }

        var afname = Delta("p1_import", "net.afname");
        var terug = Delta("p1_export", "net.teruglevering");
        var geladen = Delta("bat_charge_dc", "accu.0.laden");
        var ontladen = Delta("bat_discharge_dc", "accu.0.ontladen");
        decimal? socMin = null;
        if (rec?.V0?.Channels?.GetValueOrDefault("soc") is { Status: "ok" } sc &&
            prev?.V0?.Channels?.GetValueOrDefault("soc") is { } ps && BruikbareVorige.Contains(ps.Status) &&
            geladen is { } dGeladen && ontladen is { } dOntladen && reg is { Accus.Count: 1 } r1)
        {
            socMin = V0SocMin(ps.EndWh, sc.EndWh, dGeladen, dOntladen, r1.Accus[0].CapaciteitWh, r1.Accus[0].ResSocPct);
        }

        _ = Delta("soc", "accu.0.soc", socMin is { } sm ? Getallen.Normaal(sm * 100m) : null);

        var pvDc = Delta("pv_dc", "pv.0");
        _ = Delta("pv_ac", "pv.1");
        foreach (var h in new[] { "inv_ac_out", "inv_ac_in", "inv_grid_import", "inv_grid_export" })
        {
            if (rec?.V0?.Channels?.ContainsKey(h) == true) _ = Delta(h, "hulp." + b.Hulp.First(x => x.Kanaal.Kanaal == ImplicieteV0.Kanalen[h]).Rol);
        }

        decimal pv = 0;
        if (!k.Nacht && dev is not null && reg is not null && reg.Pv.Count == 2)
        {
            if (pvDc is null) k.Reden("ontbreekt", "pv_dc ontbreekt");
            pv += pvDc ?? 0;
            var l = ImplicieteV0.PvAcVertragingS * 1000;
            var vooruit = (ImplicieteV0.PvAcVertragingS + ImplicieteV0.PvAcVerversingS + Kw - 1) / Kw;
            var lezingen = bron.Kwartieren(dev, k.Ps - 8 * Kw, k.Ps + (vooruit + 1) * Kw)
                .Where(r => r.OntvangenMs <= k.Cutoff && r.V0?.Envoy is not null)
                .SelectMany(r => r.V0!.Envoy!)
                .DistinctBy(e => e.ReadMs)
                .OrderBy(e => e.ReadMs)
                .ToList();
            var voor = lezingen.LastOrDefault(e => e.ReadMs <= k.Q0);
            var na = lezingen.FirstOrDefault(e => e.ReadMs >= k.Q1 + l);
            if (na is null && !k.Definitief) k.WachtOp.Add(dev);
            var (wh, _) = V0Correctie.PvGrens(voor?.WhLifetime, na?.WhLifetime, false, Nacht.ZonOp(k.Q0), reg.Pv[1].NominaalW / 4m);
            pv += wh;
        }

        var invoer = new V0Invoer(k.Ps, afname, terug, geladen, ontladen, socMin, pv, k.Nacht, k.CombinatorReden);
        if (par is null)
        {
            return (null, null, null, epochs);
        }

        var (res, na0) = V0Correctie.Stap(invoer, v0 ?? new V0Toestand(), par);
        if (!res.Geldig && k.CombinatorReden is null) k.ResultaatReden = res.Reden;
        var uit = new ResultaatUit
        {
            Correctie = Getallen.Normaal(res.Correctie),
            Netlading = Getallen.Normaal(res.Netlading),
            NaarNet = Getallen.Normaal(res.NaarNet),
            Huisdeel = Getallen.Normaal(res.Huisdeel),
            Pv = res.Geldig ? Getallen.Normaal(pv) : null,
            Afname = res.Geldig ? afname : null,
            Terug = res.Geldig ? terug : null,
            Eps = Getallen.Normaal(res.Eps),
            NlMaand = Getallen.Normaal(res.NlMaand),
            BnMaand = Getallen.Normaal(res.BnMaand),
            Accus = [new AccuUit { G = Getallen.Normaal(res.G), Correctie = Getallen.Normaal(res.Correctie) }],
        };
        return (uit, null, na0, epochs);
    }
}
