# Testvectoren

De map `testvectors/` in de broncode bevat gedeelde vectoren waartegen de referentie-implementaties elkaar controleren: het knooppunt maakt vectoren die de firmware byte voor byte moet nabootsen. Een nieuwe implementatie kan dezelfde vectoren gebruiken om aan te tonen dat ze compatibel is.

## Indeling

| Pad | Inhoud | Gemaakt door | Gecontroleerd door |
|---|---|---|---|
| `cbor.json` | Primitieve CBOR-gevallen | Knooppunt (Obp.Core) | Firmware (`obp_cbor`) |
| `v1/records.json` | Records, positief en negatief, met de verwachte uitkomst | Knooppunt (Obp.Core) | Firmware (`obp_v1`, byte voor byte), andere implementaties |
| `ack/ack-v1.json` | Echt antwoord van `POST /v1/records` met knooppunttijd en bijzonderheden | Knooppunt (API-test) | Firmware (`obp_ack`) |
| `v1/installatie.json` | Installatiebeschrijving en registratie als JSON en als CBOR | Knooppunt (Obp.Core) | Andere implementaties |
| `v1/installatie-kwartieren.json` | Records van twee apparaten met ontvangsttijd en de verwachte gecombineerde kwartieren | Knooppunt (API-test) | Andere implementaties |
| `v1/correctie.json` | Rekenregels: klok, stand-intervallen, nacht, PV-bovengrens, termijn, rendement, pot | Knooppunt (Obp.Core) | Andere implementaties |
| `pin/cert.der`, `pin/pin.txt` | Certificaat en verwachte SPKI-pin | Knooppunt | Knooppunt en firmware (`obp_tlspin`) |
| `envoy/` | Antwoorden van de lokale Envoy-API en een JWT | Opname en synthetisch | Firmware (`obp_envoy_parse`) |
| `stempels/` | Bladen, Merkle-bomen en een stempel van de [tijdstempels](../tijdstempels/bewijs.md), plus echte RFC 3161-tokens met hun ketens | Knooppunt (Obp.Core) en opname | Knooppunt, andere implementaties |

Alle meetwaarden, epochs en tijden in de vectoren zijn synthetisch of testwaarden. Hex is altijd in kleine letters. Elke map heeft zo nodig een `README.md` met het precieze formaat.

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

## `v1/records.json`

Records volgens [Records](records.md). Per geval:

| Veld | Inhoud |
|---|---|
| `name` | Naam van het geval |
| `verwacht` | `geldig`, `ongeldig` (opslaan en bevestigen als `opgeslagen-ongeldig`), `onbekend` (`opgeslagen-onbekend`) of `geweigerd` (definitief) |
| `reden` | Bij `geweigerd`: `schema` of `niet-canoniek`; anders `null` |
| `toelichting` | Wat het geval test |
| `hex`, `sha256` | Het record en zijn hash |
| `diag` | Diagnostische notatie, of `null` als de bytes geen geldige CBOR volgens de regels zijn |

| Groep | Gevallen |
|---|---|
| Geldig | een `d` (twee bronnen, vijf kanalen), dezelfde `d` met `vorige_epoch_hash`, een `d` met een `device_id` van de vorm `obp-…`, een `q` die naar de hash van die `d` verwijst, een `"seq"`- en een `"tijd"`-gat |
| Geldig door must-ignore | records met onbekende sleutels, extensiesleutels, leveranciersvelden, een onbekende status en een onbekende richting |
| `ongeldig` | een status van het verkeerde type of buiten het patroon, `period_start` niet op een kwartiergrens, een `q` zonder klok, `vorige_epoch_hash` bij `seq` 2, leveranciersvelden met uint-sleutels, een kanaal met een onbekende bron, een factor met noemer 0, een tijdgat met `gat_epoch` |
| `onbekend` | een hogere recordversie, een onbekende `soort` |
| `geweigerd` | epoch 0, een `prev_hash` van de verkeerde lengte, een ongeldig `device_id`, een hogere versie zonder `seq`, niet-canonieke CBOR, een float |

Een implementatie moet:

1. elk geval met de verwachte uitkomst beoordelen;
2. voor elk opgeslagen geval de SHA-256 over de bytes gelijk aan `sha256` vinden;
3. de geldige records met dezelfde inhoud zelf byte voor byte gelijk aan `hex` kunnen coderen.

De firmware bouwt de `d` en de `q` zelf op en vergelijkt de bytes met deze vector. Uitkomsten op opslagniveau (`ander-apparaat`, `seq-conflict`, `keten-breuk`, `versie-gemengd`, tijdregels, `beschrijving-onbekend`) hangen af van wat het knooppunt al heeft en staan in de tests van het knooppunt. De hashwaarden `1111…` en `2222…` zijn plaatshouders; ze passen niet in een echte keten.

## `ack/ack-v1.json`

Een echt antwoord met alle vijf sleutels, voor de batch [`d`, kapot record, `q` met een typefout, `q` in de toekomst, record van een hogere versie]. Zie het [voorbeeld bij Transport](transport.md#voorbeeld).

| Veld | Inhoud |
|---|---|
| `items` | (`epoch`, `seq`) per positie |
| `expected` | Verwachte toestand per positie in de firmware: `stored`, `handled` of `pending` |
| `watermark_index` | Index van het laatste record waartoe het watermark opschuift |
| `node_time_ms` | De waarde in sleutel 3 |
| `response` | Het CBOR-antwoord (hex) |

De ongeldige `q` en het record van de hogere versie staan in de bereiken van sleutel 0 én in sleutel 4 (`opgeslagen-ongeldig`, `opgeslagen-onbekend`). De firmware controleert dat ze het antwoord parst, per positie de juiste toestand bepaalt en het watermark correct opschuift.

## `v1/installatie.json` en `v1/installatie-kwartieren.json`

[Installatiebeschrijving en registratie](installatie.md) als JSON-invoer en als canonieke CBOR (`hex`, `sha256`, `diag`), met negatieve gevallen (niet canoniek, onbekende sleutel, getal als tekst) met `verwacht: "ongeldig"`.

`installatie-kwartieren.json` is een scenario voor de combinator: een P1-apparaat en een omvormer-apparaat in een winternacht, met een klokafwijking van de omvormer en een kwartier dat nooit binnenkomt. Het bestand bevat beschrijving en registratie (hex, `geldig_vanaf`), de records van beide apparaten in ontvangstvolgorde met hun ontvangsttijd, het leesmoment `nu` en de verwachte [gecombineerde kwartieren](../knooppunt/lees-api.md#get-v1installatiesidkwartieren). Een eigen implementatie die dezelfde records op dezelfde momenten ontvangt, moet dezelfde kwartieren geven.

## `v1/correctie.json`

Vectoren voor de [rekenregels](../rekenregels/index.md). Bovenaan staan `bibliotheek` (versie van de rekenregels) en `eta_tabel` (versie van de η-tabel). Energie is in Wh, SoC en reserve in procent, tijden in ms (UTC, meterklok). Getallen zijn decimaal exact; een implementatie moet ze exact halen. Verdelingen naar rato zijn naar beneden afgerond op 0,001 Wh.

| Sectie | Wat |
|---|---|
| `klok` | Afwijking en onzekerheid op een tijdstip uit klokmetingen (drift 100 ppm, segmenten) |
| `standen` | Stand-intervallen per grens uit grensmonsters: klokafwijking, vertraging, resolutie, wrap, dagreset |
| `nacht` | Nacht volgens de omhullende over Nederland, of met KNMI-instraling |
| `pv_ac` | AC-bovengrens per veld uit aflezingen met vertraging (Envoy) |
| `termijn` | Definitieve termijn na het einde van het kwartier |
| `rendement` | Gemeten rendement en het opzoeken in de η-tabel |
| `pot` | Pot per accu over een reeks kwartieren |

De pot-gevallen: twee apparaten met klokafwijking, vechtende accu's, netlading in de ene en PV-export uit de andere accu, een AC-accu met standby, een installatie zonder PV, een dagteller met reset, een stilstaande teller over 12 uur, een Envoy-kwartier, verval na een ongeldig kwartier, het slechtste geval bij het afvoeren, en één DC-accu met η = 1 (het [rekenvoorbeeld](../rekenregels/index.md#rekenvoorbeeld)). Elke uitkomst is in de tests met de hand nagerekend.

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

## `stempels/`

| Bestand | Inhoud |
|---|---|
| `boom.json` | `bladen`: elke bladsoort (kop, `vorige` met en zonder tokens, deelblad, ketenblad, versieblad, versieblad met `device_id`) met diagnostische notatie, hex en `blad_hash`. `bomen`: RFC 9162-bomen van 1, 2, 3 en 7 bladen met wortel en het inclusiepad van elk blad (`leaf_index`, `tree_size`, `pad`). `stempel`: een stempel met een bovenboom en twee deelbomen (een installatie en een ongekoppeld apparaat) en de wortel. |
| `freetsa.tst`, `digicert.tst`, `globalsign.tst` | Echte tokens zonder certificaten, over de hash in het bijbehorende `.imprint`-bestand (hex). |
| `*-signer.pem`, `*-ca.pem`, `freetsa-tsa.pem` | Signer- en tussencertificaten van die tokens. |
| `freetsa-cacert.pem`, `digicert-trusted-root-g4.pem`, `globalsign-root-r6.pem`, `globalsign-timestamping-root-r45.pem` | De ankers, en de kruisgetekende R45-root van GlobalSign. |
| `digicert-g4-kruis.pem` | De kruisgetekende variant van DigiCert Trusted Root G4: de keten moet ook dan bij het zelfondertekende anker eindigen. |
| `freetsa-root.crl.pem` | Een CRL van de FreeTSA-root, voor de intrekkingscontrole. |

Een eigen implementatie rekent de bladhashes, wortels en paden van `boom.json` na, en controleert de tokens op een vaste tijd tegen hun anker en pins. Met OpenSSL 3:

```sh
openssl ts -verify -token_in -in freetsa.tst -digest "$(cat freetsa.imprint)" \
        -CAfile freetsa-cacert.pem -untrusted freetsa-tsa.pem
```

## Vectoren gebruiken in een eigen implementatie

1. **Encoder:** bouw voor elk geval uit `cbor.json` de waarde op (maps in de genoemde invoervolgorde) en vergelijk de uitvoer met `hex`.
2. **Decoder en validator:** lees elk geval uit `v1/records.json`, bepaal de uitkomst en vergelijk met `verwacht` en `reden`. Bereken de hash en codeer de geldige records opnieuw.
3. **Negatieve CBOR-gevallen:** de referentie-implementaties testen daarnaast weigeringen die niet als bestand zijn opgenomen, zoals niet-gesorteerde maps (`a2 02 00 01 00`), een niet-kortste codering (`18 05`), indefinite lengths (`9f 01 ff`), dubbele sleutels (`a2 01 00 01 00`), gemengde sleuteltypes, floats (`f9 3c00`), booleans (`f5`), tags (`c1 00`), extra bytes na de waarde, ongeldige UTF-8 in een tekst (`niet-canoniek`) en nesting dieper dan 16 niveaus. Neem die over in de eigen tests.
4. **Ack:** parse `response` uit `ack/ack-v1.json` en controleer de toestand per positie en het watermark.
5. **Combinator en rekenregels:** reken `v1/correctie.json` en `v1/installatie-kwartieren.json` na.
6. **Blokken:** inflate een blok met een raw-inflate, controleer de hash over de gecomprimeerde bytes en decodeer de kolommen volgens [Meetblokken](meetblokken.md#envoy-blok). Het voorbeeldblok op die pagina heeft hex en hash.
7. **Pin:** bereken de pin over `pin/cert.der` en vergelijk met `pin.txt`.
8. **Tijdstempels:** reken `stempels/boom.json` na (bladhash, wortel, elk pad) en controleer de tokens in `stempels/` tegen hun anker.

!!! tip "Vectoren bijwerken"
    In de referentie-implementaties controleert een test standaard dat de bestanden overeenkomen met wat de code nu maakt. Met de omgevingsvariabele `OBP_WRITE_VECTORS=1` schrijven de tests van het knooppunt ze opnieuw (`pin/` alleen als het certificaat nog niet bestaat). Een gewijzigde vector betekent een gewijzigd formaat of gewijzigde rekenregels: dat hoort bij een nieuwe versie.
