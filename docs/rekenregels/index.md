# Correctie (pot-methode)

Deze pagina beschrijft hoe OBP per kwartier bepaalt hoeveel netstroom via een thuisbatterij is teruggeleverd en dus te veel belast is. De kern is een pot \(G_i\) per accu: netstroom die aantoonbaar nog in die accu zit. Alleen wat uit die pot naar het net gaat, telt als correctie.

!!! note "Status"
    De rekenregels zijn gebouwd als controlebibliotheek in C# (`node/src/Obp.Core/Rekenen`, versie 1.0.0) met exacte [testvectoren](../protocol/testvectoren.md#v1correctiejson). Het knooppunt rekent er per installatie [gecombineerde kwartieren](../knooppunt/lees-api.md#get-v1installatiesidkwartieren) mee uit. De koppeling met P4 en KNMI, en het anomalierapport, volgen nog.

De rekenregels werken voor elke aansluiting met een P1-meter: één of meer meetapparaten, één of meer accu's, DC- en AC-koppeling, met of zonder zonnepanelen, en elke soort teller.

## Uitgangspunten

- **Bij twijfel de lagere correctie.** Elke regel en elke marge op deze pagina is zo gekozen dat een meetonzekerheid de correctie verlaagt, nooit verhoogt.
- **Zonnestroom gaat eerst.** Laden wordt eerst aan PV toegerekend, teruglevering ook. Alleen wat daarna overblijft, kan netstroom zijn.
- **Het huis verbruikt eerst netstroom.** Ontlaadt een accu naar het huis, dan gaat dat eerst van de pot af.
- **Rekenen met intervallen.** Een stand is nooit één getal maar een interval waarin de echte stand zeker ligt. Elke term gebruikt de kant van dat interval die de correctie het kleinst maakt.
- **Uitlegbaar.** Elke stap is een `min`, `max` of aftrekking op standen in Wh, en per kwartier na te rekenen.

De toerekeningsvolgorde (PV eerst, huis eerst netstroom) is een beleidskeuze, geen natuurkunde. Ze volgt de strikte lezing van de Kamerbrief (zie [Achtergrond](../achtergrond.md)). Het Beleidsbesluit schrijft geen volgorde voor; een leverancier kan met de inspecteur een andere afspreken.

## Overzicht

```mermaid
flowchart TD
    R[Records van alle meetapparaten<br/>grensmonsters, aflezingen, klok] --> S[Stand-intervallen per rol<br/>net, accu's, PV]
    S --> V{Kwartier geldig?}
    V -- nee --> X[correctie = 0<br/>vervalregel op elke G_i]
    V -- ja --> P[PV-bovengrens]
    P --> T[naar_net, huisdeel, overdracht, netlading]
    T --> H[huisdeel gaat eerst van de potten af]
    H --> C[correctie per accu, ten hoogste G_i]
    C --> L[netlading bij de potten, met η, begrensd door de SoC]
    L --> O[Uitvoer per kwartier en per maand]
    X --> O
```

## Getallen

Alle energie is in Wh als exact decimaal getal (geen drijvende komma). Zo zijn uitkomsten op elk platform gelijk en zijn de testvectoren exact na te rekenen. Alleen een deling kan een oneindige breuk geven (verdeling naar rato); die wordt **naar beneden** afgerond op 0,001 Wh, zodat afronding nooit meer correctie geeft. SoC en reserve zijn in procent.

## Invoer per kwartier

Het knooppunt wijst per kwartier elk kanaal toe aan zijn rol volgens de [installatiebeschrijving](../protocol/installatie.md) en maakt uit de grensmonsters stand-intervallen; zie [Klok en stand-intervallen](standen.md). Daaruit volgen per kwartier \(q\):

| Symbool | Grootheid | Uit |
|---|---|---|
| \(A^{laag}\) | afname | \(\Delta_{laag}\) van de netrol `net.afname` |
| \(T^{laag}\) | teruglevering | \(\Delta_{laag}\) van de netrol `net.teruglevering` |
| \(C_i\) | accu \(i\) geladen | \(\Delta_{laag}\) van `accu.i.laden` |
| \(D_i\) | accu \(i\) ontladen | \(\Delta_{laag}\) van `accu.i.ontladen` |
| \(H_i\) | afvoer van accu \(i\) | [telescopische afvoer](standen.md#telescopische-afvoer) van `accu.i.ontladen` (een bovengrens) |
| \(\text{soc}_i^{min}\) | laagste SoC van accu \(i\) | het minimum (sleutel 4) van `accu.i.soc` in het kwartier |
| \(pv\) | bovengrens van de PV-opwek | [PV-bovengrens](pv-bovengrens.md) over alle velden |

\(\Delta_{laag}\) is het kleinste verschil dat met de stand-intervallen past. Termen die bij een hogere waarde meer correctie geven (afname, teruglevering, laden, ontladen), gebruiken \(\Delta_{laag}\); de PV en de afvoer gebruiken een bovengrens.

## Pot per accu

Elke accu \(i\) heeft een eigen pot \(G_i\): netstroom die aantoonbaar in die accu zit, als AC-energie. De potten lopen door over kwartier-, dag- en maandgrenzen heen. Per geldig kwartier:

\[
\begin{aligned}
\text{naar\_net} &= \min\Bigl(\sum_i D_i,\ \max(0,\ T^{laag} - pv)\Bigr)\\
\text{huisdeel} &= \max\Bigl(0,\ \sum_i H_i - \text{naar\_net}\Bigr)\\
\text{overdracht} &= \begin{cases} 0 & \text{bij één accu}\\ \text{huisdeel} & \text{anders}\end{cases}\\
\text{netlading} &= \min\Bigl(A^{laag},\ \max\bigl(0,\ \textstyle\sum_i C_i - pv - \text{overdracht}\bigr)\Bigr)
\end{aligned}
\]

- **naar\_net**: het deel van de teruglevering dat niet uit PV kan komen, en nooit meer dan de accu's ontladen hebben.
- **huisdeel**: alles wat de accu's ontladen en niet naar het net ging, ging naar het huis of verdween als omvormerverlies.
- **overdracht**: dekt "vechtende" accu's. Wat de ene accu naar het huis ontlaadt, kan de andere hebben geladen; dat is geen netstroom.
- **netlading**: het deel van de lading dat niet uit PV of uit een andere accu kan komen, en nooit meer dan er uit het net is afgenomen.

Omdat \(pv\) een **bovengrens** is, vallen naar\_net en netlading eerder te laag dan te hoog uit. Een te hoge PV-opgave verlaagt alleen de correctie.

Daarna per accu, in deze volgorde:

1. **Cap na ongeldig.** Was het vorige kwartier ongeldig, dan eerst \(G_i \le \mathrm{cap}_i\).
2. **Huisdeel afvoeren in het slechtste geval.** Het huisdeel wordt over de accu's verdeeld, per accu ten hoogste \(H_i\), zó dat de correctie van dit kwartier zo klein mogelijk wordt. Wat daarna overblijft gaat naar de grootste \(G_i\) eerst. \(G_i \leftarrow \max(0,\ G_i - \text{deel}_i)\).
3. **Correctie.** \(\text{correctie}_i \le \min(D_i, G_i)\) en samen ten hoogste naar\_net, eerst bij de kleinste \(G_i\). \(G_i \leftarrow G_i - \text{correctie}_i\).
4. **Bijschrijven.** De netlading wordt verdeeld naar rato van \(C_i\) (een beleidskeuze; naar beneden afgerond op 0,001 Wh) en bijgeschreven met het rendement: \(G_i \leftarrow \min(G_i + \eta_i \cdot \text{netlading}_i,\ \mathrm{cap}_i)\).

De correctie van het kwartier is de som van de correcties per accu. Netlading uit dit kwartier telt pas mee voor latere kwartieren: laden en terugleveren in hetzelfde kwartier kunnen elkaar zo niet versterken.

Waarom per accu: laadt accu Z 's nachts uit het net en levert hybride H overdag PV-stroom terug terwijl Z stilstaat, dan is die teruglevering geen netstroom. Een gedeelde pot zou daar correctie geven; de pot per accu geeft 0.

!!! note "Het slechtste geval bij het afvoeren"
    "Begin bij de grootste \(G_i\)" is niet altijd het slechtste geval: een grote pot afvoeren van een accu die niet naar het net ontlaadt, verlaagt de correctie niet. Voorbeeld: accu A (pot 1 000) ontlaadde tussen 0 en 500, accu B (pot 600) precies 600, en 600 ging naar het net. Gaat het huisdeel van 500 bij A af, dan is de correctie 600; in het slechtste geval ging het huisdeel uit B en is de correctie 100. De bibliotheek probeert alle combinaties van accu's (ten hoogste 16) en neemt de laagste correctie. Bij één accu, en als er niets naar het net gaat, is de uitkomst gelijk aan "grootste eerst".

!!! note "Bekend en bewust"
    Gaat netstroom van accu A naar accu B, dan gaat de pot niet mee: een latere teruglevering uit B geeft daarvoor geen correctie. Dat is de voorzichtige kant.

### De SoC-cap

\[
\mathrm{cap}_i = \eta_{d,i} \cdot \max\bigl(0,\ \text{soc}_i^{min} - \text{res\_soc}_i - \text{reserve}_i\bigr) \cdot \text{capaciteit}_i
\]

- De pot kan nooit meer bevatten dan er boven de reserve in de accu zit. Ontlaadt de accu buiten het zicht van de tellers, of meet een teller te veel lading, dan begrenst de SoC de pot.
- \(\text{soc}_i^{min}\) is de laagste SoC in het kwartier: een lagere SoC geeft een lagere cap.
- `res_soc` is de resolutie van de SoC (de stap in procentpunt); ze gaat er voor de zekerheid af.
- `reserve` is de ondergrens waaronder de accu in de praktijk niet ontlaadt. Een hogere waarde dan de hardwaregrens geeft een lagere cap: de voorzichtige kant.
- `capaciteit` is de capaciteit waarop de SoC is gebaseerd. Rapporteert het batterijmanagement een percentage van de bruto capaciteit, dan is dat bruto capaciteit × gezondheid (SOH).

Capaciteit, reserve en vermogens komen uit het [registratieblok](../protocol/installatie.md#registratieblok). Een leverancier gebruikt zijn eigen, geverifieerde waarden.

### Rendement

- **DC-koppeling:** \(\eta = \eta_d = 1\); omvormerverlies telt als huisdeel.
- **AC-koppeling:** \(\eta_i\) (net → accu → net, op de bijschrijving) en \(\eta_{d,i}\) (opgeslagen energie → AC, op de cap) uit de **η-tabel per merk en model** (`node/src/Obp.Core/Rekenen/eta.json`, met versie). Onbekend merk of nog geen datasheetwaarde: \(\eta = 0{,}85\), \(\eta_d = 0{,}92\).
- **Gemeten rendement (V14):** het rendement over 14 dagen, \((\Sigma D + \Delta E) / \Sigma C\) naar beneden afgerond op 0,001, met \(\Delta E\) uit de SoC-verandering (een stijging telt voor \((\Delta\text{SoC} - \text{res\_soc}) \cdot \eta_d\), een daling voor \((|\Delta\text{SoC}| + \text{res\_soc})\)). Is het gemeten rendement lager dan de tabel, dan geldt het gemeten rendement, vooruit. Het verhoogt nooit. Standby-verbruik op de laadteller valt zo vanzelf weg.

!!! info "Gepland"
    De berekening van het gemeten rendement zit in de bibliotheek, maar het knooppunt past haar nog niet toe; het rekent met de η-tabel.

## Ongeldig kwartier: de vervalregel

Een kwartier dat niet door de [validatie](validatie.md) komt, levert geen correctie op. De potten worden niet op nul gezet, maar lopen leeg alsof elke accu het hele kwartier op vol vermogen naar het huis ontlaadde:

\[
\text{correctie} = 0, \qquad
G_i \leftarrow \max\bigl(0,\ G_i - P_{ontlaad,i} \cdot f_i \cdot 0{,}25\ \text{h}\bigr)
\]

met \(P_{ontlaad,i}\) het AC-ontlaadvermogen uit de registratie, en \(f_i = 1{,}1\) bij DC-tellers (de DC-ontlading kan hoger liggen dan het nominale AC-vermogen) en 1,0 bij AC-tellers. De telescopische afvoer begint opnieuw, en bij het volgende geldige kwartier geldt eerst de cap na ongeldig.

- **Waarom dit conservatief is.** Het slechtste geval wordt aangenomen: alles wat in het ongeldige kwartier ontladen kon worden, ging naar het huis en uit de pot. Een fraudeur wint er niets mee een kwartier ongeldig te maken. Tegelijk wist één storing niet de lading van een hele nacht, wat bij een reset wel zo zou zijn.
- De SoC-cap na het ongeldige kwartier vangt het geval dat de accu in die tijd verder leegliep dan de vervalstap.
- Een herstart van één meetapparaat kost zo een volle vervalstap; met meer apparaten is die kans groter. Dat is bewust.

## Begin van de reeks

De potten beginnen op 0 in het eerste kwartier van een installatie (de vroegste `geldig_vanaf` van haar beschrijving). Verandert de accuconfiguratie (een kritieke [wissel](../protocol/installatie.md#wissel-van-versie)), dan begint de pot opnieuw op 0: de nieuwe accurol kan een andere fysieke accu zijn.

Stroom van vóór 1 januari 2027 viel onder de saldering en levert voor de belasting geen correctie op.

## Voorlopig en definitief

Een kwartier is **voorlopig** zolang er nog records kunnen komen die ertoe doen, en wordt daarna **definitief**:

\[
q_{einde} + \Bigl\lceil \tfrac{\text{vertraging} + \text{verversing}}{900} \Bigr\rceil \cdot 900 + 900 + 600\ \text{s}
\]

met het maximum over de kritieke kanalen, en uiterlijk 48 uur na het einde. Zonder vertraging is dat 25 minuten. Voor een Envoy (vertraging 1 200 s, verversing 900 s) is het 4 200 s, 70 minuten.

De termijn is **monotoon**: een kwartier rust op de pot van het vorige, dus

\[
\text{termijn}_{eff}(q) = \max\bigl(\text{termijn}(q),\ \text{termijn}_{eff}(q-1)\bigr)
\]

en dat is `definitief_op` in de lees-API. Onder de [verbintenisregel](../tijdstempels/verbintenis.md#de-regel-op-het-knooppunt) telt een record bovendien alleen als het vóór die termijn tijdig verbonden was; anders is het kwartier ongeldig met `onverbonden`. De termijn zelf verandert daardoor niet. Vertraging en verversing komen alleen uit records en apparaatbeschrijvingen die vóór de termijn zelf binnen waren; een te laat record kan de termijn niet meer verlengen. Een definitief kwartier verandert nooit meer: niet door een laat record, niet door een nieuwe η-tabel en niet door een nieuwe versie van de bibliotheek. Zie [Voorlopig en definitief](../knooppunt/lees-api.md#voorlopig-en-definitief) voor hoe het knooppunt dat doet.

## Uitvoer

Per kwartier: nacht, geldig en reden, pv en de bron per veld, afname, teruglevering, naar\_net, huisdeel, overdracht, netlading, correctie, de termen voor de [maandmethode](maandmethode.md) (`nl_maand`, `bn_maand`), en per accu \(C_i\), \(D_i\), \(H_i\), \(\mathrm{cap}_i\), het afgevoerde deel, de correctie, de toegedeelde netlading, \(G_i\) en de afvoerstand \(M_i\). Totalen: correctie (nacht en dag apart), netlading, naar\_net, het aantal ongeldige kwartieren en de maandmethode per kalendermaand.

Het bedrag aan te veel betaalde energiebelasting is

\[
\text{bedrag} = \frac{\sum \text{correctie}}{1000} \cdot \text{EB-tarief}
\]

met het tarief per kWh inclusief btw. Voor 2027 is dat in de eerste schijf (tot 10 000 kWh per jaar) € 0,1065, ofwel € 0,0880 exclusief btw; in 2026 was het € 0,1108.

!!! note "Tarief van de leverancier"
    Reken met het tarief dat op de factuur van de leverancier staat. Rekent een leverancier in 2027 nog met het tarief van 2026, dan is elke te veel belaste kWh ook € 0,0043 duurder geweest.

## Rekenvoorbeeld

Eén DC-accu van 48 kWh (reserve 12 %, `res_soc` 0, \(\eta = \eta_d = 1\)), geen zonnepanelen, een nacht in januari. Alle standen zijn exact (intervallen zonder breedte), start \(G = 0\). Dit is het laatste pot-geval in `testvectors/v1/correctie.json`.

**Invoer** (Wh, SoC in %):

| Kwartier (UTC, 1 jan 2027) | \(A\) | \(T\) | \(C\) | \(D\) | \(\text{soc}^{min}\) |
|---|---:|---:|---:|---:|---:|
| 00:00 | 2 000 | 0 | 1 900 | 0 | 50 |
| 00:15 | 2 000 | 0 | 1 900 | 0 | 52 |
| 00:30 | 0 | 1 500 | 0 | 1 700 | 45 |
| 00:45 | 0 | 0 | 0 | 500 | 44 |
| 01:00 | 0 | 1 000 | 0 | 1 200 | 42 |

**Uitkomst** (Wh):

| Kwartier | netlading | naar\_net | \(H\) | huisdeel | correctie | \(G\) na |
|---|---:|---:|---:|---:|---:|---:|
| 00:00 | 1 900 | 0 | 0 | 0 | 0 | 1 900 |
| 00:15 | 1 900 | 0 | 0 | 0 | 0 | 3 800 |
| 00:30 | 0 | 1 500 | 1 700 | 200 | 1 500 | 2 100 |
| 00:45 | 0 | 0 | 500 | 500 | 0 | 1 600 |
| 01:00 | 0 | 1 000 | 1 200 | 200 | 1 000 | 400 |
| **Totaal** | **3 800** | **2 500** | | | **2 500** | |

Uitgewerkt:

- **00:00 en 00:15.** \(\text{netlading} = \min(2000, \max(0, 1900 - 0)) = 1900\). De cap is ruim (\((50 - 0 - 12)\,\% \cdot 48\,000 = 18\,240\)), dus \(G\) groeit naar 1 900 en daarna 3 800.
- **00:30.** \(\text{naar\_net} = \min(1700, 1500) = 1500\). Huisdeel \(= 1700 - 1500 = 200\): \(G = 3800 - 200 = 3600\). Correctie \(= \min(1500, 1700, 3600) = 1500\), \(G = 2100\).
- **00:45.** Alleen ontlading naar het huis: huisdeel 500, \(G = 1600\), geen correctie.
- **01:00.** \(\text{naar\_net} = \min(1200, 1000) = 1000\), huisdeel 200, \(G = 1400\); correctie 1 000; \(G = 400\).

Van de 3 800 Wh netlading is 2 500 Wh aantoonbaar zonder verbruik in huis teruggeleverd. Met het tarief voor 2027 is dat \(2{,}5 \cdot 0{,}1065 \approx\) € 0,27 aan te veel betaalde energiebelasting. De [maandmethode](maandmethode.md) komt voor dezelfde kwartieren op \(\min(3800,\ 1{,}10 \cdot 2500) = 2750\) Wh.

De andere pot-gevallen in de testvectoren dekken onder meer af: twee apparaten met klokafwijking, vechtende accu's, een AC-accu met η, een installatie zonder PV, een dagteller met reset, een stilstaande teller over 12 uur, een Envoy-kwartier, verval na een ongeldig kwartier en het slechtste geval bij het afvoeren.
