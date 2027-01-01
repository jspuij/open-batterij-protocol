# Architectuur

OBP bestaat uit drie lagen: een meetkastje in de meterkast dat alle bronnen op hun eigen interval vastlegt, een eigen knooppunt in het thuisnetwerk dat alles alleen toevoegend opslaat, en (later) een leverancier die de gegevens ontvangt en de correctie toekent. Deze pagina beschrijft de componenten, het vertrouwensmodel en hoe OBP met privacy omgaat.

## Componenten

```mermaid
flowchart TB
    subgraph meterkast["Meterkast / woning"]
        P1["Slimme meter<br/>(P1-poort)"]
        INV["Hybride omvormer<br/>+ batterij"]
        ENV["Enphase Envoy<br/>(micro-omvormers)"]
        ESP["Meetkastje<br/>ESP32-S3, OBP-firmware<br/>log-ring in flash"]
        P1 -- "P1-poort" --> ESP
        INV -- "Modbus TCP" --> ESP
        ENV -- "lokale HTTPS-API<br/>elke 60 s" --> ESP
    end

    subgraph thuis["Eigen netwerk"]
        NODE["Knooppunt (.NET)<br/>SQLite alleen-toevoegend<br/>+ blokopslag"]
        HA["Home Assistant<br/>(lezer)"]
    end

    subgraph extern["Buiten de woning"]
        LEV["Energieleverancier<br/>of ander knooppunt"]
        TSA["Tijdstempeldiensten<br/>(RFC 3161)"]
        P4["Netbeheerder: P4<br/>(kwartierwaarden)"]
        KNMI["KNMI: weerdata"]
    end

    ESP -- "HTTPS, gepinde SPKI<br/>records + meetblokken" --> NODE
    HA -- "lezer-token<br/>GET /v1/devices…" --> NODE
    NODE -- "alleen een hash<br/>per kwartier" --> TSA
    NODE -. "push, gepland (M3)" .-> LEV
    P4 -. "gepland (M4)" .-> NODE
    KNMI -. "gepland (M4)" .-> NODE
    P4 -. "eigen bron" .-> LEV
```

| Component | Rol | Status |
|---|---|---|
| **Meetkastje** (ESP32-S3, 16 MB flash, 8 MB PSRAM) | Leest de bronnen op hun eigen interval, maakt per kwartier een [record](protocol/records.md) met de grensmonsters van elk kanaal en, voor de Envoy, een [meetblok](protocol/meetblokken.md), legt die vast in een log-ring in flash en levert ze af bij het knooppunt. Eén meetkastje per aansluiting (EAN). | Gebouwd voor P1, Growatt (Modbus TCP) en Envoy; meetblokken alleen voor de Envoy |
| **Knooppunt** | Ontvangt records en blokken, controleert schema en hashketen, slaat alles alleen toevoegend op (SQLite met triggers tegen UPDATE/DELETE), bevestigt per bereik en biedt een lees-API. Draait in het eigen netwerk, nooit open op internet. | Gebouwd (ontvangen, opslag, installaties, correctie, lees-API) |
| **Tijdstempels** | Het knooppunt laat elk kwartier een hash van de nieuwe records en installatieversies tekenen door onafhankelijke tijdstempeldiensten. Daarmee bestaat de [tijdige verbintenis](tijdstempels/verbintenis.md) ook zonder leverancier, en kan iedereen per record nagaan dat het uiterlijk op een bepaald tijdstip bestond. | Gebouwd; standaard uit, de beheerder kiest |
| **Doorsturen naar leverancier** | Het knooppunt pusht records (letterlijk, met een lijst van enveloppen per hop) en hun hashes binnen de verbintenistermijn naar elke bestemming, samen met de stempels. Meetblokken alleen met toestemming. | Gepland (M3) |
| **Controlebibliotheek** | Rekenregels (pot-methode en maandmethode), validatieregels, anomaliescores, P4-import en KNMI-data. | Rekenregels en validatie gebouwd (`Obp.Core`); anomaliescores, P4 en KNMI gepland (M4) |
| **Home Assistant** | Leest kwartierwaarden met een lezer-token en toont ze; zet ze in statistieken voor het Energy-dashboard. Komt nooit aan de bewijsketen. | Gebouwd, zie [Home Assistant](home-assistant/index.md) |

!!! note "Home Assistant is alleen lezer"
    Home Assistant krijgt een token met de rol `lezer`. Daarmee kan het alleen lezen, zoals `GET /v1/devices`, `GET /v1/devices/{id}/quarters` en `GET /v1/installaties/{id}/kwartieren` (zie [Lees-API](knooppunt/lees-api.md)); schrijvende endpoints geven `403`.

### Gegevensstroom per kwartier

```mermaid
sequenceDiagram
    autonumber
    participant B as Bron (Envoy)
    participant E as Meetkastje
    participant F as Flash (obp_blk / obp_rec)
    participant N as Knooppunt
    loop elke 60 s
        E->>B: GET /production.json, /api/v1/production/inverters
        B-->>E: tellerstand, vermogen, per micro-omvormer
    end
    Note over E: kwartiergrens (NTP-tijd)
    E->>E: meetblok bouwen (CBOR) en raw deflate
    E->>F: blok vastleggen in obp_blk
    E->>E: record bouwen: prev_hash, SHA-256 van het blok
    E->>F: record vastleggen in obp_rec (nu bestaat de seq)
    E->>N: POST /v1/records (batch)
    N-->>E: opgeslagen bereiken, afgehandeld, later
    E->>N: PUT /v1/blocks/{sha256}
    N-->>E: 201 / 200
```

Het meetkastje buffert in de log-ring zolang het knooppunt onbereikbaar is: ongeveer 30 dagen aan records (3 MB) en een tot twee weken aan meetblokken (ongeveer 8,9 MB). Zie [Transport](protocol/transport.md) voor het afleveren en [Keten](protocol/keten.md) voor wat er gebeurt als de ring toch vol raakt.

## Vertrouwensmodel

OBP gaat ervan uit dat **alles wat via het meetkastje loopt vervalst kan zijn**: de firmware is open, de hardware staat bij de klant en er is geen secure boot of hardwarebewijs. Dat is een bewuste keuze, geen gebrek.

| Bron | Betrouwbaar? | Waarom |
|---|---|---|
| **P4** (kwartierwaarden van de netbeheerder) | Ja | Komt van de netbeheerder, buiten bereik van de klant. Leidend voor afname en teruglevering. |
| **Externe weerdata** (KNMI) | Ja | Onafhankelijk van de klant; begrenst wat de PV overdag kan hebben opgewekt. |
| P1 (via het meetkastje) | Nee | Loopt via hardware van de klant. Dient voor de minuutregel en controles, niet als bron voor de correctie. |
| Batterij, omvormer, Envoy | Nee | Opgave van de klant zelf. |
| Ontvangsttijden en append-only op het knooppunt | Nee | Het knooppunt draait bij de klant; het zijn verklaringen van de klant zelf. |
| Tijdstempels (RFC 3161) | Voor het tijdstip: ja | Onafhankelijke diensten tekenen dat een hash uiterlijk op een tijdstip bestond. Ze zeggen niets over de inhoud. Zie [Wat tijdstempels bewijzen](tijdstempels/index.md). |

De zekerheid komt daarom niet uit het transport maar uit **fysieke consistentie** met P4 en het weer:

- **Anomaliedetectie in plaats van secure boot.** De leverancier controleert per kwartier harde validatieregels (tellers lopen op, balansen kloppen, P1 sluit aan op P4, SoC-continuïteit) en krijgt per maand een anomalierapport. Zie [Validatie en zekerheid](rekenregels/validatie.md).
- **Zekerheidsniveaus.** Teruglevering 's nachts kan fysiek alleen uit een batterij komen; die correctie hangt alleen af van P4, KNMI en de registratie ("nacht, sterk"). Overdag hangt de correctie af van de PV-opgave van de klant ("dag, zwak"). Een huishouden zonder batterij kan overdag een consistente batterij verzinnen; 's nachts niet, want dan moet de P4-teruglevering echt bestaan.
- **Bij twijfel de lagere correctie.** Elke regel is zo opgesteld dat een storing of ontbrekende data de correctie verlaagt, nooit verhoogt.
- **Hashketen plus tijdige verbintenis.** Elk record bevat de hash van zijn voorganger. Zodra een hash kort na het kwartier buiten het huis vastligt, kan de klant de geschiedenis niet meer achteraf aanpassen aan de controles. Dat gebeurt met [tijdstempels](tijdstempels/verbintenis.md) van onafhankelijke diensten (gebouwd), en straks ook door aflevering bij de leverancier. Alleen die aflevering legt bovendien vast dat er maar één geschiedenis is.

!!! info "Gepland"
    Het doorsturen, P4 en KNMI zijn nog niet gebouwd (mijlpalen M3 en M4). Op dit moment maakt het meetkastje de hashketen, controleert het knooppunt hem, legt het hem met tijdstempels vast en rekent het de correctie per installatie; de leverancierskant bestaat nog niet.

!!! warning "Wat het knooppunt níet bewijst"
    Het knooppunt draait bij de klant. Dat het alles alleen toevoegend opslaat en ontvangsttijden registreert, is een eigenschap van de software, geen bewijs tegenover derden. Tijdstempels bewijzen alleen het tijdstip. Bewijs voor de inhoud ontstaat pas bij de leverancier, door de controle tegen P4.

## Privacy

P1-data per seconde verraadt of er iemand thuis is, wanneer er gekookt wordt en wanneer er geslapen wordt. OBP scheidt daarom twee soorten gegevens:

| Gegevens | Inhoud | Gaat naar de leverancier? |
|---|---|---|
| **Records** | Grensmonsters per kanaal en kwartier, statussen, hashes | Ja (gepland, M3). Nodig voor de correctie. |
| **Ruwe meetblokken** | Alle samples op het eigen interval van de bron (P1 ongeveer elke seconde) | **Alleen met uitdrukkelijke toestemming** van de klant en een afgesproken bewaartermijn (AVG). |

- De records bevatten de **hash** van elk meetblok. Een leverancier kan zo later een blok opvragen en controleren dat het niet is aangepast, zonder het standaard te ontvangen.
- Het knooppunt wordt nooit open op internet gezet. Doorsturen gebeurt alleen via push vanuit het knooppunt; een bestemming kan een blok alleen via een geauthenticeerd verzoek laten nasturen.
- Het knooppunt is van de klant. Wat erin staat, verlaat het eigen netwerk alleen als de klant dat instelt.
- Met tijdstempels aan gaat er per kwartier alleen een hash van 32 bytes naar de tijdstempeldiensten, met een generieke `User-Agent`. Uit die hash is niets af te leiden; de diensten zien alleen het IP-adres en het ritme. Zie [Wat er naar buiten gaat](knooppunt/tijdstempels.md#wat-er-naar-buiten-gaat).

## Zie ook

- [Protocoloverzicht](protocol/index.md)
- [Knooppunt](knooppunt/index.md) en [Firmware](firmware/index.md)
- [Status en roadmap](status.md)
