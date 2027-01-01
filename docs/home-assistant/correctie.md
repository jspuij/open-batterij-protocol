# Correctie in Home Assistant

De integratie berekent per kwartier hoeveel netstroom via de thuisbatterij is teruggeleverd en dus **te veel belast** is, en wat dat aan te veel betaalde energiebelasting kost. Dat gebeurt in een eigen **correctie-entry**, naast de knooppunt-entry die de kwartierwaarden leest. Deze pagina beschrijft beide modi van zo'n entry, de sensoren en de statistiek, en de beperkingen.

## Twee soorten entries

Kies bij **Instellingen → Apparaten en diensten → Integratie toevoegen → OBP** wat je wilt toevoegen:

| Soort | Wat | Zie |
|---|---|---|
| **OBP-knooppunt** | leest de kwartierwaarden van je knooppunt met een lezer-token; sensoren, statistieken en de kwartierkaart | [Integratie](index.md) |
| **Correctie te veel betaalde energiebelasting** | berekent of leest de correctie; sensoren, een statistiek en de correctiekaart | deze pagina |

Een correctie-entry heeft een **naam** (standaard *OBP correctie*; de naam wordt ook de naam van het apparaat in Home Assistant) en een **modus**:

| Modus | Wie rekent | Invoer | Controleerbaar voor een leverancier |
|---|---|---|---|
| **Knooppunt** (voorkeur) | het knooppunt | de [gecombineerde kwartieren](../knooppunt/lees-api.md#get-v1installatiesidkwartieren) van een installatie op het knooppunt | ja, de invoer zijn ondertekende OBP-records |
| **Sensoren** | Home Assistant | de 5-minutenstatistiek van eigen sensoren (netmeter, accu's, PV) | nee |

Je kunt meer correctie-entries naast elkaar hebben, bijvoorbeeld één per installatie op het knooppunt, of een modus knooppunt naast een modus sensoren om ze te vergelijken.

## Modus knooppunt

Het knooppunt combineert de kwartieren van alle meetapparaten van een installatie en rekent er de [rekenregels](../rekenregels/index.md) op toe. Home Assistant leest het resultaat alleen.

**Instellen.** Er moet een geladen knooppunt-entry zijn (anders: *Voeg eerst een OBP-knooppunt toe*). Het formulier toont alle installaties op alle geladen knooppunten als `<knooppunt>: <installatie>`. Kies er één en vul de verliesfactor voor de [maandmethode](../rekenregels/maandmethode.md) en het EB-tarief in. Per installatie op een knooppunt kan er één correctie-entry zijn. Achteraf kun je via **Configureren** alleen de verliesfactor en het EB-tarief wijzigen.

**Lezen.** Elke 5 minuten (op :x0:50 en :x5:50) en eenmaal bij het starten haalt de integratie `GET /v1/installaties/{id}/kwartieren` op, met het lezer-token van de knooppunt-entry. Ze leest vanaf het kwartier na het laatst opgeslagen definitieve kwartier. De eerste keer begint ze bij het begin van de installatie, maar niet eerder dan 31 dagen vóór 1 januari van het lopende jaar.

**Voorlopig en definitief.** Het knooppunt geeft per kwartier `status` (`voorlopig` of `definitief`) en `definitief_op`; zie [Voorlopig en definitief](../knooppunt/lees-api.md#voorlopig-en-definitief).

- Alleen **definitieve** kwartieren worden opgeslagen en tellen in de totalen en de statistiek. Een opgeslagen kwartier verandert niet meer.
- **Voorlopige** kwartieren staan apart: in de sensor *Correctie voorlopige kwartieren*, in de attributen `voorlopig_niet_meegeteld_kwh` en `voorlopige_kwartieren`, en licht in de kaart. Ze worden elke ronde opnieuw gelezen.
- Kwartieren worden op volgorde overgenomen. Na het eerste voorlopige kwartier is alles voorlopig, ook als het knooppunt een later kwartier al definitief noemt.

**Gaten in het antwoord.** Het knooppunt meldt een kwartier zonder gegevens zelf als ongeldig, met een reden. Ontbreekt een kwartier toch in het antwoord, dan slaat de integratie het niet over: vanaf dat kwartier wordt niets definitief, de melding staat in het attribuut `fout` en in het logboek, en de volgende ronde leest opnieuw vanaf het ontbrekende kwartier.

**Onvolledig resultaat.** Een kwartier dat geldig heet maar geen volledig resultaat heeft (afname, teruglevering, correctie, netlading of naar_net ontbreekt), telt als ongeldig met reden `onvolledig` en geeft geen correctie.

**Knooppunt niet bereikbaar.** Is de knooppunt-entry bij het starten nog niet geladen, dan wacht de correctie-entry tot dat wel zo is. Bestaat de knooppunt-entry niet meer, dan start de correctie-entry niet. Fouten tijdens het lezen (knooppunt onbereikbaar, installatie verdwenen of nog zonder beschrijving) komen in het attribuut `fout`; de volgende ronde probeert het opnieuw.

## Modus sensoren

Home Assistant rekent zelf, uit de 5-minutenstatistiek van sensoren die je kiest. Dat is handig zolang het meetkastje de P1-poort en de batterij nog niet zelf leest. De uitkomst is **voorlopig**: bruikbaar om de orde van grootte te zien en de rekenregels op echte data te proberen, niet als bewijs.

!!! warning "Niet controleerbaar voor een leverancier"
    De tellers en de SoC komen uit de recorder van Home Assistant, niet uit ondertekende OBP-records. Een energieleverancier kan deze berekening dus niet nagaan. Alleen PV-standen van een AC-veld kunnen uit OBP-records komen. Zie [Validatie en zekerheid](../rekenregels/validatie.md).

Het formulier heeft drie soorten stappen: de netmeter, daarna één stap per accu en één per PV-veld.

### Netmeter

| Veld | Betekenis |
|---|---|
| Netafname | één of meer energietellers van de netmeter, opgeteld (bijvoorbeeld `sensor.p1_afname_tarief_1` en `sensor.p1_afname_tarief_2`) |
| Netteruglevering | idem voor teruglevering (`sensor.p1_teruglevering_tarief_1`, …) |
| Levensteken | een entiteit die minstens elke minuut verandert en in de recorder staat, bijvoorbeeld de tijdstempel van het laatste P1-telegram (`sensor.p1_tijdstip`) |
| Aansluitwaarde | maximaal netvermogen in W, voor de controle `te-groot` (standaard 17 250 W = 3 × 25 A × 230 V) |
| Aantal accu's | 1 tot en met 8 |
| Aantal PV-velden | 0 tot en met 8 |
| Verliesfactor maandmethode | alleen voor de vergelijking met de [maandmethode](../rekenregels/maandmethode.md) (standaard 1,10) |
| Energiebelasting per kWh | tarief incl. btw voor de bedragen (standaard € 0,1065: het tarief voor 2027 in de eerste schijf, € 0,0880 excl. btw). Pas het aan als de factuur van je leverancier een ander tarief noemt. |

### Accu

Per accu:

| Veld | Betekenis |
|---|---|
| Merk/model (preset) | uit de η-tabel van de integratie; bepaalt het rendement bij AC-koppeling (zie hieronder) |
| Koppeling | **DC**: achter een hybride omvormer. **AC**: een accu met een eigen omvormer aan de AC-kant |
| Geladen, Ontladen | energietellers van de accu; bij een hybride omvormer de DC-tellers (`sensor.batterij_geladen_totaal`, `sensor.batterij_ontladen_totaal`) |
| Laadtoestand (SoC) | sensor in % (`sensor.batterij_soc`) |
| Capaciteit | de capaciteit **waarop de SoC is gebaseerd**, in kWh: bruto capaciteit × SOH als het batterijmanagement de SoC als percentage van de bruto capaciteit meldt |
| SoC-reserve | de laagste SoC waaronder de accu in de praktijk niet ontlaadt (standaard 10 %); netstroom onder die grens telt niet in de pot |
| Resolutie SoC | de stap van de SoC in procentpunt (standaard 1) |
| Ontlaadvermogen | maximaal AC-ontlaadvermogen in W; voor de vervalregel, de marges en `te-groot` |
| Laadvermogen | maximaal laadvermogen in W; leeg = gelijk aan het ontlaadvermogen. Bij een hybride omvormer kan laden uit DC-panelen hoger liggen |
| Uitleesinterval tellers | hoe vaak de integratie van je omvormer de tellers bijwerkt, in s (standaard 60; cloudkoppelingen vaak 300–900). Te laag ingesteld geeft een te hoge correctie |
| Resolutie tellers | kleinste stap van de tellers in Wh: 100 bij 0,1 kWh, 1 000 bij 1 kWh (standaard 100) |

**Presets.** De keuzelijst bevat de merken en modellen uit de η-tabel van de integratie, plus *Onbekend merk*. Elke keuze toont de η en \(\eta_d\) die bij AC-koppeling gelden, en of die uit de tabel komen of de terugval zijn. Een merk zonder datasheetwaarde krijgt de terugval (\(\eta = 0{,}85\), \(\eta_d = 0{,}92\)). Bij DC-koppeling is het rendement altijd 1; zie [Rendement](../rekenregels/index.md#rendement).

### PV-veld

Per PV-veld:

| Veld | Betekenis |
|---|---|
| Koppeling | **DC**: panelen aan de DC-kant van een hybride omvormer. **AC**: panelen met een eigen omvormer (bijvoorbeeld micro-omvormers met een Envoy) |
| Teller | energieteller van het veld. DC: overdag kritiek. AC: optioneel, terugval als er geen OBP-records zijn (`sensor.envoy_productie_totaal`) |
| Knooppunt | alleen AC: een knooppunt-entry waarvan de OBP-records kanaal `pv_ac` hebben. Meerdere apparaten met `pv_ac` worden opgeteld, alleen voor kwartieren die bij allemaal bekend zijn |
| Nominaal vermogen | maximaal vermogen van het veld in W |
| Rapportagevertraging \(L\) | alleen AC: hoe ver de teller achterloopt, in minuten (Envoy: 20; 0 voor een teller die direct bijwerkt) |
| Verversingsinterval | alleen AC: hoe vaak de teller ververst, in minuten (Envoy: 15; 0 voor direct) |
| Uitleesinterval, resolutie | alleen DC: zoals bij de accutellers (standaard 60 s en 1 Wh) |

- Een **DC-veld** heeft altijd een nominaal vermogen nodig, ook met een teller: het begrenst de uitleesmarge van de teller. Een DC-veld kan geen knooppunt hebben.
- Een **AC-veld** zonder teller en zonder knooppunt heeft een nominaal vermogen nodig; anders zou PV als 0 tellen en de correctie te hoog worden.

### Controles bij het opslaan

- Tellers moeten bestaan, een energie-eenheid hebben (Wh, kWh, MWh, MJ of GJ) en `state_class: total` of `total_increasing`, anders maakt de recorder geen `sum`.
- De SoC moet in % zijn en `state_class: measurement` hebben.
- Netafname, teruglevering, levensteken, de accutellers, de SoC, de capaciteit en het ontlaadvermogen zijn verplicht.
- Bestaan de gekozen sensoren bij het starten (nog) niet, dan wacht de entry tot ze er zijn.

Via **Configureren** doorloop je dezelfde stappen opnieuw, met de huidige waarden ingevuld. Een wijziging herlaadt de entry. Al opgeslagen definitieve kwartieren veranderen niet. Is de knooppunt-entry van een AC-veld op dat moment niet geladen, dan blijft de koppeling in het formulier staan met een melding; bestaat die entry niet meer, dan moet je het veld leegmaken of een ander knooppunt kiezen.

### Uitlezen uit de 5-minutenstatistiek

De integratie leest de **5-minutenstatistiek** van de recorder, niet de ruwe toestanden. Een kwartier \(q\) bestaat uit drie blokken van 5 minuten.

- Voor een teller is de stand op een kwartiergrens de `sum` aan het eind van het laatste blok vóór die grens. Alle drie de blokken van \(q\) moeten er zijn, anders kan er een herstart tussen zitten die Home Assistant niet ziet. Tellerresets die Home Assistant zelf afhandelt, zitten al in `sum`.
- Voor de SoC geldt de laagste `min` van de drie blokken. Een lagere SoC geeft een lagere bovengrens voor de pot; dat is de voorzichtige kant.
- Kwartieren zijn UTC-uitgelijnd op 900 s; in Nederland valt dat samen met de lokale kwartieren.

### Rekenen

De berekening volgt de [pot-methode](../rekenregels/index.md#pot-per-accu): netstroom die een accu in gaat komt in een pot, ontlading naar het huis haalt eerst netstroom uit de pot, en alleen wat uit de pot naar het net gaat telt als correctie. De 5-minutenstatistiek heeft geen grensmonsters zoals OBP-records; de [stand-intervallen](../rekenregels/standen.md#stand-intervallen) worden daarom uit de statistiek en de instellingen gemaakt:

| Grootheid | Interval op een kwartiergrens |
|---|---|
| netafname, teruglevering | exact: de stand aan het eind van het blok vóór de grens. Het levensteken bewaakt dat de netmeter bijwerkt |
| accutellers | van die stand tot die stand + resolutie + vermogen × uitleesinterval / 3600 (laadvermogen voor de laadteller, ontlaadvermogen voor de ontlaadteller) |
| DC-PV-teller | van die stand tot die stand + resolutie + nominaal vermogen × uitleesinterval / 3600 |
| AC-PV | de [bovengrens](../rekenregels/pv-bovengrens.md#ac-veld-met-vertraging-envoy) uit de stand vóór \(q\) en de stand aan het eind van \(q+k\), eerst uit OBP-records, dan uit de teller in Home Assistant, anders het nominale vermogen × 0,25 h |
| SoC | de laagste waarde van de drie blokken, min wat de SoC in één uitleesinterval kan dalen: ontlaadvermogen × uitleesinterval / 3600 / capaciteit, in procentpunt (niet onder 0) |

De [telescopische afvoer](../rekenregels/standen.md#telescopische-afvoer) voorkomt dat de marge op de ontlaadteller zich over de kwartieren opstapelt. Daarna gelden de rekenregels zoals beschreven: een pot per accu, de [SoC-cap](../rekenregels/index.md#de-soc-cap) met reserve en SoC-resolutie, het rendement uit de η-tabel en de [vervalregel](../rekenregels/index.md#ongeldig-kwartier-de-vervalregel). Nacht volgt uit de [zonnestand boven Nederland](../rekenregels/pv-bovengrens.md#dag-en-nacht).

Dat geldt voor elk aantal accu's, ook voor één DC-accu (rendement 1), en ook voor een correctie die nog in de opties van een knooppunt-entry staat.

Verandert het aantal accu's, dan begint elke pot opnieuw op 0, met de cap na ongeldig: de nieuwe accurol kan een andere fysieke accu zijn.

### Ongeldige kwartieren

Een ongeldig kwartier geeft correctie 0 en de [vervalregel](../rekenregels/index.md#ongeldig-kwartier-de-vervalregel). Bij het volgende geldige kwartier wordt de pot eerst begrensd op wat de SoC toelaat.

| Reden | Wanneer |
|---|---|
| `ha-down` | het levensteken is meer dan 120 s niet veranderd. Het kwartier dat de onderbreking raakt **en het kwartier erna** zijn ongeldig: na een herstart kan de recorder de blokken van de stilstand met een vlakke stand vullen |
| `onbeschikbaar` | een kritieke entiteit was `unavailable` of `unknown` in het kwartier of in het laatste blok ervoor |
| `ontbreekt` | een blok zonder statistiek bij een kritieke bron |
| `teller-terug` | een teller liep terug |
| `te-groot` | een kwartierverschil groter dan aansluitwaarde of accuvermogen × factor × 0,25 h toelaat (factor 1,1 voor DC, 1,0 voor AC) |
| `soc` | een SoC buiten 0–100 % |
| `config` | een DC-PV-veld zonder nominaal vermogen, overdag |

**Kritiek** zijn de netmetertellers, de accutellers en de SoC's, en overdag de DC-PV-tellers. Staat het levensteken niet in de recorder (uitgesloten of uitgeschakeld), dan rekent de integratie niet verder en meldt ze dat in het attribuut `fout` en in het logboek. De kwartieren worden berekend zodra het levensteken wel wordt opgeslagen.

### Planning: voorlopig en definitief

- De berekening draait elke 5 minuten (op :x0:40 en :x5:40) en eenmaal bij het starten.
- Een ronde verwerkt alle kwartieren vanaf het eerste kwartier dat nog niet definitief is, tot het laatste kwartier waarvan alle drie de blokken in de statistiek staan.
- De AC-PV-grens van kwartier \(q\) gebruikt de stand aan het eind van \(q+k\), met \(k = \lceil (L + \text{verversing}) / 15\ \text{min} \rceil\), de grootste \(L\) en de grootste verversing over de AC-velden. Bij een Envoy (\(L = 20\), verversing 15) is \(k = 3\).
- Een kwartier wordt **definitief** na de termijn uit de [rekenregels](../rekenregels/index.md#voorlopig-en-definitief): \(\lceil (L + \text{verversing}) / 900\ \text{s} \rceil \times 900 + 900 + 600\) s na het einde van \(q\), ten hoogste 48 uur. Netmeter en accutellers hebben geen vertraging; zonder AC-veld is de termijn dus 25 minuten, bij een Envoy (\(L = 20\), verversing 15) 70 minuten na het einde van \(q\). Bovendien pas vanaf de tweede ronde nadat Home Assistant draait, zodat de recorder eerst zijn inhaalronde heeft gedaan. Kwartieren worden op volgorde definitief.
- Kwartieren die nog niet definitief zijn, zijn **voorlopig**. Ze worden elke ronde opnieuw berekend vanaf de pot van het laatste definitieve kwartier, en tellen in deze modus mee in de totalen (attribuut `waarvan_voorlopig_kwh`).
- Definitieve kwartieren worden niet meer herberekend. Komen er later alsnog OBP-records binnen, dan blijft het resultaat staan; het gebruikte toen de terugval of de nominale grens en is dus voorzichtig.

### Proefreeks vóór 1 januari 2027

Tot en met 2026 valt alle teruglevering onder de salderingsregeling; de correctie is pas vanaf 2027 relevant.

- De echte reeks begint op **2027-01-01 00:00 lokale tijd** met een lege pot.
- Daarvoor loopt een **proefreeks**, vanaf het eerste kwartier waarvoor een kritieke bron 5-minutenstatistiek heeft (zo ver als de recorder die bewaart, hooguit 62 dagen terug). Ook die begint met een lege pot. Kwartieren waarin een andere kritieke bron nog geen statistiek heeft, zijn ongeldig (`ontbreekt`).
- Proefkwartieren zijn gemarkeerd (`proef`). Ze tellen niet mee in de totalen van 2027, omdat die per kalendermaand en kalenderjaar worden opgeteld.

## Sensoren

De sensoren van een correctie-entry horen bij een eigen apparaat met de naam van de entry. De entity-ID's zijn vast; een tweede correctie-entry krijgt dezelfde namen met een achtervoegsel (`_2`, …).

| Entiteit | Naam | Waarde |
|---|---|---|
| `sensor.obp_correctie_vandaag` | Correctie vandaag | te veel belaste energie vandaag (Wh, getoond in kWh) |
| `sensor.obp_correctie_maand` | Correctie deze maand | idem, deze kalendermaand |
| `sensor.obp_correctie_jaar` | Correctie dit jaar | idem, dit kalenderjaar |
| `sensor.obp_correctie_maand_maandmethode` | Correctie deze maand (maandmethode) | de [maandmethode](../rekenregels/maandmethode.md) ter vergelijking: \(\min(\Sigma\text{nl},\ f \times \Sigma\text{bn})\) |
| `sensor.obp_eb_teveel_maand` | Te veel betaalde energiebelasting deze maand | correctie × EB-tarief (EUR) |
| `sensor.obp_eb_teveel_jaar` | Te veel betaalde energiebelasting dit jaar | idem, dit jaar |
| `sensor.obp_pot_netstroom` | Netstroom in batterij (G) | de huidige pot, bij meer accu's de som (Wh) |
| `sensor.obp_correctie_voorlopig` | Correctie voorlopige kwartieren | alleen modus knooppunt: de correctie van de kwartieren die nog voorlopig zijn en nog niet meetellen |

Wat de totalen bevatten, verschilt per modus:

| Modus | In de totalen | Voorlopig |
|---|---|---|
| knooppunt | alleen definitieve kwartieren | apart: sensor *Correctie voorlopige kwartieren* en attribuut `voorlopig_niet_meegeteld_kwh` |
| sensoren | definitieve en voorlopige kwartieren | attribuut `waarvan_voorlopig_kwh` |

Attributen:

- bij alle sensoren: `laatste_definitief` (begin van het laatste definitieve kwartier) en `fout` (de laatste fout, anders leeg);
- bij de periodesensoren daarnaast: `nacht_kwh` en `dag_kwh` (de correctie gesplitst naar nacht en dag), `netlading_kwh`, `batterij_naar_net_kwh`, `maandmethode_kwh` (per kalendermaand berekend en opgeteld, ook bij dag en jaar), `ongeldige_kwartieren`, `kwartieren`, `proef` en `eb_per_kwh`; in modus knooppunt ook `voorlopige_kwartieren`;
- bij *Correctie voorlopige kwartieren*: `kwartieren`.

De nachtcorrectie is het sterkste deel: wat 's nachts teruggaat, kan niet van de zonnepanelen komen. Zie [Zekerheidsniveaus](../rekenregels/validatie.md#zekerheidsniveaus).

## Statistiek

Elke correctie-entry schrijft haar correctie als externe uurstatistiek `obp:obp_<naam>` (Wh, met cumulatieve som), met alleen **definitieve** kwartieren, op het uur waarin ze vallen. Gebruik die in een statistiekgrafiek, bijvoorbeeld voor een overzicht per dag of maand.

| Modus | Naam van de statistiek |
|---|---|
| knooppunt | `obp:obp_correctie_<installatie>` |
| sensoren | `obp:obp_correctie` |

Is die naam al in gebruik door een andere entry, of staat hij al in de recorder (bijvoorbeeld van een verwijderde entry), dan volgt `…_2`, `…_3`. Zo begint een nieuwe correctie nooit in de reeks van een andere.

Een correctie in de opties van een knooppunt-entry schrijft ook naar `obp:obp_correctie`.

Definitieve kwartieren staan per maand in de opslag van Home Assistant (`.storage/obp.<sleutel>.correctie.<JJJJ-MM>`, met `<sleutel>` de entry-id). De pot na een herstart volgt uit het laatste definitieve kwartier.

### Herberekening na een wijziging van de rekenregels

De opslag van een correctie in modus sensoren (en van een correctie in een knooppunt-entry) bevat een kenmerk van de rekenregels waarmee de kwartieren zijn berekend. Start de integratie met andere regels dan in de opslag staan, of ontbreekt het kenmerk, dan:

1. laadt ze de opgeslagen kwartieren niet en rekent ze alles opnieuw, vanaf het vroegste kwartier in de 5-minutenstatistiek (zie [Proefreeks](#proefreeks-voor-1-januari-2027));
2. zijn die kwartieren eerst voorlopig, zoals na elke start;
3. vervangt ze bij de eerste ronde met definitieve kwartieren de maandbestanden, wist ze de statistiek en schrijft ze hem opnieuw, met een som die vanaf 0 oploopt;
4. slaat ze daarna pas het nieuwe kenmerk op. Valt Home Assistant er tussenin uit, dan begint de herberekening bij de volgende start opnieuw.

De naam van de statistiek blijft gelijk, dus het energiedashboard en grafieken blijven dezelfde reeks tonen, nu met de nieuwe uitkomsten. Een volgende start rekent niet opnieuw.

## Correctie in een knooppunt-entry verplaatsen

Een knooppunt-entry kan zelf ook een correctie bevatten, in haar opties (modus sensoren met één DC-accu). Die rekent met dezelfde rekenregels als een correctie-entry: één DC-accu, de netmeter en één AC-veld met de `pv_ac`-records van de knooppunt-entry. Zo'n correctie kan worden verplaatst naar een eigen correctie-entry: **knooppunt-entry → Configureren → Naar een eigen correctie-entry**. **Instellingen wijzigen** in hetzelfde menu past de correctie aan zonder haar te verplaatsen.

- De nieuwe correctie-entry (modus sensoren) neemt de instellingen over: de netmeter, één DC-accu, een DC-PV-veld als er een DC-PV-teller was, en één AC-veld dat de `pv_ac`-records van de knooppunt-entry gebruikt.
- Entity-ID's, unique_id's, het apparaat, de opgeslagen kwartieren en de statistiek `obp:obp_correctie` blijven gelijk. Dashboards en grafieken blijven dus werken.
- Daarna heeft de knooppunt-entry geen correctie-opties meer. De correctie kan er niet opnieuw aan, want dan zouden twee correcties dezelfde opslag en statistiek beschrijven.
- Mislukt het verplaatsen, dan wordt het teruggedraaid: de correctie draait door in de knooppunt-entry en de reden staat in het logboek.
- Open je later **Configureren** bij de nieuwe correctie-entry, dan vraagt het formulier bij een DC-PV-veld het nominale vermogen.

## Beperkingen

- **Modus sensoren is niet controleerbaar.** De invoer komt uit Home Assistant en niet uit de bewijsketen.
- **Statistiekcorrecties tellen mee.** Modus sensoren rekent met de `sum` van de 5-minutenstatistiek. Pas je die statistiek achteraf aan (**Ontwikkelaarshulpmiddelen → Statistiek**), dan telt die aanpassing mee in de kwartieren die nog niet definitief zijn; al opgeslagen definitieve kwartieren veranderen niet. Alleen grote fouten vangt de controle `te-groot` af.
- **Geen minuutregel.** Een verfijning per minuut heeft P1-data per minuut nodig.
- **Nacht uit de zonnestand.** Ook modus sensoren gebruikt de zonnestand en geen weerdata.
- **P1 in plaats van P4.** De kwartierwaarden van de netbeheerder (P4) worden nog niet gebruikt.

## Zie ook

- [Rekenregels: correctie (pot-methode)](../rekenregels/index.md)
- [Klok en stand-intervallen](../rekenregels/standen.md)
- [Dag, nacht en PV-bovengrens](../rekenregels/pv-bovengrens.md)
- [Maandmethode ter vergelijking](../rekenregels/maandmethode.md)
- [Kaarten](kaarten.md#obp-correctie-card)
