# Installatie

Deze pagina beschrijft hoe je het knooppunt bouwt en uitrolt als systemd-dienst in een Linux-container of VM, of als Docker-container. Daarna volgt de eerste start: certificaat, pin en tokens.

## Vereisten

| Wat | Toelichting |
|---|---|
| Bouwmachine | .NET SDK 10 (`global.json` vraagt 10.0.301 of een nieuwere feature-release). macOS, Linux of Windows. |
| Doelmachine | Linux x64 of arm64. Getest op Debian 13 in een unprivileged LXC-container; een kleine VM of een Raspberry Pi werkt ook. |
| Geheugen en schijf | Bescheiden: enkele tientallen MB RAM. De database groeit met ongeveer één record per kwartier per meetkastje; meetblokken nemen het meeste ruimte in. |
| Netwerk | Een vast adres of een DNS-naam op het thuisnetwerk (in de voorbeelden `obp.example.net`). Poort 8443 alleen bereikbaar vanaf het eigen netwerk. |

## Bouwen

Vanuit de map `node/` van de repository:

```sh
git clone https://github.com/jspuij/open-batterij-protocol.git
cd open-batterij-protocol/node

# tests draaien (optioneel, aanbevolen; gebruikt ../testvectors)
dotnet test

# self-contained bouwen voor Linux x64 (geen .NET-runtime nodig op de doelmachine)
dotnet publish src/Obp.Node -c Release -r linux-x64 --self-contained -o /tmp/obp-publish

# of voor arm64 (bijvoorbeeld een Raspberry Pi)
dotnet publish src/Obp.Node -c Release -r linux-arm64 --self-contained -o /tmp/obp-publish

tar czf /tmp/obp-node.tgz -C /tmp/obp-publish .
```

Het resultaat bevat het uitvoerbare bestand `Obp.Node` plus de bijbehorende bibliotheken.

## Uitrollen als systemd-dienst

Deze werkwijze past in een unprivileged LXC-container, een VM of een gewone Linux-machine. De map `node/deploy/` bevat de bestanden die je nodig hebt:

| Bestand | Bestemming | Doel |
|---|---|---|
| `obp-node.service` | `/etc/systemd/system/` | systemd-unit met afscherming |
| `obp-node.env` | `/etc/` | omgevingsvariabelen (datamap, poort) |
| `obp-token` | `/usr/local/sbin/` | token aanmaken als gebruiker `obp` |
| `obp-pin` | `/usr/local/sbin/` | SPKI-pin van het certificaat tonen |
| `obp-stempels` | `/usr/local/sbin/` | tijdstempels aan- of uitzetten en beheren als gebruiker `obp` |

### Stappen

Kopieer `obp-node.tgz` en de vijf bestanden uit `deploy/` naar de doelmachine en voer als root uit:

```sh
# systeemgebruiker en datamap
useradd --system --home /var/lib/obp --shell /usr/sbin/nologin obp
install -d -o obp -g obp -m 700 /var/lib/obp

# programma
install -d -m 755 /opt/obp-node
tar xzf obp-node.tgz -C /opt/obp-node

# dienst, omgeving en hulpscripts
cp obp-node.service /etc/systemd/system/
cp obp-node.env /etc/
cp obp-token obp-pin obp-stempels /usr/local/sbin/
chmod 755 /usr/local/sbin/obp-token /usr/local/sbin/obp-pin /usr/local/sbin/obp-stempels

systemctl daemon-reload
systemctl enable --now obp-node

# tijdstempels: aan of uit (standaard ja); legt de keuze vast en herstart de dienst
obp-stempels
```

`obp-stempels` legt uit wat tijdstempels doen en vraagt of ze aan moeten. Kies je ja, dan stuurt het knooppunt elk kwartier alleen een hash (geen meetgegevens) naar FreeTSA, DigiCert en GlobalSign. Zie [Tijdstempels beheren](tijdstempels.md) en [Wat tijdstempels bewijzen](../tijdstempels/index.md).

### De omgeving: `/etc/obp-node.env`

```ini
Obp__DataDir=/var/lib/obp
Obp__Port=8443
DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ASPNETCORE_ENVIRONMENT=Production
```

`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` zorgt dat het programma geen ICU-bibliotheek nodig heeft; dat scheelt een pakket in een minimale container. Zie [Configuratie](configuratie.md) voor alle opties.

### De unit: `obp-node.service`

```ini
[Unit]
Description=OBP-knooppunt (open batterij protocol)
After=network-online.target
Wants=network-online.target

[Service]
User=obp
Group=obp
WorkingDirectory=/var/lib/obp
EnvironmentFile=/etc/obp-node.env
ExecStart=/opt/obp-node/Obp.Node
Restart=always
RestartSec=5
# afscherming
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes
ReadWritePaths=/var/lib/obp
UMask=0077

[Install]
WantedBy=multi-user.target
```

De dienst draait als de onbevoegde gebruiker `obp`. Met `ProtectSystem=strict` en `ReadWritePaths=/var/lib/obp` kan hij alleen in zijn eigen datamap schrijven. `UMask=0077` houdt nieuwe bestanden (database, blokken) privé.

!!! note "Poort onder 1024"
    De gebruiker `obp` mag geen poort onder 1024 openen. Wil je toch poort 443, gebruik dan een port-forward in de firewall of voeg `AmbientCapabilities=CAP_NET_BIND_SERVICE` toe aan de unit. De standaard 8443 vraagt niets extra's.

### Hulpscripts

De scripts lezen `/etc/obp-node.env` en draaien het programma als gebruiker `obp`, zodat de database en het certificaat de juiste eigenaar houden.

```sh
obp-pin                              # toont de SPKI-pin van het knooppuntcertificaat
obp-token obp-0123456789ab           # apparaattoken voor een meetkastje
obp-token --lezer homeassistant      # alleen-lezen token, bijvoorbeeld voor Home Assistant
obp-token beheer                     # beheertoken (mag lezen, niet aanleveren)
obp-stempels                         # tijdstempels aan? (standaard ja); daarna status, aan, uit, bewijs, …
```

Een token wordt **één keer** getoond. Zie [Configuratie en tokens](configuratie.md#tokens-aanmaken).

## Alternatief: Docker

De repository bevat een `Dockerfile` (tweetraps: SDK-image bouwt, `aspnet:10.0`-image draait). De container draait als gebruiker `app`, bewaart alles in het volume `/data` en luistert op 8443.

```sh
# bouwen, vanuit node/
docker build -t obp-node .

# draaien
docker run -d --name obp-node --restart unless-stopped \
  -p 8443:8443 -v obp-data:/data obp-node

# pin en tokens
docker exec obp-node dotnet Obp.Node.dll pin
docker exec obp-node dotnet Obp.Node.dll token nieuw obp-0123456789ab
docker exec obp-node dotnet Obp.Node.dll token lezer homeassistant

# tijdstempels aanzetten (standaard uit) en de container herstarten
docker exec obp-node dotnet Obp.Node.dll stempels aan
docker restart obp-node
```

In de image staan `Obp__DataDir=/data` en `Obp__Port=8443` al als omgevingsvariabelen. Publiceer de poort alleen op het interne netwerk, bijvoorbeeld `-p 10.0.0.5:8443:8443` (vervang door het eigen LAN-adres van de host).

## TLS-certificaat

Bij de eerste start maakt het knooppunt zelf een certificaat aan in de datamap:

| Eigenschap | Waarde |
|---|---|
| Bestand | `knooppunt.pfx` (PKCS#12, zonder wachtwoord, bestandsrechten 0600) |
| Sleutel | ECDSA P-256 |
| Onderwerp | `CN=obp-knooppunt`, SAN `DNS:obp-knooppunt` |
| Geldigheid | vanaf gisteren, 20 jaar |
| Gebruik | alleen serverauthenticatie |

Het certificaat is self-signed. Clients vertrouwen het niet via een CA maar via een **SPKI-pin**: de base64-gecodeerde SHA-256 over de `SubjectPublicKeyInfo` (DER) van het certificaat. Omdat de hostnaam niet in het certificaat staat, controleren clients de pin in plaats van de naam.

Zolang `knooppunt.pfx` blijft bestaan, blijft de pin gelijk, ook na updates en herstarts. Neem het bestand mee in de [back-up](opslag.md#back-up).

!!! info "Gepland"
    Een eigen certificaat (bijvoorbeeld van een interne CA) laden is nog niet mogelijk; het knooppunt gebruikt altijd `knooppunt.pfx` uit de datamap. Je kunt wel een eigen PKCS#12-bestand zonder wachtwoord onder die naam neerzetten; clients moeten dan de nieuwe pin krijgen.

## Eerste start

1. **Start de dienst** en bekijk de log:

    ```sh
    systemctl status obp-node
    journalctl -u obp-node -n 20
    ```

    Je ziet onder meer:

    ```text
    OBP-knooppunt: HTTPS op poort 8443
    SPKI-pin (voor de ESP32: set node_pin1 ...): AAAA…=
    ```

2. **Noteer de pin** met `obp-pin`. Vergelijk hem later met wat het meetkastje en Home Assistant zien.

3. **Maak een apparaattoken** per meetkastje. Het apparaat-id is `obp-` plus 12 hex-tekens van het MAC-adres; het meetkastje toont het op zijn console.

    ```sh
    obp-token obp-0123456789ab
    ```

4. **Stel het meetkastje in** via de seriële console (zie [Console en instellingen](../firmware/console.md)):

    ```text
    set node_url https://obp.example.net:8443
    set node_token <token>
    set node_pin1 AAAA…=
    ```

5. **Maak een lezer-token voor Home Assistant** en voeg de integratie toe (zie [Home Assistant](../home-assistant/index.md)):

    ```sh
    obp-token --lezer homeassistant
    ```

6. **Controleer** dat er records binnenkomen:

    ```sh
    curl -sk --pinnedpubkey "sha256//AAAA…=" \
      -H "Authorization: Bearer <lezer- of beheertoken>" \
      https://obp.example.net:8443/v1/devices
    ```

    Binnen enkele minuten na het eerste voltooide kwartier verschijnt het apparaat met `"chain": "ok"`. Zie [Lees-API](lees-api.md#get-v1devices).

7. **Controleer de tijdstempels** (als je ze aanzette). Ruim twee minuten na het eerste kwartier met records komt de eerste stempel:

    ```sh
    obp-stempels status
    ```

    `ooit_geslaagd` wordt `true` en `foutreeks` blijft 0. Zie [Tijdstempels beheren](tijdstempels.md#status).

## Bijwerken

```sh
systemctl stop obp-node
tar xzf obp-node.tgz -C /opt/obp-node
systemctl start obp-node
```

`/var/lib/obp` (database, blokken, certificaat) blijft staan. Schemamigraties draaien automatisch zodra het knooppunt de database na de start voor het eerst opent; maak vooraf een back-up. Zie [Beveiliging en beheer](beheer.md#updates-en-migraties).

Kopieer bij een upgrade naar een versie met tijdstempels ook `obp-stempels` naar `/usr/local/sbin/`. Tijdstempels staan na de upgrade uit tot je kiest: `obp-stempels` (vraagt het) of `obp-stempels aan|uit`. Terug naar een oudere versie kan daarna alleen met een back-up van vóór de upgrade.
