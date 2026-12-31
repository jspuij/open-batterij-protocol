# Testvectoren

De map `testvectors/` in de broncode bevat gedeelde vectoren waartegen de referentie-implementaties elkaar controleren: het knooppunt maakt vectoren die de firmware byte voor byte moet nabootsen, en andersom. Een nieuwe implementatie kan dezelfde vectoren gebruiken om aan te tonen dat ze compatibel is.

## Indeling

| Pad | Inhoud | Gemaakt door | Gecontroleerd door |
|---|---|---|---|
| `cbor.json` | Primitieve CBOR-gevallen | Knooppunt (Obp.Core) | Firmware (`obp_cbor`) |
| `records.json` | Vier complete records met hash | Knooppunt (Obp.Core) | Firmware (`obp_record`) |
| `fw/record-block.json` | Record plus meetblok uit de firmware | Firmware (hosttests) | Knooppunt (Obp.Core en opslag) |
| `ack/ack.json` | Echt antwoord van `POST /v1/records` (sleutels 0–2) | Knooppunt (API-test) | Firmware (`obp_ack`) |
| `ack/ack-v1.json` | Echt antwoord met knooppunttijd en bijzonderheden (sleutels 0–4) | Knooppunt (API-test) | Firmware (`obp_ack`, v1) |
| `v1/records.json` | v1-records, positief en negatief, met de verwachte uitkomst | Knooppunt (Obp.Core) | Firmware v1, andere implementaties |
| `pin/cert.der`, `pin/pin.txt` | Certificaat en verwachte SPKI-pin | Knooppunt | Knooppunt en firmware (`obp_tlspin`) |
| `envoy/` | Antwoorden van de lokale Envoy-API en een JWT | Opname en synthetisch | Firmware (`obp_envoy_parse`) |
| `ha/quarters.json`, `ha/deltas.json` | Antwoorden van de lees-API en verwachte verschillen | Knooppunt (API-test) en met de hand | Home Assistant-integratie |
| `correctie/scenarios.json` | Met de hand berekende correctiescenario's | Met de hand | Home Assistant-integratie (voorlopige correctie) |

Alle meetwaarden, epochs en tijden in de vectoren zijn synthetisch of testwaarden. Hex is altijd in kleine letters.

## `cbor.json`

Een array van objecten `{"name", "hex", "diag"}`. Elk geval is één CBOR-waarde in diagnostische notatie met de verwachte deterministische codering.

| Groep | Gevallen | Wat het afdekt |
|---|---|---|
| `uint-*` | 0, 23, 24, 255, 256, 65535, 65536, 2³²−1, 2³², 2⁶⁴−1 | Elke grens van de kortste codering |
| `nint-*` | −1, −24, −25, −256, −257, int64-minimum | Negatieve getallen en hun grenzen |
| `text-*` | leeg, `"a"`, `"é€"` | UTF-8, lengte in bytes (niet in tekens) |
| `bytes-*` | leeg (`40`), 32 bytes | Lege bytestring zoals `prev_hash` bij `seq` 1; hashlengte |
| `null`, `array-*` | `null`, lege array, geneste array, array van 24 elementen | `null`, nesting, lengtegrens 23/24 |
| `map-uint-unsorted` | `{256: 0, 24: 1, 255: 2, 23: 3}` als invoer | Sorteren van uint-sleutels over coderingslengtes heen |
| `map-text-unsorted` | `{"b": 0, "aa": 1, "a": 2}` als invoer | Sorteren van tekstsleutels (eerst lengte, dan bytes) |

!!! note "Invoervolgorde van maps"
    Bij de map-gevallen geeft de naam aan dat de waarden in een **ongesorteerde** volgorde worden aangeboden; `diag` toont het resultaat na sorteren. De encoder moet zelf sorteren. Een implementatie test dit door de map in de genoemde invoervolgorde op te bouwen en de uitvoer met `hex` te vergelijken.

## `records.json`

Een array van objecten `{"name", "hex", "sha256", "diag"}`:

| Naam | Wat het afdekt |
|---|---|
| `kwartier` | Een gewoon kwartierrecord (`seq` 2, 32-byte `prev_hash`, één kanaal `pv_ac`, twee Envoy-aflezingen, één blok, één serienummer) |
| `kwartier-seq1` | `seq` 1: lege `prev_hash` (`40`) en sleutel 9 (`vorige_epoch_hash`) |
| `seq-gat` | Een `"seq"`-gat-record met `gat_epoch`, reden `ring-vol` |
| `tijd-gat` | Een `"tijd"`-gat-record zonder sleutel 21, reden `stroomuitval` |

Een implementatie moet:

1. elk record uit `hex` accepteren en de velden uit `diag` teruglezen;
2. de SHA-256 over de bytes gelijk aan `sha256` vinden;
3. een record met dezelfde inhoud zelf byte voor byte gelijk aan `hex` kunnen coderen.

De hashwaarden in deze records (`1111…`, `2222…`) zijn plaatshouders; ze passen niet in een echte keten.

## `fw/record-block.json`

Het omgekeerde: een record en een meetblok zoals de firmware ze maakt, met 15 polls en twee micro-omvormers.

| Veld | Inhoud |
|---|---|
| `record` | Record (hex), `seq` 1, verwijst naar het blok |
| `block` | Raw-deflate-gecomprimeerd Envoy-blok (hex) |
| `block_sha256` | SHA-256 over de gecomprimeerde bytes; gelijk aan sleutel 13 van het record |
| `block_raw_len` | Lengte na inflate (346 bytes) |

Het knooppunt controleert dat het record wordt geaccepteerd, dat het naar het blok verwijst, dat de hash klopt en dat het blok na inflate canonieke CBOR is. De opslagtest zet eerst het record en dan het blok door de echte opslag.

!!! note "Compressor in de hosttests"
    De hosttests van de firmware gebruiken zlib als compressor in plaats van de ROM-compressor van de ESP32-S3. De gecomprimeerde bytes (en dus de blokhash) kunnen daarom verschillen van wat een echt meetkastje voor dezelfde CBOR maakt. Zie [Meetblokken](meetblokken.md#hash).

## `ack/ack.json`

| Veld | Inhoud |
|---|---|
| `items` | De batch zoals het meetkastje hem bijhoudt: (`epoch`, `seq`) per positie |
| `response` | Het CBOR-antwoord (hex) dat het knooppunt daarop gaf |

De batch bevat een opgeslagen record, een kapot record (afgehandeld met `null`-epoch en -seq en reden `niet-canoniek`) en twee records die nog niet voorbij zijn (`later`). De firmware controleert dat ze het antwoord parst, per positie de juiste toestand bepaalt en het watermark correct opschuift. Zie [Transport](transport.md#voorbeeld).

Het knooppunt geeft sinds v1 ook sleutels 3 en 4 terug. Dit bestand bevat **sleutels 0–2** van het echte antwoord en is byte voor byte gelijk aan de versie van vóór v1; het volledige antwoord staat in `ack/ack-v1.json`.

## `ack/ack-v1.json`

Een echt antwoord met alle vijf sleutels, voor de batch [`d`, kapot record, `q` met een typefout, `q` in de toekomst, record van versie 2].

| Veld | Inhoud |
|---|---|
| `items` | (`epoch`, `seq`) per positie |
| `expected` | Verwachte toestand per positie in de firmware: `stored`, `handled` of `pending` |
| `watermark_index` | Index van het laatste record waartoe het watermark opschuift |
| `node_time_ms` | De waarde in sleutel 3 |
| `response` | Het CBOR-antwoord (hex) |

De ongeldige `q` en het record van versie 2 staan in de bereiken van sleutel 0 én in sleutel 4 (`opgeslagen-ongeldig`, `opgeslagen-onbekend`). De bestaande parser van de v0-firmware (`obp_ack.c`, tot en met 0.1.3) geeft op dit antwoord precies `expected` en `watermark_index`: hij slaat sleutels 3 en 4 over omdat hun waarden arrays zijn.

## `v1/records.json`

Records volgens [Records v1](records-v1.md). Per geval:

| Veld | Inhoud |
|---|---|
| `name` | Naam van het geval |
| `verwacht` | `geldig`, `ongeldig` (opslaan en bevestigen als `opgeslagen-ongeldig`), `onbekend` (`opgeslagen-onbekend`) of `geweigerd` (definitief) |
| `reden` | Bij `geweigerd`: `schema` of `niet-canoniek`; anders `null` |
| `toelichting` | Wat het geval test |
| `hex`, `sha256` | Het record en zijn hash |
| `diag` | Diagnostische notatie, of `null` als de bytes geen geldige CBOR volgens de regels zijn |

De geldige gevallen zijn een `d` (twee bronnen, vijf kanalen), een `q` die naar de hash van die `d` verwijst, de twee gatsoorten, en records met onbekende sleutels, extensiesleutels, leveranciersvelden en onbekende waarden in open lijsten (must-ignore). Uitkomsten op opslagniveau (`ander-apparaat`, `seq-conflict`, `keten-breuk`, `versie-gemengd`, tijdregels, `beschrijving-onbekend`) hangen af van wat het knooppunt al heeft en staan in de tests van het knooppunt. Zie ook `testvectors/v1/README.md`.

## `v1/installatie.json` en `v1/installatie-kwartieren.json`

[Installatiebeschrijving en registratie](installatie.md) als JSON-invoer en als canonieke CBOR (`hex`, `sha256`, `diag`), de impliciete v0-beschrijving met haar vaste hash, en negatieve gevallen (niet canoniek, onbekende sleutel, getal als tekst) met `verwacht: "ongeldig"`.

`installatie-kwartieren.json` is een scenario voor de combinator: beschrijving en registratie (hex, `geldig_vanaf`), de records van twee apparaten in ontvangstvolgorde met hun ontvangsttijd, het leesmoment `nu` en de verwachte [gecombineerde kwartieren](../knooppunt/lees-api.md#get-v1installatiesidkwartieren). Een eigen implementatie die dezelfde records op dezelfde momenten ontvangt, moet dezelfde kwartieren geven. Zie ook `testvectors/v1/README.md`.

## `pin/`

| Bestand | Inhoud |
|---|---|
| `cert.der` | Een testcertificaat (DER) |
| `pin.txt` | De verwachte pin: base64 van SHA-256 over de SubjectPublicKeyInfo |

Het knooppunt berekent de pin met .NET, de firmware met mbedTLS; beide moeten `pin.txt` opleveren. Dit vangt de klassieke fout dat over het hele certificaat of over de kale sleutel wordt gehasht in plaats van over de SubjectPublicKeyInfo. Het certificaat is alleen voor tests en hoort bij geen enkel echt knooppunt.

## `envoy/`

| Bestand | Herkomst | Wat het afdekt |
|---|---|---|
| `production_d8_3_6022.json` | Opname van `/production.json` van een echte Envoy (firmware D8.3.6022, meters uitgeschakeld, 's nachts) zonder serienummers | De stand komt uit het item `type=inverters`; de `eim`-items en `/api/v1/production` staan op 0 |
| `production_full.json` | Synthetisch | Volledig antwoord met `readingTime` |
| `inverters.json` | Synthetisch | `/api/v1/production/inverters`: serienummer, `lastReportDate`, `lastReportWatts` |
| `jwt.txt` | Zelfgemaakt met een nep-handtekening | Alleen de payload (`exp`, `aud`) wordt gelezen |

## `ha/`

| Bestand | Inhoud |
|---|---|
| `quarters.json` | Echte antwoorden van het knooppunt uit een API-test: een pagina van `GET /v1/devices/{id}/quarters?after_rx=0`, een tijdvenster (`from`/`to`) en `GET /v1/devices` |
| `deltas.json` | Met de hand opgestelde verwachte uitkomst van de deltaregel van de Home Assistant-integratie: per kanaal en kwartier het verschil in Wh, of de reden waarom er geen verschil is (`geen-basis`, `status`, …), inclusief ingehaalde kwartieren |

Deze vectoren dekken de lees-API en de interpretatie van [statussen](kanalen.md#statussen) door een lezer af, niet het recordformaat zelf. Zie [Home Assistant](../home-assistant/index.md).

## `correctie/scenarios.json`

Met de hand berekende scenario's voor de pot-methode: per kwartier de invoer (afname, teruglevering, geladen, ontladen, minimale SoC, PV-bovengrens, nacht) en de verwachte uitkomst (geldigheid, netlading, naar net, huisdeel, correctie, pot G). Bovenaan staan de gebruikte parameters. De scenario's dekken onder meer laden en ontladen 's nachts, laden uit PV, de vervalregel na een ongeldig kwartier, ongeldige kwartieren door ontbrekende data of een teruglopende teller, en het opnieuw beginnen van G op een startdatum.

Zie [Rekenregels](../rekenregels/index.md) voor de regels zelf.

!!! info "Gepland"
    De controlebibliotheek op het knooppunt (M4) gaat dezelfde scenario's gebruiken. Nu gebruikt alleen de [voorlopige correctie](../home-assistant/correctie.md) in Home Assistant ze.

## Vectoren gebruiken in een eigen implementatie

1. **Encoder:** bouw voor elk geval uit `cbor.json` de waarde op (maps in de genoemde invoervolgorde) en vergelijk de uitvoer met `hex`.
2. **Decoder en validator:** lees elk record uit `records.json` en `fw/record-block.json`, controleer het schema en bereken de hash. Codeer opnieuw en vergelijk met de invoer.
3. **Negatieve gevallen:** de referentie-implementaties testen daarnaast weigeringen die niet als bestand zijn opgenomen, zoals niet-gesorteerde maps (`a2 02 00 01 00`), een niet-kortste codering (`18 05`), indefinite lengths (`9f 01 ff`), dubbele sleutels (`a2 01 00 01 00`), gemengde sleuteltypes, floats (`f9 3c00`), booleans (`f5`), tags (`c1 00`), extra bytes na de waarde, een ontbrekende of onbekende sleutel, een verboden sleutel per soort, een verkeerde lengte van `prev_hash`, `period_start % 900 ≠ 0`, een `device_id` met hoofdletters of de verkeerde lengte, een onbekende kanaalstatus, minuten met een verkeerde lengte, `stream_epoch` of `gat_epoch` 0, ongeldige UTF-8 in een tekst (`niet-canoniek`) en nesting dieper dan 16 niveaus. Voor een v0-decoder is versie 1 géén definitieve weigering maar de tijdelijke `versie-onbekend`; een knooppunt met v1 verwerkt versie 1 volgens [Records v1](records-v1.md) en slaat hogere versies op als `opgeslagen-onbekend`. Neem die over in de eigen tests. De negatieve gevallen van v1 staan wél als bestand in `v1/records.json`.
4. **Blokken:** inflate `block` uit `fw/record-block.json` met een raw-inflate, controleer de hash over de gecomprimeerde bytes en decodeer de kolommen volgens [Meetblokken](meetblokken.md#envoy-blok).
5. **Pin:** bereken de pin over `pin/cert.der` en vergelijk met `pin.txt`.

!!! tip "Vectoren bijwerken"
    In de referentie-implementaties controleert een test standaard dat de bestanden overeenkomen met wat de code nu maakt. Met de omgevingsvariabele `OBP_WRITE_VECTORS=1` schrijven de tests van het knooppunt (`cbor.json`, `records.json`, `ack/`, `v1/records.json`, `ha/quarters.json`, en `pin/` als het certificaat nog niet bestaat) en de hosttests van de firmware (`fw/`) ze opnieuw. Een gewijzigde vector betekent een gewijzigd formaat: dat hoort bij een nieuwe versie van het protocol.
