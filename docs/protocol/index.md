# Protocoloverzicht

Het Open Batterij Protocol (OBP) legt vast hoe een meetkastje meetdata per kwartier vastlegt, aan elkaar ketent en aflevert bij een knooppunt. Deze sectie is de referentie voor andere implementaties: veldtabellen, coderingsregels, hashing en de HTTP-interface.

!!! warning "Concept"
    OBP is een **concept**. Alles wat op deze pagina's als *gebouwd* staat, is geïmplementeerd in de referentie-implementaties (firmware en knooppunt) en gedekt door [testvectoren](testvectoren.md). Onderdelen met de markering **Gepland** zijn ontworpen maar nog niet gebouwd en kunnen nog veranderen.

## Onderdelen

| Pagina | Inhoud | Status |
|---|---|---|
| [Records](records.md) | Envelop, apparaatbeschrijving, kwartier- en gat-records, deterministische CBOR, recordhash | Gebouwd |
| [Installatiebeschrijving](installatie.md) | Welke apparaten bij een aansluiting horen, welk kanaal welke rol heeft, en het registratieblok | Gebouwd |
| [Keten, epochs en gaten](keten.md) | `stream_epoch`, `seq`, `prev_hash`, gat-records, ketencontrole | Gebouwd |
| [Kanalen en statussen](kanalen.md) | Betekenis van kanalen, grensmonsters, statussen | Gebouwd |
| [Meetblokken](meetblokken.md) | Ruwe samples per bron, delta-codering, raw deflate | Envoy-blok gebouwd; P1 en omvormer gepland |
| [Transport, acks en beveiliging](transport.md) | Upload-API, acks per bereik, knooppunttijd, TLS met SPKI-pinning, tokens | Gebouwd; doorsturen gepland |
| [Testvectoren](testvectoren.md) | Gedeelde vectoren voor implementaties | Gebouwd |

## Ontwerpprincipes

1. **De slimme meter is leidend, de rest wordt gecontroleerd.** Alleen P4 en externe weerdata zijn betrouwbaar. Het protocol eist niets van de meetketen (geen secure boot, geen gecertificeerde hardware) maar levert gegevens waarmee een leverancier consistentie kan controleren. Zie [Architectuur](../architectuur.md#vertrouwensmodel).
2. **Kwartier als eenheid.** De correctie wordt per interval van maximaal een kwartier bepaald. Elk record beschrijft precies één kwartier (`period_start` is een veelvoud van 900 seconden, UTC).
3. **Elke bron op haar eigen interval.** Het record bevat de standen rond de kwartiergrenzen (grensmonsters) en tellingen; de ruwe samples staan in een apart [meetblok](meetblokken.md), waarnaar het record verwijst met een SHA-256.
4. **Betekenis in plaats van naam.** Een kanaal zegt zelf wat het meet (grootheid, richting, meetpunt, eenheid). Zo past elke meter, omvormer en batterij, en kunnen meerdere meetapparaten samen één aansluiting meten.
5. **Deterministisch en hashbaar.** Records en meetblokken zijn deterministische CBOR (RFC 8949 §4.2). Dezelfde inhoud geeft altijd dezelfde bytes, dus dezelfde hash. Een JSON-weergave is alleen voor mensen; gehasht wordt altijd over de CBOR-bytes.
6. **Alleen toevoegen, nooit wijzigen.** Een record verandert nooit nadat het is vastgelegd. Een `seq` wordt nooit hergebruikt met andere inhoud. Verlies wordt zichtbaar gemaakt met gat-records, niet verborgen.
7. **Hashketen.** Elk record bevat de hash van zijn voorganger. Eén hash die tijdig bij een derde ligt, dekt de hele voorgeschiedenis.
8. **Betrouwbaar afleveren.** Het meetkastje geeft een plek in zijn ring pas vrij als het knooppunt het record heeft bevestigd of definitief heeft afgehandeld. Herhaald aanbieden is veilig (idempotent).
9. **Bij twijfel de lagere correctie.** Een status anders dan `ok`, een gat of een ontbrekend blok verlaagt de correctie, nooit verhoogt.
10. **Uitlegbaar.** Geen machine learning in de harde regels. Elke drempel is een parameter met een kalibratieprocedure.
11. **Geen fabrikantcloud, geen centraal platform.** Meten gebeurt lokaal. Het knooppunt draait bij de klant en pusht alleen naar bestemmingen die de klant kiest.

## Begrippen in het kort

| Begrip | Betekenis |
|---|---|
| **Meetapparaat** | Iets dat records maakt en een eigen keten heeft, zoals het meetkastje met de OBP-firmware. Een aansluiting kan meerdere meetapparaten hebben. |
| **Record** | Een CBOR-map die een meetapparaat beschrijft (soort `"d"`), één kwartier beschrijft (`"q"`) of een gat verklaart (`"gap"`). |
| **`device_id`** | Identiteit van het meetapparaat, bijvoorbeeld `esp32:0123456789ab` of `obp-0123456789ab`. |
| **`stream_epoch`** | Willekeurig 32-bits getal dat een doorlopende stroom records identificeert. Nieuw na verlies van de opgeslagen toestand. |
| **`seq`** | Volgnummer binnen een epoch, begint bij 1, loopt zonder gaten op. Gaten worden verklaard met gat-records. |
| **Recordhash** | SHA-256 over de exacte CBOR-bytes van een record. |
| **Bron** | Iets waaruit een meetapparaat leest: een P1-poort, een omvormer via Modbus, een Envoy. |
| **Kanaal** | Eén meetreeks van één bron, met een vastgelegde betekenis. |
| **Installatie** | Alles achter één aansluiting: de meetapparaten en de rol van elk kanaal. |
| **Meetblok** | Gecomprimeerde CBOR met alle samples van één bron in één kwartier. |
| **Knooppunt** | De ontvanger in het eigen netwerk (referentie-implementatie in .NET). |

Zie ook de [woordenlijst](../woordenlijst.md).

## Versies en uitbreidingen

- Sleutel 0 van elk record is de versie; het formaat op deze pagina's heeft versie `1`. De envelop (sleutels 0–5) en de CBOR-regels zijn bevroren: een record van een **hogere** versie met een geldige envelop wordt opgeslagen en bevestigd met de bijzonderheid `opgeslagen-onbekend`, en verwerkt na een upgrade van het knooppunt. De versie wisselt alleen bij een nieuwe epoch.
- Binnen een versie geldt **must-ignore**: een lezer negeert onbekende sleutels, ook in geneste maps. Sleutels vanaf 64 zijn extensies; sleutel 63 is voor vrije velden. Zie [Uitbreidbaarheid](records.md#uitbreidbaarheid).
- Het meetblok heeft een eigen versieveld (sleutel 0, waarde `0`) en een `formaat` per soort bron.
- De installatiebeschrijving en het registratieblok hebben elk een versieveld (waarde `1`). Daar geldt geen must-ignore: een onbekende sleutel wordt geweigerd.

## Wat er nog niet in zit

!!! info "Gepland"
    - Meetblokken voor P1 en de hybride omvormer.
    - Minuutdata per kanaal (sleutels 6–8 van de kanaalwaarde zijn gereserveerd).
    - Doorsturen naar leveranciers met enveloppen per hop en de tijdige verbintenis (M3).
    - Validatieregels die nu nog niet gebouwd zijn en het anomalierapport; zie [Validatie en zekerheid](../rekenregels/validatie.md).
