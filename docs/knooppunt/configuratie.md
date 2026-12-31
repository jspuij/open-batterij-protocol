# Configuratie en tokens

Het knooppunt heeft weinig instellingen: een datamap, een poort en een schakelaar voor HTTPS. Toegang regel je met tokens, die je aanmaakt met beheeropdrachten van hetzelfde programma.

## Opties

Alle opties staan onder de sectie `Obp`.

| Optie | Standaard | Betekenis |
|---|---|---|
| `Obp:DataDir` | `data` (relatief aan de werkmap) | Map voor `obp.db`, `blokken/` en `knooppunt.pfx`. Wordt omgezet naar een absoluut pad en aangemaakt als hij niet bestaat. |
| `Obp:Port` | `8443` | TCP-poort voor HTTPS. Het knooppunt luistert op alle interfaces (IPv4 en IPv6). |
| `Obp:Https` | `true` | Alleen de letterlijke waarde `false` (hoofdletterongevoelig) zet HTTPS uit. Bedoeld voor tests en ontwikkeling; zie de waarschuwing hieronder. |

Vaste grenzen (niet instelbaar):

| Grens | Waarde |
|---|---|
| Maximale requestgrootte (Kestrel) | 2 MiB |
| Records per batch (`POST /v1/records`) | 64 |
| Grootte van een batch | 256 KiB |
| Grootte van een meetblok | 1 MiB |
| Grootte van een verliesmelding | 64 KiB |
| Klokmarge voor "kwartier voorbij" | 2 minuten |
| Pagina van `after_rx` | maximaal 2000 items |
| Tijdvenster van `from`/`to` | maximaal 8 dagen |

!!! warning "`Obp:Https=false`"
    Zonder HTTPS laadt het knooppunt geen certificaat en gebruikt Kestrel zijn standaardinstellingen (`Obp:Port` wordt dan genegeerd; adressen stel je in met `--urls` of `ASPNETCORE_URLS`). Tokens gaan dan onversleuteld over het netwerk. Het meetkastje en de Home Assistant-integratie weigeren bovendien een `http://`-adres. Gebruik dit alleen lokaal tijdens ontwikkeling.

### Waar je opties zet

Het knooppunt gebruikt de standaardconfiguratie van ASP.NET Core. Latere bronnen winnen:

1. `appsettings.json` en `appsettings.<Omgeving>.json` naast het programma;
2. omgevingsvariabelen, met `__` als scheidingsteken: `Obp__DataDir`, `Obp__Port`, `Obp__Https`;
3. opdrachtregelargumenten: `--Obp:DataDir=/pad`, `--Obp:Port=9443`.

=== "Omgevingsbestand (systemd)"

    ```ini
    # /etc/obp-node.env
    Obp__DataDir=/var/lib/obp
    Obp__Port=8443
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
    ASPNETCORE_ENVIRONMENT=Production
    ```

=== "appsettings.json"

    ```json
    {
      "Logging": {
        "LogLevel": {
          "Default": "Information",
          "Microsoft.AspNetCore": "Warning"
        }
      },
      "Obp": {
        "DataDir": "/var/lib/obp",
        "Port": 8443
      }
    }
    ```

=== "Opdrachtregel"

    ```sh
    dotnet run --project src/Obp.Node -- --Obp:DataDir=./data --Obp:Port=8443
    ```

!!! note "Beheeropdrachten lezen geen appsettings"
    De subopdrachten `token` en `pin` lezen alleen omgevingsvariabelen en `--Obp:…`-argumenten, niet `appsettings.json`. Zet de datamap daarom in de omgeving (zoals `obp-token` en `obp-pin` doen) of geef hem mee met `--Obp:DataDir=…`. Anders schrijft de opdracht naar `./data` in de huidige map.

### Logging

Logniveaus stel je in onder `Logging:LogLevel`, zoals in elke ASP.NET Core-toepassing. De standaard is `Information`, met `Microsoft.AspNetCore` op `Warning`, zodat afzonderlijke HTTP-verzoeken niet gelogd worden. Zie [Beveiliging en beheer](beheer.md#logs).

## Beheeropdrachten (CLI)

Het programma `Obp.Node` start de webserver, tenzij het eerste argument `token` of `pin` is.

| Opdracht | Effect |
|---|---|
| `Obp.Node token nieuw <device_id>` | Maakt een **apparaattoken** (rol `device`) voor het meetkastje met dat id. Het id moet het patroon `^obp-[0-9a-f]{12}$` hebben (kleine letters); anders volgt een foutmelding en afsluitcode 2, want met een ander id zou het knooppunt elk record weigeren als `ander-apparaat`. |
| `Obp.Node token nieuw beheer` | Maakt een **beheertoken** (rol `beheer`). De naam `beheer` is gereserveerd. |
| `Obp.Node token lezer <naam>` | Maakt een **lezer-token** (rol `lezer`) met een vrij te kiezen naam, bijvoorbeeld `homeassistant`. |
| `Obp.Node pin` | Toont de SPKI-pin van het certificaat in de datamap (maakt het certificaat aan als het nog niet bestaat). |

Elke opdracht accepteert `--Obp:DataDir=<map>`. Een onbekende opdracht geeft een gebruiksmelding en afsluitcode 2.

```text
$ Obp.Node token nieuw obp-0123456789ab --Obp:DataDir=/var/lib/obp
Token voor obp-0123456789ab (wordt maar één keer getoond):
<43 tekens base64url>

$ Obp.Node token lezer homeassistant --Obp:DataDir=/var/lib/obp
Lezer-token voor homeassistant, alleen GET /v1/devices* (wordt maar één keer getoond):
<43 tekens base64url>

$ Obp.Node pin --Obp:DataDir=/var/lib/obp
AAAA…=
```

Op een systemd-installatie gebruik je de hulpscripts uit `node/deploy/`, die de omgeving laden en als gebruiker `obp` draaien:

| Script | Komt neer op |
|---|---|
| `obp-token <device_id>` | `Obp.Node token nieuw <device_id>` |
| `obp-token beheer` | `Obp.Node token nieuw beheer` |
| `obp-token --lezer <naam>` | `Obp.Node token lezer <naam>` |
| `obp-pin` | `Obp.Node pin` |

Draai de opdrachten als dezelfde gebruiker als de dienst. Maak je als root een token aan met het programma zelf, dan kan `obp.db` (of de WAL-bestanden) eigendom van root worden en kan de dienst niet meer schrijven.

!!! warning "Apparaat-id controleren"
    `token nieuw` controleert het formaat van het apparaat-id niet. Een tikfout levert een geldig token op voor een apparaat dat niet bestaat; het meetkastje krijgt dan op elk record de weigering `ander-apparaat`. Neem het id letterlijk over van de console van het meetkastje (`obp-` plus 12 kleine hex-tekens).

## Rollen

Elk token heeft precies één rol. De rol bepaalt per endpoint wat mag.

| Endpoint | `device` | `lezer` | `beheer` | geen of onbekend token |
|---|---|---|---|---|
| `POST /v1/records` | ✅ (eigen records) | 403 | 403 | 401 |
| `PUT /v1/blocks/{hash}` | ✅ (eigen blokken) | 403 | 403 | 401 |
| `POST /v1/blocks/lost` | ✅ | 403 | 403 | 401 |
| `GET /v1/devices` | 403 | ✅ | ✅ | 401 |
| `GET /v1/devices/{id}/quarters` | 403 | ✅ (alle apparaten) | ✅ (alle apparaten) | 401 |

- Een **apparaattoken** hoort bij één apparaat-id. Records met een ander `device_id` worden geweigerd (`ander-apparaat`), en een blok wordt alleen aangenomen als een record van datzelfde apparaat ernaar verwijst. Een apparaattoken kan niets lezen, ook niet de eigen gegevens.
- Een **lezer-token** kan alleen lezen. Op een schrijvend endpoint krijgt het 403 en geen 401: zo start Home Assistant geen onterechte herauthenticatie.
- Een **beheertoken** kan op dit moment hetzelfde als een lezer-token. De rol is er voor toekomstig beheer.

!!! info "Gepland"
    Beheertaken via de API (zoals tokens intrekken of doorstuurbestemmingen instellen) bestaan nog niet. Nu verschillen `lezer` en `beheer` alleen in naam.

## Hoe tokens werken

- Een token is 32 willekeurige bytes, gecodeerd als base64url zonder opvulling: 43 tekens.
- Het knooppunt bewaart alleen de **SHA-256** van het token, met de naam, de rol en het aanmaakmoment (ms). Het token zelf staat nergens op schijf.
- Opzoeken gebeurt op de hash. Tokens langer dan 128 tekens worden zonder databasevraag geweigerd.
- Een client stuurt het token in de header `Authorization: Bearer <token>`.
- Er mogen meerdere tokens per naam bestaan. Dat maakt rotatie zonder onderbreking mogelijk: eerst een nieuw token aanmaken en instellen, daarna het oude verwijderen. Zie [Tokenrotatie](beheer.md#tokenrotatie).

## Tokens aanmaken

### Meetkastje

1. Lees het apparaat-id af op de console van het meetkastje.
2. Maak het token op het knooppunt:

    ```sh
    obp-token obp-0123456789ab
    ```

3. Zet het token, het adres en de pin op het meetkastje (zie [Console en instellingen](../firmware/console.md)):

    ```text
    set node_url https://obp.example.net:8443
    set node_token <token>
    set node_pin1 AAAA…=
    ```

    Het meetkastje bewaart het token in NVS en toont het niet terug op de console.

### Home Assistant

1. Maak een lezer-token:

    ```sh
    obp-token --lezer homeassistant
    ```

2. Voeg in Home Assistant de integratie **OBP (Open Batterij Protocol)** toe. De integratie vraagt het adres (`https://obp.example.net:8443`), toont de SPKI-pin uit de TLS-handshake en vraagt het token.
3. Vergelijk de getoonde pin met de uitvoer van `obp-pin`. Komen ze overeen, ga dan verder. Optioneel geef je een tweede pin op voor een toekomstige certificaatwissel.
4. De integratie test het token met `GET /v1/devices`.

Zie [Home Assistant-integratie](../home-assistant/index.md) voor de rest van de configuratie.

### Eigen scripts

Gebruik een eigen lezer-token per toepassing (`obp-token --lezer grafana`, `obp-token --lezer export`), zodat je er één kunt intrekken zonder de andere te raken.

## Tokens geheimhouden

!!! warning "Een token hoort nooit in een log"
    - Het knooppunt logt geen tokens en geen `Authorization`-headers. Alleen de beheeropdracht toont een nieuw token, één keer, op de terminal.
    - Plak een token niet in tickets, chats, issues of schermafdrukken. Kopieer het direct naar het meetkastje of naar Home Assistant.
    - Let op terminalopnames (`script`), gedeelde tmux-sessies en shellgeschiedenis als je een token in een `curl`-opdracht typt. Lees het liever uit een bestand of variabele:

        ```sh
        read -rs OBP_TOKEN    # token plakken, niet zichtbaar
        curl -sk --pinnedpubkey "sha256//AAAA…=" \
          -H "Authorization: Bearer $OBP_TOKEN" https://obp.example.net:8443/v1/devices
        ```

    - De diagnostiek van de Home Assistant-integratie redigeert het token en de pins.
    - Lekt een token toch, maak dan een nieuw aan en verwijder het oude (zie [Tokenrotatie](beheer.md#tokenrotatie)).
