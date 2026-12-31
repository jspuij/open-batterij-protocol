# Records v1

Versie 1 van het recordformaat (sleutel 0 = `1`) beschrijft kanalen met een **betekenis** in plaats van een vaste naam, zodat elke omvormer, batterij en meter past, en meerdere meetapparaten per aansluiting kunnen meten. Er zijn drie soorten: de apparaatbeschrijving (`"d"`), het kwartierrecord (`"q"`) en het gat-record (`"gap"`). Deze pagina legt alle integer-sleutels vast.

!!! info "Status"
    Het knooppunt accepteert v1 naast v0. v0-records worden precies zo verwerkt als op de pagina [Kwartierrecords](records.md). De referentiefirmware schrijft nog v0; v1-firmware volgt.

## Wat gelijk blijft

- De [CBOR-regels](records.md#cbor-regels) van v0 gelden ongewijzigd, ook voor alle latere versies: deterministisch, één sleuteltype per map, alleen `uint`, negatieve gehele getallen, tekst, bytes, arrays, maps en `null`, maximaal 16 niveaus. **Nergens floats**: een breuk is `[teller, noemer]`.
- De [recordhash](records.md#recordhash) is SHA-256 over de exacte bytes.
- De keten per apparaat (`device_id`, `stream_epoch`, `seq`, `prev_hash`) en de gat-records werken zoals in [Keten, epochs en gaten](keten.md).
- De recordversie wisselt alleen bij een nieuwe epoch.

## Bevroren envelop

Sleutels 0–5 zijn voor **alle toekomstige versies** gelijk. Een knooppunt dat een versie niet kent, leest alleen deze sleutels en kan het record dan toch opslaan en bevestigen.

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `versie` | uint | `1` voor deze pagina. |
| 1 | `soort` | tekst | `"d"`, `"q"` of `"gap"`. Niet leeg. |
| 2 | `device_id` | tekst | `^[a-z0-9]{1,16}:[a-z0-9._-]{1,47}$` (bijvoorbeeld `esp32:0123456789ab`) **of** de v0-vorm `^obp-[0-9a-f]{12}$`. |
| 3 | `stream_epoch` | uint | 1 … 4294967295. |
| 4 | `seq` | uint | ≥ 1. |
| 5 | `prev_hash` | bytes | Leeg bij `seq` 1, anders precies 32 bytes. |

Een fout in de envelop is een **definitieve** weigering (`schema`).

## Uitbreidbaarheid

| Regel | Betekenis |
|---|---|
| Must-ignore | Een lezer negeert onbekende sleutels in **elke** map met integer-sleutels, ook in geneste maps (kanaal, bron, kanaalwaarde, klok). Moet een lezer iets nieuws begrijpen, dan gaat de hoofdversie omhoog. |
| Extensies | Integer-sleutels **≥ 64** zijn extensies uit een register in de repository. Het knooppunt negeert ze. |
| Leveranciersvelden | Sleutel **63** is in elke structuur-map (record, `apparaat`, bron, serienummer, kanaal, `methode`, kanaalwaarde, `klok`, meting) gereserveerd voor een map met **tekstsleutels** voor vrije velden, bijvoorbeeld `{"leverancier.veld": …}`. Het knooppunt controleert alleen dat het een map met tekstsleutels is. In een map van ids (bronnen, kanalen, blokken) is 63 gewoon een id. |
| Open lijsten | Statussen, gatredenen en de tekstwaarden in een kanaalbeschrijving zijn open. Een onbekende waarde is geldig in het record; een kanaal met een onbekende `grootheid`, `richting`, `meetpunt` of `soort` is later alleen niet toewijsbaar aan een rol. |
| Niet hergebruikt | v0-sleutels 7, 8, 11, 12 en 15–19 hebben in v1 geen betekenis en worden niet hergebruikt. Een lezer negeert ze (must-ignore). |

## Sleutels op het bovenste niveau

| Sleutel | Naam | Soort | CBOR-type | Regel |
|---|---|---|---|---|
| 0–5 | envelop | alle | | Zie hierboven. |
| 6 | `period_start` | `q` | uint | Begin van het kwartier in Unix-seconden UTC, altijd een veelvoud van 900. Strikt oplopend binnen een epoch. |
| 9 | `vorige_epoch_hash` | alle | bytes(32) | Optioneel, alleen bij `seq` 1. Zoals [in v0](keten.md#nieuwe-epoch). |
| 10 | `kanalen` | `q` | map uint → [kanaalwaarde](#kanaalwaarde) | Per kanaal-id de waarde in dit kwartier. |
| 13 | `blokken` | `q` | map uint → bytes(32) | Optioneel. Per bron-id de SHA-256 van het [meetblok](meetblokken.md). |
| 14 | `serienummers` | `q` | map uint → array van [serienummers](#serienummer) | Optioneel. Per bron-id de serienummers zoals in dit kwartier gelezen. |
| 20 | `gat_soort` | `gap` | tekst | `"seq"` of `"tijd"`, zoals v0. |
| 21 | `gat_epoch` | `gap` | uint | Verplicht bij `"seq"` (1 … 2^32−1), verboden bij `"tijd"`. |
| 22 | `gat_van` | `gap` | uint | Zoals v0. |
| 23 | `gat_tot` | `gap` | uint | Zoals v0, inclusief; `gat_van ≤ gat_tot`. |
| 24 | `gat_reden` | `gap` | tekst | Open lijst volgens `^[a-z0-9-]{1,24}$`; bekend: `ring-vol`, `herstart`, `geen-tijd`, `stroomuitval`. |
| 25 | `beschrijving` | `q` | bytes(32) | Recordhash van de geldende `d` van hetzelfde apparaat. |
| 26 | `klok` | `q` | map, zie [Klok](#klok) | Klokgegevens van het apparaat. |
| 30 | `apparaat` | `d` | map, zie [Apparaat](#apparaat) | |
| 31 | `bronnen` | `d` | map uint → [bron](#bron) | Sleutel is het bron-id. |
| 32 | `kanalen` | `d` | map uint → [kanaalbeschrijving](#kanaalbeschrijving) | Sleutel is het kanaal-id. |
| 33 | `tijdstip_ms` | `d` | uint | Optioneel. Moment van aanmaken (Unix-ms, klok van het apparaat). Informatief. |
| 63 | `leverancier` | alle | map tekst → elk | Optioneel. Vrije velden. |
| ≥ 64 | extensies | alle | elk | Genegeerd. |

**Verplicht bij `"d"`:** 30, 31, 32. **Bij `"q"`:** 6, 10, 25, 26. **Bij `"gap"`:** 20, 22, 23, 24, plus 21 bij `"seq"`.

## Apparaatbeschrijving (`"d"`)

De `d` beschrijft het meetapparaat, zijn bronnen en zijn kanalen. Het apparaat schrijft een `d` bij de start van een epoch (de `d` is dan het record met `seq` 1), bij elke configuratiewijziging en minstens elke 24 uur. Een `d` gaat in op de volgende kwartiergrens; elk `q`-record noemt de hash van de `d` die voor dat kwartier geldt (sleutel 25). Het apparaat verwijdert de geldende `d` niet uit zijn ring zolang die niet bevestigd is.

### Apparaat

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `merk` | tekst | Verplicht, niet leeg. |
| 1 | `model` | tekst | Verplicht, niet leeg. |
| 2 | `hardware` | tekst | Optioneel. |
| 3 | `firmware` | tekst | Verplicht, niet leeg. |
| 4 | `serie` | tekst | Optioneel. Serienummer van het meetapparaat zelf. |

### Bron

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `type` | tekst | Verplicht. Open lijst, bijvoorbeeld `dsmr5`, `dsmr4`, `emucs`, `modbus:<kaart>`, `envoy-local`. |
| 1 | `serienummers` | array van [serienummers](#serienummer) | Optioneel; weggelaten = geen. |
| 2 | `meter_id` | tekst | Optioneel. Identificatie van de meter (P1: equipment identifier). |
| 3 | `label` | tekst | Optioneel, informatief. |

### Serienummer

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `rol` | tekst | Verplicht. Bijvoorbeeld `omvormer`, `accu`, `bms`, `meter`, `envoy`. |
| 1 | `serie` | tekst | Verplicht, niet leeg. |

### Kanaalbeschrijving

Het kanaal-id (de sleutel in map 32) is een klein geheel getal dat **blijvend** is: het staat in de configuratie van het apparaat en blijft gelijk over epochs.

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `bron` | uint | Verplicht. Id van een bron in **dezelfde** `d`; anders is de `d` ongeldig. |
| 1 | `grootheid` | tekst | Verplicht. Gespecificeerd: `energie`, `vermogen`, `soc`. Open lijst. |
| 2 | `richting` | tekst | `afname`, `teruglevering`, `laden`, `ontladen`, `productie`. Open lijst; weggelaten bij bijvoorbeeld SoC. |
| 3 | `meetpunt` | tekst | `net`, `accu-dc`, `accu-ac`, `pv-dc`, `pv-ac`, `omvormer-ac`. Open lijst. |
| 4 | `instantie` | uint | Accu 0, accu 1, PV-veld 0, … Weggelaten = 0. |
| 5 | `eenheid` | tekst | Verplicht, bijvoorbeeld `Wh`, `W`, `%`. |
| 6 | `exponent` | int | Waarde × 10^exponent in de eenheid (`Wh` met exponent 2 = stappen van 0,1 kWh). Weggelaten = 0. |
| 7 | `factor` | `[teller, noemer]` | Optioneel. Extra schaal als breuk; teller int, noemer uint ≥ 1. |
| 8 | `resolutie` | uint ≥ 1 | Optioneel. Kleinste stap van de ruwe waarde; bij SoC de stap in procentpunt. |
| 9 | `soort` | tekst | Verplicht. `teller`, `teller-geintegreerd`, `momentwaarde`. Open lijst. |
| 10 | `reset` | tekst | `geen`, `periodiek` (dagteller), `onbekend`. |
| 11 | `wrap` | uint ≥ 1 | Optioneel. Modulus van een teller die omslaat; weggelaten = geen. |
| 12 | `interval_ms` | uint | Nominaal uitleesinterval. |
| 13 | `vertraging_s` | uint | Hoe ver de gelezen waarde achterloopt op de werkelijkheid. |
| 14 | `verversing_s` | uint | Hoe vaak de bron haar waarde ververst; 0 = direct. |
| 15 | `tijdsoort` | tekst | `ontvangst` (tijd van het apparaat) of `bron` (tijdstempel van de bron). |
| 16 | `bron_klok_onzeker_s` | uint | Bij `tijdsoort` `bron`: onzekerheid van die klok. |
| 17 | `methode` | map | Bij `teller-geintegreerd`: `0` naam (tekst, bijvoorbeeld `trapezium`), `1` `gap_max_s` (uint), `2` `dode_zone_w` (uint). |
| 18 | `label` | tekst | Optioneel, informatief (bijvoorbeeld `net_afname`). |

Tekens worden in het apparaat genormaliseerd: records volgen altijd de protocolconventie (alle tellers oplopend, richting in het veld `richting`). Een bron met alleen netto vermogen wordt in het apparaat geïntegreerd tot twee kanalen per richting.

## Kwartierrecord (`"q"`)

### Kanaalwaarde

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `eind` | int of `null` | Verplicht. Laatste waarde in het kwartier, of `null` als er geen is. Alleen gemak: de rekenregels gebruiken de grensmonsters. |
| 1 | `status` | tekst | Verplicht. Open verzameling volgens `^[a-z0-9-]{1,24}$`. Alleen `ok` is bruikbaar; vastgelegd zijn verder `deels`, `ontbreekt`, `verouderd`, `reset`, `wrap`, `auth`, `timeout`, `fout`. Onbekend = niet-`ok`. |
| 2 | `samples` | uint | Verplicht. Geslaagde uitlezingen. |
| 3 | `mislukt` | uint | Optioneel. Mislukte uitlezingen. |
| 4 | `min` | int | Optioneel. Kleinste waarde (momentwaarden). |
| 5 | `max` | int | Optioneel. Grootste waarde (momentwaarden). |
| 6–8 | | | Gereserveerd voor minuutdata (later). Nu genegeerd. |
| 10 | `grensmonsters` | array | Optioneel. Elk element `[t_ms, waarde]`, of `[t_ms, laag, hoog]` bij een geïntegreerde teller. `t_ms` uint (Unix-ms), waarden int. |
| 11 | `aflezingen` | array van `[t_ms, waarde]` | Optioneel. Voor bronnen met vertraging (vervangt v0-sleutel 12). |

**Grensmonsters (normatief):** alle samples in het venster [eindgrens − 3 s − vertraging, eindgrens + 3 s + vertraging], plus het eerste sample daarbuiten aan elke kant. Daaruit volgen de stand-intervallen van de rekenregels.

### Klok

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `tijdbron` | tekst | Verplicht. Bijvoorbeeld `ntp`, `p1`. Open lijst. |
| 1 | `metingen` | array van maps | Optioneel. Per soort klok de laatste meting (met de kortste rondreistijd). |
| 2 | `sntp_stappen` | array van `[tijdstip_ms, stap_ms]` | Optioneel. SNTP-stappen sinds het vorige `q`-record van deze epoch; `tijdstip_ms` uint, `stap_ms` int. SNTP stapt alleen (geen slew). |

Een meting:

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `klok` | tekst | `apparaat` (apparaat − knooppunt) of `meter` (meter − knooppunt, op het P1-apparaat). |
| 1 | `tijdstip_ms` | uint | Moment van de meting (klok van het apparaat). |
| 2 | `afwijking_ms` | int | Gemeten afwijking. |
| 3 | `onzekerheid_ms` | uint | Onzekerheid, bijvoorbeeld de halve rondreistijd. |

Het knooppunt geeft zijn tijd in elk ack (sleutel 3, zie [Transport](transport.md#antwoord)) en via `GET /v1/tijd`.

## Gat-record (`"gap"`)

Zoals [in v0](records.md#gat-record-gap), met de v1-envelop. Sleutels 7 en 8 (`tijdbron`, `firmware`) bestaan in v1 niet; de firmwareversie staat in de `d`.

## Verwerking door het knooppunt

Het knooppunt beslist per record:

| Uitkomst | Wanneer | Ack |
|---|---|---|
| definitief geweigerd | niet-canonieke CBOR (`niet-canoniek`); kapotte envelop of verboden CBOR-type (`schema`); `ander-apparaat`; `seq-conflict`; `keten-breuk` (vanaf v1: `prev_hash` past niet bij de opgeslagen voorganger, of een opgeslagen opvolger verwijst naar een ander record); `versie-gemengd` (de epoch bevat al records van een andere versie); `tijd-niet-oplopend`; `tijd-onmogelijk` (kwartier eindigt meer dan 24 h na de klok van het knooppunt) | sleutel 1 |
| later | `kwartier-niet-voorbij` (2 minuten tolerantie) | sleutel 2 |
| opgeslagen, onbekend | onbekende hoofdversie (≥ 2) of onbekende `soort`; envelop en keten gecontroleerd. Bewaard in `records` én de tabel `onbekend`; verwerkt na een upgrade | sleutel 0 + bijzonderheid `opgeslagen-onbekend` |
| opgeslagen, ongeldig | envelop klopt, inhoud niet: typefout op een bekende sleutel, ontbrekende verplichte sleutel, waarde buiten bereik (bijvoorbeeld `period_start % 900 ≠ 0`, een kanaal met een onbekende bron) | sleutel 0 + bijzonderheid `opgeslagen-ongeldig` |
| opgeslagen | al het andere | sleutel 0 |

- Ook een ongeldig `q`-record met een geldige `period_start` valt onder de tijdregels (`kwartier-niet-voorbij`, `tijd-onmogelijk`, `tijd-niet-oplopend`).
- Een `q` waarvan de `beschrijving` (sleutel 25) niet bekend is, wordt **gewoon opgeslagen** met de bijzonderheid `beschrijving-onbekend`. De `d` staat altijd eerder in de keten en komt dus normaal eerder binnen; is hij er (nog) niet, dan is dat zichtbaar in de leesinterface (`beschrijving_bekend: false`) en is het kwartier voor de rekenregels `config`-ongeldig tot de `d` er is. Weigeren zou het watermark vastzetten als de `d` zelf definitief geweigerd is; uitstellen evenzo.
- Een geldige `d` komt in de tabel `beschrijvingen` (hash → bytes en een JSON-weergave), op te vragen met `GET /v1/beschrijvingen/{hash}`.
- De ruwe bytes van elk opgeslagen record (elke versie en soort) staan op `GET /v1/devices/{id}/records/{epoch}/{seq}`.

## Voorbeeld

Een kwartierrecord met zes kanalen (de waarden zijn verzonnen). De beschrijving waarnaar sleutel 25 verwijst, en de bytes van beide records, staan in de [testvectoren](testvectoren.md#v1recordsjson) (`d` en `q`).

```text
{0: 1, 1: "q", 2: "esp32:0123456789ab", 3: 185270273, 4: 2,
 5: h'1111111111111111111111111111111111111111111111111111111111111111',
 6: 1798761600,
 10: {1: {0: 12345678, 1: "ok", 2: 900, 3: 0,
          10: [[1798762496800, 12345670], [1798762499000, 12345675], [1798762501100, 12345679]]},
      2: {0: 2000000, 1: "ok", 2: 900, 3: 0},
      3: {0: 120, 1: "ok", 2: 90, 11: [[1798762439000, 119], [1798762509000, 120]]},
      4: {0: 55, 1: "ok", 2: 90, 4: 54, 5: 56},
      5: {0: 1000, 1: "deels", 2: 80, 3: 10, 10: [[1798762491000, 990, 1001], [1798762501000, 995, 1006]]},
      9: {0: null, 1: "ontbreekt", 2: 0, 3: 90}},
 13: {2: h'2222222222222222222222222222222222222222222222222222222222222222'},
 14: {2: [{0: "omvormer", 1: "AB00000001"}]},
 25: h'f6165542c3b1762f43942b13f1decce9fb48d22c7e5ed7095ff9992c7e5e12a3',
 26: {0: "ntp", 1: [{0: "apparaat", 1: 1798762100000, 2: -12, 3: 40}], 2: [[1798761700000, 250]]}}
```

Recordhash (SHA-256): `669aa166deab6be866a56b3e4dada3d39c86e45256b18351962060b9bcec6159`.

- Kanaal 1 (netafname, teller) heeft drie grensmonsters rond de eindgrens 00:15:00 UTC; kanaal 5 (geïntegreerde PV-teller) meldt per monster een laagste en een hoogste stand.
- Kanaal 3 heeft een bron met vertraging en geeft daarom aflezingen.
- Kanaal 9 staat niet in de beschrijving (de combinator maakt het niet toewijsbaar) en heeft geen waarde: `eind` is `null`.
