# Protocoloverzicht

Het Open Batterij Protocol (OBP) legt vast hoe een meetkastje meetdata per kwartier vastlegt, aan elkaar ketent en aflevert bij een knooppunt. Deze sectie is de referentie voor andere implementaties: veldtabellen, coderingsregels, hashing en de HTTP-interface.

!!! warning "Concept v0.1"
    OBP v0.1 is een **concept**. Het formaat op de lijn heet in de code "contract v0" (recordversie `0`, sleutel 0). Alles wat op deze pagina's als *gebouwd* staat, is geïmplementeerd in de referentie-implementaties (firmware en knooppunt) en gedekt door [testvectoren](testvectoren.md). Onderdelen met de markering **Gepland** zijn ontworpen maar nog niet gebouwd en kunnen nog veranderen.

## Onderdelen

| Pagina | Inhoud | Status |
|---|---|---|
| [Kwartierrecords](records.md) | Velden, deterministische CBOR, recordhash | Gebouwd |
| [Keten, epochs en gaten](keten.md) | `stream_epoch`, `seq`, `prev_hash`, gat-records, ketencontrole | Gebouwd |
| [Kanalen en statussen](kanalen.md) | Meetkanalen en hun statuswaarden | `pv_ac` gebouwd, overige kanalen gepland |
| [Meetblokken](meetblokken.md) | Ruwe samples per bron, delta-codering, raw deflate | Envoy-blok gebouwd |
| [Transport, acks en beveiliging](transport.md) | Upload-API, acks per bereik, TLS met SPKI-pinning, tokens | Gebouwd; doorsturen gepland |
| [Testvectoren](testvectoren.md) | Gedeelde vectoren voor implementaties | Gebouwd |

## Ontwerpprincipes

1. **De slimme meter is leidend, de rest wordt gecontroleerd.** Alleen P4 en externe weerdata zijn betrouwbaar. Het protocol eist niets van de meetketen (geen secure boot, geen gecertificeerde hardware) maar levert gegevens waarmee een leverancier consistentie kan controleren. Zie [Architectuur](../architectuur.md#vertrouwensmodel).
2. **Kwartier als eenheid.** De correctie wordt per interval van maximaal een kwartier bepaald. Elk record beschrijft precies één kwartier (`period_start` is een veelvoud van 900 seconden, UTC).
3. **Elke bron op haar eigen interval.** Het record bevat tellerstanden en tellingen; de ruwe samples staan in een apart [meetblok](meetblokken.md), waarnaar het record verwijst met een SHA-256.
4. **Deterministisch en hashbaar.** Records en meetblokken zijn deterministische CBOR (RFC 8949 §4.2). Dezelfde inhoud geeft altijd dezelfde bytes, dus dezelfde hash. Een JSON-weergave is alleen voor mensen; gehasht wordt altijd over de CBOR-bytes.
5. **Alleen toevoegen, nooit wijzigen.** Een record verandert nooit nadat het is vastgelegd. Een `seq` wordt nooit hergebruikt met andere inhoud. Verlies wordt zichtbaar gemaakt met gat-records, niet verborgen.
6. **Hashketen.** Elk record bevat de hash van zijn voorganger. Eén hash die tijdig bij een derde ligt, dekt de hele voorgeschiedenis.
7. **Betrouwbaar afleveren.** Het meetkastje geeft een plek in zijn ring pas vrij als het knooppunt het record heeft bevestigd of definitief heeft afgehandeld. Herhaald aanbieden is veilig (idempotent).
8. **Bij twijfel de lagere correctie.** Een status anders dan `ok`, een gat of een ontbrekend blok verlaagt de correctie, nooit verhoogt.
9. **Uitlegbaar.** Geen machine learning in de harde regels. Elke drempel is een parameter met een kalibratieprocedure.
10. **Geen fabrikantcloud, geen centraal platform.** Meten gebeurt lokaal. Het knooppunt draait bij de klant en pusht alleen naar bestemmingen die de klant kiest.

## Begrippen in het kort

| Begrip | Betekenis |
|---|---|
| **Record** | Een CBOR-map die één kwartier beschrijft (soort `"q"`) of een gat verklaart (soort `"gap"`). |
| **`device_id`** | Identiteit van het meetkastje: `obp-` plus 12 kleine hex-cijfers van het MAC-adres, bijvoorbeeld `obp-0123456789ab`. |
| **`stream_epoch`** | Willekeurig 32-bits getal dat een doorlopende stroom records identificeert. Nieuw na verlies van de opgeslagen toestand. |
| **`seq`** | Volgnummer binnen een epoch, begint bij 1, loopt zonder gaten op. Gaten worden verklaard met gat-records. |
| **Recordhash** | SHA-256 over de exacte CBOR-bytes van een record. |
| **Meetblok** | Gecomprimeerde CBOR met alle samples van één bron in één kwartier. |
| **Knooppunt** | De ontvanger in het eigen netwerk (referentie-implementatie in .NET). |

Zie ook de [woordenlijst](../woordenlijst.md).

## Versiebeheer

- Sleutel 0 van elk record is de versie. Het knooppunt accepteert versie `0` (deze pagina's) en versie `1` ([Records v1](records-v1.md)). Vanaf v1 zijn de envelop (sleutels 0–5) en de CBOR-regels bevroren: een record van een **hogere** versie met een geldige envelop wordt opgeslagen en bevestigd met de bijzonderheid `opgeslagen-onbekend`, en verwerkt na een upgrade van het knooppunt. (Een knooppunt van vóór v1 weigerde elke versie ≠ 0 tijdelijk met `versie-onbekend`.) Een versie die geen uint is, geeft `schema`.
- Het meetblok heeft eveneens een versieveld (sleutel 0, waarde `0`).
- Sleutels 15–19 zijn in v0 **gereserveerd** voor mijlpaal 2 (P1 en omvormer). Het knooppunt kent ze al, controleert hun type en bewaart ze ongewijzigd. Andere onbekende sleutels worden in v0 geweigerd. In v1 geldt must-ignore, met extensiesleutels vanaf 64 en sleutel 63 voor vrije velden; zie [Records v1](records-v1.md#uitbreidbaarheid).

## Wat er nog niet in v0.1 zit

!!! info "Gepland"
    - Kanalen voor P1 (`p1_import`, `p1_export`), batterij (`bat_charge_dc`, `bat_discharge_dc`, `soc`), `pv_dc` en hulpkanalen van de omvormer, met minuutdata (M2).
    - De gereserveerde sleutels 15–19: EAN, P1-equipment-ID, P1-klokafwijking, minuutstatus en hoogste vermogen per minuut (M2).
    - Tijdbron `p1`: kwartiergrenzen op de P1-klok. Nu gebruikt de firmware altijd `ntp`.
    - Doorsturen naar leveranciers met enveloppen per hop en de tijdige verbintenis (M3).
    - Rekenregels, validatieregels en het anomalierapport (M4–M5); zie [Rekenregels](../rekenregels/index.md).
