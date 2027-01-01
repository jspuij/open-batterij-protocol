using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Obp.Core.Installaties;
using Obp.Core.Records;
using Obp.Core.Stempels;
using Microsoft.Extensions.Logging;

namespace Obp.Node.Storage;

/// <summary>Antwoord van <c>GET /v1/installaties/{id}/kwartieren</c>.</summary>
public sealed record KwartierenAntwoord(string Installatie, long Van, long Tot, IReadOnlyList<KwartierUit> Kwartieren, TotaalUit Totaal);

public sealed record InstallatieOverzicht(
    string Id, long Aangemaakt, IReadOnlyList<string> Apparaten, int? BeschrijvingVersie, int? RegistratieVersie, long? Begin);

/// <summary>
/// Een versie in de lees-API. <c>verbintenis</c> is per dienst de vroegste stempel en verbintenistijd, of null (ontwerp
/// tijdstempels §7.2); <c>geldig_vanaf_eff</c> staat er alleen als de verbintenisregel ooit begon (anders geldt
/// <c>geldig_vanaf</c>), en is dan null zolang de versie niet verbonden is.
/// </summary>
public sealed record VersieDto(int Versie, string Hash, long GeldigVanaf, long Aangemaakt, bool ImplicietV0, object Inhoud, string Cbor,
    IReadOnlyDictionary<string, VerbondenUit>? Verbintenis)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Effectief? GeldigVanafEff { get; init; }
}

/// <summary><c>geldig_vanaf_eff</c>: een getal of een expliciete null (het veld zelf ontbreekt zonder verbintenisregel).</summary>
[JsonConverter(typeof(EffectiefConverter))]
public readonly record struct Effectief(long? Waarde);

public sealed class EffectiefConverter : JsonConverter<Effectief>
{
    public override Effectief Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.TokenType == JsonTokenType.Null ? null : reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, Effectief value, JsonSerializerOptions options)
    {
        if (value.Waarde is { } w) writer.WriteNumberValue(w);
        else writer.WriteNullValue();
    }
}

public sealed record KoppelingDto(string DeviceId, long Aangemaakt);

public sealed record InstallatieDetail(
    string Id, long Aangemaakt, IReadOnlyList<KoppelingDto> Apparaten, IReadOnlyList<VersieDto> Beschrijvingen, IReadOnlyList<VersieDto> Registraties,
    string ImplicieteV0Hash);

/// <summary>
/// Installaties op het knooppunt: beheer (nieuw, koppelen, versies) en de gecombineerde kwartieren met finaliteit.
/// <para>
/// <b>Definitief is definitief</b> (ontwerp v1 §7.5): een kwartier waarvan de definitieve termijn voorbij is, wordt één
/// keer berekend (in volgorde, vanaf de bewaarde toestand van het vorige kwartier) en met de toestand daarna in
/// <c>installatie_kwartieren</c> gezet. De termijn is monotoon (nooit vóór die van het vorige kwartier) en het knooppunt
/// finaliseert <see cref="Combinator.MargeMs"/> erna. Daarna komt het altijd uit die tabel, ook na een nieuwe bibliotheek, een nieuwe
/// η-tabel of later binnengekomen data. Voorlopige kwartieren worden bij elk verzoek uitgerekend vanaf de laatste
/// bewaarde toestand.
/// </para>
/// </summary>
public sealed class InstallatieDienst(RecordStore store, ILogger? log = null)
{
    /// <summary>Zoveel definitieve kwartieren per transactie bij het inhalen van een achterstand.</summary>
    public const int BatchGrootte = 500;

    private static readonly ConcurrentDictionary<string, object> Sloten = new();

    public IReadOnlyList<InstallatieOverzicht> Lijst()
    {
        var nu = store.UtcNow.ToUnixTimeSeconds();
        return store.InstallatieIds().Select(id =>
        {
            var g = store.Installatie(id)!;
            var q = nu - nu % 900;
            return new InstallatieOverzicht(id, store.InstallatieAangemaakt(id) ?? 0, g.Apparaten,
                g.BeschrijvingOp(q)?.Nummer ?? g.Beschrijvingen.LastOrDefault()?.Nummer,
                g.RegistratieOp(q)?.Nummer ?? g.Registraties.LastOrDefault()?.Nummer, g.Begin);
        }).ToList();
    }

    public InstallatieDetail? Detail(string id)
    {
        var g = store.Installatie(id);
        if (g is null) return null;
        var bron = store.VerbintenisBron();
        var regel = bron is null ? null : new VerbintenisRegel(bron);
        var nu = store.UtcNow.ToUnixTimeMilliseconds();
        Effectief? Eff(string soort, int nr, long vanaf) => regel is null ? null : new Effectief(regel.GeldigVanafEff(id, soort, nr, vanaf, nu));
        return new InstallatieDetail(id, store.InstallatieAangemaakt(id) ?? 0,
            store.Koppelingen(id).Select(k => new KoppelingDto(k.DeviceId, k.Aangemaakt)).ToList(),
            g.Beschrijvingen.Select(v => new VersieDto(v.Nummer, Convert.ToHexStringLower(v.Hash), v.GeldigVanafS, v.AangemaaktMs, v.Inhoud.Impliciet,
                BeschrijvingCodec.ToJson(v.Inhoud), Convert.ToBase64String(store.VersieBytes(false, id, v.Nummer)!),
                regel?.VersieVerbintenis(id, VersieBlad.Beschrijving, v.Nummer))
            {
                GeldigVanafEff = Eff(VersieBlad.Beschrijving, v.Nummer, v.GeldigVanafS),
            }).ToList(),
            g.Registraties.Select(v => new VersieDto(v.Nummer, Convert.ToHexStringLower(v.Hash), v.GeldigVanafS, v.AangemaaktMs, false,
                RegistratieCodec.ToJson(v.Inhoud), Convert.ToBase64String(store.VersieBytes(true, id, v.Nummer)!),
                regel?.VersieVerbintenis(id, VersieBlad.Registratie, v.Nummer))
            {
                GeldigVanafEff = Eff(VersieBlad.Registratie, v.Nummer, v.GeldigVanafS),
            }).ToList(),
            Convert.ToHexStringLower(ImplicieteV0.Hash));
    }

    /// <summary>Nieuwe beschrijvingsversie uit JSON (CLI en schrijf-API).</summary>
    public VersieOpgeslagen BeschrijvingUitJson(string id, JsonElement json)
    {
        var (b, vanaf) = Lees(() => BeschrijvingCodec.FromJson(json));
        return store.NieuweBeschrijving(id, b, vanaf);
    }

    public VersieOpgeslagen RegistratieUitJson(string id, JsonElement json)
    {
        var (r, vanaf) = Lees(() => RegistratieCodec.FromJson(json));
        return store.NieuweRegistratie(id, r, vanaf);
    }

    /// <summary>JSON lezen: elke fout in de invoer (ook een getal dat niet past) is een 400, nooit een 500.</summary>
    private static T Lees<T>(Func<T> lees)
    {
        try
        {
            return lees();
        }
        catch (Exception e) when (e is DocumentException or FormatException or OverflowException or InvalidOperationException or ArgumentException)
        {
            throw new BeheerException(400, e is DocumentException ? e.Message : $"ongeldige invoer: {e.Message}");
        }
    }

    /// <summary>
    /// Gecombineerde kwartieren in [<paramref name="van"/>, <paramref name="tot"/>) (Unix-s, kwartiergrenzen). Alleen
    /// kwartieren die voorbij zijn en onder een beschrijving vallen. Null als de installatie niet bestaat.
    /// </summary>
    public KwartierenAntwoord? Kwartieren(string id, long van, long tot)
    {
        var inst = store.Installatie(id);
        if (inst is null) return null;
        var lijst = new List<KwartierUit>();
        if (inst.Begin is not { } begin) return new KwartierenAntwoord(id, van, tot, lijst, TotaalUit.Van(lijst));

        lock (Sloten.GetOrAdd(id, _ => new object()))
        {
            var nu = store.UtcNow.ToUnixTimeMilliseconds();
            var comb = new Combinator(inst, store.Bron(), waarschuwing: w => log?.LogWarning("{Waarschuwing}", w), verbintenis: store.VerbintenisBron());
            var laatste = store.LaatsteDefinitief(id);
            var toestand = laatste is null ? CombinatorToestand.Begin : CombinatorToestand.UitJson(laatste.Toestand);
            var volgende = laatste is null ? begin : laatste.PeriodStart + 900;

            // Review B5: zolang er nog geen kwartier is, begint de installatie pas bij het eerste kwartier met een geldende
            // beschrijving (onder de verbintenisregel: een verbonden versie). Kwartieren daarvoor bestaan niet, net als vóór
            // de eerste geldig_vanaf.
            var begonnen = laatste is not null;

            // 1. Finaliseren: in volgorde, zolang de effectieve termijn (plus marge) voorbij is; per batch één transactie.
            var batch = new List<(KwartierUit, string, string)>();
            while (volgende < tot && (volgende + 900) * 1000 <= nu && nu >= comb.EffectieveTermijnMs(volgende, toestand, nu) + Combinator.MargeMs)
            {
                if (!begonnen && !(begonnen = comb.Begonnen(volgende, toestand, nu)))
                {
                    volgende += 900;
                    continue;
                }

                var (uit, na) = comb.Kwartier(volgende, toestand, nu);
                batch.Add((uit, JsonSerializer.Serialize(uit, KwartierUit.Json), na.NaarJson()));
                if (batch.Count >= BatchGrootte)
                {
                    store.BewaarDefinitief(id, batch);
                    batch.Clear();
                }

                toestand = na;
                volgende += 900;
            }

            store.BewaarDefinitief(id, batch);

            // 2. Bewaarde kwartieren in het venster, letterlijk zoals bewaard.
            foreach (var b in store.Definitief(id, van, tot))
            {
                lijst.Add(JsonSerializer.Deserialize<KwartierUit>(b.Json, KwartierUit.Json)!);
            }

            // 3. Voorlopig: vanaf de laatste bewaarde toestand, bij elk verzoek opnieuw.
            for (var q = volgende; q < tot && (q + 900) * 1000 <= nu; q += 900)
            {
                if (!begonnen && !(begonnen = comb.Begonnen(q, toestand, nu))) continue;
                (var uit, toestand) = comb.Kwartier(q, toestand, nu);
                if (q >= van) lijst.Add(uit);
            }
        }

        return new KwartierenAntwoord(id, van, tot, lijst, TotaalUit.Van(lijst));
    }

    /// <summary>De JSON van bewaarde definitieve kwartieren, exact (voor tests en controle).</summary>
    public IReadOnlyList<string> BewaardeJson(string id, long van, long tot) => store.Definitief(id, van, tot).Select(b => b.Json).ToList();
}
