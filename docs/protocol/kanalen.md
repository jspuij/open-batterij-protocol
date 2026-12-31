# Kanalen en statussen

Een kanaal is één meetreeks uit één bron, met een vastgelegde **betekenis**: wat er gemeten wordt, in welke richting, op welk punt en in welke eenheid. Het meetapparaat beschrijft zijn kanalen in de [apparaatbeschrijving](records.md#apparaatbeschrijving-d) en geeft per kwartier per kanaal een waarde, een status en de grensmonsters. Deze pagina legt uit hoe die beschrijving gelezen wordt, welke kanalen de referentiefirmware maakt en wat de statussen betekenen.

## Betekenis in plaats van naam

Een kanaal heeft geen vaste naam. Het knooppunt herkent een kanaal aan de combinatie van `grootheid`, `richting`, `meetpunt` en `instantie`. Daardoor past elke meter, omvormer en batterij, en maakt het niet uit welk apparaat welk kanaal levert. Welke rol een kanaal in de rekenregels krijgt (netafname, accu 0 laden, PV-veld 1, …), staat in de [installatiebeschrijving](installatie.md#rollen-en-betekenis).

| Veld | Waarden | Betekenis |
|---|---|---|
| `grootheid` | `energie`, `vermogen`, `soc` | Wat er gemeten wordt. Andere waarden zijn toegestaan maar informatief. |
| `richting` | `afname`, `teruglevering`, `laden`, `ontladen`, `productie` | De richting van de energiestroom. Weggelaten bij SoC. |
| `meetpunt` | `net`, `accu-dc`, `accu-ac`, `pv-dc`, `pv-ac`, `omvormer-ac` | Waar gemeten wordt. |
| `instantie` | 0, 1, … | Welke accu of welk PV-veld. Weggelaten = 0. |
| `label` | vrije tekst | Alleen voor mensen, bijvoorbeeld `net_afname`. Heeft geen betekenis voor de regels. |

Het kanaal-id is een klein geheel getal dat **blijvend** is: het staat in de configuratie van het apparaat en blijft gelijk over epochs. Een kanaal met een onbekende waarde in `grootheid`, `richting`, `meetpunt` of `soort` is geldig in het record, maar kan aan geen rol worden toegewezen.

### Regels voor het apparaat

- **Tekens worden in het apparaat genormaliseerd.** Alle tellers lopen op; de richting staat in het veld `richting`, nooit in het teken van de waarde.
- **Geen netto-energieteller.** Een bron die alleen netto vermogen levert (positief = afname, negatief = teruglevering), wordt in het apparaat geïntegreerd tot twee kanalen, één per richting (`teller-geintegreerd`).
- **Net per fase eerst salderen**, vóór het splitsen in afname en teruglevering, zoals de meter dat doet.

## Soort, schaal en tijd

| Veld | Betekenis |
|---|---|
| `soort` | `teller`: een oplopende stand die de bron zelf bijhoudt. `teller-geintegreerd`: een stand die het apparaat zelf integreert uit vermogen, met een `methode` (bijvoorbeeld `trapezium`, `gap_max_s`, `dode_zone_w`); elk grensmonster meldt dan een laagste en een hoogste stand. `momentwaarde`: een waarde op één moment, zoals vermogen of SoC; het kwartier meldt `min` en `max`. |
| `eenheid`, `exponent`, `factor` | De waarde in het record × 10^`exponent` × `factor` is de waarde in de `eenheid`. Een Growatt-teller in stappen van 0,1 kWh is `Wh` met exponent 2. Energie mag in `Wh` of `kWh` staan. |
| `resolutie` | Kleinste stap van de ruwe waarde. Bij SoC de stap in procentpunt. De rekenregels tellen hem bij de bovengrens van een stand op. |
| `reset` | `geen`, `periodiek` (een dagteller die naar 0 springt) of `onbekend`. |
| `wrap` | Modulus van een teller die omslaat, bijvoorbeeld 2³² voor een 32-bits register. |
| `interval_ms` | Nominaal uitleesinterval. |
| `vertraging_s` | Hoe ver de gelezen waarde achterloopt op de werkelijkheid. Een Envoy-stand kan tot 20 minuten oud zijn; een Modbus-register zo oud als het scaninterval. |
| `verversing_s` | Hoe vaak de bron haar waarde ververst; 0 = direct. |
| `tijdsoort` | `ontvangst`: de tijden in het record zijn die van het apparaat bij ontvangst. `bron`: de tijdstempel van de bron zelf, met `bron_klok_onzeker_s`. |

Vertraging en verversing bepalen hoe breed de grensvensters zijn, hoe ruim de [PV-bovengrens](../rekenregels/pv-bovengrens.md) uitvalt en hoe lang het knooppunt op een kwartier wacht voordat het [definitief](../rekenregels/index.md#voorlopig-en-definitief) wordt.

## Waarde per kwartier

Per kanaal staat in het kwartierrecord een [kanaalwaarde](records.md#kanaalwaarde): `eind`, `status`, `samples`, eventueel `mislukt`, `min`/`max`, grensmonsters of aflezingen.

- **Grensmonsters** zijn alle samples rond het einde van het kwartier, binnen 3 s plus de vertraging aan elke kant, plus het eerste sample daarbuiten aan elke kant. De rekenregels maken daaruit een interval waarin de echte stand op de kwartiergrens zeker ligt; zie [Klok en stand-intervallen](../rekenregels/standen.md).
- **Aflezingen** zijn alle aflezingen in het kwartier, voor een bron die met vertraging rapporteert. De PV-bovengrens van een Envoy komt uit de aflezingen van naburige records.
- **`eind`** is de laatste waarde in het kwartier. Ze is er voor het gemak; de rekenregels gebruiken haar niet.

Het record bevat standen, geen verschillen. Een lezer berekent de energie in een kwartier zelf, uit de grensmonsters van het begin en het einde van het kwartier.

## Kanalen in de referentiefirmware

De referentiefirmware maakt per bron deze kanalen. Bron- en kanaal-ids liggen vast in de firmware.

| Bron | Kanaal | Betekenis | Soort | Monsters |
|---|---|---|---|---|
| P1 (`dsmr5`, `dsmr4`, …) | `net_afname`, `net_teruglevering` | `energie`, richting `afname` / `teruglevering`, meetpunt `net`, in Wh | `teller` | grensmonsters; interval 1 s (DSMR 5) of 10 s (DSMR 4) |
| | `net_vermogen_afname`, `net_vermogen_teruglevering` | `vermogen` op het net, in W | `momentwaarde` | min/max |
| Growatt via Modbus (`modbus:<kaart>`) | `accu_laden`, `accu_ontladen` | `energie`, meetpunt `accu-dc`, stappen van 0,1 kWh, omslag bij 2³² | `teller` | grensmonsters |
| | `accu_soc` | `soc` in %, meetpunt `accu-dc` | `momentwaarde` | min/max |
| | `pv_dc` | `energie`, richting `productie`, meetpunt `pv-dc`, stappen van 0,1 kWh | `teller` | grensmonsters |
| | `accu_vermogen_laden`, `accu_vermogen_ontladen` | `vermogen` aan de accu, in stappen van 0,1 W | `momentwaarde` | min/max |
| Enphase Envoy (`envoy-local`) | `pv_ac` | `energie`, richting `productie`, meetpunt `pv-ac`, in Wh; vertraging 1 200 s, verversing 900 s | `teller` | aflezingen, elke 60 s |

De firmwaredocumentatie beschrijft hoe elke bron wordt uitgelezen; zie [Firmware](../firmware/index.md) en [Enphase Envoy](../firmware/envoy.md).

!!! warning "Een echt register, nooit een vaste waarde"
    Een kanaal dat niet echt gemeten is, mag nooit status `ok` krijgen. Lukt het uitlezen van bijvoorbeeld de DC-PV-teller niet, dan meldt de firmware een fout voor dat kanaal in plaats van een vaste waarde.

## Statussen

De status is een open verzameling volgens `^[a-z0-9-]{1,24}$`. **Alleen `ok` is bruikbaar**; elke andere waarde, ook een onbekende, betekent dat het kanaal in dit kwartier niet volledig te vertrouwen is.

| Status | Betekenis |
|---|---|
| `ok` | Het kanaal is het hele kwartier gemeten, zonder reset en zonder ontbrekende monsters. |
| `deels` | Het kanaal is maar een deel van het kwartier gemeten, bijvoorbeeld het eerste kwartier na een start, of een momentwaarde waarbij uitlezingen mislukten (het minimum kan dan een dal missen). |
| `ontbreekt` | Geen enkele geslaagde uitlezing in het kwartier. |
| `verouderd` | De bron gaf een waarde die niet ververst was. |
| `reset` | De teller is in dit kwartier teruggelopen. |
| `wrap` | De teller is in dit kwartier omgeslagen. |
| `auth` | De bron weigerde de toegang (bijvoorbeeld een verlopen Envoy-token). |
| `timeout` | De bron antwoordde niet op tijd. |
| `fout` | Een andere fout bij het uitlezen. |

De referentiefirmware bepaalt de status aan het eind van het kwartier per kanaal zo:

```text
als er geen geslaagde uitlezing was:
    de laatste foutstatus van de bron (auth, timeout, fout), of anders ontbreekt
anders:
    als de teller terugliep               → reset
    anders als het kwartier niet helemaal gemeten is → deels
    anders als een momentwaarde mislukte uitlezingen had → deels
    anders                                → ok
```

Het aantal geslaagde en mislukte uitlezingen staat in `samples` en `mislukt`. Een teller met 14 geslaagde en 1 mislukte uitlezing kan `ok` zijn: de grensmonsters bepalen de stand op de grens, niet het aantal uitlezingen.

### Kritiek of niet

Welke kanalen ertoe doen, hangt af van hun rol in de installatie. Een status anders dan `ok` in een **kritieke** rol maakt het kwartier ongeldig voor de correctie: de netrollen, alle accurollen en overdag de PV-velden. 's Nachts is geen enkel PV-kanaal kritiek; dan geldt PV = 0. Een storing in een hulpkanaal geeft alleen een melding. Zie [Validatie en zekerheid](../rekenregels/validatie.md).
