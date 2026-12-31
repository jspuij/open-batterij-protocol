# Achtergrond

Per 1 januari 2027 vervalt de salderingsregeling. Netstroom die in een thuisbatterij wordt opgeslagen en later via dezelfde aansluiting wordt teruggeleverd, wordt daardoor te veel belast. Deze pagina legt uit waarom, onder welke voorwaarden een leverancier dat mag corrigeren, en wat het Open Batterij Protocol (OBP) daaraan wil bijdragen.

!!! note "Status"
    OBP is een **concept**. Het Beleidsbesluit schrijft geen vaste rekenmethode voor; de inspecteur beoordeelt de meetmethode per geval. De rekenregels van OBP zijn daarom een voorstel. Niets op deze site is een standpunt van de Belastingdienst.

## Het einde van de saldering

Tot en met 2026 mag een kleinverbruiker teruggeleverde stroom wegstrepen tegen afgenomen stroom. Over het saldo betaal je energiebelasting. Of een kWh uit de batterij, van de zonnepanelen of rechtstreeks uit het net kwam, maakt voor de belasting dan niet uit.

Vanaf 1 januari 2027 valt dat wegstrepen weg. Elke kWh die je afneemt, wordt belast. Een kWh die je teruglevert, levert geen belasting terug.

## Waarom batterijstroom te veel belast wordt

Energiebelasting is een heffing op stroom die wordt geleverd om te verbruiken. Neem een thuisbatterij die 's nachts goedkoop laadt uit het net en de stroom 's ochtends weer aan het net verkoopt (handel):

```mermaid
flowchart LR
    N1[Net] -- "afname: energiebelasting betaald" --> B[Thuisbatterij]
    B -- "teruglevering: geen belasting terug" --> N2[Net]
    N2 --> A[Andere afnemer<br/>verbruikt de stroom]
```

Over de afname betaalt de klant energiebelasting, maar het huishouden heeft die stroom niet verbruikt: ze is alleen opgeslagen en weer teruggeleverd. Zonder saldering valt de belasting over die kWh niet meer weg. Dat deel van de energiebelasting is **te veel betaald**.

Het gaat alleen om netstroom die aantoonbaar zonder verbruik in huis weer naar het net gaat. Zonnestroom die de batterij laadt, valt erbuiten: daarover is geen energiebelasting betaald. Netstroom die uit de batterij in huis wordt verbruikt, valt er ook buiten: die is gewoon verbruikt.

## De Kamerbrief van 7 december 2026

Volgens de Kamerbrief van 7 december 2026 (kenmerk 2026-0000498712) mag een leverancier die stroom buiten de heffing houden als hij voldoende nauwkeurig kan aantonen om welke stroom het gaat. De kern is stroom die "uitsluitend opgeslagen [wordt] in de thuisbatterij … en **vervolgens** vanuit de thuisbatterij via hetzelfde leveringspunt teruggeleverd", "en dus niet verbruikt in het huishouden".

De brief noemt vier voorwaarden:

1. de slimme meter is leidend;
2. de batterij wordt adequaat gemeten;
3. de correctie wordt per interval van maximaal een kwartier bepaald;
4. de leverancier past anomalie- en fraudedetectie toe.

!!! note "Kwartier en toestand over kwartieren heen"
    De rekenregels van OBP houden een pot bij met netstroom die nog in de batterij zit (zie [Correctie (pot-methode)](rekenregels/index.md)). Die pot loopt over kwartiergrenzen heen. Dat past bij de brief: "vervolgens" is per definitie een volgorde in de tijd, dus laden en later terugleveren liggen vaak in verschillende kwartieren. De eis van maximaal een kwartier gaat over de resolutie waarop de correctie per kwartier wordt bepaald, en daaraan voldoet de pot-methode. Het Beleidsbesluit noemt meetintervallen van ten hoogste een (onbalans)kwartier en schrijft verder geen methode voor.

## Het Beleidsbesluit van 7 december 2026

Het Beleidsbesluit van de Staatssecretaris van Financiën van 7 december 2026, nr. 2026-24087 (Staatscourant 2026, 41157, gepubliceerd op 9 december 2026), voegt aan het Besluit belastingen op milieugrondslag onderdeel 4.11 toe: "Elektriciteitsopslag achter kleinverbruikaansluitingen in een thuisbatterij". Het geldt vanaf 1 januari 2027. De kern:

- het deel van de geleverde elektriciteit dat in een thuisbatterij wordt opgeslagen en via dezelfde aansluiting wordt teruggeleverd, valt niet onder de grondslag van de energiebelasting;
- de inspecteur beoordeelt de meetmethode per geval: slimme meter, meetintervallen van ten hoogste een (onbalans)kwartier, en anomalie- en fraudedetectie;
- een leverancier kan vooraf een standpunt vragen bij de Belastingdienst, kantoor Arnhem.

Het onderdeel noemt geen verliesfactor en geen vaste rekenmethode. De rekenregels van OBP zijn één mogelijke uitwerking, die een leverancier aan de inspecteur kan voorleggen.

## Het TNO-rapport "Meten Op Kwartierbasis"

TNO (rapport TNO-2026-19025, "Meten Op Kwartierbasis") adviseert om **meetdata te controleren** in plaats van eisen te stellen aan de meetketen. TNO noemt:

- de P1-data van de slimme meter, per 1–10 seconden, als controlebron;
- hybride omvormers als knelpunt: zonder meting aan de DC-kant van de batterij is niet te zien welke stroom uit het net kwam;
- de toegang tot batterijdata als knelpunt: die zit vaak achter een fabrikantcloud.

OBP volgt dat advies. De zekerheid komt uit de fysieke consistentie tussen de batterijmeting, de slimme meter (P4-kwartierwaarden van de netbeheerder) en het weer, niet uit vertrouwen in de meetketen of het transport.

## Doel van OBP

Een open standaard plus referentie-implementaties waarmee een zelfgebouwd of merkonafhankelijk batterijsysteem meetdata kan aanleveren waarop een leverancier een verdedigbare correctie kan baseren. Daarvoor is geen fabrikantcloud voor de batterij nodig en geen centraal platform: de klant draait een eigen knooppunt in het eigen netwerk.

Concreet bestaat OBP uit:

1. firmware voor een ESP32 die alle bronnen op hun eigen interval vastlegt, per kwartier records en ruwe meetblokken maakt, buffert zolang het knooppunt onbereikbaar is, en alles betrouwbaar aflevert (zie [Firmware](firmware/index.md));
2. een knooppunt in het eigen netwerk dat records ontvangt, ze alleen toevoegend opslaat en ze later kan doorsturen (zie [Knooppunt](knooppunt/index.md));
3. een controlebibliotheek met rekenregels, validatie en anomaliescores (zie [Rekenregels](rekenregels/index.md));
4. de specificatie van OBP, opgesteld uit wat 1 tot en met 3 opleveren (zie [Protocol](protocol/index.md)).

Hoe ver elk onderdeel is, staat op [Status en roadmap](status.md).

### Non-goals

OBP doet bewust niet aan:

- secure boot of bewijs van de hardware;
- een platform voor anderen;
- ML-modellen;
- bidirectioneel laden;
- MID-certificering van zelfbouwhardware;
- zelf een standpunt van de Belastingdienst verkrijgen.

### Anti-goals

Dit mag OBP nooit worden:

- **correcties die hoger zijn dan wat werkelijk via de batterij is teruggeleverd.** Bij twijfel kiezen de regels altijd de lagere correctie;
- regels die niet uitlegbaar zijn;
- afhankelijk van een fabrikantcloud voor de batterijdata;
- een ontwerp waarin de ontwikkelaar of beheerder van een knooppunt aansprakelijk wordt voor de correctie.

!!! note "Bekende uitzondering: het Envoy-token"
    Een Enphase Envoy heeft eens per jaar een token uit de Enphase-cloud nodig. Het meten zelf gebeurt lokaal. Een verlopen token legt alleen de dagcorrectie stil, niet de nachtcorrectie (zie [Validatie en zekerheid](rekenregels/validatie.md)).

## Randvoorwaarden

- **Wat betrouwbaar is.** Alleen de P4-kwartierwaarden van de netbeheerder en externe weerdata (KNMI) gelden als betrouwbaar. Alles wat via het meetkastje bij de klant loopt, P1 inbegrepen, kan vervalst zijn. De rekenregels en validatie zijn daarop ingericht.
- **Toerekeningsvolgorde.** De toerekeningsvolgorde (zonnestroom gaat eerst, het huis verbruikt eerst netstroom uit de batterij) is een **beleidskeuze** en geen natuurkunde. Het Beleidsbesluit legt geen volgorde vast; een leverancier kan met de inspecteur een andere afspreken.
- **Privacy.** P1-data per seconde verraadt of er iemand thuis is. Ruwe meetblokken gaan alleen naar een leverancier met uitdrukkelijke toestemming van de klant en een afgesproken bewaartermijn (AVG).

## Positie: de leverancier beslist

OBP is geen standpunt van de Belastingdienst en vervangt geen afspraak tussen leverancier en Belastingdienst. OBP levert:

- uitlegbare rekenregels met testvectoren;
- uitkomsten per kwartier, gesplitst naar zekerheidsniveau (nacht en dag);
- validatie per kwartier en een anomalierapport.

De leverancier beslist of en hoe hij die gebruikt. Hij past de methode toe die de Belastingdienst bij hem heeft goedgekeurd, en hij mag bijvoorbeeld de dagcorrectie begrenzen of op nul zetten. Daarom rekent OBP ook een tweede, veelgebruikte methode uit ter vergelijking: de [maandmethode](rekenregels/maandmethode.md).

## Bronnen

- Kamerbrief van 7 december 2026, kenmerk 2026-0000498712.
- TNO, *Meten Op Kwartierbasis*, rapport TNO-2026-19025.
- Beleidsbesluit van de Staatssecretaris van Financiën van 7 december 2026, nr. 2026-24087, Staatscourant 2026, 41157, onderdeel 4.11: [zoek.officielebekendmakingen.nl/stcrt-2026-41157.html](https://zoek.officielebekendmakingen.nl/stcrt-2026-41157.html).
- TNO, *Correctie dubbele energiebelasting thuisbatterijen*, memo van 7 december 2026: [publications.tno.nl](https://publications.tno.nl/publication/34647353/aeWwJzrR/TNO-2026-Correctie-dubbele-energiebelasting-thuisbatterijen.pdf).
