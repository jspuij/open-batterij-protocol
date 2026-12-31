# Het meetkastje (firmware)

Het meetkastje is een ESP32-S3 met eigen firmware. Het leest de meters in huis lokaal uit, legt per kwartier één [kwartierrecord](../protocol/records.md#kwartierrecord-q) met alle kanalen vast in flash, en levert alles betrouwbaar af bij het [knooppunt](../knooppunt/index.md). Deze pagina beschrijft de hardware, de bronnen en de werking. OBP is een **concept**; deze pagina beschrijft wat in de firmware gebouwd is.

## Hardware

| Onderdeel | Eis | Waarom |
|---|---|---|
| SoC | ESP32-S3 (QFN56) | wifi, ingebouwde USB en genoeg rekenkracht voor TLS |
| Flash | 16 MB | twee OTA-sloten plus bijna 12 MiB log-ring voor records en meetblokken |
| PSRAM | 8 MB, octal | accumulators en monstergeschiedenis van alle kanalen, werkbuffers voor records, TLS-buffers en de deflate-compressor |
| Voeding en console | ingebouwde USB (Serial/JTAG) | flashen en de [seriële console](console.md) via dezelfde kabel |
| P1 (optioneel) | één vrije GPIO als UART-ontvangst | de P1-poort van de slimme meter; zie [P1](#p1-slimme-meter) |

De firmware gebruikt **puur ESP-IDF** (v6.1.1), zonder Arduino of PlatformIO. Zie [Bouwen en flashen](bouwen.md).

Het apparaat heeft een vaste identiteit: `obp-` plus het wifi-MAC-adres in kleine hex, bijvoorbeeld `obp-0123456789ab`. Dat is de `device_id` in elk record en ook de DHCP-hostnaam.

## Bronnen

Een bron is iets waaruit het meetkastje leest. Welke bronnen actief zijn, volgt bij het opstarten uit de [instellingen](console.md#instellingen): een bron zonder instelling bestaat niet en komt niet in de apparaatbeschrijving. Bron- en kanaal-ids liggen vast in de firmware en blijven gelijk over epochs.

| Bron-id | Bron | Verbinding | Type in de `d` | Kanalen |
|---|---|---|---|---|
| 1 | slimme meter | P1-poort, UART | `dsmr5` of `dsmr4` | 1–4 |
| 2 | Growatt-hybride omvormer met accu | Modbus-TCP | `modbus:growatt-sph` | 10–15 |
| 3 | Enphase Envoy (micro-omvormers) | lokale HTTPS-API met token | `envoy-local` | 20 |

| Kanaal | Label | Betekenis | Soort | In het record |
|---|---|---|---|---|
| 1 | `net_afname` | energie, afname, meetpunt `net`, Wh | `teller` | grensmonsters |
| 2 | `net_teruglevering` | energie, teruglevering, meetpunt `net`, Wh | `teller` | grensmonsters |
| 3 | `net_vermogen_afname` | vermogen, afname, meetpunt `net`, W | `momentwaarde` | min/max |
| 4 | `net_vermogen_teruglevering` | vermogen, teruglevering, meetpunt `net`, W | `momentwaarde` | min/max |
| 10 | `accu_laden` | energie, laden, meetpunt `accu-dc`, stappen van 0,1 kWh (exponent 2), omslag bij 2³² | `teller` | grensmonsters |
| 11 | `accu_ontladen` | energie, ontladen, idem | `teller` | grensmonsters |
| 12 | `accu_soc` | SoC in %, meetpunt `accu-dc` | `momentwaarde` | min/max |
| 13 | `pv_dc` | energie, productie, meetpunt `pv-dc`, stappen van 0,1 kWh, omslag bij 2³² | `teller` | grensmonsters |
| 14 | `accu_vermogen_laden` | vermogen, laden, meetpunt `accu-dc`, stappen van 0,1 W (exponent −1) | `momentwaarde` | min/max |
| 15 | `accu_vermogen_ontladen` | vermogen, ontladen, idem | `momentwaarde` | min/max |
| 20 | `pv_ac` | energie, productie, meetpunt `pv-ac`, Wh; vertraging 1 200 s, verversing 900 s | `teller` | aflezingen |

De betekenis van de velden staat op [Kanalen en statussen](../protocol/kanalen.md). De twee tarieven van de slimme meter telt het meetkastje op: er is één netkanaal per richting.

Eén meetkastje kan alle drie de bronnen tegelijk lezen. Meerdere meetkastjes kunnen samen één aansluiting meten; hoe hun kanalen bij elkaar horen, staat in de [installatiebeschrijving](../protocol/installatie.md).

### P1 (slimme meter)

- **Aansluiting:** een vrije poort van de P1-uitgang (bijvoorbeeld op een actieve P1-splitter) op één GPIO, ingesteld met `p1_rx_pin`. De P1-poort zendt **geïnverteerd** (open collector); de firmware zet de inversie van de UART-ontvangst aan, dus er is geen transistor of inverter nodig. Instellingen: UART 1, 115200 baud, 8N1, alleen ontvangen.
- **Telegrammen:** DSMR 4 (elke 10 s) en DSMR 5 (elke seconde). Een telegram loopt van `/` tot en met `!` en moet een geldige CRC16 hebben; oudere DSMR-versies zonder CRC accepteert de firmware niet. Een telegram mag maximaal 3 072 bytes lang zijn. Telegrammen met een foute CRC of die te lang zijn, vallen weg en tellen mee in `status`.
- **Gelezen OBIS-codes:**

    | OBIS | Inhoud | Gebruik |
    |---|---|---|
    | `1-3:0.2.8` | DSMR-versie | type `dsmr5` (versie ≥ 50) of `dsmr4`; interval 1 s of 10 s |
    | `0-0:1.0.0` | tijdstempel (lokale tijd, `S` zomer of `W` winter) | tijd van de monsters, omgerekend naar UTC |
    | `0-0:96.1.1` | equipment identifier | `meter_id` van de bron in de `d` |
    | `1-0:1.8.1`, `1-0:1.8.2` | afname tarief 1 en 2 (kWh) | opgeteld naar kanaal 1, in Wh |
    | `1-0:2.8.1`, `1-0:2.8.2` | teruglevering tarief 1 en 2 | opgeteld naar kanaal 2, in Wh |
    | `1-0:1.7.0`, `1-0:2.7.0` | actueel vermogen afname en teruglevering (kW) | kanalen 3 en 4, in W |

- **Tijd:** de monsters krijgen de tijd uit het telegram, niet de ontvangsttijd. Een telegram zonder tijdstempel levert geen monsters. Zie [Kwartierklok](#kwartierklok-en-tijdbasis).
- **Wijziging:** meldt de meter een andere meter-id of DSMR-versie, dan schrijft de firmware een nieuwe apparaatbeschrijving.

### Growatt via Modbus-TCP

- **Verbinding:** Modbus-TCP naar `growatt_host`, poort `growatt_port` (standaard 502), unit-id `growatt_unit` (standaard 1). Een Growatt-omvormer accepteert meestal maar één Modbus-verbinding; gebruikt een ander systeem die al, zet er dan een Modbus-TCP-proxy tussen en laat het meetkastje met de proxy praten. Lees- en schrijftime-out: 3 s.
- **Uitlezen:** elke 10 s, op een veelvoud van 10 s van de klok, de registerblokken van de registerkaart. Het serienummer leest de firmware één keer per verbinding. Na een fout (geen antwoord, onverwacht antwoord) sluit ze de verbinding en maakt ze bij de volgende ronde een nieuwe; alleen na een Modbus-uitzondering blijft de verbinding open.
- **Vertraging:** `growatt_vertr` zegt hoeveel seconden de registers achterlopen op de werkelijkheid (standaard 60 s, maximaal 300 s). De waarde komt als `vertraging_s` in de kanaalbeschrijving en verbreedt het venster van de grensmonsters. Een grotere opgeslagen waarde begrenst de firmware op 300 s, met een waarschuwing in het log.
- **Fouten:** zonder verbinding krijgen alle kanalen van de bron een mislukte uitlezing met status `timeout`, bij een andere fout `fout`. Ontbreekt alleen de PV-teller, dan krijgt alleen kanaal 13 `fout`; een kanaal krijgt nooit een vaste waarde. Een SoC boven 100 % maakt de hele uitlezing ongeldig.

!!! warning "Registerkaart SPH"
    De firmware kent één registerkaart, `growatt-sph`, voor de SPH-reeks met opslag (Growatt Modbus RTU Protocol II). De registers zijn overgenomen uit het openbare protocol en **niet op echte hardware gecontroleerd**. Andere modellen (bijvoorbeeld MOD/MIN-XH of WIT) gebruiken andere registers en hebben dus een andere registerkaart nodig; controleer de kaart vóór gebruik.

    | Register(s) | Functie | Inhoud | Eenheid |
    |---|---|---|---|
    | 1009–1010 | input (4) | vermogen ontladen | 0,1 W |
    | 1011–1012 | input (4) | vermogen laden | 0,1 W |
    | 1014 | input (4) | SoC | 1 % |
    | 1054–1055 | input (4) | energie ontladen totaal | 0,1 kWh |
    | 1058–1059 | input (4) | energie laden totaal | 0,1 kWh |
    | 91–92 | input (4) | energie PV totaal | 0,1 kWh |
    | 23–27 | holding (3) | serienummer, 10 ASCII-tekens | |

    Waarden van 32 bits staan met het hoge woord eerst.

### Enphase Envoy

Elke minuut op seconde 10 leest de firmware `/production.json` en de micro-omvormers. De stand komt als aflezing in kanaal 20; alle polls van het kwartier komen in een meetblok. Zie [Enphase Envoy](envoy.md).

## Werking

```mermaid
flowchart LR
    P[P1-poort<br/>elke 1 of 10 s] --> A
    G[Growatt<br/>Modbus-TCP, elke 10 s] --> A
    E[Envoy<br/>elke minuut] --> A
    A[Accumulators<br/>per kanaal, PSRAM] -- kwartierklok --> Q[q-record<br/>alle kanalen]
    E -- kwartierklok --> B[Meetblok Envoy<br/>CBOR + deflate]
    D[d-record<br/>beschrijving] --> RR
    Q --> RR[(ring obp_rec<br/>3 MiB)]
    B --> RB[(ring obp_blk<br/>ca. 8,9 MiB)]
    RR -- POST /v1/records --> N[Knooppunt]
    RB -- PUT /v1/blocks/hash --> N
    N -- acks + tijd --> W[watermarks in NVS<br/>klokmeting]
```

Elke bron draait in een eigen taak en levert **monsters** `[tijd, waarde]` aan de accumulators van haar kanalen. Een aparte taak laat de kwartierklok lopen, schrijft de apparaatbeschrijving en legt per kwartier één `q`-record vast.

### Tijd

Meten begint pas als de klok geldig is: na een geslaagde SNTP-synchronisatie, niet op basis van het jaartal. De firmware vraagt de NTP-server die de router via DHCP meegeeft en daarnaast `pool.ntp.org`. SNTP stapt de klok alleen (geen geleidelijke bijstelling); elke stap komt in het volgende `q`-record (`sntp_stappen`, maximaal 8 per record).

### Kwartierklok en tijdbasis

De **tijdbasis** van de monsters is de klok van het meetkastje (SNTP). Op een meetkastje met een P1-bron is het de **meterklok**: de klok van het meetkastje plus de geschatte afwijking meter − apparaat. Zo knipt dat meetkastje de kwartieren op de klok van de slimme meter, en hebben al zijn kanalen (ook Growatt en Envoy) een afwijking van ongeveer 0 tegenover de meter. Het record heeft dan `tijdbron` `p1`; zonder P1-bron `ntp`.

- De accumulators delen monsters in op hun **tijdstempel**, niet op het moment van aankomst. Een monster dat niet later is dan het vorige van hetzelfde kanaal, valt weg.
- Op een meetkastje met P1-bron start de kwartierklok pas als het eerste telegram er is, of na 60 s zonder telegram. Growatt en Envoy leveren pas monsters als de kwartierklok loopt, zodat de tijdbasis niet onder lopende monsters verspringt.
- Op elke kwartiergrens (UTC, veelvoud van 900 s) wacht de klok 2 s op monsters die nog onderweg zijn en sluit dan alle kanalen van alle bronnen tegelijk.
- Daarna verzamelt elk kanaal met grensmonsters door tot het eerste monster na het venster binnen is. Het venster is de eindgrens ± (3 s + `vertraging_s`). Uiterlijk op de eindgrens plus het grootste venster plus 30 s legt de firmware het kwartier toch vast, en ook als de volgende grens eraan komt.
- Het eerste kwartier na het opstarten is niet volledig gemeten: de kanalen krijgen `deels`.
- Springt de klok meer dan een kwartier vooruit, dan verzint de firmware geen lege kwartieren: ze slaat ze over en legt er een tijdgat voor vast.

### Kanaalwaarden en status

Per kanaal en kwartier houdt de accumulator de laatste waarde (`eind`), het aantal geslaagde en mislukte uitlezingen, minimum en maximum (momentwaarden), de [grensmonsters](../protocol/records.md#kanaalwaarde) (tellers) of de aflezingen (Envoy) bij. Het record bevat standen, geen verschillen; de [rekenregels](../rekenregels/standen.md) maken uit de grensmonsters een stand-interval op elke kwartiergrens.

De status volgt de regel op [Kanalen en statussen](../protocol/kanalen.md#statussen):

| Status | Wanneer |
|---|---|
| `ok` | het hele kwartier gemeten, geen reset, grensmonsters compleet |
| `deels` | eerste kwartier na het opstarten; een momentwaarde met mislukte uitlezingen; geen monster na het venster van de grensmonsters, of monsters uit de geschiedenis gevallen; meer dan 32 aflezingen; het record is verkleind tot onder de ankers (zie hieronder) |
| `reset` | een teller zonder omslag liep terug (bijvoorbeeld de Envoy na een herstart) |
| `auth`, `timeout`, `fout` | geen geslaagde uitlezing; de status van de laatste mislukte uitlezing |
| `ontbreekt` | geen enkele uitlezing in het kwartier |

Per kanaal bewaart de firmware de laatste 80 monsters; dat dekt het venster plus de monsters ervoor en erna bij 10 s per monster en de grootste vertraging. Er gaan maximaal 32 grensmonsters en 32 aflezingen per kanaal in een record.

### Te grote kwartierrecords verkleinen

Een record mag maximaal 2 048 bytes zijn. Past het `q`-record niet, dan maakt de firmware het stap voor stap kleiner tot het past. Er komt altijd een `q`-record.

| Stap | Wat | Status |
|---|---|---|
| 1–6 | grensmonsters per kanaal begrenzen tot 24, 16, 12, 8, 6 en ten slotte 4. De **ankers** blijven altijd: het monster vóór het venster, het laatste ≤ de grens, het eerste ≥ de grens + vertraging en het monster na het venster. | blijft: minder monsters geven alleen een ruimer, nog steeds veilig stand-interval |
| 7 | alleen de monsters vóór en na het venster; aflezingen ingekort tot de eerste twee en de laatste twee | `deels` |
| 8 | geen grensmonsters en geen aflezingen meer | `deels` |

Het log meldt elke verkleining met het aantal stappen.

### Apparaatbeschrijving (`d`)

De [apparaatbeschrijving](../protocol/records.md#apparaatbeschrijving-d) noemt merk `obp`, model `esp32-s3`, de firmwareversie, de actieve bronnen (met serienummers en meter-id) en hun kanalen. De firmware schrijft een `d`:

- bij de start van een epoch (de `d` is dan het eerste record);
- na het opstarten, als de inhoud verschilt van de laatste `d` in de ring;
- als een bron iets nieuws meldt: een ander serienummer van de omvormer of de Envoy, een andere meter-id of DSMR-versie;
- minstens elke 24 uur.

Voor de eerste `d` wacht de firmware tot 120 s op serienummers en meter-id, zodat er niet meteen een tweede volgt. Een `d` gaat in op de volgende kwartiergrens; elk `q`-record noemt de hash van de `d` die voor dat kwartier geldt. Daardoor krijgt het eerste (onvolledige) kwartier van een nieuwe epoch geen `q`-record. Mislukt het vastleggen van een `d`, dan probeert de firmware het opnieuw na 1 s, en daarna steeds twee keer zo laat, tot hooguit 60 s.

Zou het wissen van de oudste sector van de ring een `d` meenemen die nog geldt en nog niet bevestigd is, dan schrijft de firmware eerst een kopie van die `d`. Zo krijgt het knooppunt de beschrijving van elk `q`-record.

### Klokmeting en klokonzekerheid

Elk `q`-record bevat in sleutel 26 (`klok`) een meting van de afwijking tegenover het knooppunt. Zie [Klok](../protocol/records.md#klok).

- **Apparaat − knooppunt:** uit de knooppunttijd in elk ack (sleutel 3) en uit [`GET /v1/tijd`](../protocol/transport.md#get-v1tijd), dat de firmware na een uplink-ronde opvraagt, hooguit eens per 5 minuten. Voor `/v1/tijd` loopt de rondreistijd vanaf de geopende verbinding tot de antwoordkop, dus zonder DNS, TCP en TLS. Per kwartier telt de meting met de kortste rondreistijd: afwijking = midden van verzoek en antwoord − knooppunttijd, onzekerheid = de halve rondreistijd (naar boven afgerond) plus 2 ms voor het afronden op hele milliseconden. Zonder nieuwe meting in een kwartier gaat de vorige opnieuw mee. Een SNTP-stap tijdens een verzoek maakt die meting onbruikbaar; na een stap vervallen de oudere metingen en vraagt de firmware meteen opnieuw de tijd.
- **Meter − apparaat (P1):** een telegram met tijdstempel *S* (het begin van de meterseconde) en ontvangsttijd *r* geeft een afwijking tussen *S* − *r* en *S* − *r* + 1 000 ms + latentie. De latentie is de verzendtijd van het telegram op 115200 baud plus de leesvertraging plus 20 ms marge. Alleen telegrammen die tijdens het lezen binnenkwamen (niet al in de buffer stonden) tellen mee. De doorsnede over een kwartier geeft de schatting; de onzekerheid is minstens 1 s plus de grootste latentie.
- **Meter − knooppunt:** op een meetkastje met P1-bron bevat het record een meting `meter`: de som van beide metingen. Omdat ze van verschillende momenten zijn, komt er 2 × 100 ppm × de tijd ertussen bij de onzekerheid. Zonder P1-bron bevat het record de meting `apparaat`.

Hoe de rekenregels deze metingen gebruiken, staat bij [Klok en stand-intervallen](../rekenregels/standen.md#tijd-over-meerdere-apparaten).

### Meetblokken

Alleen de Envoy maakt een [meetblok](../protocol/meetblokken.md#envoy-blok): alle polls van het kwartier als CBOR-kolommen met delta-codering, daarna raw deflate (de `tdefl` uit de ROM van de S3, met de compressor in PSRAM). De SHA-256 over de gecomprimeerde bytes is de naam van het blok en staat in sleutel 13 van het `q`-record. P1 en Growatt hebben geen meetblok.

De firmware slaat eerst het blok op en dan het record dat ernaar verwijst. Lukt het blok niet, dan komt het record er toch, zonder verwijzing; het log meldt waarom. Lukt het record niet terwijl het blok al in de ring staat, dan onthoudt de firmware dat blok als wees en uploadt ze het niet.

### Keten, epochs en gaten

Elk record verwijst met een hash naar het vorige. Bij het opstarten leest de firmware de ketentoestand (laatste seq en hash) uit de recordring zelf; de ring is de enige bron van waarheid. Gegevens in de ring laten de firmware nooit vastlopen en worden nooit gewist om een fout te omzeilen; onleesbare records staan als `LET OP` in `status`.

De `stream_epoch` is een willekeurig 32-bits getal (nooit 0) in NVS. De firmware kiest een **nieuwe epoch** als NVS er geen heeft (een nieuw apparaat, of na het wissen van de flash), als de ring minder bevat dan het knooppunt al heeft bevestigd, of als het nieuwste record in de ring niet te lezen is. Het eerste record van een nieuwe epoch krijgt seq 1 en, als die bekend is, de hash van het laatste record van de vorige epoch (sleutel 9). Zie [Keten, epochs en gaten](../protocol/keten.md#nieuwe-epoch).

[Gat-records](../protocol/keten.md#gat-records) schrijft de firmware in deze gevallen:

| Gat | Reden | Wanneer |
|---|---|---|
| `"tijd"` | `stroomuitval` | na het opstarten, voor de gemiste kwartieren, als de chip na een power-on of brownout startte |
| `"tijd"` | `herstart` | idem, na elke andere reset |
| `"tijd"` | `geen-tijd` | vóór een `q`-record, als er sinds het vorige vastgelegde kwartier kwartieren ontbreken (klok sprong vooruit, kwartier niet vastgelegd) |
| `"seq"` | `ring-vol` | de ring is vol en de oudste sector bevat nog onbevestigde records |

!!! warning "Verlies bij stroomuitval"
    Het lopende kwartier staat alleen in PSRAM. Valt de stroom uit, dan gaat dat kwartier verloren; het volgende opstarten legt er een tijdgat voor vast.

### Opslag: log-ringen en watermarks

Twee partities werken als alleen-toevoegende log-ring op rauwe flash:

| Partitie | Grootte | Inhoud |
|---|---|---|
| `obp_rec` | 3 MiB | `d`-, `q`- en gat-records |
| `obp_blk` | ca. 8,9 MiB | meetblokken (eventueel in delen over sectoren) |

- Elke entry heeft een schrijfteller die nooit terugloopt, en een CRC32 over kop en data. Een afgebroken schrijfactie maakt alleen de rest van die sector onbruikbaar.
- Per ring staat een **watermark** in NVS: de hoogste schrijfteller die het knooppunt heeft bevestigd.
- Is de ring vol, dan wist de firmware de oudste sector. Onbevestigde records die daarbij verdwijnen, krijgen een `"seq"`-gat-record; onbevestigde meetblokken meldt ze later bij het knooppunt via `POST /v1/blocks/lost`.

### Upload met acks

De uplink draait zodra er wifi en een geldige tijd is, en alleen als `node_url`, `node_token` en minstens `node_pin1` zijn ingesteld (zie [Console en instellingen](console.md)).

1. **Records:** de eerstvolgende maximaal 32 records na het watermark gaan als CBOR-array naar `POST /v1/records`. Het knooppunt antwoordt per record: opgeslagen, definitief geweigerd ("afgehandeld") of later. Het watermark schuift op tot het einde van het langste begin van de batch dat opgeslagen of afgehandeld is. Een record met een bijzonderheid komt in het log; `opgeslagen-ongeldig` geeft een alarm, want dat wijst op een fout in de firmware.
2. **Meetblokken:** pas als alle records bevestigd zijn, het eerstvolgende blok met `PUT /v1/blocks/{sha256}`. Een 404 wordt een paar keer opnieuw geprobeerd; na tien keer 404 voor hetzelfde blok geeft de firmware het op met een alarm. 413 en 422 zijn definitief. Een opgegeven blok meldt ze als verloren.
3. **Verloren blokken:** ook pas als alle records bevestigd zijn, de hashes van blokken die verloren zijn, maximaal 64 per verzoek. De lijst staat in het RAM en houdt er maximaal 256.
4. **Tijd:** hooguit eens per 5 minuten `GET /v1/tijd` voor de [klokmeting](#klokmeting-en-klokonzekerheid).

Mislukt een stap, dan wacht de uplink 5 s; elke volgende mislukking maakt die wachttijd twee keer zo lang, tot hooguit 60 s. Een nieuw record of een nieuwe wifi-verbinding zet de wachttijd terug op 5 s. Zie [Transport, acks en beveiliging](../protocol/transport.md).

Alle TLS-verbindingen gebruiken **SPKI-pinning**: de SHA-256 van de publieke sleutel van het servercertificaat. Voor het knooppunt moet de pin vooraf ingesteld zijn (geen TOFU). Voor de Envoy onthoudt de firmware de pin bij de eerste geslaagde poll.

## Componenten

De firmware bestaat uit `main/` (taken, configuratie, netwerk) en doelneutrale componenten in `firmware/components/`. De componenten bevatten geen HTTP, geen UART en geen klok, zodat ze ook op de host te testen zijn.

| Component | Taak |
|---|---|
| `obp_cbor` | deterministische CBOR (RFC 8949 §4.2.1): schrijver zonder malloc met gesorteerde maps, en een begrensde lezer |
| `obp_ring` | de alleen-toevoegende log-ring op een `esp_partition`, met schrijftellers, CRC, watermark en wat verloren gaat bij het wissen |
| `obp_record` | ketentoestand en vastleggen in de ringen (`obp_store`), gat-records, het Envoy-meetblok, deflate via de ROM, de keuze van de epoch bij het opstarten |
| `obp_v1` | records bouwen (`d`, `q`, gap), kanaalaccumulators met grensmonsters en aflezingen, de broninterface en de kwartierklok, klokmeting, vastleggen en verkleinen |
| `obp_bronnen` | de drie bronnen: beschrijving en kanalen, en het omzetten van uitlezingen naar monsters |
| `obp_p1` | DSMR-telegrammen: framing, CRC16 en het lezen van de OBIS-codes |
| `obp_modbus` | Modbus-TCP-frames en de Growatt-registerkaart |
| `obp_ack` | batches voor `POST /v1/records` coderen en het ack-antwoord toepassen op het watermark |
| `obp_envoy_parse` | Envoy-JSON en de JWT parsen (cJSON), en de accumulator voor het meetblok |
| `obp_tlspin` | SPKI-pinning als verify-callback voor esp-tls / `esp_http_client`, met TOFU-modus |

| Bestand in `main/` | Taak |
|---|---|
| `app_main.c` | opstarten: NVS, apparaat-ID, ringen openen, `stream_epoch`, taken starten |
| `net.c` | wifi (station) en SNTP |
| `v1.c` | kwartierklok, apparaatbeschrijving, kwartierrecords en klokmeting |
| `v1_p1.c`, `v1_growatt.c`, `v1_envoy.c` | de taken die de bronnen lezen |
| `uplink.c` | taak `uplink`: records, blokken, verloren blokken en tijd |
| `http.c` | één HTTP(S)-verzoek met pin-hook |
| `config.c` | instellingen (NVS-namespace `obp`) en toestand (`obp_state`) |
| `console.c` | de [seriële console](console.md) |

## Zie ook

- [Bouwen en flashen](bouwen.md)
- [Console en instellingen](console.md)
- [Enphase Envoy](envoy.md)
- [Records](../protocol/records.md)
- [Status en roadmap](../status.md)
