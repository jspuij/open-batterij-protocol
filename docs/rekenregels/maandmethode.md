# Maandmethode ter vergelijking

Naast de [pot-methode](index.md) rekent OBP een tweede, eenvoudigere methode uit: de maandmethode. Ze staat in de uitvoer alleen ter vergelijking, omdat ze in de praktijk wordt toegepast maar hoger kan uitvallen dan wat aantoonbaar via de batterij is teruggeleverd.

## De regel

Per **geldig** kwartier:

\[
\mathrm{nl}_q = \min\Bigl(A^{laag},\ \sum_i C_i\Bigr),
\qquad
\mathrm{bn}_q = \min\Bigl(T^{laag},\ \sum_i D_i\Bigr)
\]

en per maand:

\[
K_{\text{maand}} = \min\Bigl(\sum_q \mathrm{nl}_q,\ f \cdot \sum_q \mathrm{bn}_q\Bigr)
\]

met afname \(A^{laag}\), teruglevering \(T^{laag}\), en per accu geladen \(C_i\) en ontladen \(D_i\) zoals op de pagina [Correctie](index.md#invoer-per-kwartier), en een verliesfactor \(f\) (standaard 1,10).

- Bij een hybride omvormer gebruikt de maandmethode de DC-batterijtellers. Zonder DC-meting kan de maandmethode bij hybride systemen niets (TNO).
- Ongeldige kwartieren tellen niet mee in de sommen. De [validatieregels](validatie.md) gelden voor beide methodes.

## Herkomst

| | |
|---|---|
| Beschreven | op jeroen.nl, als de methode van Zonneplan |
| Toegepast | door batterijbewijs |
| Kamerbrief en TNO-rapport *Meten Op Kwartierbasis* | **niet** terug te vinden |
| Beleidsbesluit (onderdeel 4.11) | schrijft geen methode en geen verliesfactor voor |
| Verliesfactor \(f = 1{,}10\) | **voorbeeldwaarde** uit de TNO-memo van 7 december 2026, blz. 3 ("bijv. bij een verlies van 10%, c = 1,10"); niet vastgelegd in het Beleidsbesluit |

De maandmethode is daarmee een legitieme variant die leveranciers kunnen gebruiken, maar ze is geen afgeleide van de Kamerbrief. OBP neemt haar op zodat uitkomsten tegen elkaar kunnen worden gelegd, ook met andere hulpmiddelen die deze methode volgen.

## De verliesfactor f

De factor \(f\) staat aan de kant van de teruglevering: de correctie mag tot \(f\) keer de batterij-naar-net-som oplopen. Bij \(f = 1{,}10\) kan de maandcorrectie dus 10% **hoger** zijn dan wat er in die maand uit de batterij naar het net ging. \(f\) rekent de laad- en ontlaadverliezen van de batterij terug naar de netstroom die ervoor geladen moest worden. De waarde 1,10 staat als voorbeeld in de TNO-memo *Correctie dubbele energiebelasting thuisbatterijen* van 7 december 2026 (blz. 3), bij een verlies van 10%. Volgens die memo is de verliescorrectiefactor een statische factor die centraal wordt vastgesteld; het Beleidsbesluit legt geen waarde vast (zie [Achtergrond](../achtergrond.md#het-beleidsbesluit-van-7-december-2026)).

De pot-methode kent geen verliesfactor. Bij een DC-accu tellen verliezen als huisverbruik en verlagen ze de pot; bij een AC-accu gaat de netlading met het rendement \(\eta\) de pot in (zie [Pot per accu](index.md#pot-per-accu)).

## Waarom de maandmethode hoger kan uitvallen

| Verschil | Pot-methode | Maandmethode | Gevolg |
|---|---|---|---|
| PV | afgetrokken als bovengrens (PV gaat eerst) | niet afgetrokken | lading uit PV kan als netlading tellen zolang er tegelijk afname is |
| Huisverbruik uit de batterij | gaat eerst van de pot af | telt niet | netstroom die in huis is verbruikt, kan toch gecorrigeerd worden |
| Volgorde in de tijd | alleen eerder geladen netstroom kan worden teruggeleverd | sommen over de maand | teruglevering vóór het laden telt ook |
| Verliesfactor | geen; AC-accu's met \(\eta \le 1\) | \(f = 1{,}10\) | tot 10% boven de batterij-naar-net |
| Meerdere accu's | pot per accu; overdracht tussen accu's is geen netstroom | sommen over alle accu's | lading die uit een andere accu kwam, kan als netlading tellen |
| SoC en vervalregel | pot begrensd door de SoC; vervalregel bij ongeldige kwartieren | geen | geen begrenzing door de werkelijke laadtoestand |

Het omgekeerde kan ook: de pot loopt door over maandgrenzen, de maandmethode niet. Netstroom die op de laatste avond van een maand wordt geladen en de volgende ochtend wordt teruggeleverd, telt in de pot-methode wel en in de maandmethode niet. In het geval "installatie zonder PV" uit de testvectoren valt de maandmethode daardoor lager uit (zie hieronder). Bij handel die binnen de maand begint en eindigt, wegen de punten uit de tabel zwaarder.

## Waarom het nooit het kopgetal is

Een correctie die hoger is dan wat werkelijk via de batterij is teruggeleverd, is een **anti-goal** van OBP (zie [Achtergrond](../achtergrond.md#anti-goals)). De maandmethode kan door de punten hierboven, en zeker door \(f > 1\), boven die grens uitkomen. Daarom:

- is de pot-methode altijd de standaard en het kopgetal, ook voor het bedrag aan te veel betaalde energiebelasting;
- staat de maandmethode alleen als vergelijking in een tweede regel, nooit als kopgetal;
- past de leverancier de methode toe die de Belastingdienst bij hem heeft goedgekeurd. OBP levert beide uitkomsten.

## Vergelijking met de testvectoren

Uit de pot-gevallen in `testvectors/v1/correctie.json` (Wh):

| Geval | Pot-methode | \(\sum \mathrm{nl}\) | \(\sum \mathrm{bn}\) | Maandmethode | Oorzaak van het verschil |
|---|---:|---:|---:|---:|---|
| Eén DC-accu, nacht ([rekenvoorbeeld](index.md#rekenvoorbeeld)) | 2 500 | 3 800 | 2 500 | 2 750 | \(f\): 10% boven wat er uit de accu naar het net ging |
| Vechtende accu's | 0 | 1 200 | 1 200 | 1 200 | wat de ene accu laadt, kwam uit de andere; de maandmethode telt het als netlading |
| AC-accu met standby en η | 494 | 640 | 500 | 550 | rendement en SoC-cap in de pot; \(f\) verhoogt de maandmethode |
| Netlading in de ene accu, PV-export uit de andere | 0 | 600 | 1 100 | 600 | de teruglevering kwam uit PV via de andere accu; de maandmethode trekt geen PV af en kent geen pot per accu |
| Installatie zonder PV | 800 | 0 | 800 | 0 | de pot was al gevuld vóór het geval begon; de maandmethode ziet alleen de eigen maand |

In het eerste geval: \(\min(3800,\ 1{,}10 \cdot 2500) = 2750\). Dat is 250 Wh **meer** dan de 2 500 Wh die er in totaal uit de accu naar het net ging.

## In de implementatie

- Per kwartier geven de rekenregels \(\mathrm{nl}_q\) en \(\mathrm{bn}_q\) (`nl_maand`, `bn_maand`), ook in de [gecombineerde kwartieren](../knooppunt/lees-api.md#get-v1installatiesidkwartieren) van het knooppunt. Voor ongeldige kwartieren zijn beide 0.
- De totalen per kalendermaand bevatten de maandmethode naast de pot-methode. De Home Assistant-kaart toont haar als tweede regel (zie [Voorlopige correctie](../home-assistant/correctie.md)).

!!! info "Gepland"
    Het anomalierapport van de controlebibliotheek toont per maand beide uitkomsten, het verschil en de oorzaak van dat verschil. Bijvoorbeeld: het deel waarbij netstroom uit de batterij in het huis is verbruikt, of zonnestroom die tegelijk met ontladen werd teruggeleverd.
