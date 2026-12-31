# PV-bovengrens

Netlading en batterij-naar-net tellen alleen wat niet uit zonnepanelen kan komen. Daarvoor is per kwartier een **bovengrens** van de PV-opwek nodig: een waarde waarvan zeker is dat de werkelijke opwek niet hoger was. Deze pagina beschrijft die grens voor een Enphase Envoy, die zijn tellerstand met vertraging bijwerkt.

## Waarom een bovengrens

In de [rekenregels](index.md) wordt de PV-opwek \(P_q\) afgetrokken van de lading en van de teruglevering:

\[
\mathrm{NL}_q = \min\bigl(A_q,\ \max(0,\ \Delta C_q - P_q)\bigr),
\qquad
\mathrm{BN}^{\ast}_q = \min\bigl(\Delta D_q,\ \max(0,\ T_q - P_q)\bigr)
\]

Een te hoge \(P_q\) verlaagt beide termen en dus de correctie. Een te lage \(P_q\) zou zonnestroom als netstroom laten meetellen, en dat is de fraude-richting. De grens moet dus aan de veilige kant liggen: liever te hoog dan te laag.

\[
P_q = \mathrm{pv\_dc}_q + \mathrm{pv\_ac}^{\max}_q
\]

- `pv_dc` is de opwek van DC-panelen aan de hybride omvormer, gemeten door de omvormer zelf. Het ontwerp eist dat het echte register wordt uitgelezen; nooit een vaste waarde als `ok`.
- \(\mathrm{pv\_ac}^{\max}_q\) is de bovengrens voor micro-omvormers aan de AC-kant, hier van een Envoy.

## De Envoy rapporteert met vertraging

De Envoy telt de opbrengst van de micro-omvormers op, maar de micro-omvormers melden zich niet continu. Een stand die je om 10:16 uitleest, kan energie missen die om 10:10 al was opgewekt. De stand van het einde van een kwartier is dus pas later volledig. OBP neemt daarom een **maximale rapportagevertraging \(L\)** aan (standaard 20 minuten).

## De regel uit het ontwerp (§6.2)

\[
\mathrm{pv\_ac}^{\max}_q = C(t_k) - C(t_j)
\]

met \(C(t)\) de tellerstand van de Envoy op aflezing \(t\), en

- \(t_j\) = de laatste aflezing op of vóór het begin van \(q\);
- \(t_k\) = de eerste aflezing op of na het einde van \(q\) plus \(L\).

Dit is een echte bovengrens: alle energie van het kwartier zit erin, plus mogelijk energie van ervoor of erna. Dat is conservatief.

**Stilstand.** Staat de Envoy stil (langer dan \(L\) geen tellerwijziging terwijl de instraling > 0 is), of is er geen aflezing na einde \(+ L\), dan geldt:

\[
\mathrm{pv\_ac}^{\max}_q = \min(\text{AC-nominaal},\ \text{instralingsmaximum}) \times 0{,}25\ \text{h}
\]

In de praktijk wordt het kwartier dan vaak een dagkwartier zonder correctie. De controlebibliotheek haalt de aflezingen uit de naburige records; ontbreken die, dan geldt de regel voor een stilstaande Envoy.

**Kalibratie.** \(L\) is te kalibreren met de `lastReportDate` die de Envoy per micro-omvormer meldt. Die staat in de ruwe [meetblokken](../protocol/meetblokken.md).

## Toepassing op kwartierstanden

De HA-implementatie heeft geen losse aflezingen, maar per kwartier één stand: `end_wh`, de laatste geslaagde aflezing binnen het kwartier (uit het OBP-record van `pv_ac`, zie [Kanalen en statussen](../protocol/kanalen.md)). Daarmee wordt de regel:

\[
\mathrm{pv\_ac}^{\max}_q = \mathrm{end\_wh}(q+k) - \mathrm{end\_wh}(q-1),
\qquad
k = \left\lceil \frac{L + V}{15\ \text{min}} \right\rceil
\]

met \(V\) de verversingstijd: de Envoy werkt zijn `readingTime` minstens eens per \(V\) bij (aangenomen \(V = 15\) min; gemeten 5–15 minuten).

**Waarom dit klopt.**

- \(\mathrm{end\_wh}(q-1)\) is afgelezen vóór het begin van \(q\). Het is dus een geldige \(C(t_j)\).
- De laatste aflezing in kwartier \(q+k\) ligt vlak voor het einde van \(q+k\), dus rond einde\((q) + k \cdot 15\) min. De stand daarin is hooguit \(V\) oud, dus van na einde\((q) + k \cdot 15 - V \ge\) einde\((q) + L\). Het is dus een geldige \(C(t_k)\), of een latere stand, die alleen hoger kan zijn.

Met \(L = 20\) en \(V = 15\) minuten is \(k = \lceil 35/15 \rceil = 3\). Elk kwartier krijgt zo overdag de productie van vier kwartieren (\(q\) tot en met \(q+3\)) als bovengrens. Dat is sterk conservatief, en zo bedoeld.

!!! example "Voorbeeld (verzonnen waarden)"
    | Kwartier | 09:45 | 10:00 | 10:15 | 10:30 | 10:45 |
    |---|---:|---:|---:|---:|---:|
    | `end_wh` | 12 000 | 12 300 | 12 750 | 13 300 | 13 900 |

    Voor het kwartier van 10:00 is \(\mathrm{pv\_ac}^{\max} = \mathrm{end\_wh}(10{:}45) - \mathrm{end\_wh}(09{:}45) = 13\,900 - 12\,000 = 1\,900\) Wh, terwijl het kwartier zelf misschien 450 Wh opwekte. Elke lading of teruglevering tot 1 900 Wh wordt in dit kwartier aan PV toegerekend.

Ook met een grotere \(L\) blijft het werken: bij \(L = 40\) min is \(k = \lceil 55/15 \rceil = 4\).

### Bronnen van de standen

1. **OBP-records** van het Envoy-kanaal `pv_ac`, alleen met status `ok` of `deels`.
2. **Terugval:** de lifetime-productiesensor van de Envoy in Home Assistant, voor de periode van vóór de OBP-records. Daarvan geldt de 5-minutenstatistiek aan het eind van elk kwartier als `end_wh`.

Beide standen van één kwartier komen altijd uit **dezelfde bron**. Zijn ze in geen van beide bronnen compleet, dan geldt de nominale grens.

### Uitkomsten

De functie `pv_grens` geeft een waarde en een label (`pv_bron`) dat in de uitvoer per kwartier staat. Het label krijgt het voorvoegsel `obp-` of `ha-` naar de bron.

| Geval | \(\mathrm{pv\_ac}^{\max}_q\) | Label |
|---|---|---|
| nacht | 0 | `nacht` |
| een van beide standen ontbreekt | nominaal | `nominaal` |
| stand loopt terug (\(\text{na} < \text{voor}\)) | nominaal | `terugloop` |
| zon op en stand gelijk (\(\text{na} = \text{voor}\)) | nominaal | `stilstand` |
| anders | \(\text{na} - \text{voor}\) | `teller` |

### Stilstand

Een Envoy kan blijven antwoorden met status `ok` terwijl de stand niet meer verandert, bijvoorbeeld als de micro-omvormers niet meer rapporteren. Een gelijke stand overdag zou dan \(\mathrm{pv\_ac}^{\max} = 0\) geven: alle lading en teruglevering zou als netstroom tellen. Daarom geldt in de implementatie:

- zon **op** (zonnehoogte > 0° midden in het kwartier) en gelijke stand tussen \(q-1\) en \(q+k\): **stilstand**, nominale grens;
- een teruglopende stand, bijvoorbeeld na een firmware-update van de Envoy: nominale grens;
- in de **schemering** (zon onder de horizon, maar geen nacht) is een gelijke stand gewoon 0: dan wekken de panelen echt niets op.

Omdat het venster van \(q-1\) tot \(q+k\) ruim een uur beslaat, is een gelijke stand overdag geen gewone situatie.

### Nominale grens

\[
\mathrm{pv\_ac}^{\max}_q = \text{AC-nominaal} \times 0{,}25\ \text{h}
\]

AC-nominaal is instelbaar (`ac_nominaal_w`, standaard 3 800 W, dus 950 Wh per kwartier). Het is het maximale AC-vermogen van alle micro-omvormers samen.

!!! note "Verschil met het ontwerp"
    Het ontwerp neemt het minimum van AC-nominaal en een instralingsmaximum uit KNMI-data. De HA-implementatie heeft geen KNMI-data en gebruikt alleen AC-nominaal. Dat is een hogere en dus voorzichtigere grens.

### Nacht

- **Ontwerp:** nacht is een kwartier waarin de KNMI-instraling het hele kwartier ≈ 0 is. Dan geldt `pv_ac` = 0, ongeacht wat de Envoy meldt.
- **Implementatie:** nacht is een kwartier waarin de zonnehoogte op begin, midden én einde onder −3° ligt, berekend vanaf de locatie van Home Assistant. Dit vervangt KNMI in de voorlopige versie.

's Nachts is \(\mathrm{pv\_ac}^{\max} = 0\), ook als er geen Envoy-standen zijn. Daarom legt een verlopen Envoy-token alleen de dagcorrectie stil. Nacht bepaalt ook het [zekerheidsniveau](validatie.md#zekerheidsniveaus).

### DC-panelen

Is er een `pv_dc`-teller ingesteld, dan telt de implementatie het kwartierverschil daarvan op bij de AC-grens (negatieve verschillen als 0). Ontbreekt dat verschil, dan is het kwartier ongeldig (`pv_dc` is kritiek); een vaste vervangwaarde zou te laag kunnen zijn. Zonder `pv_dc`-teller is \(\mathrm{pv\_dc} = 0\). De `pv_dc`-term geldt ook 's nachts; een correct register meldt dan 0.

## Definitief en voorlopig

Een kwartier kan pas definitief worden als de stand van \(q+k\) afgelezen had kunnen zijn. De implementatie maakt een kwartier definitief op **einde\((q+k)\) + 10 minuten**; met \(k = 3\) is dat 55 minuten na het einde van \(q\).

- Tot dan is het kwartier **voorlopig**: met de nominale grens als standen nog ontbreken. Bij elke run wordt het opnieuw berekend.
- Er wordt niet gewacht op OBP-records die misschien nooit komen. Komen er later alsnog records binnen (het meetkastje had gebufferd), dan blijft het definitieve resultaat staan. Het gebruikte de terugval of de nominale grens, en is dus conservatief.

!!! info "Gepland"
    De ruwe meetblokken bevatten per aflezing de eigen tijd van de Envoy (`bron_tijd_s`) en de laatste melding per micro-omvormer (`last_report_s`). Daarmee kan de regel terug naar losse aflezingen (\(t_j\), \(t_k\)) en kan \(L\) per installatie gekalibreerd worden. De HA-integratie leest de meetblokken nog niet.
