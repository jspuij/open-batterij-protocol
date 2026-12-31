# Records

Een record is een CBOR-map met kleine gehele getallen als sleutels. Er zijn drie soorten: de apparaatbeschrijving (`"d"`), die het meetapparaat en zijn kanalen beschrijft, het kwartierrecord (`"q"`), dat één kwartier beschrijft, en het gat-record (`"gap"`), dat verklaart waarom er records of kwartieren ontbreken. Deze pagina legt alle sleutels, de exacte codering en de recordhash vast.

Kanalen hebben in OBP een **betekenis** in plaats van een vaste naam. Zo past elke omvormer, batterij en meter, en kunnen meerdere meetapparaten samen één aansluiting meten. Wat een kanaal betekent, staat op [Kanalen en statussen](kanalen.md).

## CBOR-regels

Records en meetblokken zijn **deterministische CBOR** volgens RFC 8949 §4.2.1, met een paar extra beperkingen. Een ontvanger weigert alles wat hier niet aan voldoet.

| Regel | Toelichting |
|---|---|
| Kortste codering | Gehele getallen en lengtes in de kortst mogelijke vorm (`23` → `17`, `24` → `1818`). |
| Definite lengths | Geen indefinite-length arrays, maps of strings. |
| Maps gesorteerd | Paren gesorteerd op de **gecodeerde bytes** van de sleutel (bytewise lexicografisch). |
| Eén sleuteltype per map | Binnen één map zijn alle sleutels `uint`, of alle sleutels tekst. Gemengde sleuteltypes zijn verboden. |
| Geen dubbele sleutels | |
| Toegestane typen | `uint` (major type 0), negatieve gehele getallen (major type 1, binnen int64), tekst (3), bytes (2), array (4), map (5) en `null` (`f6`). |
| Verboden | Floats, `true`/`false`, `undefined`, tags. Een breuk is altijd `[teller, noemer]`. |
| Geen extra bytes | Na de bovenste waarde volgt niets meer. |
| Geldige UTF-8 | Tekst (major type 3) is geldige UTF-8. Anders: `niet-canoniek`. |
| Nesting | Maximaal 16 niveaus diep; de bovenste waarde is niveau 1. Dieper geeft `schema`. |

!!! note "Waarom één sleuteltype per map"
    Omdat alle sleutels in een map hetzelfde major type hebben, valt de volgorde "eerst op lengte, dan bytewise" (de canonieke CBOR van RFC 7049) samen met de bytewise volgorde van RFC 8949 §4.2.1. Implementaties mogen dus elke van beide sorteerregels gebruiken. De .NET-referentie gebruikt `CborConformanceMode.Canonical` plus een eigen controle op gemengde sleuteltypes.

    Voor uint-sleutels betekent dit: oplopend op numerieke waarde. Voor tekstsleutels: eerst op lengte, dan bytewise (`"a"` < `"b"` < `"aa"`).

Het knooppunt controleert canoniciteit op twee manieren: het leest met een strikte decoder én codeert de gelezen waarde opnieuw. Geeft dat andere bytes, dan volgt de weigering `niet-canoniek`.

## Envelop

Sleutels 0–5 vormen de envelop. Die is **bevroren**: ze heeft in elke toekomstige versie van het recordformaat dezelfde sleutels en betekenis. Een knooppunt dat een versie niet kent, leest alleen de envelop en kan het record toch opslaan en bevestigen.

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `versie` | uint | `1`. Een hogere waarde: zie [Uitbreidbaarheid](#uitbreidbaarheid). |
| 1 | `soort` | tekst | `"d"`, `"q"` of `"gap"`. Niet leeg. |
| 2 | `device_id` | tekst | `^[a-z0-9]{1,16}:[a-z0-9._-]{1,47}$` (bijvoorbeeld `esp32:0123456789ab`) of `^obp-[0-9a-f]{12}$` (`obp-` plus het wifi-MAC-adres in kleine letters, zoals de referentiefirmware gebruikt). |
| 3 | `stream_epoch` | uint | 1 … 4294967295 (32 bits). 0 is ongeldig. |
| 4 | `seq` | uint | ≥ 1. |
| 5 | `prev_hash` | bytes | **Leeg** (`40`) bij `seq` 1; anders precies 32 bytes: de recordhash van `seq − 1` in dezelfde epoch. |

Een fout in de envelop is een **definitieve** weigering (`schema`). De betekenis van epoch, `seq` en `prev_hash` staat op [Keten, epochs en gaten](keten.md). De recordversie wisselt alleen bij een nieuwe epoch.

## Uitbreidbaarheid

| Regel | Betekenis |
|---|---|
| Must-ignore | Een lezer negeert onbekende sleutels in **elke** map met integer-sleutels, ook in geneste maps (kanaal, bron, kanaalwaarde, klok). Moet een lezer iets nieuws begrijpen, dan gaat de versie in sleutel 0 omhoog. |
| Hogere versie | Een record met een hogere versie of een onbekende `soort` en een geldige envelop wordt opgeslagen en bevestigd met de bijzonderheid `opgeslagen-onbekend`, en verwerkt na een upgrade van het knooppunt. |
| Extensies | Integer-sleutels **≥ 64** zijn extensies uit een register in de repository. Het knooppunt negeert ze. |
| Leveranciersvelden | Sleutel **63** is in elke structuur-map (record, `apparaat`, bron, serienummer, kanaal, `methode`, kanaalwaarde, `klok`, meting) gereserveerd voor een map met **tekstsleutels** voor vrije velden, bijvoorbeeld `{"leverancier.veld": …}`. Het knooppunt controleert alleen dat het een map met tekstsleutels is. In een map van ids (bronnen, kanalen, blokken) is 63 gewoon een id. |
| Open lijsten | Statussen, gatredenen en de tekstwaarden in een kanaalbeschrijving zijn open. Een onbekende waarde is geldig in het record; een kanaal met een onbekende `grootheid`, `richting`, `meetpunt` of `soort` is later alleen niet toewijsbaar aan een rol. |
| Gereserveerd | Sleutels 7, 8, 11, 12 en 15–19 op het bovenste niveau zijn gereserveerd en worden niet gebruikt. Een lezer negeert ze. |

## Sleutels op het bovenste niveau

| Sleutel | Naam | Soort | CBOR-type | Regel |
|---|---|---|---|---|
| 0–5 | envelop | alle | | Zie [Envelop](#envelop). |
| 6 | `period_start` | `q` | uint | Begin van het kwartier in Unix-seconden UTC, altijd een veelvoud van 900. Strikt oplopend binnen een epoch. |
| 9 | `vorige_epoch_hash` | alle | bytes(32) | Optioneel, alleen bij `seq` 1. Zie [Keten](keten.md#nieuwe-epoch). |
| 10 | `kanalen` | `q` | map uint → [kanaalwaarde](#kanaalwaarde) | Per kanaal-id de waarde in dit kwartier. |
| 13 | `blokken` | `q` | map uint → bytes(32) | Optioneel. Per bron-id de SHA-256 van het [meetblok](meetblokken.md). |
| 14 | `serienummers` | `q` | map uint → array van [serienummers](#serienummer) | Optioneel. Per bron-id de serienummers zoals in dit kwartier gelezen. |
| 20 | `gat_soort` | `gap` | tekst | `"seq"`: records zijn verloren gegaan. `"tijd"`: er is niet gemeten. |
| 21 | `gat_epoch` | `gap` | uint | Verplicht bij `"seq"` (1 … 2³²−1), verboden bij `"tijd"`. |
| 22 | `gat_van` | `gap` | uint | Bij `"seq"`: eerste verloren `seq`. Bij `"tijd"`: eerste niet-gemeten seconde (Unix-s). |
| 23 | `gat_tot` | `gap` | uint | Idem, **inclusief**; `gat_van ≤ gat_tot`. |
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

Een bron is iets waaruit het apparaat leest: een P1-poort, een omvormer via Modbus, een Envoy, een BMS.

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

Het kanaal-id (de sleutel in map 32) is een klein geheel getal dat **blijvend** is: het staat in de configuratie van het apparaat en blijft gelijk over epochs. De betekenis van de velden staat uitgewerkt op [Kanalen en statussen](kanalen.md).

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

## Kwartierrecord (`"q"`)

### Kanaalwaarde

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `eind` | int of `null` | Verplicht. Laatste waarde in het kwartier, of `null` als er geen is. Alleen gemak: de rekenregels gebruiken de grensmonsters. |
| 1 | `status` | tekst | Verplicht. Open verzameling volgens `^[a-z0-9-]{1,24}$`. Alleen `ok` is bruikbaar; zie [Statussen](kanalen.md#statussen). |
| 2 | `samples` | uint | Verplicht. Geslaagde uitlezingen. |
| 3 | `mislukt` | uint | Optioneel. Mislukte uitlezingen. |
| 4 | `min` | int | Optioneel. Kleinste waarde (momentwaarden). |
| 5 | `max` | int | Optioneel. Grootste waarde (momentwaarden). |
| 6–8 | | | Gereserveerd voor minuutdata. Nu genegeerd. |
| 10 | `grensmonsters` | array | Optioneel. Elk element `[t_ms, waarde]`, of `[t_ms, laag, hoog]` bij een geïntegreerde teller. `t_ms` uint (Unix-ms), waarden int. |
| 11 | `aflezingen` | array van `[t_ms, waarde]` | Optioneel. Alle aflezingen in het kwartier, voor bronnen met vertraging (zoals de Envoy). |

**Grensmonsters (normatief):** alle samples in het venster [eindgrens − 3 s − vertraging, eindgrens + 3 s + vertraging], plus het eerste sample daarbuiten aan elke kant. Daaruit volgen de [stand-intervallen](../rekenregels/standen.md) van de rekenregels.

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

Het knooppunt geeft zijn tijd in elk ack (sleutel 3, zie [Transport](transport.md#antwoord)) en via `GET /v1/tijd`. Een apparaat meet zo zijn afwijking tegenover het knooppunt. Hoe de rekenregels die metingen gebruiken, staat bij [Klok en stand-intervallen](../rekenregels/standen.md#tijd-over-meerdere-apparaten).

## Gat-record (`"gap"`)

Een gat-record staat gewoon in de keten (het heeft een eigen `seq` en `prev_hash`) en verklaart een gat elders. De sleutels zijn 20–24 (zie de [tabel](#sleutels-op-het-bovenste-niveau)), plus de envelop en eventueel sleutel 9. Zie [Keten, epochs en gaten](keten.md#gat-records) voor de betekenis en wanneer de firmware welk gat schrijft.

## Tijd

| Veld | Eenheid |
|---|---|
| `period_start`, `gat_van`/`gat_tot` bij `"tijd"` | Unix-**seconden** UTC |
| `t_ms` in grensmonsters en aflezingen, tijden in `klok` en `tijdstip_ms` van een `d` | Unix-**milliseconden** UTC |

Een `"tijd"`-gat-record dekt het kwartier `[period_start, period_start + 899]` als `gat_van = period_start` en `gat_tot = period_start + 899`. Zonder geldige tijd maakt een apparaat geen records.

## Recordhash

\[
\text{recordhash} = \operatorname{SHA\text{-}256}(\text{exacte CBOR-bytes van het record})
\]

- Gehasht wordt over de bytes zoals ze op de lijn staan en in de ring zijn vastgelegd. Er is geen aparte "hashvorm"; omdat de codering deterministisch is, zijn die bytes uniek bepaald door de inhoud.
- De recordhash staat in `prev_hash` (sleutel 5) van het volgende record in dezelfde epoch, en de hash van een `d` in sleutel 25 van de `q`-records waarvoor ze geldt.
- Het knooppunt berekent de hash altijd over de ontvangen bytes, ook als het record wordt geweigerd, en slaat hem op naast het record.
- Een JSON-weergave of de [lees-API](../knooppunt/lees-api.md) bevat nooit de bytes waarover gehasht wordt; gebruik altijd de CBOR (`GET /v1/devices/{id}/records/{epoch}/{seq}`).

## Verwerking door het knooppunt

Het knooppunt beslist per record:

| Uitkomst | Wanneer | Ack |
|---|---|---|
| definitief geweigerd | niet-canonieke CBOR (`niet-canoniek`); kapotte envelop of verboden CBOR-type (`schema`); `ander-apparaat`; `seq-conflict`; `keten-breuk` (`prev_hash` past niet bij de opgeslagen voorganger, of een opgeslagen opvolger verwijst naar een ander record); `versie-gemengd` (de epoch bevat al records met een andere versie); `tijd-niet-oplopend`; `tijd-onmogelijk` (kwartier eindigt meer dan 24 h na de klok van het knooppunt) | sleutel 1 |
| later | `kwartier-niet-voorbij` (2 minuten tolerantie) | sleutel 2 |
| opgeslagen, onbekend | hogere versie of onbekende `soort`; envelop en keten gecontroleerd. Bewaard in `records` én de tabel `onbekend`; verwerkt na een upgrade | sleutel 0 + bijzonderheid `opgeslagen-onbekend` |
| opgeslagen, ongeldig | envelop klopt, inhoud niet: typefout op een bekende sleutel, ontbrekende verplichte sleutel, waarde buiten bereik (bijvoorbeeld `period_start % 900 ≠ 0`, een kanaal met een onbekende bron) | sleutel 0 + bijzonderheid `opgeslagen-ongeldig` |
| opgeslagen | al het andere | sleutel 0 |

- Ook een ongeldig `q`-record met een geldige `period_start` valt onder de tijdregels (`kwartier-niet-voorbij`, `tijd-onmogelijk`, `tijd-niet-oplopend`).
- Een `q` waarvan de `beschrijving` (sleutel 25) niet bekend is, wordt **gewoon opgeslagen** met de bijzonderheid `beschrijving-onbekend`. De `d` staat altijd eerder in de keten en komt dus normaal eerder binnen; is hij er (nog) niet, dan is dat zichtbaar in de leesinterface (`beschrijving_bekend: false`) en is het kwartier voor de rekenregels `config`-ongeldig tot de `d` er is. Weigeren zou het watermark vastzetten als de `d` zelf definitief geweigerd is; uitstellen evenzo.
- Een geldige `d` komt in de tabel `beschrijvingen` (hash → bytes en een JSON-weergave), op te vragen met `GET /v1/beschrijvingen/{hash}`.
- De ruwe bytes van elk opgeslagen record staan op `GET /v1/devices/{id}/records/{epoch}/{seq}`.

De weigeringen en hun betekenis voor het meetkastje staan bij [Transport](transport.md#weigeringen).

## Voorbeeld

Een apparaatbeschrijving en een kwartierrecord van één meetapparaat met een P1-bron en een omvormer. Alle waarden zijn verzonnen; beide records staan met hun bytes in de [testvectoren](testvectoren.md#v1recordsjson) (gevallen `d` en `q`).

=== "Apparaatbeschrijving (`d`)"

    ```text
    {0: 1, 1: "d", 2: "esp32:0123456789ab", 3: 185270273, 4: 1, 5: h'',
     30: {0: "obp", 1: "esp32-s3", 2: "rev-a", 3: "obp-fw 1.0.0"},
     31: {1: {0: "dsmr5", 2: "E0000000000000001", 3: "p1"},
          2: {0: "modbus:growatt-sph", 1: [{0: "omvormer", 1: "AB00000001"}], 3: "omvormer"}},
     32: {1: {0: 1, 1: "energie", 2: "afname", 3: "net", 5: "Wh", 8: 1, 9: "teller", 10: "geen",
              12: 1000, 18: "net_afname"},
          2: {0: 1, 1: "energie", 2: "teruglevering", 3: "net", 5: "Wh", 8: 1, 9: "teller", 10: "geen",
              12: 1000, 18: "net_teruglevering"},
          3: {0: 2, 1: "energie", 2: "laden", 3: "accu-dc", 5: "Wh", 6: 2, 8: 1, 9: "teller", 10: "geen",
              12: 10000, 13: 60, 14: 0, 15: "ontvangst", 18: "accu_laden"},
          4: {0: 2, 1: "soc", 3: "accu-dc", 5: "%", 8: 1, 9: "momentwaarde", 12: 10000, 18: "accu_soc"},
          5: {0: 2, 1: "energie", 2: "productie", 3: "pv-dc", 5: "Wh", 7: [1, 10],
              9: "teller-geintegreerd", 10: "geen", 11: 4294967296, 12: 10000,
              17: {0: "trapezium", 1: 30, 2: 5}, 18: "pv_dc"}},
     33: 1798761590000}
    ```

    558 bytes; recordhash (SHA-256): `f6165542c3b1762f43942b13f1decce9fb48d22c7e5ed7095ff9992c7e5e12a3`.

    - Kanalen 1 en 2 tellen afname en teruglevering in Wh op het net, uit bron 1 (P1).
    - Kanaal 3 telt het laden van de accu in stappen van 0,1 kWh (exponent 2) en loopt 60 s achter.
    - Kanaal 5 is een PV-teller die het apparaat zelf integreert uit vermogen (trapeziumregel), met een factor 1/10 en een omslag bij 2³².

=== "Kwartierrecord (`q`)"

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

    438 bytes; recordhash (SHA-256): `669aa166deab6be866a56b3e4dada3d39c86e45256b18351962060b9bcec6159`.

    - Sleutel 25 is de hash van de `d` hiernaast.
    - Kanaal 1 (netafname, teller) heeft drie grensmonsters rond de eindgrens 00:15:00 UTC; kanaal 5 (geïntegreerde PV-teller) meldt per monster een laagste en een hoogste stand.
    - Kanaal 3 geeft aflezingen, zoals een bron met vertraging dat doet.
    - Kanaal 4 (SoC, momentwaarde) meldt het minimum en maximum in het kwartier.
    - Kanaal 9 staat niet in de beschrijving en heeft geen waarde: `eind` is `null`. Het record is geldig (must-ignore), maar de combinator kan kanaal 9 aan geen rol toewijzen.
    - `prev_hash` en de blokhash zijn plaatshouders. Hetzelfde kwartier in een echte keten staat op de pagina [Keten](keten.md#voorbeeld).

!!! tip "Zelf controleren"
    Decodeer de hex uit de testvectoren met een willekeurige CBOR-bibliotheek, codeer opnieuw met deterministische codering en vergelijk de bytes. Bereken daarna de SHA-256 over de bytes. Voor een geautomatiseerde controle zijn er de [testvectoren](testvectoren.md).
