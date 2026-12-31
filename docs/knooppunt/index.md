# Knooppunt

Het knooppunt is de server waar meetkastjes hun records en meetblokken naartoe sturen. Het controleert wat binnenkomt, bewaart alles alleen toevoegend, combineert de records van alle meetapparaten van een aansluiting en rekent de correctie uit. Een lees-API levert alles aan bijvoorbeeld Home Assistant. Het knooppunt draait bij de gebruiker thuis, op het eigen netwerk.

## Wat het knooppunt doet

| Taak | Wat er gebeurt | Status |
|---|---|---|
| Ontvangen | Meetkastjes leveren records aan in batches via `POST /v1/records` (CBOR) en meetblokken via `PUT /v1/blocks/{sha256}`. | Gebouwd |
| Controleren | Elk record wordt streng gedecodeerd (canonieke CBOR, envelop, inhoud), het apparaat-id moet bij het token horen, een bestaande `epoch`+`seq` mag niet met andere bytes terugkomen, `prev_hash` moet passen bij de opgeslagen buren, een kwartier moet voorbij zijn (2 min marge) en `period_start` moet binnen een epoch oplopen. Een record met een inhoudsfout of van een onbekende versie wordt bewaard en bevestigd, met een bijzonderheid. | Gebouwd |
| Keten bewaken | Ontbrekende voorgangers, verklaarde gaten en geweigerde voorgangers worden bij het opvragen doorgerekend en verschijnen in het statusoverzicht. | Gebouwd |
| Alleen toevoegend opslaan | Records, weigeringen, blokken, blokverwijzingen, verliesmeldingen en de aankomstvolgorde staan in SQLite-tabellen met triggers die `UPDATE` en `DELETE` blokkeren. | Gebouwd |
| Acks | Het antwoord op een batch noemt de aaneengesloten bereiken van opgeslagen `seq`'s, de definitief afgehandelde records, de records die later opnieuw moeten, de bijzonderheden en de tijd van het knooppunt. Het meetkastje geeft alleen bevestigde plekken in zijn ring vrij. | Gebouwd |
| Blokopslag | Meetblokken staan als bestand op naam van hun SHA-256. Per verwijzing berekent het knooppunt de status `aanwezig`, `onderweg` of `verloren`. | Gebouwd |
| Installaties en rekenen | Per aansluiting een [installatiebeschrijving](../protocol/installatie.md) en een registratieblok, met versies. Het knooppunt combineert per kwartier de records van alle apparaten en rekent de [correctie](../rekenregels/index.md) uit; definitieve kwartieren worden bewaard. | Gebouwd |
| Lees-API | `GET /v1/devices` (overzicht en ketenstatus), `GET /v1/devices/{id}/quarters` (records per apparaat, op tijdvenster of met een aankomstcursor), de ruwe CBOR van elk record, apparaatbeschrijvingen en de gecombineerde kwartieren per installatie. JSON in snake_case. | Gebouwd |
| Doorsturen | Records letterlijk doorsturen naar bestemmingen zoals een energieleverancier, alleen via push. | Gepland |

!!! info "Gepland"
    **Doorsturen.** Per bestemming komt er een wachtrij met dezelfde ack-semantiek als tussen meetkastje en knooppunt. Het record zelf blijft byte voor byte gelijk; er komt een lijst van enveloppen bij (per hop een knooppunt-id, ontvangsttijd en hash), eventueel ondertekend met Ed25519. Meetblokken gaan alleen mee als de bestemming dat wil en de klant toestemming geeft.

    **Tijdige verbintenis.** Binnen 60 minuten na elk kwartier stuurt het knooppunt de recordhash naar elke bestemming die dat ondersteunt. Zo kan het knooppunt achteraf geen andere records verzinnen zonder dat het opvalt.

    Het knooppunt wordt ook dan **nooit** open op internet gezet: het maakt zelf de verbinding naar buiten.

!!! warning "Wat het knooppunt níet bewijst"
    Het knooppunt draait bij de klant. Ontvangsttijden en de alleen-toevoegende opslag zijn verklaringen van de klant zelf. Bewijs ontstaat pas bij een onafhankelijke ontvanger, zoals een leverancier die de records (of hun hashes) tijdig ontvangt.

## Overzicht

```mermaid
flowchart LR
    subgraph thuis[Thuisnetwerk]
        K[Meetkastje<br/>ESP32] -- "HTTPS + SPKI-pin<br/>apparaattoken<br/>POST /v1/records<br/>PUT /v1/blocks/{hash}<br/>POST /v1/blocks/lost" --> N
        subgraph N[Knooppunt]
            API[ASP.NET Core<br/>minimal API]
            DB[(obp.db<br/>SQLite, WAL)]
            BL[[blokken/<br/>bestanden op hash]]
            API --> DB
            API --> BL
        end
        HA[Home Assistant<br/>integratie obp] -- "HTTPS + SPKI-pin<br/>lezer-token<br/>GET /v1/devices*" --> N
        B[Beheerder<br/>obp-token, obp-pin] -. CLI .-> N
    end
    N -. "push (gepland)" .-> L[Leverancier /<br/>andere bestemming]
```

De datastroom van één kwartier:

```mermaid
sequenceDiagram
    participant K as Meetkastje
    participant N as Knooppunt
    participant H as Home Assistant
    K->>N: POST /v1/records [record 7/41, 7/42]
    N->>N: decoderen, controleren, opslaan (+ arrivals)
    N-->>K: ack {0: [[7, 1, 42]], 1: [], 2: []}
    K->>N: PUT /v1/blocks/3f9a…
    N-->>K: 201 Created
    H->>N: GET /v1/devices
    H->>N: GET /v1/devices/obp-0123456789ab/quarters?after_rx=1287
    N-->>H: {store_id, items: [...], next_rx: 1289, more: false}
```

## Techniek

| Onderdeel | Keuze |
|---|---|
| Runtime | .NET 10 (C#), `TreatWarningsAsErrors` |
| Webserver | ASP.NET Core minimal API op Kestrel, alleen HTTPS, standaard poort 8443 op alle interfaces |
| TLS | Eigen self-signed ECDSA P-256-certificaat in de datamap (`knooppunt.pfx`); clients pinnen de SPKI-SHA-256 |
| Opslag | SQLite via `Microsoft.Data.Sqlite`, WAL-modus, één bestand `obp.db`; meetblokken als losse bestanden onder `blokken/` |
| Recordformaat | Canonieke CBOR, gedecodeerd door de gedeelde bibliotheek `Obp.Core` (ook gebruikt voor de testvectoren) |
| Authenticatie | Bearer-tokens met rollen `device`, `lezer` en `beheer`; alleen de SHA-256 van een token wordt bewaard |
| Beheer | Dezelfde binary met subopdrachten `token nieuw`, `token lezer`, `pin` en `installatie` |
| Uitrol | systemd-dienst in een Linux-container of VM, of een Docker-image |

De broncode staat in de map `node/` van de repository [open-batterij-protocol](https://github.com/jspuij/open-batterij-protocol) en bestaat uit twee projecten:

- **`Obp.Core`**: records coderen en decoderen (CBOR), installatiebeschrijvingen, de combinator en de rekenregels, zonder afhankelijkheid van ASP.NET.
- **`Obp.Node`**: de webserver, opslag, tokens, certificaat en de beheeropdrachten.

## Verder lezen

- [Installatie](installatie.md): bouwen, uitrollen en de eerste start.
- [Configuratie en tokens](configuratie.md): opties, beheeropdrachten en rollen.
- [Lees-API](lees-api.md): volledige HTTP-referentie.
- [Opslag en schema](opslag.md): tabellen, migraties, back-up en herstel.
- [Beveiliging en beheer](beheer.md): netwerk, monitoring, updates en problemen oplossen.
- [Transport, acks en beveiliging](../protocol/transport.md): het aanleverprotocol in detail.
