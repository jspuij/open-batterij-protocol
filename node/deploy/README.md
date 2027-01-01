# Uitrol als systemd-dienst (zonder Docker)

Voor een Linux-container (bijvoorbeeld een unprivileged LXC) of VM met Debian. Uitgebreide uitleg: <https://jspuij.github.io/open-batterij-protocol/knooppunt/installatie/>.

```sh
# op de bouwmachine
dotnet publish src/Obp.Node -c Release -r linux-x64 --self-contained -o /tmp/obp-publish
tar czf /tmp/obp-node.tgz -C /tmp/obp-publish .
# in de container
useradd --system --home /var/lib/obp --shell /usr/sbin/nologin obp
install -d -o obp -g obp -m 700 /var/lib/obp
install -d -m 755 /opt/obp-node && tar xzf obp-node.tgz -C /opt/obp-node
cp obp-node.service /etc/systemd/system/; cp obp-node.env /etc/; cp obp-token obp-pin obp-stempels /usr/local/sbin/
systemctl daemon-reload && systemctl enable --now obp-node
obp-stempels                                 # tijdstempels aan? (standaard ja); legt de keuze vast
obp-pin                                      # SPKI-pin voor de ESP32 en Home Assistant
obp-token obp-0123456789ab                   # apparaattoken, één keer getoond
obp-token --lezer homeassistant              # alleen-lezen token voor Home Assistant
```

Bijwerken: nieuwe tarball uitpakken over `/opt/obp-node`, dan `systemctl restart obp-node`.
Na een upgrade staan tijdstempels uit tot je kiest: `obp-stempels` (vraagt het), of `obp-stempels aan|uit`;
`obp-stempels status` toont de diensten en de melding; `obp-stempels controleer` haalt de opgeslagen stempels en tokens
opnieuw door de controle. Een database van een nieuwere versie opent een oudere versie niet: terug kan alleen met een
reservekopie van vóór de upgrade.
`/var/lib/obp` (database, blokken, `knooppunt.pfx`) blijft staan; zolang `knooppunt.pfx`
blijft, blijft de pin gelijk. Het knooppunt hoort niet open op internet.

Lezen (`GET /v1/devices*`) kan alleen met een lezer- of beheertoken, ook vanaf de container zelf:

```sh
curl -sk -H "Authorization: Bearer <token>" https://localhost:8443/v1/devices
```

Een apparaattoken kan niet lezen, en een lezer-token kan niets aanleveren (403).
