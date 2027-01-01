# Transport, acks en beveiliging

Het meetkastje levert records en meetblokken af bij het knooppunt via een kleine HTTPS-API. Het knooppunt bevestigt per bereik van volgnummers, zodat het meetkastje precies weet welke plekken in zijn ring het mag vrijgeven. Deze pagina beschrijft de schrijvende endpoints, de ack-semantiek, het opnieuw proberen, TLS met SPKI-pinning en de tokens.

## Endpoints

Alle endpoints lopen via HTTPS (standaard poort 8443) en vereisen een bearer-token.

| Methode en pad | Rol | Doel |
|---|---|---|
| `POST /v1/records` | apparaat | Een batch records aanleveren |
| `PUT /v1/blocks/{sha256hex}` | apparaat | Eén meetblok aanleveren |
| `POST /v1/blocks/lost` | apparaat | Melden dat meetblokken verloren zijn gegaan |
| `GET /v1/devices` | lezer, beheer | Overzicht per apparaat en epoch |
| `GET /v1/devices/{id}/quarters` | lezer, beheer | Kwartieren en gaten lezen |
| `GET /v1/devices/{id}/records/{epoch}/{seq}` | lezer, beheer | De exacte bytes van één record (CBOR) |
| `GET /v1/beschrijvingen/{hash}` | lezer, beheer | Een apparaatbeschrijving (`d`) |
| `GET /v1/installaties…` | lezer, beheer | Installaties en gecombineerde kwartieren |
| `POST /v1/installaties…` | beheer | Installaties beheren |
| `GET /v1/tijd` | elk token | Tijd van het knooppunt, voor de klokmeting van apparaten |

De leesendpoints staan beschreven bij [Lees-API](../knooppunt/lees-api.md). Deze pagina gaat over de schrijvende kant.

## `POST /v1/records`

### Verzoek

```http
POST /v1/records HTTP/1.1
Host: obp.example.net:8443
Authorization: Bearer <apparaattoken>
Content-Type: application/cbor

<CBOR-array van bytestrings>
```

- De body is een CBOR-array; elk element is een **bytestring** met daarin de exacte bytes van één record.
- Maximaal **64 records** en **256 KB** per verzoek. Meer geeft `413`.
- De buitenste array wordt soepel gelezen (een indefinite-length array mag). Elk record zelf wordt streng gecontroleerd volgens de [recordregels](records.md#verwerking-door-het-knooppunt).
- Een element dat geen bytestring is, ongeldige CBOR of bytes na de array geven `400`.
- Records van verschillende epochs mogen in één batch.

Het knooppunt verwerkt de records in volgorde, elk in een eigen transactie. Een geweigerd record houdt de rest van de batch niet tegen.

### Antwoord

Bij een verwerkt verzoek antwoordt het knooppunt met `200` en een CBOR-map (`application/cbor`) met altijd vijf sleutels:

| Sleutel | Naam | Inhoud |
|---|---|---|
| 0 | `opgeslagen` | `[[epoch, van, tot], …]`: alle aaneengesloten bereiken van opgeslagen `seq`'s, **voor elke epoch die in het verzoek voorkwam** (niet alleen de records uit deze batch). `van` en `tot` zijn inclusief. Gesorteerd op epoch, dan op `van`. |
| 1 | `afgehandeld` | `[[epoch, seq, reden, index], …]`: **definitief** geweigerd. `epoch` en `seq` zijn `null` als het record niet te decoderen was. |
| 2 | `later` | `[[epoch, seq, reden, index], …]`: **tijdelijk** geweigerd; later opnieuw aanbieden. |
| 3 | `knooppunttijd` | `[tijd_ms]`: de klok van het knooppunt bij het antwoord, in Unix-milliseconden (uint). Voor de klokmeting van apparaten ([Records](records.md#klok)). |
| 4 | `bijzonderheden` | `[[epoch, seq, bijzonderheid, index], …]`: opgeslagen records (dus ook in sleutel 0) met een bijzonderheid, zie hieronder. Meestal leeg. |

Elke waarde in het ack is een array, ook die van sleutel 3. Een client slaat onbekende sleutels in het ack over: er kunnen later sleutels bijkomen, maar de betekenis van bestaande sleutels verandert niet.

| Bijzonderheid | Betekenis |
|---|---|
| `opgeslagen-onbekend` | Hogere recordversie of onbekende `soort`. De envelop en de keten zijn gecontroleerd; het record is bewaard en wordt verwerkt na een upgrade van het knooppunt. Het meetkastje mag het vrijgeven. |
| `opgeslagen-ongeldig` | Record waarvan de envelop klopt maar de inhoud niet (typefout op een bekende sleutel, ontbrekende verplichte sleutel, waarde buiten bereik). Bewaard en bevestigd; het kwartier is ongeldig (`schema`). Wijst op een fout in de firmware. |
| `beschrijving-onbekend` | `q` dat verwijst naar een `d` die het knooppunt (nog) niet heeft. Bewaard en bevestigd. |

`index` is de positie (vanaf 0) van het record in de batch. Een client moet afgehandelde en uitgestelde records via `index` koppelen, niet via (`epoch`, `seq`): bij een onleesbaar record zijn die onbekend.

De epoch van een record met de weigering `ander-apparaat` telt niet mee voor sleutel 0; het knooppunt toont geen bereiken van een ander apparaat.

### Weigeringen

| Reden | Soort | Wanneer |
|---|---|---|
| `niet-canoniek` | definitief | De bytes zijn geen deterministische CBOR (sortering, kortste codering, indefinite lengths, gemengde sleuteltypes, extra bytes). |
| `schema` | definitief | De envelop (sleutels 0–5) klopt niet, of het record bevat een niet-toegestaan CBOR-type (float, tag, boolean) of is te diep genest. Een fout in de rest van het record is geen weigering maar `opgeslagen-ongeldig`. |
| `ander-apparaat` | definitief | `device_id` in het record is niet het apparaat van het token. |
| `seq-conflict` | definitief | Er staat al een record met dezelfde (`device_id`, epoch, `seq`) maar met andere bytes. |
| `tijd-niet-oplopend` | definitief | `period_start` loopt niet strikt op ten opzichte van de buurkwartieren in dezelfde epoch. |
| `tijd-onmogelijk` | definitief | `period_start + 900 > nu + 24 h`: zo ver vooruit kan geen echt kwartier liggen (bijvoorbeeld na een kloksprong in het meetkastje). Definitief, zodat zo'n record het watermark niet eeuwig tegenhoudt. |
| `kwartier-niet-voorbij` | tijdelijk | `nu + 120 s < period_start + 900 ≤ nu + 24 h`: het kwartier is volgens de klok van het knooppunt nog niet voorbij (2 minuten tolerantie). |
| `keten-breuk` | definitief | `prev_hash` is niet de hash van de opgeslagen voorganger, of een opgeslagen opvolger verwijst naar een ander record. |
| `versie-gemengd` | definitief | De epoch bevat al records met een andere versie in sleutel 0. De versie wisselt alleen bij een nieuwe epoch. |

Definitief geweigerde records worden bewaard in een aparte, alleen toevoegende tabel (`rejected`), met reden, detail en hash. Een record dat precies zo al is opgeslagen, geldt als opgeslagen (idempotent) en verschijnt niet in sleutel 1.

### Voorbeeld

Het meetkastje stuurt vijf records: de `d` van epoch 21 (`seq` 1), een kapot record, een `q` met een typefout (`seq` 2), een `q` waarvan het kwartier volgens de klok van het knooppunt nog niet voorbij is (`seq` 3), en het eerste record van epoch 22 met een hogere recordversie. Dit is het echte antwoord uit de testvector [`ack/ack-v1.json`](testvectoren.md#ackack-v1json):

```text
{0: [[21, 1, 2], [22, 1, 1]],
 1: [[null, null, "niet-canoniek", 1]],
 2: [[21, 3, "kwartier-niet-voorbij", 3]],
 3: [1798797600000],
 4: [[21, 2, "opgeslagen-ongeldig", 2],
     [22, 1, "opgeslagen-onbekend", 4]]}
```

- `seq` 1 en 2 van epoch 21 zijn opgeslagen (bereik `[21, 1, 2]`); `seq` 2 heeft een bijzonderheid, maar telt als opgeslagen.
- Het kapotte record (index 1) is definitief afgehandeld; epoch en `seq` zijn onbekend.
- `seq` 3 moet later opnieuw.
- Het record van epoch 22 is opgeslagen als onbekend, en telt dus ook als opgeslagen.

### Verwerking door het meetkastje

Het meetkastje bepaalt per record in de batch een toestand:

| Toestand | Voorwaarde |
|---|---|
| afgehandeld | `index` staat in sleutel 1. Geldt als bevestigd; het meetkastje logt een alarm met de eerste reden. |
| uitgesteld | `index` staat in sleutel 2. |
| opgeslagen | Niet afgehandeld of uitgesteld, en (`epoch`, `seq`) valt in een bereik van sleutel 0. Een bijzonderheid in sleutel 4 verandert dat niet; de firmware logt haar. |
| open | Al het andere. |

Daarna schuift het **watermark** op tot de schrijfteller van het laatste record van het **langste begin van de batch** waarin elk record opgeslagen of afgehandeld is. Een uitgesteld of open record houdt het watermark dus tegen; alles daarna wordt bij de volgende poging opnieuw aangeboden. Dat is veilig, omdat het knooppunt een identiek record als opgeslagen beschouwt.

In het voorbeeld zijn index 0, 1 en 2 opgeslagen of afgehandeld; het watermark schuift op tot en met index 2. Index 3 is uitgesteld en houdt het watermark tegen, dus index 3 en 4 worden bij de volgende poging opnieuw aangeboden. Index 4 is al opgeslagen en telt dan als duplicaat.

```mermaid
sequenceDiagram
    participant E as Meetkastje
    participant N as Knooppunt
    E->>N: POST /v1/records [r(7,1), r(7,2), r(7,3)]
    N-->>E: {0: [[7,1,1]], 1: [], 2: [[7,2,"kwartier-niet-voorbij",1], [7,3,…,2]]}
    Note over E: watermark → r(7,1)
    Note over E: wachten (5 s … 60 s)
    E->>N: POST /v1/records [r(7,2), r(7,3)]
    N-->>E: {0: [[7,1,3]], 1: [], 2: []}
    Note over E: watermark → r(7,3)
```

## `PUT /v1/blocks/{sha256hex}`

```http
PUT /v1/blocks/19f24ad65743ff6b91b60065443010820e0abf7d9ac844b3855fb9a1c5b5df92 HTTP/1.1
Authorization: Bearer <apparaattoken>
Content-Type: application/octet-stream

<gecomprimeerde blokbytes>
```

- `{sha256hex}` is de SHA-256 van de body in 64 hex-tekens (de firmware gebruikt kleine letters).
- De body is het gecomprimeerde [meetblok](meetblokken.md), maximaal 1 MB.

| Status | Betekenis | Meetkastje (referentie) |
|---|---|---|
| `201` | Nieuw blok opgeslagen | Klaar |
| `200` | Blok was er al | Klaar |
| `400` | Pad is geen 64 hex-tekens | — |
| `404` | Geen opgeslagen record van dit apparaat verwijst naar deze hash | Opnieuw proberen met wachttijd; na 10 keer `404` voor hetzelfde blok opgeven met een alarm en als verloren melden |
| `413` | Blok groter dan 1 MB | Opgeven, alarm, als verloren melden |
| `422` | De SHA-256 van de body is niet gelijk aan de hash in het pad | Opgeven, alarm, als verloren melden |
| `401` / `403` | Zie [Tokens](#tokens-en-rollen) | Opnieuw proberen met wachttijd |

Het knooppunt controleert eerst de verwijzing en dan pas de hash.

Een blok wordt pas aangeboden als **alle records bevestigd** zijn (geen record meer na het recordwatermark). Het record dat naar het blok verwijst is dan zeker binnen, dus een `404` betekent echt dat geen opgeslagen record ernaar verwijst.

## `POST /v1/blocks/lost`

```http
POST /v1/blocks/lost HTTP/1.1
Authorization: Bearer <apparaattoken>
Content-Type: application/cbor

<CBOR-array van bytestrings van 32 bytes>
```

- Body: een CBOR-array met definite length, elk element een SHA-256 van 32 bytes; maximaal 64 KB.
- Het knooppunt registreert elke hash als `verloren`, maar alleen als een record van dit apparaat ernaar verwijst. Een hash die al gemeld is, wordt genegeerd.
- Een meetkastje meldt daarom pas als alle records bevestigd zijn. De referentiefirmware stuurt maximaal 64 hashes per verzoek en houdt de rest voor de volgende ronde.
- Antwoord: `204 No Content`. Een element dat geen 32 bytes is, of een ongeldige body, geeft `400`.

!!! note "Elke 2xx is geslaagd"
    Behandel elke `2xx` als geslaagd. Wie alleen `200` als succes telt, blijft na verloren blokken dezelfde melding opnieuw sturen, terwijl het knooppunt die al had verwerkt.

## `GET /v1/tijd`

```http
GET /v1/tijd HTTP/1.1
Authorization: Bearer <token>
Accept: application/cbor
```

Geeft de klok van het knooppunt in Unix-milliseconden: JSON `{"tijd_ms": 1798797600000}`, of de CBOR-map `{0: 1798797600000}` als de client `application/cbor` in `Accept` zet. Elk geldig token mag. Een apparaat meet zo zijn afwijking tegenover het knooppunt en houdt de meting met de kortste rondreistijd (onzekerheid = halve rondreistijd); zie [Records](records.md#klok). Elk ack van `POST /v1/records` bevat dezelfde tijd in sleutel 3.

## Opnieuw proberen en bufferen

Het meetkastje houdt alles bij in twee log-ringen in flash:

| Ring | Partitie | Inhoud | Capaciteit (ongeveer) |
|---|---|---|---|
| Records | `obp_rec`, 3 MB | Records, elk in één entry | 30 dagen |
| Blokken | `obp_blk`, ongeveer 8,9 MB | Gecomprimeerde meetblokken, zo nodig over meerdere sectoren | een tot twee weken |

Elke entry heeft een **schrijfteller** (u64) die nooit terugloopt, ook niet bij een nieuwe epoch. Per ring staat in NVS alleen het **watermark**: de hoogste schrijfteller tot waar alles bevestigd of afgehandeld is. Alles na het watermark wordt (opnieuw) verstuurd. De ring wist pas iets als hij vol is, en dan de oudste sector; onbevestigde records die daarbij verloren gaan, worden eerst verklaard met een `"seq"`-gat-record (zie [Keten](keten.md#seq-gaten-ring-vol)).

De uploadlus van de referentiefirmware:

1. **Records:** de eerstvolgende entries na het watermark, in schrijfvolgorde en ongeacht de epoch, in batches van maximaal 32. Een entry die niet te lezen is (bijvoorbeeld een record dat groter is dan deze firmware aankan) wordt met een alarm in het log overgeslagen; het watermark gaat er daarna overheen, en het knooppunt ziet op die `seq` een onverklaard gat.
2. **Blokken:** pas als er geen records meer na het watermark staan, het eerstvolgende blok na het blokwatermark, met `PUT`. Records gaan dus altijd voor blokken.
3. **Verloren blokken:** ook pas als alle records bevestigd zijn, de verzamelde hashes, maximaal 64 per verzoek, met `POST /v1/blocks/lost`.

| Situatie | Gedrag |
|---|---|
| Vooruitgang geboekt | Direct de volgende ronde. |
| Niets te doen | Wachten op een nieuw record of een nieuwe wifi-verbinding, maximaal 60 s. |
| Fout (netwerk, status ≠ `200` bij records, onleesbaar ack-antwoord, `404` of `5xx` bij blokken) | Wachten met oplopende wachttijd: 5 s, 10 s, 20 s, 40 s, 60 s, 60 s, … Teruggezet naar 5 s bij elk nieuw vastgelegd record en bij elke nieuwe wifi-verbinding. |
| Alleen uitgestelde records | Geen vooruitgang; wachten zoals bij "niets te doen". |

Verbindingen hebben een time-out van 15 s en geen keep-alive.

## TLS en SPKI-pinning

### Certificaat van het knooppunt

Het knooppunt maakt bij de eerste start een **self-signed ECDSA P-256-certificaat** (geldig 20 jaar, CN en SAN `obp-knooppunt`) en bewaart het in de datamap. Bij elke start logt het de SPKI-pin; de pin is ook op te vragen via de opdrachtregel. Zie [Configuratie](../knooppunt/configuratie.md).

Er is geen CA en geen hostnaamcontrole: het vertrouwen komt alleen uit de pin.

### Pinformaat

\[
\text{pin} = \operatorname{base64}\bigl(\operatorname{SHA\text{-}256}(\text{DER van SubjectPublicKeyInfo})\bigr)
\]

- Standaard base64 met opvulling (`=`), dus altijd 44 tekens. Hetzelfde formaat als `pin-sha256` uit HPKP (RFC 7469).
- Gehasht wordt over de DER-codering van de **SubjectPublicKeyInfo** van het servercertificaat (het blad), niet over het hele certificaat. Een nieuw certificaat met dezelfde sleutel houdt dus dezelfde pin.
- Plaatshouder in deze documentatie: `AAAA…=`.

Zelf berekenen uit een certificaat in PEM:

```sh
openssl x509 -in knooppunt.pem -pubkey -noout \
  | openssl pkey -pubin -outform der \
  | openssl dgst -sha256 -binary \
  | base64
```

De testvector `pin/` bevat een certificaat (DER) met de verwachte pin; zowel het knooppunt (.NET) als de firmware (mbedTLS) controleren daartegen.

### Controle in het meetkastje

| | Knooppunt | Envoy |
|---|---|---|
| Pins | Twee plaatsen (`node_pin1`, `node_pin2`), zodat een nieuwe sleutel kan worden ingevoerd voordat de oude vervalt | Eén pin (`envoy_pin`) |
| Zonder pin | Geen verbinding: de pin moet ingesteld zijn | **TOFU**: de eerste verbinding wordt geaccepteerd |
| Opslaan van de pin | Handmatig via de console | Pas na een HTTP `200` met een geldig `/production.json`-antwoord |
| Opnieuw pinnen | `set node_pin1 …` / `set node_pin2 …` | `envoy_repin` wist de pin; de volgende verbinding pint opnieuw |

De verify-callback kijkt alleen naar het bladcertificaat (diepte 0). Komt de SPKI-hash overeen met een pin, dan worden alle verificatievlaggen gewist: self-signed, een verkeerde hostnaam of IP en een verlopen certificaat zijn dan toegestaan. Komt hij niet overeen, dan faalt de handshake. Tussencertificaten tellen niet mee.

Zie [Console en instellingen](../firmware/console.md) voor het instellen.

!!! note "Home Assistant"
    De Home Assistant-integratie toont bij het instellen de pin van het knooppunt, zodat de gebruiker die kan vergelijken met de pin die het knooppunt logt.

## Tokens en rollen

Elk verzoek draagt een token in de kop `Authorization: Bearer <token>`.

- Een token is 32 willekeurige bytes, gecodeerd als base64url zonder opvulling (43 tekens).
- Het knooppunt bewaart alleen de **SHA-256** van het token, in SQLite in de datamap; opzoeken gebeurt op die hash. Het token zelf wordt één keer getoond bij het aanmaken.
- Tokens langer dan 128 tekens worden zonder opzoeken geweigerd.

| Rol | Naam bij het token | Mag | Aanmaken |
|---|---|---|---|
| `device` | Het `device_id` (bijvoorbeeld `obp-0123456789ab` of `esp32:0123456789ab`) | `POST /v1/records`, `PUT /v1/blocks/…`, `POST /v1/blocks/lost` | `obp-node token nieuw <device_id>` |
| `lezer` | Vrije naam (`homeassistant`) | `GET /v1/devices`, `GET /v1/devices/{id}/quarters`, `GET /v1/devices/{id}/records/…`, `GET /v1/beschrijvingen/{hash}`, `GET /v1/installaties…` | `obp-node token lezer <naam>` |
| `beheer` | `beheer` | Lezen, zoals `lezer`, en installaties beheren (`POST /v1/installaties…`) | `obp-node token nieuw beheer` |

| Situatie | Status |
|---|---|
| Geen token, onbekend token | `401` |
| Geldig token met een rol die het endpoint niet mag | `403` (zodat een lezer als Home Assistant geen onterechte herauthenticatie start) |
| Apparaattoken, maar record van een ander `device_id` | `200`, met het record in `afgehandeld` en reden `ander-apparaat` |

`GET /v1/tijd` mag met elk geldig token, van welke rol ook.

Het apparaat waaraan records en blokken worden toegeschreven, komt altijd uit het token, nooit uit het verzoek.

## Overzicht van HTTP-statuscodes

| Status | Endpoint | Betekenis |
|---|---|---|
| `200` | records | Verwerkt; zie de ack-map voor de uitkomst per record |
| `200` / `201` | blocks | Blok aanwezig / nieuw opgeslagen |
| `204` | blocks/lost | Verwerkt |
| `400` | alle schrijvende | Body of pad onleesbaar |
| `401` | alle | Geen of onbekend token |
| `403` | alle | Token met de verkeerde rol |
| `404` | blocks | Geen record van dit apparaat verwijst naar het blok |
| `413` | records, blocks, blocks/lost | Te groot (records: meer dan 64 of meer dan 256 KB; blok: meer dan 1 MB; lost: meer dan 64 KB) |
| `422` | blocks | Hash past niet bij de inhoud |

## Doorsturen naar een leverancier

!!! info "Gepland (M3)"
    - Het knooppunt stuurt records alleen via **push** door; een leverancier kan het knooppunt nooit van buitenaf benaderen.
    - Per bestemming is er een wachtrij met dezelfde ack-semantiek als hierboven.
    - Het record blijft letterlijk. Er komt een **lijst van enveloppen** bij: per hop het `node_id`, de ontvangsttijd en de hash, optioneel met een Ed25519-handtekening van het knooppunt.
    - **Tijdige verbintenis:** de recordhash (of een latere hash in dezelfde keten) moet uiterlijk `q_einde` + 105 minuten (`VERBINTENIS_TERMIJN` plus `VERTRAGING_MAX`) bij de bestemming zijn. Aflevering bij de bestemming is dan een tweede vorm van verbintenis naast de [tijdstempels](../tijdstempels/verbintenis.md), die al gebouwd zijn. Het volledige record en de blokken mogen later volgen.
    - **Stempels gaan mee:** bovenboom, de deelboom van de installatie, tokens en certificaten, ook van mislukte stempels, zodat de bestemming elk record zelf kan [bewijzen](../tijdstempels/bewijs.md). Records blijven byte voor byte gelijk; stempels zijn een aparte stroom. Een leverancier die aansluit, kan ook stempels van vóór de aansluiting accepteren.
    - Meetblokken gaan alleen mee als de bestemming dat wil en de klant toestemming heeft gegeven. Een bestemming kan een blok laten nasturen via een geauthenticeerd verzoek.
