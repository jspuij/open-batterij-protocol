# Kanalen en statussen

Een kanaal is één oplopende tellerstand uit één bron, bijvoorbeeld de opgewekte AC-energie van de micro-omvormers. Elk kwartierrecord bevat per kanaal de eindstand, een status en het aantal samples. Deze pagina beschrijft welke kanalen er zijn, wat er per kanaal wordt vastgelegd en wat de statussen betekenen.

## Overzicht

Alle tellerstanden zijn in **Wh** en lopen op. Een lezer berekent de energie in een kwartier zelf als verschil tussen twee opeenvolgende eindstanden.

| Kanaal | Bron | Kritiek? | Betekenis | Status |
|---|---|---|---|---|
| `pv_ac` | Enphase Envoy | alleen overdag | Opgewekte AC-energie van de micro-omvormers (`whLifetime` uit het item `type=inverters` van `/production.json`) | **Gebouwd** |
| `p1_import` | P1 (DSMR 5.0) | ja | Afname van het net: som van tarief 1 en tarief 2 | Gepland (M2) |
| `p1_export` | P1 (DSMR 5.0) | ja | Teruglevering aan het net: som van tarief 1 en tarief 2 | Gepland (M2) |
| `bat_charge_dc` | Hybride omvormer | ja | Energie de batterij in, DC-zijde, geïntegreerd uit het vermogen | Gepland (M2) |
| `bat_discharge_dc` | Hybride omvormer | ja | Energie de batterij uit, DC-zijde, geïntegreerd uit het vermogen | Gepland (M2) |
| `soc` | Omvormer (BMS) | ja | Laadtoestand in hele procenten | Gepland (M2) |
| `pv_dc` | Hybride omvormer | ja | PV-energie op de DC-ingang van de omvormer | Gepland (M2) |
| `inv_ac_out`, `inv_ac_in` | Hybride omvormer | nee (hulpkanaal) | AC-uitgang en -ingang van de omvormer, voor de balanscontrole | Gepland (M2) |
| `inv_grid_import`, `inv_grid_export` | Hybride omvormer | nee (hulpkanaal) | Eigen netmeter van de omvormer, ter vergelijking met P1 en P4 | Gepland (M2) |
| `*_native` | Hybride omvormer | nee (hulpkanaal) | Eigen tellers van de omvormer naast de geïntegreerde waarden | Gepland (M2) |

**Kritiek** betekent dat een status anders dan `ok` het kwartier ongeldig maakt voor de correctie. Een storing in een **hulpkanaal** geeft alleen een vlag. `pv_ac` is 's nachts niet kritiek: dan geldt `pv_ac = 0`, ongeacht de Envoy. Zie [Rekenregels](../rekenregels/index.md) en [Validatie](../rekenregels/validatie.md).

!!! info "Gepland"
    Alleen `pv_ac` is gebouwd. De namen en betekenissen van de andere kanalen komen uit het ontwerp en kunnen nog veranderen voordat ze in de firmware zitten. Voor `pv_dc` geldt een harde eis uit het ontwerp: lees altijd het echte register uit en verstuur nooit een vaste waarde met status `ok`.

!!! question "Open punt: `soc`"
    Het veld heet `eindstand_wh`, maar voor `soc` is de eenheid een percentage. Hoe `soc` precies in de kanaalarray komt (eindwaarde, minimum over het kwartier of beide), ligt nog niet vast. De rekenregels gebruiken het minimum van de laadtoestand in het kwartier.

## Velden per kanaal

### In het kwartierrecord

| Plaats | Veld | Type | Betekenis | Status |
|---|---|---|---|---|
| sleutel 10, positie 0 | `eindstand_wh` | int | Tellerstand aan het eind van het kwartier | Gebouwd |
| sleutel 10, positie 1 | `status` | tekst | Zie [Statussen](#statussen) | Gebouwd |
| sleutel 10, positie 2 | `samples` | uint | Aantal geslaagde aflezingen in het kwartier | Gebouwd |
| sleutel 11 | `minuten` | array(15) int of `null` | Wh-verschil per minuut | `null` voor `pv_ac`; gepland voor P1 en omvormer |
| sleutel 18 | `minuutstatus` | array(15) uint | Statusmasker per minuut | Gereserveerd (M2) |
| sleutel 19 | `minuut_max_w` | array(15) int | Hoogste vermogen per minuut in W | Gereserveerd (M2) |

Voor de Envoy staat daarnaast in sleutel 12 elke geslaagde aflezing (`[leestijd_ms, wh_lifetime]`). Daarmee kan een controlebibliotheek de [PV-bovengrens](../rekenregels/pv-bovengrens.md) uit naburige records halen. De ruwe gegevens per poll, inclusief het vermogen en de gegevens per micro-omvormer, staan in het [meetblok](meetblokken.md).

### `pv_ac` in de referentiefirmware

- De firmware pollt de Envoy elke 60 seconden, op seconde 10 van elke minuut. Een poll bestaat uit twee verzoeken: `/production.json` (verplicht) en `/api/v1/production/inverters` (aanvullend; mislukt dat, dan telt de poll toch).
- `samples` is het aantal geslaagde polls in het kwartier, normaal 15. De accumulator houdt er maximaal 32 per kwartier bij.
- `eindstand_wh` is `whLifetime` van de laatste geslaagde poll in het kwartier. Is er in het kwartier geen enkele poll gelukt, dan is het de laatst bekende stand uit een eerder kwartier, of 0 als er sinds de start nooit een stand is gelezen. De status zegt dan dat er geen nieuwe data is.
- Een `whLifetime` die lager is dan de vorige aflezing (ook over een kwartiergrens heen) is een **reset**, geen negatieve opbrengst. Dat gebeurt bijvoorbeeld na een firmware-update van de Envoy.
- Sleutel 11 is `{"pv_ac": null}`.

Zie ook [Enphase Envoy](../firmware/envoy.md).

## Statussen

| Status | Betekenis | Gevolg voor een lezer |
|---|---|---|
| `ok` | Het kanaal is het hele kwartier gemeten; er was minstens één geslaagde aflezing en geen reset. | Bruikbaar. Kijk ook naar `samples`. |
| `deels` | Het kanaal is maar een deel van het kwartier gemeten, omdat het meten pas tijdens het kwartier begon (het eerste kwartier na een start). | Niet `ok`: het kwartier is voor dit kanaal onvolledig. De eindstand zelf is wel een echte aflezing. |
| `reset` | De teller is in dit kwartier teruggevallen. De ruwe waarden staan in het meetblok. | Geen verschil berekenen over de reset heen. Een nieuwe basis begint bij deze eindstand. |
| `token-verlopen` | Geen geslaagde aflezing, en de bron weigerde minstens één keer met HTTP 401 (token verlopen of geweigerd). | Geen nieuwe data. Voor de Envoy legt dit alleen de dagcorrectie stil; 's nachts is `pv_ac` toch 0. |
| `fout` | Geen geslaagde aflezing, wel mislukte pogingen (netwerkfout, onleesbaar antwoord, bron niet ingesteld). | Geen nieuwe data. |
| `geen-data` | Geen geslaagde aflezing en ook geen mislukte poging: er is in het kwartier niet gepolld. | Geen nieuwe data. |

### Volgorde bij de bepaling

De referentiefirmware bepaalt de status van `pv_ac` aan het eind van het kwartier zo:

```text
als er geen geslaagde poll was:
    als een poll 401 gaf        → token-verlopen
    anders als een poll mislukte → fout
    anders                       → geen-data
anders:
    als de teller terugviel      → reset
    anders als het kwartier begon vóór de start van het meten → deels
    anders                       → ok
```

!!! note "Mislukte polls naast geslaagde"
    Een kwartier met 14 geslaagde en 1 mislukte poll krijgt de status `ok` met `samples = 14`. Het aantal mislukte polls staat (nog) niet in het record. Een lezer die volledigheid wil beoordelen, vergelijkt `samples` met het verwachte aantal (15 bij een pollinterval van 60 s).

!!! note "`token-verlopen` bij elke 401"
    De firmware zet `token-verlopen` bij elke HTTP 401 van de Envoy, ook als het token formeel nog niet verlopen is maar wel geweigerd wordt. Het onderscheid (verlopen of geweigerd) staat alleen in de statusregel van de console.

### Statussen en verschillen

Het record bevat eindstanden, geen verschillen. Een lezer berekent het verschil voor kwartier \(q\) als

\[
\Delta_q = \texttt{eindstand\_wh}_q - \texttt{eindstand\_wh}_{\text{vorige bruikbare}}
\]

waarbij beide eindstanden echte aflezingen moeten zijn en er geen `reset` tussen mag liggen. Na een kwartier zonder nieuwe data kan het volgende `ok`-kwartier de gemiste energie "inhalen"; zo'n verschil hoort dan niet bij één kwartier. Hoe Home Assistant dit doet, staat bij [Entiteiten en statistieken](../home-assistant/entiteiten.md). Voor de correctie geldt: elk kwartier waarin een kritiek kanaal niet `ok` is, is ongeldig.
