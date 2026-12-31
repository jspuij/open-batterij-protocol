# Het meetkastje (firmware)

Het meetkastje is een ESP32-S3 met eigen firmware. Het leest de meters in huis lokaal uit, legt per kwartier een record en een ruw meetblok vast in flash, en levert alles betrouwbaar af bij het [knooppunt](../knooppunt/index.md). Deze pagina beschrijft de hardware, de bronnen en de werking. De firmware hoort bij OBP v0.1 en is een **concept**.

## Hardware

| Onderdeel | Eis | Waarom |
|---|---|---|
| SoC | ESP32-S3 (QFN56) | wifi, ingebouwde USB en genoeg rekenkracht voor TLS |
| Flash | 16 MB | twee OTA-sloten plus bijna 12 MiB log-ring voor records en meetblokken |
| PSRAM | 8 MB, octal | de samples van een lopend kwartier, TLS-buffers en de deflate-compressor (~300 KB) |
| Voeding en console | ingebouwde USB (Serial/JTAG) | flashen en de [seriële console](console.md) via dezelfde kabel |

De firmware gebruikt **puur ESP-IDF** (v6.1.1), zonder Arduino of PlatformIO. Zie [Bouwen en flashen](bouwen.md).

Het apparaat heeft een vaste identiteit: `obp-` plus het wifi-MAC-adres in kleine hex, bijvoorbeeld `obp-0123456789ab`. Dezelfde naam is ook de DHCP-hostnaam.

## Bronnen

| Bron | Verbinding | Kanalen | Status |
|---|---|---|---|
| Enphase Envoy (micro-omvormers) | lokale HTTPS-API met token, elke minuut | `pv_ac` | **gebouwd**, zie [Enphase Envoy](envoy.md) |
| Hybride omvormer met batterij (Growatt) | Modbus-TCP via een proxy op de Home Assistant-host | `bat_charge_dc`, `bat_discharge_dc`, `soc`, `pv_dc`, hulpkanalen | gepland |
| Slimme meter (P1) | vrije poort op een actieve P1-splitter, geïnverteerde UART, DSMR | `p1_import`, `p1_export` | gepland |

!!! info "Gepland"
    De Growatt en de P1-poort volgen in mijlpaal 2: integratie van de Growatt-tellers met de trapeziumregel op echte tijdstempels, P1 via de splitter met de kwartiergrens op de P1-klok, minuutdata en meetblokken per bron. Tot die tijd haalt de [Home Assistant-integratie](../home-assistant/correctie.md) de P1- en batterijgegevens voorlopig uit Home Assistant.

Eén meetkastje per aansluiting (EAN) voegt alle bronnen samen. Zie [Kanalen en statussen](../protocol/kanalen.md) voor de betekenis van elk kanaal.

## Werking

```mermaid
flowchart LR
    E[Envoy<br/>/production.json<br/>/api/v1/production/inverters] -- elke minuut, seconde 10 --> A[Kwartier-<br/>accumulator<br/>PSRAM]
    A -- kwartiergrens --> B[Meetblok<br/>CBOR + deflate]
    A -- kwartiergrens --> R[Kwartierrecord<br/>CBOR]
    B --> RB[(ring obp_blk<br/>ca. 8,9 MiB)]
    R --> RR[(ring obp_rec<br/>3 MiB)]
    RR -- POST /v1/records<br/>batches van 32 --> N[Knooppunt]
    RB -- PUT /v1/blocks/hash --> N
    N -- acks --> W[watermarks<br/>in NVS]
```

### Tijd

Meten begint pas als de klok geldig is. Geldig betekent: na een geslaagde SNTP-synchronisatie, niet op basis van het jaartal. De firmware vraagt eerst de NTP-server die de router via DHCP meegeeft en daarnaast `pool.ntp.org`; geeft de router geen NTP-server mee, dan gebruikt ze alleen `pool.ntp.org`. (Tot en met firmware 0.1.3 had lwIP maar één serverplaats en werd `pool.ntp.org` stil genegeerd: zonder NTP-server van de router kreeg het meetkastje dan nooit een geldige tijd.) In elk record staat `tijdbron = "ntp"`.

!!! info "Gepland"
    Met de P1-bron wordt de klok van de slimme meter de tijdbron (`tijdbron = "p1"`) en ligt de kwartiergrens bij het eerste telegram met een tijd ≥ hh:mm:00.

### Polls en de kwartieraccumulator

- Elke minuut op seconde 10 doet de firmware één poll bij de Envoy: twee verzoeken, zie [Enphase Envoy](envoy.md).
- Een geslaagde poll komt in de **accumulator** van het lopende kwartier (in PSRAM): ontvangsttijd in ms, `whLifetime`, `wNow`, `readingTime` en per micro-omvormer het laatste rapport. Er passen 32 polls in een kwartier; normaal zijn het er 15.
- Een mislukte poll telt als fout. Een HTTP 401 markeert het kwartier als mogelijk `token-verlopen`.
- Daalt de lifetime-teller ten opzichte van de vorige poll (ook over een kwartiergrens heen), dan krijgt het kwartier de status `reset`.

Op de kwartiergrens (UTC, veelvoud van 900 s) legt de firmware het kwartier vast. De status van kanaal `pv_ac` volgt uit de accumulator:

| Status | Wanneer |
|---|---|
| `ok` | minstens één geslaagde poll, geen reset, volledig kwartier |
| `deels` | het eerste kwartier na het opstarten: meten begon midden in het kwartier |
| `reset` | de teller liep terug |
| `token-verlopen` | geen geslaagde poll en minstens één 401 |
| `fout` | geen geslaagde poll, wel mislukte pogingen |
| `geen-data` | niets geprobeerd (bijvoorbeeld Envoy niet ingesteld) |

De eindstand `end_wh` is de stand van de laatste geslaagde poll in het kwartier. Zonder geslaagde poll is het de laatst bekende stand; de status zegt dan dat er geen data is.

!!! warning "Verlies bij stroomuitval"
    Alleen het lopende kwartier staat in PSRAM. Valt de stroom uit, dan gaat dat kwartier verloren. Na het opstarten legt de firmware een **tijd-gat-record** vast voor de gemiste kwartieren, met reden `stroomuitval` (power-on of brownout) of `herstart` (alle andere resets).

Ook tijdens het draaien kan een kwartier ontbreken: de klok springt vooruit, of het kwartier kon niet worden vastgelegd. Vóór elk kwartierrecord controleert de firmware daarom of er sinds het vorige vastgelegde kwartier iets ontbreekt, en legt ze zo nodig eerst een tijd-gat-record vast met reden `geen-tijd`.

### Records en meetblokken

Per kwartier maakt de firmware, in deze volgorde:

1. het **meetblok**: alle polls van het kwartier als CBOR-kolommen met delta-codering, daarna raw deflate (de `tdefl` uit de ROM van de S3, met de compressor in PSRAM). De SHA-256 over de gecomprimeerde bytes is de naam van het blok;
2. het **kwartierrecord**: deterministische CBOR met onder andere `period_start`, de kanalen met eindstand, status en aantal samples, de hash van het meetblok, het serienummer van de Envoy (uit de token) en de koppeling aan het vorige record.

Lukt het meetblok niet (geen geheugen, opbouw, compressie of flash mislukt), dan komt het kwartierrecord er toch, met een lege `blokken`-map; het log meldt waarom. Lukt het record zelf niet terwijl het blok al in de ring staat, dan onthoudt de firmware dat blok als wees en uploadt ze het niet (het knooppunt zou `404` geven); het volgende kwartier krijgt een tijdgat.

Een seq bestaat pas als het record volledig in de ring staat. Zie [Kwartierrecords](../protocol/records.md), [Meetblokken](../protocol/meetblokken.md) en [Keten, epochs en gaten](../protocol/keten.md) voor het formaat.

### Keten en stream_epoch

Elk record verwijst met een hash naar het vorige. Bij het opstarten leest de firmware de ketentoestand (laatste seq en hash) uit de recordring zelf; de ring is de enige bron van waarheid. Seq en epoch komen uit de kop van de ring-entry en de hash uit de ruwe bytes, dus een record dat deze firmware niet kan parsen houdt de start niet tegen. Gegevens in de ring laten de firmware nooit vastlopen en worden nooit gewist om een fout te omzeilen; onleesbare records staan als `LET OP` in `status`.

De `stream_epoch` is een willekeurig 32-bits getal in NVS. De firmware kiest een nieuwe als NVS er geen heeft, als de ring minder bevat dan het knooppunt al heeft bevestigd (de toestand is dan verloren), of als het nieuwste record in de ring helemaal niet te lezen is. Het eerste record van een nieuwe epoch krijgt seq 1 en, als dat bekend is, de hash van het laatste record van de vorige epoch (sleutel 9). Zo loopt de keten nooit vast op een seq die het knooppunt al met andere inhoud kent.

### Opslag: log-ringen en watermarks

Twee partities werken als alleen-toevoegende log-ring op rauwe flash:

| Partitie | Grootte | Inhoud |
|---|---|---|
| `obp_rec` | 3 MiB | kwartierrecords en gat-records |
| `obp_blk` | ca. 8,9 MiB | meetblokken (eventueel in delen over sectoren) |

- Elke entry heeft een schrijfteller die nooit terugloopt, en een CRC32 over kop en data. Een afgebroken schrijfactie maakt alleen de rest van die sector onbruikbaar.
- Per ring staat een **watermark** in NVS: de hoogste schrijfteller die het knooppunt heeft bevestigd.
- Is de ring vol, dan wist de firmware de oudste sector. Staan daar nog onbevestigde records in, dan legt ze eerst een **seq-gat-record** vast met het bereik en reden `ring-vol`. Onbevestigde meetblokken die verdwijnen, meldt ze later bij het knooppunt via `POST /v1/blocks/lost`.

### Upload met acks

De uplink draait zodra er wifi en een geldige tijd is, en alleen als `node_url`, `node_token` en minstens `node_pin1` zijn ingesteld (zie [Console en instellingen](console.md)).

1. **Records:** de eerstvolgende maximaal 32 records na het watermark gaan als CBOR-array naar `POST /v1/records`. Het knooppunt antwoordt per record: opgeslagen, definitief geweigerd ("afgehandeld") of later. Het watermark schuift op tot het einde van het langste begin van de batch dat opgeslagen of afgehandeld is. Een afgehandeld record geeft een alarm in het log.
2. **Meetblokken:** pas als alle records bevestigd zijn, het eerstvolgende blok met `PUT /v1/blocks/{sha256}`. Het record staat dan zeker op het knooppunt. Een 404 wordt toch nog een paar keer opnieuw geprobeerd; na tien keer 404 voor hetzelfde blok geeft de firmware het op met een alarm. 413 en 422 zijn definitief. Een opgegeven blok meldt ze als verloren.
3. **Verloren blokken:** ook pas als alle records bevestigd zijn, de lijst met hashes van blokken die verloren zijn (door de ring gewist, opgegeven of onleesbaar), maximaal 64 per verzoek. De lijst staat in het RAM en houdt er maximaal 256; wat daarboven verloren gaat, telt de firmware als alarm.

Mislukt een stap, dan wacht de uplink 5 s; elke volgende mislukking maakt die wachttijd twee keer zo lang, tot hooguit 60 s. Een nieuw record of een nieuwe wifi-verbinding zet de wachttijd terug op 5 s. Zie [Transport, acks en beveiliging](../protocol/transport.md).

Alle TLS-verbindingen gebruiken **SPKI-pinning**: de SHA-256 van de publieke sleutel van het servercertificaat. Voor het knooppunt moet de pin vooraf ingesteld zijn (geen TOFU). Voor de Envoy onthoudt de firmware de pin bij de eerste geslaagde poll.

## Componenten

De firmware bestaat uit `main/` (taken, configuratie, netwerk) en zes doelneutrale componenten in `firmware/components/`. De componenten bevatten geen HTTP en geen klok, zodat ze ook op de host te testen zijn.

| Component | Taak |
|---|---|
| `obp_cbor` | deterministische CBOR (RFC 8949 §4.2.1): schrijver zonder malloc met gesorteerde maps, en een begrensde lezer voor ack-antwoorden |
| `obp_ring` | de alleen-toevoegende log-ring op een `esp_partition`, met schrijftellers, CRC, watermark en `victims` (wat verloren gaat bij het wissen) |
| `obp_record` | records (kwartier, seq-gat, tijd-gat) en het Envoy-meetblok bouwen; `obp_store` legt kwartieren vast in de ringen; deflate via de ROM |
| `obp_ack` | batches voor `POST /v1/records` coderen en het ack-antwoord toepassen op het watermark; uitkomst van `PUT /v1/blocks` |
| `obp_envoy_parse` | Envoy-JSON en de JWT parsen (cJSON) en de kwartieraccumulator met statusbepaling |
| `obp_tlspin` | SPKI-pinning als verify-callback voor esp-tls / `esp_http_client`, met TOFU-modus |

| Bestand in `main/` | Taak |
|---|---|
| `app_main.c` | opstarten: NVS, apparaat-ID, ringen openen, `stream_epoch`, taken starten |
| `net.c` | wifi (station) en SNTP |
| `measure.c` | taak `meten`: Envoy pollen en kwartieren vastleggen |
| `uplink.c` | taak `uplink`: records, blokken en verloren blokken afleveren |
| `http.c` | één HTTP(S)-verzoek met pin-hook |
| `config.c` | instellingen (NVS-namespace `obp`) en toestand (`obp_state`: `epoch`, `wm_rec`, `wm_blk`) |
| `console.c` | de [seriële console](console.md) |

## Zie ook

- [Bouwen en flashen](bouwen.md)
- [Console en instellingen](console.md)
- [Enphase Envoy](envoy.md)
- [Status en roadmap](../status.md)
