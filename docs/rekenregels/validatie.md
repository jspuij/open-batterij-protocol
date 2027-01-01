# Validatie en zekerheid

Een correctie is alleen verdedigbaar als de meetdata eronder klopt. OBP toetst daarom elk kwartier aan harde regels en splitst de uitkomst naar zekerheidsniveau. Deze pagina beschrijft beide, en welke regels het knooppunt nu al toepast.

## Zekerheidsniveaus

Niet elke correctie is even sterk onderbouwd. OBP onderscheidt twee niveaus:

| Niveau | Wanneer | Waarom |
|---|---|---|
| **Nacht (sterk)** | [nacht](pv-bovengrens.md#dag-en-nacht) en P4-teruglevering > 0 | Teruglevering 's nachts kan fysiek alleen uit een batterij of een geregistreerde generator komen. Dit hangt alleen af van P4, de zonnestand (of KNMI) en de registratie. |
| **Dag (zwak)** | alle andere kwartieren met correctie | Hangt af van de PV-opgave van de klant zelf (Envoy, DC-PV-teller, nominaal vermogen). |

- Het zekerheidsniveau volgt uit de zonnestand, nooit uit de opgegeven topologie.
- De totalen van de rekenregels splitsen de correctie in `nacht` en `dag`.
- De specificatie beveelt aan om dagcorrectie alleen toe te kennen als het systeem ook nachtgedrag laat zien (aantoonbare teruglevering uit de batterij 's nachts) en als de PV binnen de verwachting uit het weer valt.
- De leverancier mag de dagcorrectie begrenzen of op nul zetten.

!!! warning "Wat overdag niet uit te sluiten is"
    Een huishouden zonder batterij kan een consistente batterij verzinnen: verzonnen batterijtellers die precies passen bij de afname en teruglevering van de zonnepanelen. Overdag is dat met de regels alleen niet uit te sluiten. 's Nachts wel, want dan moet de P4-teruglevering echt bestaan en kan die nergens anders vandaan komen. Daarom is de nachtcorrectie het sterke niveau.

Een optionele kruiscontrole is de PV-data die de Envoy zelf naar de Enphase-cloud (Enlighten) stuurt: die wijkt af van lokaal gemanipuleerde data.

## Geldigheid per kwartier

De validatie is een **harde poort per kwartier**. Een ongeldig kwartier levert geen correctie op, en voor de potten geldt de [vervalregel](index.md#ongeldig-kwartier-de-vervalregel). Het knooppunt geeft per gecombineerd kwartier `geldig` en de eerste `reden`, in deze voorrang:

| Reden | Wanneer |
|---|---|
| `conflict` | Twee geldige kwartierrecords van hetzelfde apparaat voor hetzelfde kwartier, in verschillende epochs. |
| `schema` | Het enige kwartierrecord van een kritiek apparaat is opgeslagen als ongeldig (`opgeslagen-ongeldig`). |
| `config` | De beschrijving of de registratie past niet: een kanaal met een rol bestaat niet of heeft de verkeerde betekenis, de apparaatbeschrijving is onbekend, het `meter_id` klopt niet, aantal of koppeling van accu's en PV-velden wijkt af van de registratie, of één serienummer hoort bij twee accu's of PV-velden (V13). |
| `wissel` | Eerste kwartier onder een nieuwe beschrijving of registratie met een kritieke wijziging. |
| `gat` | Een gat-record dekt het kwartier, of de seq's ervan. |
| `ontbreekt` | Een kritiek apparaat leverde niets voor dit kwartier, of een grens ontbreekt. |
| `onverbonden` | Onder de [verbintenisregel](../tijdstempels/verbintenis.md): het record van een kritiek apparaat is binnen, maar was niet tijdig verbonden (niet door elke vertrouwde tijdstempeldienst gestempeld binnen `q_einde` + 105 min, en lokaal vóór de definitieve termijn). Het telt dan als ontbrekend. |
| `klok` | De klokonzekerheid van een apparaat met een kritieke rol is groter dan `klok_max`. |
| status van een kanaal | Een kanaal met een kritieke rol is niet `ok` (bijvoorbeeld `deels`, `auth`, `timeout`); de status zelf is de reden. |
| `reset`, `monsters`, `teller-terug` | De stand-intervallen zijn niet te bepalen; zie [Klok en stand-intervallen](standen.md). |
| `soc` | Een SoC buiten 0–100 %. |
| `te-groot` | Een \(\Delta_{laag}\) boven wat fysiek kan: net boven de aansluitwaarde × 0,25 h, een accu boven zijn laad- of ontlaadvermogen × factor × 0,25 h (factor 1,1 bij DC-tellers, 1,0 bij AC-tellers). |
| `intern` | Een onverwachte fout in het combineren of rekenen. Alleen dat kwartier is ongeldig; de volgende rekenen door. |

**Kritiek** zijn de netrollen, alle accurollen, en overdag de PV-velden. 's Nachts is geen enkel PV-kanaal kritiek. Hulpkanalen zijn nooit kritiek: een storing daarin geeft alleen een melding in `details`. *Kritiek hangt af van wie rekent:* een leverancier vervangt de netrollen door P4, zodat een uitgevallen P1-apparaat bij hem het kwartier niet ongeldig maakt. Het P1-apparaat blijft wel verplicht in elke installatie.

## Validatieregels V1–V14

Een regel van de soort *hard* maakt een kwartier ongeldig. Een regel van de soort *vlag* maakt het kwartier niet ongeldig, maar komt in het anomalierapport.

| ID | Regel | Soort | In het knooppunt |
|---|---|---|---|
| V1 | Alle kritieke kanalen `ok`; de serie sluit aan (gat-records tellen als aansluiting, het gat zelf is ongeldig); P4 aanwezig en niet als schatting gemarkeerd (als P4 die vlag levert) | hard | Gebouwd, behalve P4 |
| V2 | Tellers lopen op; \(\Delta \le\) maximaal vermogen \(\times\) 0,25 h \(\times\) 1,1 | hard | Gebouwd (`teller-terug`, `te-groot`) |
| V3 | P1 tegen P4: \(\lvert\Delta\rvert \le \max(10\ \text{Wh},\ 1\%)\). Spoort alleen kapotte hardware op, geen fraude | hard | Gepland |
| V4 | Balans van de omvormer binnen de verliesband, gekalibreerd per bedrijfsstand (laden, ontladen, stand-by) | hard bij kritieke kanalen | Gepland |
| V5 | SoC-continuïteit, per kwartier ruim en per dag cumulatief. Herkalibratie van het batterijmanagement bij ongeveer 100% is vrijgesteld, **maximaal 1× per 24 uur** | hard | Alleen het bereik 0–100 % (`soc`) |
| V6 | Vermogensgrenzen en aansluitwaarde uit de registratie | hard | Gebouwd (`te-groot`) |
| V7 | Balans van de aansluiting: afname − teruglevering (P4) + AC-PV-ondergrens + AC-uitgang − AC-ingang van de omvormer ligt tussen de minimale standby (gekalibreerd) en de aansluitwaarde | hard | Gepland |
| V8 | Netmeter van de omvormer tegen P1 en P4 | vlag | Gepland |
| V9 | Minuten en ruwe meetblokken tellen op tot het kwartier | hard als het blok aanwezig is | Gepland |
| V10 | Per dag: geïntegreerde tellers tegen de eigen tellers van de omvormer | vlag | Gepland |
| V11 | Hetzelfde serienummer van batterij of omvormer op meer dan één aansluiting (EAN) | vlag, voor de leverancier | Niet van toepassing op één knooppunt |
| V12 | Accustappen zichtbaar in P1 op hetzelfde moment. Toont samenhang, geen aanwezigheid; werkt slecht bij nul-export en DSMR 4 | vlag | Gepland |
| V13 | Eén fysiek serienummer bij ten hoogste één instantie per roltype (één accu, één PV-veld). Een hybride omvormer levert dus wel laden, ontladen, SoC en DC-PV | hard | Gebouwd (`config`) |
| V14 | Rendement van een AC-accu: gemeten rendement ≥ η uit de tabel; anders vervangt het gemeten rendement η, vooruit | hard | In de bibliotheek; nog niet toegepast (zie [Rendement](index.md#rendement)) |

**PV tegen het weer** is bewust geen harde regel. Een te hoge PV-opgave verlaagt alleen de correctie. Een te lage opgave is de fraude-richting; die wordt een score in het anomalierapport.

### Kalibratie

Alle drempels zijn parameters. Bij elke drempel beschrijft de specificatie een **kalibratieprocedure**, bijvoorbeeld: "het 99,5e percentiel over 14 dagen eigen geldige data, opnieuw te bepalen na een hardwarewijziging". De procedures per regel worden nog uitgewerkt; de tabel geeft de richting:

| Regel | Wat wordt vastgesteld | Hoe |
|---|---|---|
| V2 | maximaal vermogen per teller | uit de registratie, met een vaste marge van 10% |
| V3 | geen kalibratie | vaste grens van 10 Wh of 1% |
| V4 | verliesband van de omvormer | per bedrijfsstand (laden, ontladen, stand-by), uit eigen geldige data |
| V5 | toegestane SoC-sprong per kwartier en per dag | uit eigen geldige data; vrijstelling voor één herkalibratie per 24 uur |
| V6 | vermogensgrenzen en aansluitwaarde | uit de registratie die de leverancier verifieert |
| V7 | minimale standby van het huis | uit eigen geldige data |
| V14 | rendement van een AC-accu | over 14 dagen eigen data, alleen naar beneden |

Na een hardwarewijziging (andere omvormer, extra batterij, nieuwe meter) worden de gekalibreerde drempels opnieuw bepaald.

!!! info "Gepland"
    De regels met de markering *gepland*, de kalibratie en het maandelijkse anomalierapport: percentage ongeldige kwartieren per regel, correctie per zekerheidsniveau, PV tegen de verwachting uit het weer per panelenveld, cycli per dag, de correctie als aandeel van \(\min(\sum A, \sum T)\), de potten als tijdreeks, samenhang tussen accu en P1, en hoe vaak de Envoy stilstond.
