# Meetblokken

Een meetblok bevat alle ruwe samples van één bron in één kwartier, op het eigen interval van die bron. Het kwartierrecord bevat alleen de SHA-256 van het blok; het blok zelf wordt apart geüpload. Zo kan een leverancier later controleren dat de minuut- en kwartierwaarden kloppen met de ruwe data, zonder dat die standaard het huis verlaat.

## Doel en plaats in het protocol

- Per kwartier en per bron is er hooguit één meetblok.
- Het kwartierrecord verwijst ernaar in **sleutel 13** (`blokken`): een map van bron-id naar de SHA-256 van het gecomprimeerde blok, bijvoorbeeld `{3: h'…'}`. Het bron-id is dat uit de [apparaatbeschrijving](records.md#bron).
- Omdat de hash in het record staat en het record in de hashketen, ligt de inhoud van het blok vast zodra het record vastligt.
- Records gaan altijd vóór blokken: eerst moet het record op het knooppunt staan, dan pas accepteert het knooppunt het blok.
- Ruwe blokken gaan alleen naar een leverancier met uitdrukkelijke toestemming van de klant; zie [Privacy](../architectuur.md#privacy).

## Algemene opbouw

Een meetblok is een CBOR-map met uint-sleutels, volgens dezelfde [deterministische CBOR-regels](records.md#cbor-regels) als records. Daarna wordt het blok gecomprimeerd met **raw deflate** (RFC 1951, zonder zlib- of gzip-kop).

Gemeenschappelijke sleutels:

| Sleutel | Naam | Type | Betekenis |
|---|---|---|---|
| 0 | `versie` | uint | `0` |
| 1 | `formaat` | tekst | Formaat van het blok, bijvoorbeeld `"envoy"`. Elke soort bron heeft haar eigen formaat. |
| 2 | `period_start` | uint | Unix-seconden UTC, gelijk aan `period_start` van het record |
| 3 … | kolommen | per bron | Zie hieronder |

### Delta-codering

Kolommen met tijden of oplopende tellerstanden worden als **delta's met teken** gecodeerd:

\[
c_0 = x_0, \qquad c_i = x_i - x_{i-1} \quad (i \ge 1)
\]

Het eerste element is absoluut, elk volgend element is het verschil met het vorige element. De delta's zijn gehele getallen met teken (int64), omdat SNTP de klok kan terugzetten en een teller kan resetten. Terugrekenen:

\[
x_0 = c_0, \qquad x_i = x_{i-1} + c_i
\]

Een lege kolom is een lege array. Kleine delta's coderen in CBOR in 1–3 bytes, en de herhaling comprimeert goed met deflate.

## Envoy-blok

| Sleutel | Naam | Type | Codering | Bron |
|---|---|---|---|---|
| 0 | `versie` | uint | `0` | |
| 1 | `formaat` | tekst | `"envoy"` | |
| 2 | `period_start` | uint | absoluut, Unix-s | |
| 3 | `poll_ms` | array int | **delta** | Tijd van het meetkastje in zijn tijdbasis (op een apparaat met P1: de meterklok), genomen direct na het antwoord van elke geslaagde poll, Unix-ms |
| 4 | `wh_lifetime` | array int | **delta** | `whLifetime` uit `/production.json`, item `type=inverters` |
| 5 | `w_now` | array int | absoluut | `wNow` uit hetzelfde item, in W |
| 6 | `bron_tijd_s` | array int of `null` | **delta** | `readingTime` uit hetzelfde item (Unix-s, de eigen klok van de Envoy) |
| 7 | `omvormers` | array van array(3) | zie hieronder | `/api/v1/production/inverters` |

Kolommen 3, 4, 5 en 6 hebben één element per geslaagde poll, in dezelfde volgorde als de aflezingen (sleutel 11) van het Envoy-kanaal in het kwartierrecord.

**Kolom 6** is alleen een array als *elke* geslaagde poll in het kwartier een `readingTime` had. Ontbreekt die bij één poll, of was er geen enkele geslaagde poll, dan is kolom 6 `null`.

**Kolom 7** bevat per micro-omvormer die in het kwartier is gezien één array:

| Positie | Naam | Type | Codering |
|---|---|---|---|
| 0 | `serial` | tekst | serienummer van de micro-omvormer |
| 1 | `last_report_s` | array int | **delta**; `lastReportDate` in Unix-s |
| 2 | `last_report_w` | array int | absoluut; `lastReportWatts` in W |

!!! warning "Reeksen per omvormer lopen niet altijd gelijk op met de polls"
    De firmware voegt alleen een element aan een omvormerreeks toe als het verzoek naar `/api/v1/production/inverters` bij die poll is gelukt. Mislukt dat verzoek bij een poll (terwijl `/production.json` wel lukte), dan telt de poll wel mee in kolommen 3–6 maar niet in kolom 7. Een reeks in kolom 7 kan daarom korter zijn dan kolom 3, en element *i* van een omvormerreeks hoort dan niet bij poll *i*. Gebruik `last_report_s` als tijd voor die reeks, niet `poll_ms`.

Grenzen in de referentiefirmware: maximaal 32 polls per kwartier en 32 micro-omvormers. Het ongecomprimeerde blok mag maximaal 16 KB zijn.

Meldt de Envoy meer dan 32 micro-omvormers, dan neemt de firmware de eerste 32 uit het antwoord op en logt ze een waarschuwing. Het blok zelf heeft (nog) geen veld dat het afkappen aangeeft.

Lukt het niet om het blok te maken of op te slaan (geen geheugen, compressie of flash mislukt), dan komt het kwartierrecord er toch, zonder verwijzing naar dat blok in sleutel 13. Er is dan voor dat kwartier geen blok en ook geen verloren-melding: het record verwijst nergens naar.

## Hash

\[
\text{blokhash} = \operatorname{SHA\text{-}256}(\text{gecomprimeerde bytes})
\]

- De hash wordt genomen over de **gecomprimeerde** bytes, precies zoals ze worden opgeslagen en geüpload.
- Deflate is niet deterministisch tussen implementaties: dezelfde CBOR kan met een andere compressor (of een ander compressieniveau) andere bytes en dus een andere hash geven. Een controleur moet daarom altijd de ontvangen bytes hashen en die vergelijken met het record. Opnieuw comprimeren en vergelijken werkt niet.
- Na het decomprimeren moet de inhoud canonieke CBOR zijn volgens de regels hierboven.
- De referentiefirmware comprimeert met de `tdefl`-compressor uit de ROM van de ESP32-S3 (compressorstate in PSRAM). Het knooppunt decomprimeert met een standaard raw-inflate (`DeflateStream` in .NET).

## Uploaden en opslaan

| Stap | Wat |
|---|---|
| 1 | Het meetkastje legt het gecomprimeerde blok vast in de partitie `obp_blk`, vóór het record. Een blok mag over meerdere sectoren worden verdeeld. |
| 2 | Het record met de blokhash wordt vastgelegd in `obp_rec` en geüpload. |
| 3 | Het knooppunt registreert bij het opslaan van het record per bron een **blokverwijzing** (recordhash, apparaat, bron-id, blokhash). |
| 4 | Het meetkastje uploadt het blok met `PUT /v1/blocks/{sha256hex}`. Het knooppunt accepteert alleen blokken waarnaar een opgeslagen record van **hetzelfde apparaat** verwijst, controleert de SHA-256 en slaat het blok op als bestand op naam van de hash. |

Zie [Transport](transport.md#put-v1blockssha256hex) voor de statuscodes.

Het knooppunt bewaart elk blok één keer (op hash), ook als meerdere records ernaar verwijzen. Een record verandert nooit; of een blok aanwezig is, is toestand van het knooppunt.

!!! note "Geen inhoudscontrole bij ontvangst"
    Bij `PUT` controleert het knooppunt alleen de grootte (maximaal 1 MB) en de hash. Het decomprimeert het blok niet en controleert de CBOR-inhoud niet; dat is aan de controlebibliotheek (validatieregel V9: minuten en ruwe blokken tellen op tot het kwartier).

### Blokstatus

| Status | Voorwaarde |
|---|---|
| `aanwezig` | Het blok staat op het knooppunt. Gaat voor `verloren`: een blok dat toch nog binnenkomt, is aanwezig. |
| `onderweg` | Een record verwijst ernaar, maar het blok is er nog niet en is niet als verloren gemeld. |
| `verloren` | Het meetkastje heeft gemeld dat het blok is gewist voordat het was geüpload. |

De [lees-API](../knooppunt/lees-api.md) toont per kwartier en per bron de blokstatus, en `GET /v1/devices` telt per apparaat hoeveel blokken aanwezig, onderweg en verloren zijn.

## Verloren blokken

De blokkenring (`obp_blk`, ongeveer 8,9 MB) is kleiner in tijd dan de recordring. Bij ruimtegebrek gaan eerst de oudste blokken weg. Moet de ring een blok wissen dat nog niet is geüpload, dan:

1. onthoudt de firmware de hash in het RAM (maximaal 256; wat daarna nog verloren gaat, telt ze en logt ze als alarm, maar kan ze niet meer melden);
2. meldt ze die hashes met `POST /v1/blocks/lost` (een CBOR-array van bytestrings van elk 32 bytes, maximaal 64 per verzoek; de rest volgt in de volgende ronde), maar **pas als alle records bevestigd zijn**: het knooppunt kent een hash alleen uit een opgeslagen record;
3. registreert het knooppunt ze als `verloren`, maar alleen voor hashes waarnaar een record van dit apparaat verwijst.

Ook een blok dat de firmware opgeeft (na herhaald `404`, of bij `413` of `422`, zie [Transport](transport.md#put-v1blockssha256hex)) en een blok dat onleesbaar of onvolledig uit de ring komt, meldt ze als verloren. Een blok waarvan het record niet geschreven kon worden (een "wees"), uploadt ze niet en meldt ze niet: geen record verwijst ernaar.

De lijst staat alleen in het RAM. Na een herstart zijn nog niet gemelde hashes weg; die blokken blijven op het knooppunt `onderweg`.

Een verloren blok maakt het record niet ongeldig, maar de controle tegen ruwe data (V9) is dan niet mogelijk. Het ontwerp gaat ervan uit dat een leverancier dat meeweegt.

Het lopende kwartier staat in het RAM. Bij stroomuitval gaat het verloren en wordt er voor dat kwartier geen blok gemaakt; het eerste kwartier na de start heeft status `deels`.

## Voorbeeld

Een Envoy-blok met drie polls en twee micro-omvormers. Alle waarden zijn verzonnen.

=== "Diagnostische notatie (na inflate)"

    ```text
    {0: 0,
     1: "envoy",
     2: 1800014400,
     3: [1800014410120, 60000, 60000],
     4: [4812300, 27, 28],
     5: [1612, 1650, 1688],
     6: [1800014402, 60, 60],
     7: [["000000000001", [1800014360, 0, 300], [161, 161, 168]],
         ["000000000002", [1800014365, 0, 300], [158, 158, 166]]]}
    ```

=== "Gedecodeerde kolommen"

    | Poll | `poll_ms` | `wh_lifetime` | `w_now` | `bron_tijd_s` |
    |---|---|---|---|---|
    | 0 | 1800014410120 | 4812300 | 1612 | 1800014402 |
    | 1 | 1800014470120 | 4812327 | 1650 | 1800014462 |
    | 2 | 1800014530120 | 4812355 | 1688 | 1800014522 |

    Omvormer `000000000001`: `last_report_s` = 1800014360, 1800014360, 1800014660 (dezelfde rapportage twee keer gezien, daarna een nieuwe), `last_report_w` = 161, 161, 168.

=== "CBOR (hex, 130 bytes, ongecomprimeerd)"

    ```text
    a800000165656e766f79021a6b4a0a4003831b000001a31938318819ea6019ea
    6004831a00496e0c181b181c058319064c19067219069806831a6b4a0a42183c
    183c0782836c303030303030303030303031831a6b4a0a180019012c8318a118
    a118a8836c303030303030303030303032831a6b4a0a1d0019012c83189e189e
    18a6
    ```

=== "Raw deflate (95 bytes)"

    ```text
    5bc1c0c0989a9a57965fc92495edc5e5c0dc2c0d14592c6961d821f92a018858
    9aa5183cf37824a42564589b25d97c24d98a24d966b03583543b49d848d8b037
    35e718208021584682419251a759622110ae409136024bcb42a4e701e13200
    ```

    Blokhash (SHA-256 over deze 95 bytes):

    ```text
    19f24ad65743ff6b91b60065443010820e0abf7d9ac844b3855fb9a1c5b5df92
    ```

    Deze bytes zijn gemaakt met zlib (niveau 9, raw). Een andere compressor geeft voor dezelfde CBOR waarschijnlijk andere bytes en dus een andere hash; zie [Hash](#hash).

## Andere bronnen

!!! info "Gepland"
    Alleen de Envoy maakt nu een meetblok. Voor de P1-poort en de hybride omvormer is er nog geen blok: hun kwartierrecord heeft voor die bronnen geen verwijzing in sleutel 13. Gepland zijn blokken met:

    - **P1**: elk telegram (ongeveer elke seconde), met de ontvangsttijd op het meetkastje in ms en de tijd uit het telegram;
    - **hybride omvormer**: elke uitvraag van de registers, met ontvangsttijd.

    De indeling volgt hetzelfde patroon (kolommen van gehele getallen, delta-gecodeerd, raw deflate), elk met een eigen `formaat`; de precieze sleutels liggen nog niet vast. Een algemeen kolomformaat voor alle bronnen is uitgesteld.
