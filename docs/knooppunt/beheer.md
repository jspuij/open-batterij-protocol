# Beveiliging en beheer

Het knooppunt bewaart meetgegevens van een huishouden en de sleutels waarmee meetkastjes en Home Assistant het vertrouwen. Deze pagina beschrijft hoe je het afschermt, hoe je het in de gaten houdt en bijwerkt, en hoe je veelvoorkomende problemen oplost.

## Beveiliging

### Nooit aan internet

!!! danger "Zet het knooppunt niet open op internet"
    Maak geen port-forward naar poort 8443 en zet het knooppunt niet achter een publieke reverse proxy. Het knooppunt is gebouwd voor het eigen netwerk. Gegevens gaan alleen naar buiten doordat het knooppunt zelf een verbinding opzet (push); niemand van buiten hoeft het te bereiken. Met [tijdstempels](tijdstempels.md#wat-er-naar-buiten-gaat) aan zet het knooppunt elk kwartier uitgaande verbindingen op naar de tijdstempeldiensten; daar gaat alleen een hash heen.

!!! info "Gepland"
    Doorsturen naar een leverancier of andere bestemming gebeurt straks ook uitsluitend via push vanaf het knooppunt. Een bestemming die een meetblok wil laten nasturen, doet dat via een geauthenticeerd verzoek in die uitgaande verbinding, niet door het knooppunt te benaderen.

### Netwerk en firewall

Alleen meetkastjes en lezers (Home Assistant) hoeven poort 8443 te bereiken. Beperk de toegang tot het eigen netwerk, of nog beter tot de adressen van die apparaten. Een voorbeeld met nftables op het knooppunt (vervang de subnetten door die van je eigen netwerk):

```nft
table inet obp {
    chain input {
        type filter hook input priority 0; policy accept;
        tcp dport 8443 ip saddr 10.0.0.0/24 accept
        tcp dport 8443 ip6 saddr fd00::/8 accept
        tcp dport 8443 drop
    }
}
```

Draait het knooppunt in een container of VM, dan kan dezelfde regel ook in de firewall van de host of van de router. Beperk je ook uitgaand verkeer, laat dan de tijdstempeldiensten en hun CRL-distributiepunten door (zie [Tijdstempels beheren](tijdstempels.md#wat-er-naar-buiten-gaat)). Zet IoT-apparaten zoals het meetkastje bij voorkeur in een eigen VLAN dat alleen het knooppunt mag bereiken.

### TLS en de pin

- Het knooppunt spreekt alleen HTTPS (TLS via Kestrel) met een eigen ECDSA P-256-sleutel.
- Clients controleren de **SPKI-pin** (SHA-256 van de publieke sleutel), niet een CA of hostnaam. Het meetkastje en de Home Assistant-integratie controleren de pin vóórdat ze het token versturen; bij een verkeerde pin gaat er geen token over de lijn.
- Beide clients kennen twee pinplekken (`node_pin1` en `node_pin2` op het meetkastje; pin 1 en optioneel pin 2 in Home Assistant). Zo kun je de sleutel wisselen zonder onderbreking.
- Controleer bij het instellen altijd de pin tegen de uitvoer van `obp-pin` op het knooppunt zelf. Een pin die je alleen "uit de handshake" overneemt, beschermt niet tegen een aanvaller die op dat moment al tussen zit.

#### Certificaat wisselen

Het knooppunt maakt een nieuw certificaat zodra `knooppunt.pfx` ontbreekt. Gebruik dat om eerst een nieuwe sleutel klaar te zetten:

```sh
# 1. nieuwe sleutel maken in een tijdelijke map en de pin tonen
install -d -o obp -g obp -m 700 /var/lib/obp-nieuw
runuser -u obp -- /opt/obp-node/Obp.Node pin --Obp:DataDir=/var/lib/obp-nieuw
#    → BBBB…=

# 2. die pin als tweede pin instellen op elk meetkastje en in Home Assistant
#    (meetkastje: set node_pin2 BBBB…=)

# 3. wisselen
systemctl stop obp-node
mv /var/lib/obp/knooppunt.pfx /var/lib/obp/knooppunt.pfx.oud
mv /var/lib/obp-nieuw/knooppunt.pfx /var/lib/obp/
systemctl start obp-node
obp-pin            # moet nu BBBB…= tonen

# 4. later: nieuwe pin naar plek 1, plek 2 leegmaken; knooppunt.pfx.oud veilig vernietigen
```

Vervang het certificaat ook als de privésleutel mogelijk is uitgelekt, bijvoorbeeld via een onversleutelde back-up.

### Tokens

- Elk meetkastje heeft een eigen apparaattoken. Dat token kan alleen records en blokken van dát apparaat aanleveren en niets lezen.
- Geef elke lezer een eigen lezer-token (`homeassistant`, `grafana`, …). Een lezer kan niets aanleveren.
- Het knooppunt bewaart alleen de SHA-256 van tokens. Een gestolen database levert dus geen bruikbare tokens op.
- Zie [Tokens geheimhouden](configuratie.md#tokens-geheimhouden).

#### Tokenrotatie

Er kunnen meerdere tokens per naam tegelijk geldig zijn. Roteer daarom zo:

1. Maak een nieuw token: `obp-token obp-0123456789ab` (of `obp-token --lezer homeassistant`).
2. Stel het in op het meetkastje (`set node_token <nieuw token>`) of in Home Assistant (herauthenticatie of opnieuw configureren).
3. Controleer dat het werkt: `last_received_at` in `GET /v1/devices` loopt op, of Home Assistant haalt weer gegevens op.
4. Trek het oude token in. Er is nog geen opdracht voor; verwijder de rij uit `tokens`:

    ```sh
    # overzicht (toont geen tokens of hashes)
    runuser -u obp -- sqlite3 /var/lib/obp/obp.db \
      "SELECT device_id, role, created_at, datetime(created_at/1000, 'unixepoch') FROM tokens ORDER BY device_id, created_at;"
    ```

    Verwijder op naam en aanmaaktijd (ms), met een grens tussen het oude en het nieuwe token:

    ```sh
    runuser -u obp -- sqlite3 /var/lib/obp/obp.db \
      "DELETE FROM tokens WHERE device_id = 'obp-0123456789ab' AND created_at < 1798800000000;"
    ```

    Het knooppunt zoekt elk token bij elk verzoek opnieuw op; een herstart is niet nodig.

!!! info "Gepland"
    Opdrachten om tokens te tonen en in te trekken (bijvoorbeeld `token lijst` en `token intrekken`) bestaan nog niet.

### Afscherming van de dienst

De meegeleverde systemd-unit draait het knooppunt als de onbevoegde gebruiker `obp`, met `NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome`, `PrivateTmp`, alleen schrijfrechten op `/var/lib/obp` en `UMask=0077`. Draai het knooppunt in een eigen container of VM, los van andere diensten. Zie [Installatie](installatie.md#de-unit-obp-nodeservice).

## Monitoring

### Statusoverzicht

`GET /v1/devices` is het statusoverzicht. Let op:

| Signaal | Normaal | Actie bij afwijking |
|---|---|---|
| `last_received_at` | Hooguit enkele minuten na elk kwartier | Meetkastje offline, wifi weg, verkeerd token of pin. Zie [problemen oplossen](#problemen-oplossen). |
| `chain` | `ok` | `onverklaard-gat`: kort normaal tijdens inhalen; blijvend betekent verloren records. `geweigerd`: een ontbrekend record is definitief geweigerd; de seq en reden staan in `epochs[].rejected_seqs`. `breuk`: onderzoeken, dit hoort nooit voor te komen. |
| `epochs[].chain_broken` | 0 | Zie hierboven. |
| `rejected` | 0, of stabiel | Stijgt het, bekijk dan de reden in de tabel `rejected`. |
| `blocks.onderweg` | Klein, daalt na inhalen | Blijft het groeien, dan lukt het uploaden van meetblokken niet. |
| `blocks.verloren` | 0, of stabiel | Het meetkastje heeft blokken moeten weggooien (ring vol). |
| `gap_records` | Stabiel | Elke stijging is een stroomuitval, herstart of volle ring. |

Een eenvoudige controle met `curl` en `jq`, bijvoorbeeld als cronjob of in een monitoringsysteem:

```sh
#!/bin/sh
# Waarschuwt als een apparaat langer dan 30 minuten niets stuurde of de keten niet ok is.
PIN='sha256//AAAA…='
TOKEN="$(cat /etc/obp-monitor.token)"   # lezer-token, bestand 0600
curl -sfk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" \
     https://obp.example.net:8443/v1/devices |
jq -r --argjson nu "$(date +%s)" '
  .devices[]
  | select(.last_received_at / 1000 < $nu - 1800 or .chain != "ok")
  | "\(.device_id): chain=\(.chain), laatst ontvangen \((($nu - .last_received_at / 1000) / 60) | floor) min geleden"'
```

De [Home Assistant-integratie](../home-assistant/entiteiten.md) maakt van deze velden ook entiteiten, zodat je er automatiseringen op kunt bouwen.

### Tijdstempels

`GET /v1/stempels/status` (of `obp-stempels status`) laat zien of tijdstempels aan staan en of elke dienst tokens levert. Let op `fout` (geen bruikbare primaire dienst, of een klokafwijking), een oplopende `foutreeks` van een primaire dienst, `klok_afwijking_ms` boven 2 s en `gedeeltelijk` of `mislukt` in `dagen`. Zie [Status](tijdstempels.md#status). Een controle in dezelfde stijl:

```sh
curl -sfk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" \
     https://obp.example.net:8443/v1/stempels/status |
jq -r 'if .aan | not then "tijdstempels uit: \(.melding)"
       elif .fout then "tijdstempels: \(.fout)"
       else (.diensten[] | select(.rol == "primair" and .foutreeks > 2) | "\(.naam): \(.foutreeks) stempels zonder token")
       end'
```

`obp-stempels controleer` haalt alle opgeslagen stempels en tokens opnieuw door de controle; draai het af en toe, bijvoorbeeld na een herstel.

### Weigeringen bekijken

```sh
runuser -u obp -- sqlite3 -header -column /var/lib/obp/obp.db "
  SELECT device_id, epoch, seq, reason, detail,
         datetime(received_at/1000, 'unixepoch') AS ontvangen
  FROM rejected ORDER BY id DESC LIMIT 20;"
```

### Installaties bekijken

Heb je [installaties](configuratie.md#installaties) ingericht, dan zegt `GET /v1/installaties/{id}/kwartieren` per kwartier of het geldig is en waarom niet. Een snelle telling van de laatste dag:

```sh
VAN=$(( $(date +%s) - 86400 )); TOT=$(date +%s)
curl -sfk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" \
     "https://obp.example.net:8443/v1/installaties/thuis/kwartieren?van=$VAN&tot=$TOT" |
jq -r '.totaal, ([.kwartieren[] | select(.geldig | not) | .reden] | group_by(.) | map({(.[0]): length}) | add)'
```

| Reden | Betekenis | Actie |
|---|---|---|
| `ontbreekt` | Een kritiek apparaat leverde (nog) niets voor dit kwartier. Voorlopig: het knooppunt wacht nog (`wacht_op`). Definitief: te laat. | Kijk naar `last_received_at` van dat apparaat in `/v1/devices`. |
| `config` | Beschrijving, registratie en apparaatbeschrijving passen niet bij elkaar (zie `details`). | Nieuwe versie van de beschrijving of registratie met een latere `geldig_vanaf`. |
| `klok` | De klokonzekerheid van een apparaat is groter dan `klok_max` (2 s), of er is geen klokmeting. | NTP op het meetapparaat controleren. |
| `conflict` | Een apparaat heeft voor dit kwartier records in twee epochs. | Meestal een herstart met een verkeerd teruggezette ring; onderzoeken. |
| `wissel` | Eerste kwartier na een kritieke wijziging van beschrijving of registratie. | Geen; verwacht. |
| `onverbonden` | Het record is binnen, maar was niet op tijd door elke primaire tijdstempeldienst gestempeld. | `GET /v1/stempels/status` en de stempels rond dat kwartier bekijken; zie [Tijdige verbintenis](../tijdstempels/verbintenis.md#bij-uitval). |

Een definitief kwartier verandert nooit meer. Een verkeerde beschrijving herstel je alleen voor de toekomst.

!!! info "Gepland"
    Een apart health-endpoint, metrics (bijvoorbeeld Prometheus) en een webpagina met de status zijn er nog niet.

## Updates en migraties

1. **Back-up maken** van de datamap (zie [Back-up](opslag.md#back-up)).
2. **Nieuwe versie bouwen** (`dotnet publish`, zie [Installatie](installatie.md#bouwen)).
3. **Uitrollen:**

    ```sh
    systemctl stop obp-node
    tar xzf obp-node.tgz -C /opt/obp-node
    systemctl start obp-node
    journalctl -u obp-node -n 20
    ```

4. **Controleren** dat `obp-pin` dezelfde pin toont en dat `GET /v1/devices` werkt.

Schemaversie 3 (installaties) voegt alleen tabellen toe; bestaande records, tokens en de lees-API blijven precies gelijk. Een knooppunt van vóór versie 3 kan zo'n database nog gewoon gebruiken, maar ziet de installaties niet.

Schemaversie 4 (tijdstempels) voegt ook alleen tabellen en triggers toe. Na deze upgrade staan tijdstempels uit tot je kiest met `obp-stempels` (kopieer dat script mee naar `/usr/local/sbin/`). **Terug kan alleen met de back-up van vóór de upgrade**: het knooppunt opent geen database met een hogere schemaversie dan het kent, en een oudere versie kent de stempeltabellen niet. Zie [Tijdstempels beheren](tijdstempels.md#upgrade-en-terug).

Schemamigraties draaien automatisch zodra het knooppunt de database na de start voor het eerst opent (bij het eerste verzoek), in één transactie; zie [Migraties](opslag.md#migraties). Mislukt een migratie, dan wordt niets gewijzigd en geven verzoeken een serverfout (500) met de oorzaak in de log. Het huidige schema zie je met:

```sh
runuser -u obp -- sqlite3 /var/lib/obp/obp.db "PRAGMA user_version;"
```

Tijdens de update kunnen meetkastjes niet aanleveren. Dat is geen probleem: ze bewaren records in hun ring en halen de achterstand in met oplopende wachttijden. Een update van een paar minuten kost geen gegevens.

Bij Docker: nieuwe image bouwen, container stoppen en verwijderen, opnieuw starten met hetzelfde volume.

## Logs

```sh
journalctl -u obp-node -f            # volgen
journalctl -u obp-node --since today
```

| Wat | In de log |
|---|---|
| Start | `OBP-knooppunt: HTTPS op poort 8443` en de SPKI-pin. De pin is een vingerafdruk van de publieke sleutel en geen geheim. |
| HTTP-verzoeken | Niet gelogd (`Microsoft.AspNetCore` staat op `Warning`). |
| Fouten | Uitzonderingen en waarschuwingen van ASP.NET Core en SQLite. |
| Tijdstempels | Regels die beginnen met `Stempels:` (elke gebouwde stempel, pogingen, afwijkende tokens, niet gebruikte diensten, klokcontroles) of met `Tijdstempels staan uit` (nog geen keuze, uitgezet of een configuratiefout). Geen meetgegevens. |
| Tokens | Nooit. Ook `Authorization`-headers worden niet gelogd. |

Wil je tijdelijk meer zien, zet dan in `/opt/obp-node/appsettings.json` het niveau van `Microsoft.AspNetCore` op `Information` en herstart. Zet het daarna terug (een update overschrijft het bestand ook). Voeg geen eigen logging van headers toe.

## Problemen oplossen

### Het meetkastje levert niets aan

| Symptoom | Oorzaak | Oplossing |
|---|---|---|
| Console: "knooppunt niet ingesteld" | `node_url`, `node_token` of `node_pin1` ontbreekt. | Instellen, zie [Console en instellingen](../firmware/console.md). |
| TLS-fout / pin past niet | Verkeerde pin, ander certificaat, of een ander apparaat op dat adres. | Pin vergelijken met `obp-pin`. Na verlies van `knooppunt.pfx` de nieuwe pin instellen. |
| HTTP 401 | Token onbekend (tikfout, ingetrokken, of database teruggezet). | Nieuw apparaattoken maken en instellen. |
| HTTP 403 | Een lezer- of beheertoken op het meetkastje gezet. | Apparaattoken maken met `obp-token <device_id>`. |
| Alles geweigerd met `ander-apparaat` | Token aangemaakt voor een ander apparaat-id. | Token maken voor het id dat het meetkastje zelf meldt. |
| Steeds `kwartier-niet-voorbij` | Klok van het knooppunt loopt achter (meer dan 2 minuten). | Tijdsynchronisatie van de host/container controleren (`timedatectl`). |
| `tijd-niet-oplopend` | Klok van het meetkastje sprong terug binnen een epoch. | Tijdbron van het meetkastje controleren. |
| `seq-conflict` | Het meetkastje stuurt andere bytes voor een bestaande `epoch`+`seq`, bijvoorbeeld na toestandsverlies zonder nieuwe epoch. | Onderzoeken; hoort niet voor te komen. De firmware hoort na toestandsverlies een nieuwe epoch te kiezen. |
| Blokupload 404 | Het record dat naar het blok verwijst, is (nog) niet opgeslagen, of verdween door een teruggezette back-up. | Records gaan voor blokken; wacht tot de records binnen zijn. |

### Home Assistant of een script kan niet lezen

| Symptoom | Oorzaak | Oplossing |
|---|---|---|
| 401, Home Assistant vraagt om herauthenticatie | Lezer-token onbekend of ingetrokken. | Nieuw lezer-token maken en invoeren. |
| 403 | Apparaattoken gebruikt om te lezen. | Lezer-token maken met `obp-token --lezer <naam>`. |
| 404 op `/quarters` | Er zijn (nog) geen opgeslagen records van dat apparaat. | Wachten op het eerste voltooide kwartier; `GET /v1/devices` controleren. |
| 400 op `/quarters` | Ongeldige parameters of venster langer dan 8 dagen. | Zie [foutmeldingen](lees-api.md#foutmeldingen). |
| Reparatiemelding "pin" in Home Assistant | Certificaat van het knooppunt is veranderd. | Pin controleren met `obp-pin` en de integratie opnieuw configureren. |
| Home Assistant mist recente kwartieren na een herstel | Oudere back-up van dezelfde database teruggezet. | Nieuwe `store_id` forceren, zie [Herstel](opslag.md#oudere-back-up-van-dezelfde-database). |

### De dienst start niet

| Symptoom in `journalctl -u obp-node` | Oorzaak | Oplossing |
|---|---|---|
| Toegang geweigerd op `obp.db`, `obp.db-wal` of `knooppunt.pfx` | Een beheeropdracht is als root gedraaid, of een herstel liet bestanden van root achter. | `chown -R obp:obp /var/lib/obp`. Gebruik voortaan `obp-token` en `obp-pin`. |
| Adres al in gebruik | Een ander proces gebruikt poort 8443. | Proces stoppen of `Obp__Port` aanpassen (en de clients). |
| Fout bij laden van het certificaat | `knooppunt.pfx` beschadigd of met wachtwoord. | Herstellen uit back-up, of verwijderen (nieuwe pin!) en clients bijwerken. |
| `database is locked` | Een langlopende handmatige `sqlite3`-sessie houdt een schrijfslot vast. | Sessie sluiten. Het knooppunt wacht tot 5 seconden op een slot. |
| Schijf vol | Meetblokken nemen de meeste ruimte in; tijdstempels voegen ongeveer 190 MB per jaar toe. | Schijf vergroten. Verwijder niets uit de datamap; de opslag is alleen toevoegend. |
| "de database heeft schemaversie …" | De database komt van een nieuwere versie van het knooppunt. | De nieuwere versie gebruiken, of een back-up van vóór de upgrade terugzetten. |
| Fout in `Obp:Stempels` | Configuratiefout terwijl tijdstempels expliciet aan staan. | Configuratie herstellen of tijdstempels uitzetten; zie [Tijdstempels beheren](tijdstempels.md#problemen-oplossen). |
