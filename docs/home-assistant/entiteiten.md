# Entiteiten en statistieken

Per OBP-apparaat maakt de integratie een Home Assistant-apparaat met sensoren en een probleemsensor voor de keten. Voor het Energy-dashboard schrijft ze per kanaal een externe uurstatistiek. Deze pagina beschrijft die entiteiten, de delta-regel waarmee energie per kwartier wordt bepaald, en de websocket-commando's voor de kaarten.

## Entiteiten per apparaat

De entity-ID's zijn vast en onafhankelijk van de taal: `<platform>.<apparaat>_<sleutel>`, met het apparaat-ID in slug-vorm. Voor het apparaat `obp-0123456789ab`:

| Entiteit | Naam | Waarde |
|---|---|---|
| `sensor.obp_0123456789ab_laatste_kwartier` | Laatste kwartier | tijdstempel van het begin van het nieuwste kwartierrecord; attribuut `ontvangen` = wanneer het knooppunt het ontving |
| `sensor.obp_0123456789ab_gaten_vandaag` | Gaten vandaag | aantal gat-records met een tijdbereik dat vandaag (lokale tijd) raakt |
| `sensor.obp_0123456789ab_blokken_verloren` | Verloren meetblokken | aantal meetblokken dat het meetkastje als verloren heeft gemeld (diagnostisch) |
| `sensor.obp_0123456789ab_epoch` | Epoch | de huidige `stream_epoch` (diagnostisch) |
| `sensor.obp_0123456789ab_teller_<kanaal>` | Teller `<kanaal>` | tellerstand (Wh, weergegeven in kWh) van het nieuwste kwartier met status `ok` of `deels`; attributen `period_start` en `status` |
| `binary_sensor.obp_0123456789ab_keten` | Keten | **aan** (probleem) als de keten niet `ok` is; attributen `keten`, `gat_records`, `afgewezen` |

Per energiekanaal van het apparaat komt er een tellersensor bij, bijvoorbeeld `sensor.obp_0123456789ab_teller_pv_ac`; de [kanaalnaam](#kanaalnamen) volgt uit wat het kanaal meet. Nieuwe apparaten en kanalen verschijnen vanzelf. De ketenstatus (`ok`, `onverklaard-gat`, `breuk`) komt van het knooppunt; zie [Keten, epochs en gaten](../protocol/keten.md).

De sensoren van een [correctie](correctie.md#sensoren) horen niet bij een OBP-apparaat maar bij een eigen apparaat met de naam van de correctie-entry. Die entry schrijft ook een eigen [statistiek](correctie.md#statistiek) `obp:obp_correctie…`.

## Kanaalnamen

Een kwartierrecord noemt zijn kanalen bij kanaal-id. Wat een kanaal meet, staat in de [apparaatbeschrijving](../protocol/kanalen.md); de integratie haalt die op bij het knooppunt (`GET /v1/beschrijvingen/{hash}`). Elk energietellerkanaal krijgt een naam op basis van zijn **betekenis** (meetpunt, richting en instantie), niet op basis van het kanaal-id, het label of de volgorde. Die naam staat in de unique_id van de tellersensor (`<apparaat>_teller_<kanaal>`), in de entity-ID en in de statistiek. Nummert het apparaat zijn kanalen anders, of verandert een label, dan blijven sensor en statistiek dus dezelfde.

| Meetpunt | Richting | Kanaalnaam |
|---|---|---|
| `net` | `afname` | `p1_import` |
| `net` | `teruglevering` | `p1_export` |
| `accu-dc` | `laden` | `bat_charge_dc` |
| `accu-dc` | `ontladen` | `bat_discharge_dc` |
| `pv-dc` | `productie` | `pv_dc` |
| `pv-ac` | `productie` | `pv_ac` |
| andere | andere | `<meetpunt>_<richting>`, bijvoorbeeld `accu_ac_laden` |

- Instantie 1, 2, … krijgt `_1`, `_2`, … achter de naam: het tweede AC-PV-veld is `pv_ac_1`.
- Hebben twee kanalen van één apparaat dezelfde betekenis, dan houdt het laagste kanaal-id de naam en krijgt het andere `_k<kanaal-id>` erachter.
- Alleen kanalen met grootheid `energie`, soort `teller` of `teller-geintegreerd` en eenheid `Wh` of `kWh` krijgen een sensor en een statistiek. De ruwe waarde wordt omgerekend naar Wh met `exponent` en `factor`; een stand kan dan een fractie van een Wh zijn. SoC- en vermogenskanalen vallen weg.
- Zolang het knooppunt de beschrijving van een kwartier niet heeft, telt dat kwartier niet mee. Komt de beschrijving later binnen, dan neemt de integratie het kwartier bij de volgende poll alsnog op, inclusief de statistiek.
- PV-standen voor een [correctie](correctie.md) in modus sensoren (*PV uit OBP-records*) zijn de som van alle AC-PV-velden van het apparaat, alleen in kwartieren waarin elk veld een bruikbare stand heeft.

Apparaten met de oudere kwartierrecords (`kind: "q"`) hebben vaste kanaalnamen; daarvoor gelden de kanalen uit het overzicht van het knooppunt, ongewijzigd.

### Overstap naar het protocolformaat

Begint een apparaat met hetzelfde `device_id` een nieuwe epoch met records in het protocolformaat (`kind: "q1"`), dan loopt alles door:

- Een kanaal met dezelfde betekenis houdt dezelfde naam, dus **dezelfde tellersensor en dezelfde statistiek**. Voor de Envoy is dat `pv_ac`.
- De delta-regel kijkt over de epochgrens heen: de eerste stand in het nieuwe formaat krijgt de laatste oude stand als basis. Het kwartier van de overstap telt dus mee, zonder sprong, zolang de teller dezelfde is (zelfde eenheid na omrekening, en hetzelfde serienummer als het oude record er een had).
- Verschilt het serienummer, dan krijgt dat ene kwartier de reden `ander-serienummer` en geen delta: de statistiek mist dan dat kwartier, maar springt niet.
- Nieuwe kanalen (bijvoorbeeld `p1_import` als het meetkastje nu ook de P1-poort leest) krijgen een nieuwe sensor en een statistiek die bij 0 begint.
- Een oud kanaal zonder tegenhanger in het nieuwe formaat houdt zijn sensor zolang er oude records in de werkset (16 dagen) staan; daarna is de sensor niet meer beschikbaar en blijft de statistiek staan zoals ze was.

## Externe statistieken

Voor elk kanaal schrijft de integratie een externe statistiek met id

```text
obp:<apparaat>_<kanaal>
```

bijvoorbeeld `obp:obp_0123456789ab_pv_ac`. Het is een energiestatistiek in Wh met een cumulatieve som (`has_sum`).

- Per uur is `state` de som van de kwartierdelta's in dat uur en `sum` het lopende totaal.
- Een kwartier telt bij het uur **waarin het kwartier valt**, niet bij het moment waarop Home Assistant het ophaalt.
- Komt een record laat binnen (het meetkastje had gebufferd), dan schrijft de integratie vanaf het eerste gewijzigde uur alle latere uren opnieuw, in één keer.
- Uren zonder delta krijgen `state` 0. Kwartieren zonder delta (`delta_wh = null`) tellen niet mee; de [kwartierkaart](kaarten.md) laat zien waar dat zo is.
- Bij de eerste import bouwt de integratie de hele geschiedenis op die het knooppunt heeft, met `sum` vanaf 0.

### Welke kies je in het Energy-dashboard?

!!! warning "Kies de statistiek, niet de sensor"
    Kies in het Energy-dashboard de **statistiek** `obp:<apparaat>_<kanaal>` en **niet** de sensor `sensor.<apparaat>_teller_<kanaal>`.

    - De statistiek boekt elk kwartier op het juiste uur en wordt achteraf gecorrigeerd als een record laat binnenkomt.
    - De sensor is een gewone `total_increasing`-sensor. Home Assistant boekt de toename op het moment dat de stand verandert, dus bij laat binnengekomen records op het verkeerde uur.
    - Kies je beide, dan telt dezelfde energie twee keer.

## Delta-regel

De integratie berekent de energie per kwartier zelf uit de oplopende tellerstanden (`end_wh`) die het knooppunt levert. Dezelfde code gebruiken de sensoren, de statistieken en de kaart.

Per kanaal loopt ze de kwartieren in tijdvolgorde af en onthoudt ze de laatste **basis**: het laatste kwartier met een bruikbare stand.

\[
\text{delta}_q = \text{end\_wh}_q - \text{end\_wh}_{\text{basis}}
\]

- Een stand is bruikbaar als de status `ok`, `deels` of `reset` is en de stand groter is dan 0. In het protocolformaat telt ook `wrap` als het kanaal een omslagwaarde (`wrap`) heeft; een lagere stand dan de basis is dan een omslag als het verschil kleiner is dan de helft van die waarde. Een kanaal zonder stand (`eind` leeg) is niet bruikbaar.
- Ligt de basis direct vóór het kwartier, dan is de delta gewoon de energie van dat kwartier.
- Ontbreken er kwartieren tussen basis en kwartier, dan bevat de delta de energie van die hele periode. Het resultaat krijgt dan `ingehaald_van`: het begin van de periode die is **ingehaald**. De kaart toont dat met een eigen markering.
- Kan er geen delta bepaald worden, dan is `delta_wh` leeg en staat er een **reden** bij.

| Reden | Wanneer | Wordt dit kwartier de nieuwe basis? |
|---|---|---|
| `status` | geen record met een geldige status (`fout`, `geen-data`, `token-verlopen`) | nee |
| `nul-stand` | de stand is 0; een bron die net herstart meldt dat soms (zie [Envoy](../firmware/envoy.md#herstart-van-de-envoy)) | nee |
| `niet-eenduidig` | voor hetzelfde kwartier zijn er records met verschillende standen (bijvoorbeeld uit twee epochs). Het eerstvolgende bruikbare kwartier krijgt dezelfde reden, omdat de basis dan niet vaststaat | het kwartier zelf: ja, maar zonder vaste stand; het kwartier daarna: ja, met zijn eigen stand |
| `reset` | de bron meldt dat de teller is teruggezet | ja |
| `geen-basis` | er is nog geen eerdere bruikbare stand (het eerste kwartier) | ja |
| `te-oud` | de basis ligt meer dan 7 dagen terug | ja |
| `ander-serienummer` | het serienummer van de bron verschilt van dat van de basis (andere Envoy) | ja |
| `negatief` | de stand is lager dan die van de basis, zonder `reset`-status | ja |

Records mogen in willekeurige volgorde en meer dan één keer binnenkomen; ze worden gegroepeerd per kanaal en `period_start`. Gat-records worden genegeerd: een gat blijkt uit kwartieren die ontbreken.

Welke bron bij een kanaal hoort (voor het serienummer), ligt bij de oudere kwartierrecords vast: `pv_ac` → `envoy`, kanalen die met `p1_` beginnen → `p1`, de rest → `growatt`. In het protocolformaat staat de bron per kanaal in de beschrijving; het serienummer zijn de serienummers van die bron in het kwartier (of anders in de beschrijving), gesorteerd en met komma's samengevoegd.

## Websocket-commando's

De kaarten halen hun gegevens via de websocket van Home Assistant. Het token van het knooppunt blijft in Home Assistant. Tijden zijn Unix-seconden (UTC), het venster is `[from, to)` en mag hooguit 8 dagen zijn.

| Type | Parameters | Antwoord |
|---|---|---|
| `obp/entries` | — | per geladen knooppunt-entry: `entry_id`, `title`, `devices` |
| `obp/quarters` | `device_id`, `from`, `to`, optioneel `entry_id` | `device` (samenvatting), `quarters` (per kwartier de kanalen met status, stand, samples, `delta_wh`, `ingehaald_van`, `reden`, plus `epoch`, `seq`, `received_at`, `blocks`) en `gaps` |
| `obp/correctie` | `from`, `to`, optioneel `entry_id` (een correctie-entry, of een knooppunt-entry met een correctie) | de correctie per kwartier, het totaal over het venster, de lopende totalen, `echt_vanaf`, `modus` (`knooppunt` of `sensoren`) en de gebruikte parameters; in modus knooppunt ook `installatie`. Zonder `entry_id` de oudste actieve correctie, zoals bij de [correctiekaart](kaarten.md#obp-correctie-card). Zie [Correctie](correctie.md) |

Foutcodes: `invalid_window` (venster leeg of groter dan 8 dagen), `not_found` (onbekend apparaat, of geen geladen entry met een correctie) en `node_error` (het knooppunt gaf een fout).

Voorbeeld vanuit de ontwikkelaarstools of een eigen kaart:

```js
const res = await hass.callWS({
  type: "obp/quarters",
  device_id: "obp-0123456789ab",
  from: 1798758000,
  to: 1798844400,
});
```

## Zie ook

- [Integratie](index.md)
- [Kaarten](kaarten.md)
- [Kanalen en statussen](../protocol/kanalen.md)
