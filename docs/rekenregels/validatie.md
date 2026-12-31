# Validatie en zekerheid

Een correctie is alleen verdedigbaar als de meetdata eronder klopt. OBP toetst daarom elk kwartier aan harde validatieregels en splitst de uitkomst naar zekerheidsniveau. Deze pagina beschrijft beide, en wat de voorlopige Home Assistant-berekening er nu al van doet.

## Zekerheidsniveaus

Niet elke correctie is even sterk onderbouwd. OBP onderscheidt twee niveaus:

| Niveau | Wanneer | Waarom |
|---|---|---|
| **Nacht (sterk)** | instraling ≈ 0 en P4-teruglevering > 0 | Teruglevering 's nachts kan fysiek alleen uit een batterij of een geregistreerde generator komen. Dit hangt alleen af van P4, KNMI en de registratie. |
| **Dag (zwak)** | alle andere kwartieren met correctie | Hangt af van de PV-opgave van de klant zelf (Envoy, `pv_dc`). |

- Het rapport geeft de correctie per niveau.
- De specificatie beveelt aan om dagcorrectie alleen toe te kennen als het systeem ook nachtgedrag laat zien (aantoonbare teruglevering uit de batterij 's nachts) en als de PV binnen de verwachting uit het weer valt.
- De leverancier mag de dagcorrectie begrenzen of op nul zetten.

!!! warning "Wat overdag niet uit te sluiten is"
    Een huishouden zonder batterij kan een consistente batterij verzinnen: verzonnen batterijtellers die precies passen bij de afname en teruglevering van de zonnepanelen. Overdag is dat met de regels alleen niet uit te sluiten. 's Nachts wel, want dan moet de P4-teruglevering echt bestaan en kan die nergens anders vandaan komen. Daarom is de nachtcorrectie het sterke niveau.

Een optionele kruiscontrole is de PV-data die de Envoy zelf naar de Enphase-cloud (Enlighten) stuurt: die wijkt af van lokaal gemanipuleerde data.

**In de implementatie** is het niveau *nacht* als het kwartier nacht is volgens de zonnehoogte (onder −3° op begin, midden en einde; zie [PV-bovengrens](pv-bovengrens.md#nacht)), en anders *dag*. De voorwaarde "teruglevering > 0" volgt vanzelf: een kwartier met correctie heeft altijd batterij-naar-net > 0 en dus teruglevering > 0. De totalen splitsen de correctie in `nacht` en `dag`.

## Validatieregels V1–V11

De validatie is een **harde poort per kwartier**. Een kwartier dat een harde regel schendt, is ongeldig: het levert geen correctie op, en voor de pot geldt de [vervalregel](index.md#ongeldig-kwartier-de-vervalregel). Een regel van de soort *vlag* maakt het kwartier niet ongeldig, maar komt in het anomalierapport.

Alleen een storing in een **kritiek kanaal** maakt een kwartier ongeldig. Kritiek zijn afname en teruglevering, de DC-batterijtellers, de SoC en `pv_dc`; `pv_ac` alleen overdag. Een storing in een **hulpkanaal** (de AC-tellers en de netmeter van de omvormer) geeft een vlag. Zie [Kanalen en statussen](../protocol/kanalen.md).

| ID | Regel | Soort |
|---|---|---|
| V1 | Alle kritieke kanalen `ok`; de serie sluit aan (gat-records tellen als aansluiting, het gat zelf is ongeldig); P4 aanwezig en niet als schatting gemarkeerd (als P4 die vlag levert) | hard |
| V2 | Tellers lopen op; \(\Delta \le\) maximaal vermogen \(\times\) 0,25 h \(\times\) 1,1 | hard |
| V3 | P1 tegen P4: \(\lvert\Delta\rvert \le \max(10\ \text{Wh},\ 1\%)\). Spoort alleen kapotte hardware op, geen fraude | hard |
| V4 | Balans van de omvormer binnen de verliesband, gekalibreerd per bedrijfsstand (laden, ontladen, stand-by) | hard bij kritieke kanalen |
| V5 | SoC-continuïteit, per kwartier ruim en per dag cumulatief. Herkalibratie van het batterijmanagement bij ongeveer 100% is vrijgesteld, **maximaal 1× per 24 uur** | hard |
| V6 | Vermogensgrenzen en aansluitwaarde uit de registratie | hard |
| V7 | Balans van de aansluiting: \(A^{\text{P4}} - T^{\text{P4}} + \mathrm{pv\_ac}^{\min} + \Delta\mathrm{inv\_ac\_out} - \Delta\mathrm{inv\_ac\_in}\) ligt tussen de minimale standby (gekalibreerd) en de aansluitwaarde | hard |
| V8 | Netmeter van de omvormer tegen P1 en P4 | vlag |
| V9 | Minuten en ruwe meetblokken tellen op tot het kwartier | hard als het blok aanwezig is |
| V10 | Per dag: geïntegreerde tellers tegen de eigen tellers van de omvormer | vlag |
| V11 | Hetzelfde serienummer van batterij of omvormer op meer dan één aansluiting (EAN) | vlag, voor de leverancier |

**PV tegen het weer** is bewust geen harde regel. Een te hoge PV-opgave verlaagt alleen de correctie. Een te lage opgave is de fraude-richting; die wordt een score in het anomalierapport.

### Kalibratie

Alle drempels zijn parameters. Bij elke drempel beschrijft de specificatie een **kalibratieprocedure**, bijvoorbeeld: "het 99,5e percentiel over 14 dagen eigen geldige data, opnieuw te bepalen na een hardwarewijziging". De procedures per regel worden in OBP v0.1 nog uitgewerkt; de tabel geeft de richting:

| Regel | Wat wordt vastgesteld | Hoe |
|---|---|---|
| V2 | maximaal vermogen per teller | uit de registratie, met een vaste marge van 10% |
| V3 | geen kalibratie | vaste grens van 10 Wh of 1% |
| V4 | verliesband van de omvormer | per bedrijfsstand (laden, ontladen, stand-by), uit eigen geldige data |
| V5 | toegestane SoC-sprong per kwartier en per dag | uit eigen geldige data; vrijstelling voor één herkalibratie per 24 uur |
| V6 | vermogensgrenzen en aansluitwaarde | uit de registratie die de leverancier verifieert |
| V7 | minimale standby van het huis | uit eigen geldige data |

Na een hardwarewijziging (andere omvormer, extra batterij, nieuwe meter) worden de gekalibreerde drempels opnieuw bepaald.

!!! info "Gepland"
    V1–V11 en de kalibratie horen bij de controlebibliotheek, die nog gebouwd moet worden. Hetzelfde geldt voor het maandelijkse anomalierapport: percentage ongeldige kwartieren per regel, correctie per zekerheidsniveau, PV tegen de verwachting uit het weer per panelenveld, cycli per dag, de correctie als aandeel van \(\min(\sum A, \sum T)\), \(G\) als tijdreeks, dynamische samenhang per minuut en hoe vaak de Envoy stilstond.

## Wat de voorlopige implementatie al doet

De HA-berekening heeft geen P4, geen KNMI, geen ruwe meetblokken en geen hulpkanalen. Ze controleert daarom een deel van de regels, met de gegevens die Home Assistant heeft. Een kwartier is ongeldig met één van deze redenen (de eerste die van toepassing is):

| Reden | Wanneer | Verwant aan |
|---|---|---|
| `ha-down` | Home Assistant draaide niet: het levensteken had een gat van meer dan 120 s in dit kwartier of het kwartier ervoor | V1 (serie sluit aan) |
| `onbeschikbaar` | een kritieke entiteit was `unavailable` of `unknown` in dit kwartier of het laatste 5-minutenblok ervoor | V1 (kanaal `ok`) |
| `ontbreekt` | een benodigd 5-minutenblok van een kritieke grootheid ontbreekt | V1 |
| `teller-terug` | een kwartierverschil is negatief | V2 |
| `te-groot` | een kwartierverschil is groter dan de drempel | V2, V6 |
| `soc` | de SoC ligt buiten 0–100% | deel van V5 |

### `ha-down` en `onbeschikbaar`

Na een herstart kan de recorder van Home Assistant de 5-minutenblokken van de stilstand vullen met een vlakke stand. De kwartierverschillen lijken dan geldig, maar alles wat er in die tijd gebeurde, komt in één keer in het eerste blok na de herstart. Daarom leest de implementatie onderbrekingen uit de states-tabel van de recorder:

- **Levensteken.** Een entiteit die minstens elke minuut verandert, zoals de tijdstempel van het P1-telegram. Een gat van meer dan 120 s geldt als onderbreking. Staat het levensteken niet in de recorder, dan rekent de integratie niet verder tot het er wel is.
- **Onbeschikbaar.** Perioden waarin een kritieke entiteit (afname, teruglevering, batterij geladen of ontladen, SoC) `unavailable` of `unknown` was.

Een kwartier dat een onderbreking raakt, is ongeldig, en het kwartier erna ook: het beginpunt van dat volgende kwartier (de stand aan het eind van het vorige kwartier) is dan niet te vertrouwen.

### `ontbreekt`

Het kwartierverschil van een teller is de stand aan het eind van blok 3 van \(q\) min die aan het eind van blok 3 van \(q-1\). Het kwartier is alleen geldig als dat blok van \(q-1\) en alle drie de blokken van \(q\) er zijn, ook het middenblok: anders kan er een herstart tussen zitten die Home Assistant zelf niet ziet. Voor de SoC moeten de `min`-waarden van alle drie de blokken er zijn.

### `te-groot`

De drempel is het maximale vermogen over een kwartier plus de uitleesvertraging, plus één stap van de teller:

\[
\Delta_{\max}^{\text{net}} = P_{\text{net,max}} \cdot \frac{900 + t_{\text{scan}}}{3600} + 10\ \text{Wh}
\qquad
\Delta_{\max}^{\text{bat}} = P_{\text{bat,max}} \cdot f_{\text{DC}} \cdot \frac{900 + t_{\text{scan}}}{3600} + \text{stap}
\]

Met de standaardwaarden (aansluitwaarde 17 250 W, batterij 9 450 W, \(f_{\text{DC}} = 1{,}1\), \(t_{\text{scan}} = 60\) s, stap 100 Wh) is dat 4 610 Wh voor afname en teruglevering en 2 872 Wh voor de batterijtellers. De uitleesvertraging zit erin omdat een teller die tot 60 s later wordt gelezen, in één kwartier energie van 960 s kan tonen. De factor \(f_{\text{DC}}\) dekt dat de DC-kant meer kan tonen dan het nominale AC-vermogen.

### Wat niet ongeldig maakt

Is er overdag geen PV-bron (geen OBP-records en geen terugvalsensor), dan maakt dat het kwartier niet ongeldig. Dan geldt de [nominale PV-grens](pv-bovengrens.md#nominale-grens), die de correctie overdag meestal tot nul terugbrengt.

### Wat ontbreekt

| Regel | Status in de HA-berekening |
|---|---|
| V1 (P4, gat-records) | geen P4; de serie wordt benaderd met `ha-down` en `onbeschikbaar` |
| V2 | gedekt door `teller-terug` en `te-groot`, met een eigen drempel (zie boven) |
| V3 | niet mogelijk zonder P4 |
| V4, V7, V8, V10 | niet gebouwd; de hulpkanalen worden niet ingelezen |
| V5 | alleen het bereik 0–100%; geen continuïteitscontrole |
| V6 | aansluitwaarde en batterijvermogen via `te-groot` |
| V9 | niet mogelijk zonder minuutdata en meetblokken |
| V11 | niet van toepassing op één installatie |

!!! warning "Bekende beperking"
    Een handmatige correctie van de statistiek in Home Assistant verschuift de `sum` van een teller. Alleen grote fouten vangt `te-groot` af. Dit is een van de redenen dat de HA-berekening voorlopig is en niet als bewijs voor een leverancier dient.
