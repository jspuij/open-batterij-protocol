# Console en instellingen

Het meetkastje heeft een seriële console over de ingebouwde USB-poort. Daarmee stel je wifi, het knooppunt en de bronnen (P1, Growatt, Envoy) in en bekijk je de toestand. Er is geen webinterface en geen instelling over het netwerk.

## Verbinden

Open de console met `idf.py -p <poort> monitor` of met `firmware/console.sh` (zie [Bouwen en flashen](bouwen.md#flashen-en-monitor)). De prompt is:

```text
obp>
```

De console onthoudt maar één regel geschiedenis, en alleen in RAM. Zo blijven geheimen die je plakt niet in een geschiedenisbestand staan.

## Commando's

| Commando | Wat het doet |
|---|---|
| `set <sleutel> <waarde>` | slaat een instelling op in NVS, na controle van de waarde |
| `show` | toont apparaat-ID, firmwareversie en alle instellingen; geheimen alleen als lengte en hash |
| `status` | toont keten, ringen, wifi, tijd, de bronnen en de uplink |
| `envoy_repin` | wist de opgeslagen Envoy-pin; de volgende geslaagde poll pint opnieuw (TOFU) |
| `dump_fw` | het nieuwste record en het nieuwste meetblok als hex, voor testvectoren |
| `inject_bad` | test: de volgende batch krijgt een kapot record mee; verwacht in het log "afgehandeld (goed)" |
| `reboot` | herstart het apparaat |
| `help` | lijst met commando's |

## Instellingen

Alle instellingen staan als tekst in NVS-namespace `obp`. Met `set` kun je alleen de onderstaande sleutels zetten. `set` weigert een waarde die langer is dan het maximum; zo past elke opgeslagen waarde in de buffer die de firmware ervoor heeft.

| Sleutel | Inhoud | Controle bij `set` | Max. tekens | Actief |
|---|---|---|---|---|
| `wifi_ssid` | naam van het wifi-netwerk | — | 32 | na `reboot` |
| `wifi_pass` | wifi-wachtwoord (WPA2); leeg laten voor een open netwerk | 8 tot 63 tekens, of precies 64 hex-tekens (PSK) | 64 | na `reboot` |
| `node_url` | basisadres van het knooppunt, bijvoorbeeld `https://obp.example.net:8443` | moet met `https://` beginnen | 127 | volgende uplink-ronde |
| `node_token` | apparaattoken van het knooppunt (`obp-token <apparaat-ID>`) | — | 128 | volgende uplink-ronde |
| `node_pin1` | SPKI-pin van het knooppunt (uitvoer van `obp-pin`) | 44 tekens base64, 32 bytes | 44 | volgende uplink-ronde |
| `node_pin2` | tweede pin, voor een certificaatwissel (optioneel) | idem | 44 | volgende uplink-ronde |
| `envoy_host` | adres of hostnaam van de Envoy in het lokale netwerk, zonder `https://` | wist ook `envoy_pin` | 63 | na `reboot` als er nog geen Envoy was; anders volgende poll |
| `envoy_token` | Enphase-token (JWT) voor de lokale API | moet een JWT met `exp` zijn en niet verlopen | 2000 | volgende poll |
| `p1_rx_pin` | GPIO-nummer van de P1-ontvangst; niet ingesteld = geen P1-bron | 0 tot en met 48 | 2 | na `reboot` |
| `growatt_host` | adres of hostnaam van de Modbus-TCP-server (omvormer of proxy); niet ingesteld = geen Growatt-bron | — | 63 | na `reboot` |
| `growatt_port` | TCP-poort; standaard 502 | 1 tot en met 65535 | 5 | na `reboot` |
| `growatt_unit` | Modbus-unit-id; standaard 1 | 1 tot en met 247 | 3 | na `reboot` |
| `growatt_vertr` | hoeveel seconden de registers achterlopen (`vertraging_s`); standaard 60 | 0 tot en met 300 | 4 | na `reboot` |

Welke bronnen er zijn, legt de firmware bij het opstarten vast: een bron zonder instelling bestaat niet en staat niet in de [apparaatbeschrijving](../protocol/records.md#apparaatbeschrijving-d). Een P1-, Growatt- of Envoy-bron die je voor het eerst instelt, is er dus pas na `reboot`. Zie [Bronnen](index.md#bronnen).

Kan de firmware een opgeslagen `wifi_pass` niet lezen (bijvoorbeeld een te lange waarde), dan maakt ze **geen** verbinding en logt ze een fout; ze valt nooit terug op een leeg wachtwoord. `show` toont zo'n waarde als `ONLEESBAAR`. Zet hem dan opnieuw met `set`.

Daarnaast schrijft de firmware zelf:

- `envoy_pin` (namespace `obp`): de SPKI-pin van de Envoy, opgeslagen na de eerste geslaagde poll. `show` toont hem; wissen gaat met `envoy_repin` of door `envoy_host` opnieuw te zetten.
- `epoch`, `wm_rec`, `wm_blk` (namespace `obp_state`): de `stream_epoch` en de watermarks van beide ringen. Die kun je niet via de console wijzigen.

Een voorbeeld van een eerste inrichting, met plaatshouders:

```text
obp> set wifi_ssid MijnNetwerk
obp> set wifi_pass ••••••••
obp> set node_url https://obp.example.net:8443
obp> set node_token ••••••••
obp> set node_pin1 AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
obp> set p1_rx_pin <gpio>
p1_rx_pin: opgeslagen (actief na 'reboot')
obp> set growatt_host modbus-proxy.local
growatt_host: opgeslagen (actief na 'reboot')
obp> set envoy_host envoy.local
obp> set envoy_token eyJ…
token geldig tot 1798761600 (365 dagen)
envoy_token: opgeslagen
obp> reboot
```

Vervang `<gpio>` door het GPIO-nummer waarop je de P1-uitgang hebt aangesloten. Het knooppunt maakt het apparaattoken en toont de pin; zie [Configuratie en tokens](../knooppunt/configuratie.md). Voor het knooppunt is de pin verplicht: zonder `node_pin1` maakt de firmware geen verbinding en meldt `status` "knooppunt niet ingesteld".

### Geheimen

`wifi_pass`, `node_token` en `envoy_token` gelden als geheim. `show` toont ze nooit, alleen de lengte en de eerste vier bytes van de SHA-256:

```text
obp> show
apparaat obp-0123456789ab, obp-fw 0.1.4, contract v1
  wifi_ssid    MijnNetwerk
  wifi_pass    geheim, 16 tekens, sha256 1a2b3c4d…
  node_url     https://obp.example.net:8443
  node_token   geheim, 43 tekens, sha256 5e6f7a8b…
  …
```

Zo kun je controleren of de juiste waarde is aangekomen zonder hem te tonen. Bereken op je computer hetzelfde en vergelijk:

```sh
printf %s "$TOKEN" | wc -c
printf %s "$TOKEN" | shasum -a 256 | cut -c1-8
```

!!! warning "Fysieke toegang"
    De geheimen staan als platte tekst in NVS. Wie het apparaat via USB uitleest, kan ze vinden. Dat valt buiten het dreigingsmodel: het meetkastje staat in de meterkast van de eigenaar, en wat via de ESP32 loopt kan sowieso vervalst zijn. Zie [Validatie en zekerheid](../rekenregels/validatie.md).

### Lange regels

Een Enphase-token is enkele honderden tekens lang. De console accepteert lange regels, maar de USB-seriële ontvangstbuffer van de ESP32-S3 loopt over als je zo'n regel in één keer plakt: boven ongeveer 250 tekens gaan dan tekens verloren. Stuur lange regels daarom **gedoseerd**: in blokjes van ongeveer 16 bytes, met een korte pauze (een paar milliseconden) ertussen. Veel terminalprogramma's hebben daarvoor een instelling als "character delay" of "paste delay". Met een script kan het zo:

```python
import serial, time
regel = "set envoy_token " + open("token.txt").read().strip() + "\r\n"
with serial.Serial("/dev/ttyACM0", 115200) as s:
    for i in range(0, len(regel), 16):
        s.write(regel[i:i + 16].encode())
        time.sleep(0.02)
```

!!! warning "Het openen van de poort herstart de chip"
    Bij de USB-seriële aansluiting van de ESP32-S3 herstart het openen van de poort de chip meestal. Wacht na het openen tot de prompt `obp>` verschijnt voordat je iets stuurt.

Controleer daarna lengte en hash met `show`, en vergelijk die met `shasum -a 256` van het bestand op je computer.

## Wat `status` laat zien

```text
obp> status
epoch 123456789, laatste seq 4711, laatste kwartier 1798761600
records: nieuwste teller 4730, watermark 4730
blokken: nieuwste teller 9120, watermark 9118, verloren te melden 0
wifi verbonden, tijd geldig (1798762512)
contract v1: kwartier 1798761600 vastgelegd (seq 4711, 11 kanalen)
  p1: dsmr5, 5400 telegrammen, 0 CRC-fouten, laatste 12345678 Wh afname
  growatt: ok: laden 4321, ontladen 4012 (0,1 kWh), SoC 55%
  envoy: envoy ok: 12345678 Wh, 1520 W, 10 omvormers
uplink: records: 1 opgeslagen, 0 afgehandeld, 0 later; watermark 4730
```

(Alle getallen zijn verzonnen.)

| Regel | Betekenis |
|---|---|
| `epoch`, `laatste seq`, `laatste kwartier` | de huidige `stream_epoch`, de seq van het laatste record en het begin (Unix-tijd) van het laatste kwartierrecord |
| `records` | schrijfteller van de nieuwste entry in de recordring en het bevestigde watermark; gelijk betekent: alles is afgeleverd |
| `blokken` | idem voor de blokring, plus het aantal verloren blokken dat nog gemeld moet worden (en, als de lijst vol was, hoeveel er niet meer gemeld kunnen worden). Verloren blokken worden pas gemeld als alle records bevestigd zijn. |
| `LET OP: …` | alleen bij problemen: het nieuwste record was bij het opstarten onleesbaar (er is een nieuwe epoch gekozen), of er staan records in de ring die deze firmware niet kan lezen. Er wordt niets gewist. |
| `wifi`, `tijd` | verbinding en of SNTP gelukt is; zonder geldige tijd wordt er niet gemeten |
| `contract v1: …` | de kwartierklok: `loopt: N bronnen` na de start (met `P1-apparaat` als er een P1-bron is), daarna het laatst vastgelegde kwartier of de fout |
| `p1` | aantal telegrammen, CRC-fouten en de laatste afname, of `wacht op het eerste telegram (GPIO n)`; `niet ingesteld` zonder `p1_rx_pin` |
| `growatt` | de laatste uitlezing (laden en ontladen in 0,1 kWh, SoC), of de fout (bijvoorbeeld `geen verbinding met …`, `uitlezen mislukt: …`) |
| `envoy` | resultaat van de laatste Envoy-poll, of de fout (bijvoorbeeld `envoy 401 (token verlopen)`, `envoy niet ingesteld`). `(afgekapt)` achter het aantal omvormers: de Envoy meldt er meer dan er in het meetblok passen (32). |
| `uplink` | resultaat van de laatste uplink-ronde, of de fout (bijvoorbeeld `POST /v1/records: -1` bij een netwerk- of pinfout) |

Een HTTP-status `-1` betekent dat er geen antwoord kwam: geen verbinding, time-out of een TLS-fout zoals een pin die niet past.

Het log (zichtbaar in de monitor) meldt daarnaast onder andere elke vastgelegde beschrijving (`beschrijving (d) vastgelegd`), elk kwartier, een verkleind record (`record verkleind (stap n)`), SNTP-stappen en records met een bijzonderheid in het ack.

## Zie ook

- [Het meetkastje](index.md)
- [Enphase Envoy](envoy.md)
- [Records](../protocol/records.md)
- [Configuratie en tokens](../knooppunt/configuratie.md)
