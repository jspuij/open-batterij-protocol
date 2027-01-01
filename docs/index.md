# Open Batterij Protocol

Het **Open Batterij Protocol (OBP)** is een open standaard met referentie-implementaties. Een huishouden met een thuisbatterij kan daarmee meetdata aanleveren waarop een energieleverancier een verdedigbare correctie kan baseren: voor netstroom die via de batterij weer wordt teruggeleverd en daardoor **te veel belast** wordt.

!!! warning "Concept"
    OBP is een concept in ontwikkeling. De specificatie volgt uit wat de referentie-implementaties opleveren. Op [Status en roadmap](status.md) staat wat al gebouwd is en wat nog gepland is.

## Waarom

Per 1 januari 2027 vervalt de salderingsregeling. Stroom die uit het net in een thuisbatterij gaat en later via dezelfde aansluiting wordt teruggeleverd, belast je dan met energiebelasting zonder dat je die stroom zelf hebt verbruikt. Een leverancier mag die stroom buiten de heffing houden als hij voldoende nauwkeurig kan aantonen om welke stroom het gaat. Zie [Achtergrond](achtergrond.md).

OBP wil dat aantonen mogelijk maken:

- **zonder fabrikantcloud**: de meetdata komen lokaal uit de apparaten;
- **zonder centraal platform**: elk huishouden draait een eigen knooppunt;
- **met controleerbare data**: records met een hashketen, onafhankelijke tijdstempels, ruwe meetblokken op het eigen interval van elke bron, en rekenregels die bij twijfel altijd de lagere correctie geven.

## Onderdelen

```mermaid
flowchart LR
  subgraph Huis
    E[Enphase Envoy] -->|lokale API| M[Meetkastje<br/>ESP32-S3]
    G[Hybride omvormer<br/>+ batterij] -->|Modbus TCP| M
    P[P1-poort<br/>slimme meter] --> M
    M -->|records<br/>+ meetblokken| K[(Knooppunt)]
    K -->|lees-API| HA[Home Assistant]
  end
  K -.->|doorsturen, gepland| L[Leverancier]
```

| Onderdeel | Wat | Documentatie |
|---|---|---|
| Protocol | Records in deterministische CBOR, apparaatbeschrijving en kanalen, hashketen, gat-records, meetblokken, installaties, transport met acks | [Protocol](protocol/index.md) |
| Rekenregels | Correctie met de pot-methode, PV-bovengrens, validatie | [Rekenregels](rekenregels/index.md) |
| Knooppunt | .NET-dienst in het eigen netwerk: ontvangt, controleert en bewaart alles, alleen toevoegend | [Knooppunt](knooppunt/index.md) |
| Tijdstempels | Elk kwartier een hash bij onafhankelijke tijdstempeldiensten, zodat iedereen kan nagaan dat records uiterlijk op een tijdstip bestonden | [Tijdstempels](tijdstempels/index.md) |
| Meetkastje | ESP-IDF-firmware voor een ESP32-S3: leest de bronnen, buffert en levert betrouwbaar af | [Firmware](firmware/index.md) |
| Home Assistant | Integratie en kaarten: kwartierwaarden, statistieken en de correctie | [Home Assistant](home-assistant/index.md) |

## Broncode

De code van het [knooppunt](knooppunt/index.md) en de [testvectoren](protocol/testvectoren.md) staan in de repository [open-batterij-protocol](https://github.com/jspuij/open-batterij-protocol), onder de MIT-licentie. De firmware en de Home Assistant-integratie zijn nog niet gepubliceerd.

## Voor wie

- **Huishoudens en hobbyisten** met een thuisbatterij die zelf willen meten wat er te veel belast wordt.
- **Energieleveranciers** die een open, controleerbaar aanleverformaat zoeken.
- **Ontwikkelaars** die een eigen implementatie bouwen. De [testvectoren](protocol/testvectoren.md) leggen het gedrag vast.
