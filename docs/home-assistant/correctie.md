# Voorlopige correctie in Home Assistant

De integratie kan per kwartier berekenen hoeveel netstroom via de thuisbatterij is teruggeleverd en dus **te veel belast** is, en wat dat aan te veel betaalde energiebelasting kost. Zolang het meetkastje de P1-poort en de batterij nog niet zelf leest, komen die gegevens uit Home Assistant. De uitkomst is daarom **voorlopig**: bruikbaar om de orde van grootte te zien en de rekenregels op echte data te testen, niet als bewijs.

!!! warning "Niet controleerbaar voor een leverancier"
    De P1-tellers, de batterijtellers en de SoC komen hier uit de recorder van Home Assistant, niet uit ondertekende OBP-records. Een energieleverancier kan deze berekening dus niet nagaan. Alleen de PV-standen komen (als ze er zijn) uit OBP-records. Zie [Validatie en zekerheid](../rekenregels/validatie.md).

!!! info "Gepland"
    Als de firmware de P1-poort en de Growatt zelf leest, komt de correctie uit OBP-records en kanaalwaarden van het knooppunt. De rekenregels worden dan ook in een aparte controlebibliotheek gebouwd; deze Python-versie en haar testvectoren dienen daarvoor als referentie.

## Wat er berekend wordt

De berekening volgt de **pot-methode**. Netstroom die de batterij in gaat, komt in een pot \(G\); batterijstroom die naar het net gaat, telt als correctie zolang er netstroom in de pot zit. Ontlading naar het huis haalt eerst netstroom uit de pot. De pot kan nooit meer bevatten dan de batterij boven de reserve kan bevatten.

In het kort, per geldig kwartier:

\[
\begin{aligned}
\text{netlading} &= \min\bigl(\text{afname},\ \max(0,\ \Delta\text{geladen} - \text{pv})\bigr)\\
\text{naar\_net} &= \min\bigl(\Delta\text{ontladen},\ \max(0,\ \text{teruglevering} - \text{pv})\bigr) - \varepsilon\\
G &\leftarrow \max(0,\ G - \text{huisdeel}), \quad \text{correctie} = \min(\text{naar\_net},\ G), \quad G \leftarrow G - \text{correctie}\\
G &\leftarrow \min\bigl(G + \text{netlading},\ \max(0,\ \text{soc}_{\min} - \text{reserve}) \times \text{capaciteit}\bigr)
\end{aligned}
\]

De volledige regels, de marge \(\varepsilon\), de vervalregel voor ongeldige kwartieren en de onderbouwing staan bij de [rekenregels](../rekenregels/index.md). De PV-bovengrens staat bij [PV-bovengrens](../rekenregels/pv-bovengrens.md), de maandmethode bij [Maandmethode](../rekenregels/maandmethode.md).

## Bronnen uit Home Assistant

| Grootheid | Soort entiteit | Voorbeeld |
|---|---|---|
| afname | één of meer energietellers van de P1-meter (worden opgeteld) | `sensor.p1_afname_tarief_1`, `sensor.p1_afname_tarief_2` |
| teruglevering | één of meer energietellers van de P1-meter | `sensor.p1_teruglevering_tarief_1`, `sensor.p1_teruglevering_tarief_2` |
| batterij geladen | energieteller geladen (bij een hybride omvormer de DC-teller) | `sensor.batterij_geladen_totaal` |
| batterij ontladen | energieteller ontladen (bij een hybride omvormer de DC-teller) | `sensor.batterij_ontladen_totaal` |
| SoC | laadtoestand in % | `sensor.batterij_soc` |
| levensteken | een entiteit die minstens elke minuut verandert en in de recorder staat, bijvoorbeeld de tijdstempel van het laatste P1-telegram | `sensor.p1_tijdstip` |
| PV op DC (optioneel) | energieteller van panelen aan de DC-kant van de omvormer | `sensor.omvormer_pv_dc_totaal` |
| AC-PV (optioneel) | lifetime-teller van een AC-omvormer in Home Assistant (bv. de Envoy-integratie) | `sensor.envoy_productie_totaal` |

De tellers moeten energiesensoren met langetermijnstatistiek zijn (een energie-eenheid en `state_class: total_increasing` of `total`); de SoC een sensor in % met `state_class: measurement`. Het optiescherm controleert dat en weigert andere entiteiten. Afname, teruglevering, geladen, ontladen, SoC en (als ingesteld) PV op DC zijn **kritiek**: ontbreekt er één, dan is het kwartier ongeldig.

De AC-opbrengst van de zonnepanelen komt uit de OBP-records van de Envoy (kanaal `pv_ac`, status `ok` of `deels`). Voor kwartieren waarvoor die er niet zijn, gebruikt de integratie de PV-terugval.

### Uitlezen uit de 5-minutenstatistiek

De integratie leest de **5-minutenstatistiek** van de recorder, niet de ruwe toestanden. Een kwartier \(q\) bestaat uit drie blokken van 5 minuten.

- Voor een teller is het kwartierverschil `sum` aan het eind van blok 3 van \(q\) min `sum` aan het eind van blok 3 van \(q-1\). Alle drie de blokken van \(q\) moeten er zijn, anders kan er een herstart tussen zitten die Home Assistant niet ziet. Tellerresets die Home Assistant zelf afhandelt, zitten al in `sum`.
- Voor de SoC geldt de laagste `min` van de drie blokken. Een lagere SoC geeft een lagere bovengrens voor \(G\); dat is de voorzichtige kant.
- Kwartieren zijn UTC-uitgelijnd op 900 s; in Nederland valt dat samen met de lokale kwartieren.

### Onderbrekingen

Na een herstart kan de recorder de blokken van de stilstand vullen met een vlakke stand. Daarom zoekt de integratie onderbrekingen in de states-tabel:

| Reden | Wanneer |
|---|---|
| `ha-down` | het levensteken is meer dan 120 s niet veranderd. Het kwartier dat de onderbreking raakt **en het kwartier erna** zijn ongeldig |
| `onbeschikbaar` | een kritieke entiteit was `unavailable` of `unknown` in het kwartier of in het laatste blok ervoor |

Staat het levensteken niet in de database (uitgesloten van de recorder of uitgeschakeld), dan rekent de integratie niet verder en meldt ze dat in het attribuut `fout` en in het logboek. De kwartieren worden berekend zodra het levensteken wel wordt opgeslagen. Daarnaast is een kwartier ongeldig bij `ontbreekt` (een blok zonder statistiek), `teller-terug` (een teller liep terug), `te-groot` (een stap groter dan aansluitwaarde of batterijvermogen in 16 minuten toelaat) of `soc` (SoC buiten 0–100 %).

Een ongeldig kwartier geeft correctie 0. De pot daalt dan met het maximale ontlaadvermogen × 1,1 × 0,25 h, en bij het volgende geldige kwartier wordt hij eerst begrensd op wat de SoC toelaat.

## Opties

De opties open je via **Configureren** bij de integratie. Een wijziging herlaadt de integratie.

| Optie | Eenheid | Betekenis |
|---|---|---|
| Correctie berekenen | aan/uit | zet de berekening aan of uit |
| Netafname | entiteiten | tellers voor afname, worden opgeteld (bv. tarief 1 en 2) |
| Netteruglevering | entiteiten | tellers voor teruglevering, worden opgeteld |
| Batterij geladen | entiteit | teller geladen energie (hybride: DC-teller) |
| Batterij ontladen | entiteit | teller ontladen energie (hybride: DC-teller) |
| Laadtoestand (SoC) | entiteit | SoC in % |
| Levensteken | entiteit | voor het herkennen van onderbrekingen; moet in de recorder staan |
| PV op DC | entiteit, optioneel | wordt bij de PV-bovengrens opgeteld; kritiek als ingesteld |
| AC-PV | entiteit, optioneel | teller van een AC-omvormer in Home Assistant, gebruikt als OBP-records ontbreken |
| Capaciteit | kWh | de capaciteit **waarop de SoC is gebaseerd**: bruto capaciteit × SOH als de omvormer de SoC als percentage van de bruto capaciteit meldt |
| SoC-reserve | % | de laagste SoC waaronder de batterij niet ontlaadt; netstroom onder die grens telt niet in de pot |
| Maximaal ontlaadvermogen | W | voor de vervalregel, de marge \(\varepsilon\) en de controle `te-groot` |
| Maximaal laadvermogen | W | voor de controle `te-groot`; bij een hybride omvormer kan laden uit DC-panelen hoger liggen dan het ontlaadvermogen |
| Aansluitwaarde | W | maximaal netvermogen, voor de controle `te-groot` (bijvoorbeeld 3 × 25 A × 230 V = 17 250 W) |
| Nominaal vermogen AC-PV | W | maximaal AC-vermogen van de panelen; bovengrens als er geen bruikbare PV-stand is. 0 als er geen AC-PV is |
| Uitleesinterval batterijtellers | s | hoe vaak de integratie van je omvormer de tellers bijwerkt; cloudkoppelingen vaak 300–900 s. Bepaalt de marge \(\varepsilon\): te laag ingesteld geeft een te hoge correctie |
| Resolutie batterijtellers | Wh | kleinste stap van de tellers: 100 bij 0,1 kWh, 1 000 bij 1 kWh |
| Rapportagevertraging AC-PV \(L\) | min | hoe ver de AC-PV-teller achterloopt (Envoy: 20; 0 voor een teller die direct bijwerkt) |
| Verversingsinterval AC-PV | min | hoe vaak de AC-PV-teller ververst (Envoy: 15; 0 voor direct) |
| Verliesfactor maandmethode \(f\) | — | alleen voor de vergelijking met de maandmethode |
| Energiebelasting per kWh | € incl. btw | tarief voor de bedragen; standaard € 0,1065 (het tarief voor 2027) |

!!! warning "Vul je eigen waarden in"
    De correctie staat standaard uit en heeft geen standaardbronnen. Kies alle kritieke entiteiten en vul capaciteit, vermogens en het nominale AC-PV-vermogen in; zolang die ontbreken verschijnen er geen correctiesensoren en staat er een melding in het logboek.

!!! note "Eén batterij en één DC-PV-teller"
    Deze versie rekent met één batterij (één paar tellers en één SoC) en één DC-PV-teller. Meerdere batterijen, vermogenssensoren zonder teller en AC-gekoppelde batterijen volgen met OBP v1.

!!! note "Capaciteit en bedrijfsgrenzen"
    Laad je de batterij in de praktijk tot bijvoorbeeld 93 % en af en toe tot 100 % om te balanceren, dan verandert dat niets aan de instelling: de bovengrens volgt de werkelijke SoC. Kies voor de SoC-reserve liever een paar procent boven de hardwaregrens; een hogere reserve maakt de correctie kleiner, dus voorzichtiger.

## Planning: voorlopig en definitief

- De berekening draait elke 5 minuten (op :x0:40 en :x5:40) en eenmaal bij het starten.
- Een run verwerkt alle kwartieren vanaf het eerste kwartier dat nog niet definitief is, tot het laatste kwartier waarvan alle drie de blokken in de statistiek staan.
- De PV-bovengrens van kwartier \(q\) gebruikt de Envoy-stand van \(q+k\), met \(k = \lceil (L + 15\ \text{min}) / 15\ \text{min} \rceil\) (bij \(L = 20\) min is \(k = 3\)).
- Een kwartier wordt **definitief** zodra de stand van \(q+k\) afgelezen had kunnen zijn: 10 minuten na het einde van \(q+k\), dus bij \(k = 3\) ongeveer 70 minuten na het begin van \(q\). Bovendien pas na de tweede run sinds Home Assistant draait, zodat de recorder eerst zijn inhaalronde heeft gedaan.
- Kwartieren die nog niet definitief zijn, zijn **voorlopig**. Ze worden bij elke run opnieuw berekend vanaf de pot van het laatste definitieve kwartier.
- Definitieve kwartieren worden niet meer herberekend. Komen er later alsnog OBP-records binnen, dan blijft het resultaat staan; het gebruikte toen de terugval of de nominale grens en is dus voorzichtig.

Definitieve kwartieren staan per maand in de opslag van Home Assistant (`.storage/obp.<entry_id>.correctie.<JJJJ-MM>`). De pot na een herstart volgt uit het laatste definitieve kwartier.

## Proefreeks vóór 1 januari 2027

Tot en met 2026 valt alle teruglevering onder de salderingsregeling; de correctie is pas vanaf 2027 relevant.

- De echte reeks begint op **2027-01-01 00:00 lokale tijd** met \(G = 0\).
- Daarvoor loopt een **proefreeks**, vanaf het eerste kwartier waarvoor alle kritieke bronnen 5-minutenstatistiek hebben (zo ver als de recorder die bewaart, hooguit 31 dagen terug). Ook die begint met \(G = 0\).
- Proefkwartieren zijn gemarkeerd (`proef`). Ze tellen niet mee in de totalen van 2027, omdat die per kalendermaand en kalenderjaar worden opgeteld.

## Sensoren

De correctiesensoren horen bij het apparaat *OBP correctie* en hebben vaste entity-ID's:

| Entiteit | Naam | Waarde |
|---|---|---|
| `sensor.obp_correctie_vandaag` | Correctie vandaag | te veel belaste energie vandaag (Wh, getoond in kWh) |
| `sensor.obp_correctie_maand` | Correctie deze maand | idem, deze kalendermaand |
| `sensor.obp_correctie_jaar` | Correctie dit jaar | idem, dit kalenderjaar |
| `sensor.obp_correctie_maand_maandmethode` | Correctie deze maand (maandmethode) | de maandmethode ter vergelijking: \(\min(\Sigma\text{nl},\ f \times \Sigma\text{bn})\) |
| `sensor.obp_eb_teveel_maand` | Te veel betaalde energiebelasting deze maand | correctie × EB-tarief (EUR) |
| `sensor.obp_eb_teveel_jaar` | Te veel betaalde energiebelasting dit jaar | idem, dit jaar |
| `sensor.obp_pot_netstroom` | Netstroom in batterij (G) | de huidige pot (Wh) |

De totalen bevatten ook de voorlopige kwartieren. Attributen:

- bij alle sensoren: `laatste_definitief` (begin van het laatste definitieve kwartier) en `fout` (de laatste fout van de berekening, anders leeg);
- bij de periodesensoren daarnaast: `nacht_kwh`, `dag_kwh` (de correctie gesplitst naar nacht en dag), `netlading_kwh`, `batterij_naar_net_kwh`, `maandmethode_kwh` (per kalendermaand berekend en opgeteld, ook bij dag en jaar), `ongeldige_kwartieren`, `kwartieren`, `waarvan_voorlopig_kwh`, `proef` en `eb_per_kwh`.

Een kwartier is *nacht* als de zon op begin, midden en einde lager staat dan −3°, berekend vanaf de locatie van Home Assistant. Dan is de PV-bovengrens 0.

## Statistiek `obp:obp_correctie`

De integratie schrijft de correctie ook als externe uurstatistiek `obp:obp_correctie` (Wh, met cumulatieve som). Daarin staan alleen **definitieve** kwartieren, op het uur waarin ze vallen. Je kunt die statistiek in een statistiekgrafiek gebruiken, bijvoorbeeld voor een overzicht per dag of maand.

## Beperkingen

- **Niet controleerbaar.** De invoer komt uit Home Assistant en niet uit de bewijsketen (zie boven).
- **Handmatige statistiekcorrecties** in Home Assistant verschuiven `sum` van een teller. Alleen grote fouten vangt de controle `te-groot` af.
- **Geen minuutregel.** De verfijning per minuut heeft P1-data per minuut nodig en komt pas met de P1-bron in de firmware.
- **Nacht uit de zonnestand.** De voorlopige versie gebruikt de zonnehoogte in plaats van weerdata.
- **P1 in plaats van P4.** De kwartierwaarden van de netbeheerder (P4) worden nog niet gebruikt.

## Zie ook

- [Rekenregels: correctie (pot-methode)](../rekenregels/index.md)
- [PV-bovengrens](../rekenregels/pv-bovengrens.md)
- [Maandmethode ter vergelijking](../rekenregels/maandmethode.md)
- [Kaarten](kaarten.md#obp-correctie-card)
