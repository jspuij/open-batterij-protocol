# Maandmethode ter vergelijking

Naast de [pot-methode](index.md) rekent OBP een tweede, eenvoudigere methode uit: de maandmethode. Ze staat in de uitvoer alleen ter vergelijking, omdat ze in de praktijk wordt toegepast maar hoger kan uitvallen dan wat aantoonbaar via de batterij is teruggeleverd.

## De regel

Per **geldig** kwartier:

\[
\mathrm{nl}_q = \min(A_q,\ \Delta C_q),
\qquad
\mathrm{bn}_q = \min(T_q,\ \Delta D_q)
\]

en per maand:

\[
K_{\text{maand}} = \min\Bigl(\sum_q \mathrm{nl}_q,\ f \cdot \sum_q \mathrm{bn}_q\Bigr)
\]

met afname \(A_q\), teruglevering \(T_q\), batterij geladen \(\Delta C_q\) en ontladen \(\Delta D_q\) (DC-kant) zoals op de pagina [Correctie](index.md#kanalen-per-kwartier), en een verliesfactor \(f\) (instelbaar, standaard 1,10).

- Bij een hybride omvormer gebruikt de maandmethode de DC-batterijtellers. Zonder DC-meting kan de maandmethode bij hybride systemen niets (TNO).
- Ongeldige kwartieren tellen niet mee in de sommen. De [validatieregels](validatie.md) gelden voor beide methodes.

## Herkomst

| | |
|---|---|
| Beschreven | op jeroen.nl, als de methode van Zonneplan |
| Toegepast | door batterijbewijs |
| Kamerbrief en TNO-rapport | **niet** terug te vinden |
| Verliesfactor \(f = 1{,}10\) | herkomst **onbevestigd** |

De maandmethode is daarmee een legitieme variant die leveranciers kunnen gebruiken, maar ze is geen afgeleide van de Kamerbrief. OBP neemt haar op zodat uitkomsten tegen elkaar kunnen worden gelegd, ook met andere hulpmiddelen die deze methode volgen.

## De verliesfactor f

De factor \(f\) staat aan de kant van de teruglevering: de correctie mag tot \(f\) keer de batterij-naar-net-som oplopen. Bij \(f = 1{,}10\) kan de maandcorrectie dus 10% **hoger** zijn dan wat er in die maand uit de batterij naar het net ging. Een voor de hand liggende lezing is dat \(f\) de laad- en ontlaadverliezen van de batterij terugrekent naar de netstroom die ervoor geladen moest worden; de bron daarvan is niet bevestigd.

De pot-methode kent geen verliesfactor. Verliezen tellen daar als huisverbruik en verlagen de pot (zie [Geldig kwartier](index.md#geldig-kwartier)).

## Waarom de maandmethode hoger kan uitvallen

| Verschil | Pot-methode | Maandmethode | Gevolg |
|---|---|---|---|
| PV | afgetrokken als bovengrens (PV gaat eerst) | niet afgetrokken | lading uit PV kan als netlading tellen zolang er tegelijk afname is |
| Huisverbruik uit de batterij | gaat eerst van de pot af | telt niet | netstroom die in huis is verbruikt, kan toch gecorrigeerd worden |
| Volgorde in de tijd | alleen eerder geladen netstroom kan worden teruggeleverd | sommen over de maand | teruglevering vóór het laden telt ook |
| Verliesfactor | geen | \(f = 1{,}10\) | tot 10% boven de batterij-naar-net |
| SoC en vervalregel | pot begrensd door de SoC; vervalregel bij ongeldige kwartieren | geen | geen begrenzing door de werkelijke laadtoestand |

Het omgekeerde kan ook: de pot loopt door over maandgrenzen, de maandmethode niet. Netstroom die op de laatste avond van een maand wordt geladen en de volgende ochtend wordt teruggeleverd, telt in de pot-methode wel en in de maandmethode niet. Ook de marge ε van de pot-methode kan een klein verschil geven. Bij handel die binnen de maand begint en eindigt, wegen de punten uit de tabel zwaarder; in geen van de testscenario's valt de maandmethode lager uit.

## Waarom het nooit het kopgetal is

Een correctie die hoger is dan wat werkelijk via de batterij is teruggeleverd, is een **anti-goal** van OBP (zie [Achtergrond](../achtergrond.md#anti-goals)). De maandmethode kan door de punten hierboven, en zeker door \(f > 1\), boven die grens uitkomen. Daarom:

- is de pot-methode altijd de standaard en het kopgetal, ook voor het bedrag aan te veel betaalde energiebelasting;
- staat de maandmethode alleen als vergelijking in een tweede regel, nooit als kopgetal;
- past de leverancier de methode toe die de Belastingdienst bij hem heeft goedgekeurd. OBP levert beide uitkomsten.

## Vergelijking met de testvectoren

Uit `testvectors/correctie/scenarios.json` (Wh, standaardparameters):

| Scenario | Pot-methode | \(\sum \mathrm{nl}\) | \(\sum \mathrm{bn}\) | Maandmethode | Oorzaak van het verschil |
|---|---:|---:|---:|---:|---|
| Nacht laden, teruglevering, huis, teruglevering | 2 242,5 | 3 800 | 2 500 | 2 750 | huisverbruik uit de batterij, marge ε, en \(f\) |
| Laden uit PV, daarna teruglevering | 0 | 500 | 1 800 | 500 | PV wordt niet afgetrokken: lading uit zonnestroom telt als netlading |
| Ongeldig kwartier, vervalregel, SoC-cap | 742,5 | 5 000 | 1 000 | 1 100 | vervalregel en SoC-cap begrenzen de pot; \(f\) verhoogt de maandmethode |

In het eerste scenario: \(\min(3800,\ 1{,}10 \cdot 2500) = 2750\). Dat is 250 Wh **meer** dan de 2 500 Wh die er in totaal uit de batterij naar het net ging, en 507,5 Wh meer dan de pot-methode.

## In de implementatie

- Per kwartier slaat de implementatie \(\mathrm{nl}_q\) en \(\mathrm{bn}_q\) op (`nl_maand`, `bn_maand`), zodat de C#-controlebibliotheek de uitkomst later per kwartier kan vergelijken. Voor ongeldige kwartieren zijn beide 0.
- De totalen per maand bevatten de maandmethode naast de pot-methode. De Home Assistant-kaart toont haar als tweede regel (zie [Voorlopige correctie](../home-assistant/correctie.md)).

!!! info "Gepland"
    Het anomalierapport van de controlebibliotheek toont per maand beide uitkomsten, het verschil en de oorzaak van dat verschil. Bijvoorbeeld: het deel waarbij netstroom uit de batterij in het huis is verbruikt, of zonnestroom die tegelijk met ontladen werd teruggeleverd.
