# Dag, nacht en PV-bovengrens

Naar\_net en netlading tellen alleen wat niet uit zonnepanelen kan komen. Daarvoor is per kwartier een **bovengrens** van de PV-opwek nodig: een waarde waarvan zeker is dat de werkelijke opwek niet hoger was. 's Nachts is die grens 0. Deze pagina beschrijft wanneer een kwartier nacht is en hoe de grens overdag wordt bepaald, ook voor een Enphase Envoy die zijn stand met vertraging bijwerkt.

## Waarom een bovengrens

In de [pot-methode](index.md#pot-per-accu) wordt de PV-opwek \(pv\) afgetrokken van de lading en van de teruglevering:

\[
\text{naar\_net} = \min\Bigl(\sum_i D_i,\ \max(0,\ T^{laag} - pv)\Bigr),
\qquad
\text{netlading} = \min\Bigl(A^{laag},\ \max\bigl(0,\ \textstyle\sum_i C_i - pv - \text{overdracht}\bigr)\Bigr)
\]

Een te hoge \(pv\) verlaagt beide termen en dus de correctie. Een te lage \(pv\) zou zonnestroom als netstroom laten meetellen, en dat is de fraude-richting. De grens moet dus aan de veilige kant liggen: liever te hoog dan te laag.

## Dag en nacht

**Nacht** is een kwartier waarin de zon aan begin, midden en eind lager staat dan −6° op **elk punt van Nederland**. De KNMI-instraling ≈ 0 (optionele invoer) maakt een kwartier alleen nacht als de zon daarbij aan begin, midden en eind overal in het vak **onder de horizon** (0°) staat; een donkere dag met zware bewolking blijft zo dag. Er wordt geen coördinaat van de klant gebruikt.

- Nederland wordt omsloten door een vast vak: breedte 50,75°–53,55° N, lengte 3,35°–7,25° O. Het vak is iets groter dan het land; dat geeft meer dag en dus minder correctie.
- De zonnestand komt uit het NOAA-algoritme (Meeus). Op één tijdstip zijn declinatie en tijdsvereffening voor het hele vak gelijk; de hoogste zonnestand ligt dan op de lengte met de kleinste uurhoek en op de breedte die het dichtst bij de zon ligt. Zo is het maximum over het vak exact, zonder raster.
- Het algoritme is nauwkeurig tot ongeveer 0,01°. De bibliotheek eist toch een marge van 0,1°: nacht alleen als het maximum onder −6,1° ligt. Vlak bij de drempel valt de uitkomst zo altijd naar dag.

's Nachts is de PV-term 0 voor alle velden, DC en AC, met of zonder kanaal, en geen PV-kanaal is kritiek. Een verlopen Envoy-token of een uitgevallen omvormerkoppeling legt daardoor alleen de dagcorrectie stil. Nacht bepaalt ook het [zekerheidsniveau](validatie.md#zekerheidsniveaus).

"Zon op" (voor de stilstandsregel hieronder) betekent: de zon staat aan begin, midden **of** eind van het kwartier ergens in het vak boven de horizon.

!!! info "Gepland"
    De KNMI-instraling is een invoer van de bibliotheek, maar het knooppunt haalt haar nog niet op. Tot dan bepaalt alleen de zonnestand of een kwartier nacht is.

## De grens overdag

\[
pv = \begin{cases}
0 & \text{'s nachts}\\
\sum_{j \in DC} \Delta pv_j^{hoog} + \sum_{j \in AC} \text{bovengrens}_j & \text{overdag}
\end{cases}
\]

Het aantal PV-velden, hun koppeling en hun nominale vermogen staan in het [registratieblok](../protocol/installatie.md#registratieblok); welk kanaal bij welk veld hoort, staat in de installatiebeschrijving.

| Veld | Bovengrens | Label (`pv_bronnen`) |
|---|---|---|
| DC-veld met kanaal | \(\Delta_{hoog}\) van de PV-teller (zie [stand-intervallen](standen.md#stand-intervallen)). Een kapot DC-kanaal maakt het dagkwartier ongeldig. | `teller` |
| AC-veld met aflezingen (Envoy) | De regel hieronder. | `teller`, of `nominaal`, `terugloop`, `stilstand` |
| Veld zonder kanaal | Nominaal vermogen × 0,25 h. | `geen-kanaal` |
| Elk veld, 's nachts | 0 | `nacht` |

Een installatie zonder PV-velden heeft \(pv = 0\), ook overdag.

## AC-veld met vertraging (Envoy)

De Envoy telt de opbrengst van de micro-omvormers op, maar de micro-omvormers melden zich niet continu. Een stand die je om 10:16 uitleest, kan energie missen die om 10:10 al was opgewekt. Het kanaal geeft daarom een **vertraging** \(L\) op (bij de Envoy 1 200 s) en een verversingstijd (900 s). Het kwartierrecord bevat alle **aflezingen** van het kanaal; de grens komt uit de aflezingen rond het kwartier, ook uit naburige records.

\[
\text{bovengrens} = C(t_k) + \text{resolutie} - C(t_j)
\]

met \(C(t)\) de stand op aflezing \(t\), en

- \(t_j\) = de laatste aflezing met \(t \le b_0' - u\);
- \(t_k\) = de eerste aflezing met \(t \ge b_1' + L + u\);

waarbij \(b' = b + \text{afwijking}\) de grens in de klok van het apparaat is en \(u\) de klokonzekerheid (zie [Klok en stand-intervallen](standen.md#tijd-over-meerdere-apparaten)). Dit is een echte bovengrens: alle energie van het kwartier zit erin, plus mogelijk energie van ervoor of erna. Dat is conservatief, en zo bedoeld.

| Geval | Bovengrens | Label |
|---|---|---|
| een van beide aflezingen ontbreekt, of de klok is onbekend | nominaal × 0,25 h | `nominaal` |
| de stand loopt terug (bijvoorbeeld na een firmware-update van de Envoy) | nominaal × 0,25 h | `terugloop` |
| zon op en de stand is gelijk gebleven | nominaal × 0,25 h | `stilstand` |
| anders | \(C(t_k) + \text{resolutie} - C(t_j)\) | `teller` |

Is de klokonzekerheid van het Envoy-apparaat groter dan `klok_max`, dan is het dagkwartier ongeldig (`klok`).

**Stilstand.** Een Envoy kan blijven antwoorden terwijl de stand niet meer verandert, bijvoorbeeld als de micro-omvormers niet meer rapporteren. Een gelijke stand overdag zou dan een grens van 0 geven: alle lading en teruglevering zou als netstroom tellen. Daarom geldt bij zon op de nominale grens. In de schemering (zon overal onder de horizon, maar geen nacht) geeft een gelijke stand alleen de resolutie: dan wekken de panelen echt niets op.

!!! example "Voorbeeld (uit de testvectoren)"
    Een kwartier van 15 minuten met een Envoy-klok die 1 000 ± 500 ms voorloopt, \(L\) = 1 200 s, resolutie 1 Wh. De laatste aflezing vóór \(b_0' - u\) heeft stand 12 000 Wh; de eerste aflezing na \(b_1' + L + u\) heeft stand 13 900 Wh. De bovengrens is \(13\,900 + 1 - 12\,000 = 1\,901\) Wh (label `teller`), terwijl het kwartier zelf misschien maar 400 Wh opwekte. Elke lading of teruglevering tot 1 901 Wh wordt in dit kwartier aan PV toegerekend.

Omdat de Envoy-stand pas na \(L\) plus de verversingstijd compleet is, wordt een kwartier met een Envoy pas na 70 minuten [definitief](index.md#voorlopig-en-definitief).

!!! info "Gepland"
    Het ontwerp kent naast het nominale vermogen een instralingsmaximum uit KNMI-data als lagere grens bij stilstand. De bibliotheek gebruikt nu alleen het nominale vermogen; dat is een hogere en dus voorzichtigere grens. Met de eigen tijd van de Envoy en de laatste melding per micro-omvormer uit de [meetblokken](../protocol/meetblokken.md) kan \(L\) later per installatie worden gekalibreerd.

## Testvectoren

De secties `nacht` en `pv_ac` van `testvectors/v1/correctie.json` bevatten nachtkwartieren en AC-grenzen met hun verwachte uitkomst. Het pot-geval "Envoy-kwartier" rekent een heel kwartier door (pv 1 901, netlading 599); "installatie zonder PV" laat zien dat zonder velden \(pv = 0\) is. Zie [Testvectoren](../protocol/testvectoren.md#v1correctiejson).
