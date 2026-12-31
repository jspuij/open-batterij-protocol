# Klok en stand-intervallen

Een correctie rekent met verschillen tussen standen op de kwartiergrenzen. Geen meetapparaat leest precies op de grens, klokken lopen niet gelijk en sommige bronnen rapporteren met vertraging. Deze pagina beschrijft hoe de rekenregels daaruit per teller en per grens een interval maken waarin de werkelijke stand zeker ligt.

## Tijd over meerdere apparaten

De kwartiergrenzen volgen de **klok van de meter** (P4, en het P1-apparaat dat op de telegrammen knipt). Elk ander apparaat X meet zijn afwijking tegenover het knooppunt (met de knooppunttijd uit elk ack en uit `GET /v1/tijd`); het P1-apparaat meet meter − knooppunt. Dan is

\[
\text{afwijking}_X = (X - \text{knooppunt}) - (\text{meter} - \text{knooppunt})
\]

Elke term wordt geïnterpoleerd tussen metingen in hetzelfde segment (zonder SNTP-stap). Een meting \(m\) zegt dat de echte afwijking ligt in \(a_m \pm (\text{onz}_m + 100\ \text{ppm} \cdot |t - t_m|)\). De bibliotheek neemt de doorsnede van al die intervallen, ook van latere metingen; de onzekerheid \(u\) is de grootste afstand van de geïnterpoleerde afwijking tot een rand van die doorsnede. De onzekerheden van beide termen tellen op. Is de doorsnede leeg (de klok liep sneller dan 100 ppm) of is er geen meting in het segment, dan is de klok onbekend.

- De **bekende afwijking wordt gecorrigeerd**: de grensmonsters van X worden geëvalueerd op \(b + \text{afwijking}\).
- Alleen de **onzekerheid** telt: ze verbreedt de stand-intervallen.
- Is \(u\) van een apparaat met een kritieke rol groter dan `klok_max` (standaard 2 s, instelbaar in de registratie), dan is het kwartier ongeldig (`klok`).
- Een installatie met één apparaat heeft geen klokterm: alleen de eigen grens telt.

De klokmetingen staan in sleutel 26 van elk kwartierrecord; zie [Records](../protocol/records.md#klok).

## Stand-intervallen

Per teller en per kwartiergrens \(b\) maakt de bibliotheek uit de grensmonsters een interval waarin de werkelijke stand zeker ligt:

\[
\begin{aligned}
S_{lo}(b) &= \text{laagste stand van het laatste monster met } t \le b' - u\\
S_{hi}(b) &= \text{hoogste stand van het eerste monster met } t \ge b' + u + \text{vertraging} \;+\; \text{resolutie}
\end{aligned}
\]

met \(b' = b + \text{afwijking}\). Een monster op tijd \(t\) geeft de stand van een moment in \([t - \text{vertraging}, t]\); daarom is \(S_{lo}\) een ondergrens en \(S_{hi}\) een bovengrens. Een geïntegreerde teller (uit vermogen) meldt zelf een laagste en een hoogste stand.

**Omslag en dagreset** worden eerst toegepast, doorlopend over de grenzen heen:

- Een teller met `wrap` krijgt bij een terugloop de modulus erbij (ten hoogste één omslag per kwartier).
- Een **dagteller** die binnen een grensvenster naar 0 springt, loopt door: de laagste stand vóór de reset komt bij één basis. De onzekerheid van de reset, \(\delta\) = (hoogste − laagste stand vóór de reset) + resolutie + het maximale vermogen maal het gat tussen het laatste monster vóór en het eerste na de reset, telt alleen in de bovengrens van de standen **na** de reset. Een stand is daarom \([lo, hi]\) met de \(\delta\) die erin zit (in de testvectoren `delta_lo` en `delta_hi`). In een kwartier waarvan beide grenzen in hetzelfde resetsegment liggen, valt \(\delta\) weg uit \(\Delta\); alleen het kwartier over de reset heen krijgt hem. Zonder bekend maximumvermogen is de grens ongeldig (`reset`).
- Springt een dagteller tussen twee grensvensters terug, dan is het kwartier tot die grens niet te bepalen (`reset`); het volgende kwartier wel.
- Een andere teller die terugloopt, is ongeldig (`teller-terug`).
- Grensmonsters die elkaar tegenspreken (hoogste stand onder de laagste, of overlappende monsters met onverenigbare standen), en waarden of tijden die niet exact te rekenen zijn, geven een ongeldige grens met reden `monsters`; de toestand van de teller begint daarna opnieuw.

Per kwartier \(q = [b_0, b_1]\):

\[
\Delta_{laag}(q) = \max\bigl(0,\ S_{lo}(b_1) - S_{hi}(b_0)\bigr),
\qquad
\Delta_{hoog}(q) = S_{hi}(b_1) - S_{lo}(b_0)
\]

Met een reset-\(\delta\) gebruikt \(\Delta_{hoog}\) de bovengrens inclusief \(\delta\) bij \(b_1\) en de ondergrens inclusief \(\delta\) bij \(b_0\), zodat de \(\delta\) van een eerdere reset niet in elk volgend kwartier terugkomt.

\(\Delta_{laag}\) is er voor termen die bij een hogere waarde meer correctie geven (afname, teruglevering, laden, ontladen); \(\Delta_{hoog}\) voor de DC-PV.

Ontbreekt een grens (geen record, geen bruikbare monsters), dan is het kwartier ongeldig: `ontbreekt`, of de reden van de grens.

## Telescopische afvoer

Wat een accu naar het huis ontlaadt, gaat van zijn pot af. Daarvoor is een **bovengrens** van de ontlading nodig. Per kwartier \(\Delta_{hoog}\) optellen zou de onzekerheid van elke grens steeds opnieuw tellen: een stilstaande teller met resolutie 100 Wh zou dan 100 Wh per kwartier afvoeren, 4,8 kWh in 12 uur. Daarom houdt de bibliotheek per accu \(M_i\) bij, de hoogste ontlaadstand die al is afgevoerd:

\[
H_i = \max\bigl(0,\ S_{hi}(b_1) - M_i\bigr),
\qquad
M_i \leftarrow \max\bigl(M_i,\ S_{hi}(b_1)\bigr)
\]

Over elke periode is de extra afvoer zo ten hoogste één resolutie plus één grensvenster. Na een ongeldig kwartier of een epochwissel wordt \(M_i\) opnieuw gezet op \(S_{lo}\) van de eerstvolgende geldige grens.

Wordt \(G_i\) in een kwartier **afgekapt** (de cap na ongeldig in stap 1, een huisdeel groter dan \(G_i\) in stap 2, of de cap bij het bijschrijven in stap 4 van de [pot-methode](index.md#pot-per-accu)), dan gaat een deel van de afvoer niet van de pot af. \(M_i\) wordt dan teruggezet op \(\min(M_i, S_{lo}(b_1))\), zodat de nog onzekere ontlading boven \(S_{lo}\) later alsnog kan worden afgevoerd. Voorbeeld: ontlaadstand \([100, 110]\) in kwartier 1 met \(G = 0\) (afgekapt): \(M\) wordt 100, niet 110. Later is \(D_{hi} = 150\), \(D_{lo} = 140\) en gaat 30 naar het net: \(H = 150 - 100 = 50\) en het huisdeel is 20 (en niet 10, wat de pot te weinig zou laten afvoeren).

## Testvectoren

De secties `klok` en `standen` van `testvectors/v1/correctie.json` bevatten de klokschattingen en de stand-intervallen per grens, met klokafwijking, vertraging, resolutie, wrap en dagreset. Het pot-geval "stilstaande teller over 12 uur" laat de telescopische afvoer zien: in totaal 100 Wh afgevoerd, niet 4 800. Zie [Testvectoren](../protocol/testvectoren.md#v1correctiejson).
