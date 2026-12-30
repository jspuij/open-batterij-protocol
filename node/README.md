# OBP-knooppunt

Ontvangt kwartierrecords en meetblokken van OBP-apparaten (ESP32) en bewaart ze **alleen toevoegend**.
Documentatie: <https://jspuij.github.io/open-batterij-protocol/knooppunt/>.

## Draaien

```bash
# lokaal (vanuit node/)
dotnet run --project src/Obp.Node -- --Obp:DataDir=./data --Obp:Port=8443

# of met Docker
docker build -t obp-node .
docker run -d --name obp-node -p 8443:8443 -v obp-data:/data obp-node
```

Bij de eerste start maakt het knooppunt een eigen certificaat in de datamap (`knooppunt.pfx`) en
logt het de **SPKI-pin**. Die pin stel je in op de ESP32 (`set node_pin1 <pin>`).

## Apparaat toevoegen

```bash
dotnet run --project src/Obp.Node -- token nieuw obp-<12 hex van het MAC-adres> --Obp:DataDir=./data
# Docker:
docker exec obp-node dotnet Obp.Node.dll token nieuw obp-0123456789ab
```

Het token wordt één keer getoond. Alleen de SHA-256 ervan wordt bewaard. Stel het in op de ESP32
(`set node_token <token>`). Een alleen-lezen token (bijvoorbeeld voor Home Assistant) maak je met
`token lezer <naam>`, een beheertoken met `token nieuw beheer`.

## Endpoints

| Methode | Pad | Doel |
|---|---|---|
| POST | `/v1/records` | CBOR-array van records (max 64 / 256 KB). Antwoord: bereiken, afgehandeld, later |
| PUT | `/v1/blocks/{sha256}` | meetblok (max 1 MB), alleen als een record van dit apparaat ernaar verwijst |
| POST | `/v1/blocks/lost` | blokken die het apparaat niet meer heeft |
| GET | `/v1/devices` | statusoverzicht (lezer- of beheertoken) |
| GET | `/v1/devices/{id}/quarters` | kwartieren en gaten, met `after_rx[&limit]` of `from`/`to` (lezer- of beheertoken) |

## Gegevens

Alles staat in de datamap: `obp.db` (SQLite) en `blokken/`. Records, weigeringen, blokken en
verliesmeldingen kunnen niet worden gewijzigd of gewist (triggers). Maak een back-up van de hele map.
