# Enphase Envoy

De Envoy is de gateway van een installatie met Enphase-micro-omvormers. Het meetkastje leest hem elke minuut lokaal uit via HTTPS en maakt daar kanaal 20 (`pv_ac`) van: de AC-opbrengst van de zonnepanelen, als teller in Wh. Deze pagina beschrijft welke gegevens de firmware gebruikt, welke niet, en hoe ze omgaat met herstarts, certificaten en tokens.

## Lokale API met token

Envoys met firmware D7 en hoger vragen voor de lokale API een token: een JWT die Enphase uitgeeft aan de eigenaar van het systeem. Een token voor de eigenaar is ongeveer een jaar geldig en haal je op via je Enphase-account (Enlighten/Entrez). Het meetkastje praat daarna alleen nog met de Envoy in je eigen netwerk; er gaat niets via de Enphase-cloud.

De firmware leest uit de payload van de token alleen:

- `exp`: de vervaldatum;
- `aud`: het serienummer van de Envoy, als dat erin staat. Dat komt als serienummer met rol `envoy` bij de bron in de [apparaatbeschrijving](../protocol/records.md#bron) en in sleutel 14 van elk kwartierrecord. Een ander serienummer (een andere token) geeft een nieuwe apparaatbeschrijving.

De handtekening controleert de Envoy zelf. Instellen gaat met `set envoy_host` en `set envoy_token` in de [console](console.md).

## Gebruikte endpoints

Elke minuut op seconde 10 doet de firmware twee verzoeken met `Authorization: Bearer <token>`. De eerste poll volgt pas als de [kwartierklok](index.md#kwartierklok-en-tijdbasis) loopt.

| Endpoint | Gebruikt | Waarvoor |
|---|---|---|
| `GET /production.json` | het item in `production[]` met `type = "inverters"`: `whLifetime`, `wNow`, `readingTime` | de lifetime-teller (Wh) die het kanaal `pv_ac` wordt, het momentane vermogen en de tijd van de laatste aflezing |
| `GET /api/v1/production/inverters` | per micro-omvormer `serialNumber`, `lastReportDate`, `lastReportWatts` | aanvullende details in het meetblok |

Regels bij het lezen:

- `whLifetime` moet een geheel getal **groter dan 0** zijn, anders telt de poll als mislukt (zie hieronder).
- `wNow` is op sommige firmware een kommagetal; de firmware rondt af op hele watts.
- `readingTime` is optioneel. In het meetblok staat de kolom alleen als elke poll van het kwartier een `readingTime` had, anders `null`.
- Mislukt het tweede verzoek, dan telt de poll toch: de omvormerdetails zijn aanvullend.
- Meldt de Envoy meer dan 32 micro-omvormers, dan gaan de eerste 32 uit het antwoord in het meetblok en toont `status` `(afgekapt)`. Het kanaal `pv_ac` merkt daar niets van: dat komt uit `/production.json`.
- De token mag maximaal 2000 tekens lang zijn; `set envoy_token` weigert een langere.

## Van poll naar record

- Elke geslaagde poll geeft een **aflezing** `[t_ms, whLifetime]` in kanaal 20 (sleutel 11 van de [kanaalwaarde](../protocol/records.md#kanaalwaarde)). De tijd is het moment **na** het antwoord op `/production.json`, in de tijdbasis van het meetkastje: een aflezing zegt dat de stand op een moment vóór die tijd gold, en de tijd van vóór het verzoek zou te vroeg zijn (TLS en het antwoord duren seconden).
- Er gaan maximaal 32 aflezingen per kwartier in het record; normaal zijn het er 15. Komen er meer, dan krijgt het kanaal `deels`.
- De kanaalbeschrijving noemt `interval_ms` 60000, `vertraging_s` 1200 en `verversing_s` 900: de stand loopt tot 20 minuten achter en ververst ongeveer per kwartier. Daarom heeft dit kanaal aflezingen in plaats van grensmonsters; de [PV-bovengrens](../rekenregels/pv-bovengrens.md#ac-veld-met-vertraging-envoy) gebruikt de aflezingen van naburige records.
- Een mislukte poll telt als mislukte uitlezing (`mislukt`), met status `auth` bij een HTTP 401 en anders `fout`.

Alle polls van een kwartier komen ook in het [meetblok](../protocol/meetblokken.md#envoy-blok) van de Envoy: de tijd van de poll, `whLifetime`, `wNow`, `readingTime` en per omvormer de reeks laatste rapporten. De hash van het blok staat in sleutel 13 van het kwartierrecord.

### Waarom niet `/api/v1/production`

Het voor de hand liggende endpoint `/api/v1/production` geeft `wattHoursLifetime` en `wattsNow`. Op een Envoy met firmware D8.3 waarvan de ingebouwde meters (CT's) uitgeschakeld zijn, staat daar **overal 0**. Het item `type = "inverters"` in `/production.json` telt de rapporten van de micro-omvormers zelf op en werkt wel. De opname in `testvectors/envoy/` (firmware D8.3.6022, meters uit) laat dit zien.

!!! note "Wat de Envoy-teller wel en niet is"
    De `whLifetime` van het inverters-item is de som van wat de micro-omvormers rapporteren. Micro-omvormers rapporteren met vertraging (gemeten 5 tot 15 minuten). De stand aan het eind van een kwartier bevat dus niet altijd alle energie van dat kwartier. De rekenregels houden daar rekening mee met een rapportagevertraging \(L\); zie [PV-bovengrens](../rekenregels/pv-bovengrens.md).

## Herstart van de Envoy

Na een herstart gedraagt de Envoy zich op twee manieren die de teller zouden kunnen verstoren:

1. **Kort 0.** Direct na het opstarten meldt hij soms `whLifetime = 0`. Een lifetime-teller van een geïnstalleerde Envoy is nooit echt 0. De firmware behandelt zo'n antwoord daarom als **mislukte poll**. Anders zou 0 de eindstand van een kwartier worden en zou de herstelde stand daarna als opbrengst tellen: een sprong ter grootte van de hele teller.
2. **Oude stand.** Daarna meldt hij soms een stand die lager is dan de vorige. De firmware vergelijkt elke poll met de vorige (ook over een kwartiergrens heen) en geeft het kwartier dan de status **`reset`**. De [rekenregels](../rekenregels/validatie.md) en de [delta-regel in Home Assistant](../home-assistant/entiteiten.md#delta-regel) tellen de sprong niet als energie.

## Certificaat: TOFU-pin

De Envoy gebruikt een zelfondertekend certificaat. De firmware vertrouwt het op basis van een **SPKI-pin** (SHA-256 over de publieke sleutel), volgens *trust on first use*:

- Is er nog geen `envoy_pin`, dan accepteert de firmware het certificaat van de eerste verbinding en onthoudt ze de pin pas na een **geslaagde poll**: HTTP 200 met een geldig inverters-item. Het log meldt `envoy gepind (TOFU)`.
- Daarna moet elke verbinding met dezelfde pin komen. Past hij niet, dan mislukt de poll en toont `status` een fout bij `/production.json`.
- Verandert het certificaat bewust (nieuwe Envoy, fabrieksreset), wis de pin dan met `envoy_repin`. `set envoy_host` met een nieuw adres wist hem ook.

Hostnaam, geldigheidsdatum en uitgever van het certificaat tellen niet mee; alleen de pin. Zo werkt het ook als de Envoy op een IP-adres staat.

## Token-verloop

- `set envoy_token` weigert een token die geen JWT met `exp` is, of die al verlopen is (als de klok geldig is). Bij een geldige token toont de console de vervaldatum en het aantal resterende dagen.
- Bij elke geslaagde poll controleert de firmware de resterende tijd. Onder de 30 dagen komt er een waarschuwing in het log: `envoy-token verloopt over N dagen`.
- Weigert de Envoy de token (HTTP 401), dan meldt `status` `envoy 401 (token verlopen)` of `envoy 401 (token geweigerd)`. Heeft een kwartier geen enkele geslaagde poll, dan krijgt kanaal 20 de status van de laatste mislukte poll; na een 401 is dat `auth`.

!!! tip "Op tijd vernieuwen"
    Haal een nieuwe token op zodra de waarschuwing verschijnt en zet hem met `set envoy_token`. De nieuwe token geldt vanaf de volgende poll; herstarten is niet nodig.

## Zie ook

- [Het meetkastje](index.md)
- [Console en instellingen](console.md)
- [Kanalen en statussen](../protocol/kanalen.md)
- [Meetblokken](../protocol/meetblokken.md)
- [Testvectoren](../protocol/testvectoren.md)
