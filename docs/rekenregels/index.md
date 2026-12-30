# Correctie (pot-methode)

Deze pagina beschrijft hoe OBP per kwartier bepaalt hoeveel netstroom via de thuisbatterij is teruggeleverd en dus te veel belast is. De kern is een pot \(G\) met netstroom die aantoonbaar nog in de batterij zit; alleen wat uit die pot naar het net gaat, telt als correctie.

!!! note "Status"
    De pot-methode is gebouwd als **voorlopige berekening** in de [Home Assistant-integratie](../home-assistant/correctie.md) (module `correctie.py`, zonder HA-afhankelijkheden). De controlebibliotheek in C# komt later en moet dezelfde [testvectoren](../protocol/testvectoren.md) halen. Waar de implementatie afwijkt van het ontwerp, staat dat bij de regel en samengevat [onderaan](#verschillen-tussen-ontwerp-en-implementatie).

## Uitgangspunten

- **Bij twijfel de lagere correctie.** Elke regel en elke marge op deze pagina is zo gekozen dat een meetonzekerheid de correctie verlaagt, nooit verhoogt.
- **Zonnestroom gaat eerst.** Laden wordt eerst aan PV toegerekend, teruglevering ook. Alleen wat daarna overblijft, kan netstroom zijn.
- **Het huis verbruikt eerst netstroom.** Ontlaadt de batterij naar het huis, dan gaat dat eerst van de pot af.
- **Uitlegbaar.** Elke stap is een `min`, `max` of aftrekking op tellerstanden in Wh, en per kwartier na te rekenen.

De toerekeningsvolgorde (PV eerst, huis eerst netstroom) is een beleidskeuze, geen natuurkunde. Ze volgt de strikte lezing van de Kamerbrief (zie [Achtergrond](../achtergrond.md)) en kan veranderen als het Beleidsbesluit iets anders voorschrijft.

## Overzicht

```mermaid
flowchart TD
    I[Tellerstanden per kwartier<br/>afname, teruglevering,<br/>batterij geladen/ontladen DC, SoC, PV] --> V{Kwartier geldig?}
    V -- nee --> X[correctie = 0<br/>vervalregel op G]
    V -- ja --> P[PV-bovengrens]
    P --> T[netlading en batterij-naar-net]
    T --> E[marge ε eraf]
    E --> H[huisdeel gaat eerst van G af]
    H --> C[correctie = min batterij-naar-net, G]
    C --> L[netlading bij G, begrensd door SoC]
    L --> O[Uitvoer per kwartier en per maand]
    X --> O
```

## Kanalen per kwartier

Kwartieren zijn UTC-uitgelijnd op 900 seconden; in Nederland valt dat samen met de lokale kwartieren. Alle grootheden zijn verschillen van oplopende tellers over het kwartier, in Wh.

| Symbool | Grootheid | Ontwerp (controlebibliotheek) | Huidige implementatie (HA) |
|---|---|---|---|
| \(A_q\) | afname | P4-kwartierwaarde van de netbeheerder | P1-tellers uit HA, som van tarief 1 en 2 |
| \(T_q\) | teruglevering | P4-kwartierwaarde | P1-tellers uit HA, som van tarief 1 en 2 |
| \(\Delta C_q\) | batterij geladen, DC-kant | `bat_charge_dc` uit het OBP-record | batterijteller uit HA (resolutie 0,1 kWh) |
| \(\Delta D_q\) | batterij ontladen, DC-kant | `bat_discharge_dc` uit het OBP-record | batterijteller uit HA (resolutie 0,1 kWh) |
| \(s_q\) | laadtoestand (SoC), fractie 0–1 | `soc` uit het OBP-record | laagste `min` van de drie 5-minutenblokken van \(q\) |
| \(P_q\) | bovengrens van de PV-opwek | `pv_dc` + Envoy-bovengrens (§6.2) | idem, zie [PV-bovengrens](pv-bovengrens.md) |

In de HA-implementatie komen de tellers uit de 5-minutenstatistiek van de recorder. Het kwartierverschil van een teller is de stand aan het eind van het derde 5-minutenblok van \(q\) min die aan het eind van het derde blok van \(q-1\). Een kwartier telt alleen mee als dat blok van \(q-1\) en alle drie de blokken van \(q\) aanwezig zijn; anders is het ongeldig met reden `ontbreekt`. Zie [Entiteiten en statistieken](../home-assistant/entiteiten.md) voor de configuratie.

De SoC-keuze is conservatief: een lagere SoC geeft een lagere bovengrens voor \(G\).

!!! warning "Waarom de DC-kant"
    Bij een hybride omvormer is aan de AC-kant niet te zien welk deel van de lading uit het net kwam en welk deel rechtstreeks van DC-panelen. Daarom gebruiken de formules de DC-tellers van de batterij en tellen ze de PV-opwek (DC en AC) als bovengrens af.

## Netlading en batterij-naar-net

Per kwartier:

\[
\mathrm{NL}_q = \min\bigl(A_q,\ \max(0,\ \Delta C_q - P_q)\bigr)
\]

\[
\mathrm{BN}^{\ast}_q = \min\bigl(\Delta D_q,\ \max(0,\ T_q - P_q)\bigr)
\]

- **Netlading** \(\mathrm{NL}_q\): het deel van de lading dat niet uit PV kan komen, en nooit meer dan er uit het net is afgenomen.
- **Batterij-naar-net** \(\mathrm{BN}^{\ast}_q\): het deel van de teruglevering dat niet uit PV kan komen, en nooit meer dan de batterij ontladen heeft.

Omdat \(P_q\) een **bovengrens** is van de PV-opwek, vallen beide termen eerder te laag dan te hoog uit. Een te hoge PV-opgave verlaagt alleen de correctie.

### Marge voor uitleesvertraging en kwantisatie (ε)

De batterijtellers worden met een vertraging gelezen (tot `scan_s` = 60 s) en lopen in stappen van 0,1 kWh. Daardoor kan ontlading die in het vorige kwartier naar het huis ging, pas in dit kwartier in de teller verschijnen. Als er in dit kwartier wordt teruggeleverd, zou die verschoven ontlading ten onrechte als batterij-naar-net meetellen. De implementatie trekt daarom een marge af:

\[
\varepsilon_q = \min\bigl(\mathrm{BN}^{\ast}_q,\ \varepsilon_{\max},\ H_{q-1}\bigr),
\qquad
\varepsilon_{\max} = \text{stap} + P_{\text{ontlaad,max}} \cdot \frac{t_{\text{scan}}}{3600}
\]

\[
\mathrm{BN}_q = \mathrm{BN}^{\ast}_q - \varepsilon_q
\]

Met de standaardwaarden is \(\varepsilon_{\max} = 100 + 9450 \cdot 60/3600 = 257{,}5\) Wh.

- De marge is nooit groter dan wat in de vertraging past (\(\varepsilon_{\max}\)).
- De marge is nooit groter dan het huisdeel \(H_{q-1}\) van het vorige kwartier: alleen ontlading die naar het huis ging, kan ten onrechte zijn verschoven.
- Na een ongeldig kwartier is onbekend wat er naar het huis ging. Dan geldt de volle marge (\(H_{q-1} := \varepsilon_{\max}\)).

**Waarom dit conservatief is.** \(\varepsilon_q\) gaat van batterij-naar-net af en komt daardoor bij het huisdeel (zie hieronder). Beide effecten verlagen de correctie: er is minder batterij-naar-net om te corrigeren, en de pot loopt sneller leeg. Een marge die te ruim is, kost dus hooguit correctie; een marge die te krap is, zou correctie kunnen opleveren die niet bestaat.

!!! note "Verschil met het hoofdontwerp"
    De marge ε staat niet in §6.1 van het hoofdontwerp. Ze is toegevoegd na een review van de HA-berekening, omdat HA de tellers met vertraging en grove stappen aanlevert. Of de controlebibliotheek haar ook nodig heeft, hangt af van de resolutie en tijdstempels van de firmwaretellers.

## De pot met netstroom G

\(G\) is de hoeveelheid netstroom (Wh) die aantoonbaar nog in de batterij zit. De pot loopt door over kwartier-, dag- en maandgrenzen heen. Er is geen verliesfactor.

### Geldig kwartier

De stappen worden in deze volgorde uitgevoerd:

\[
\begin{aligned}
H_q &= \Delta D_q - \mathrm{BN}_q && \text{(huisdeel)}\\
G &\leftarrow \max(0,\ G - H_q) && \text{(huis verbruikt eerst netstroom)}\\
K_q &= \min(\mathrm{BN}_q,\ G) && \text{(correctie)}\\
G &\leftarrow G - K_q\\
G &\leftarrow \min\bigl(G + \mathrm{NL}_q,\ \mathrm{cap}_q\bigr) && \text{(netlading erbij, SoC-cap)}
\end{aligned}
\]

met

\[
\mathrm{cap}_q = \max(0,\ s_q - s_{\text{reserve}}) \cdot \text{capaciteit}.
\]

Toelichting per stap:

1. **Huisdeel.** Alles wat de batterij ontlaadt en niet als batterij-naar-net telt, ging naar het huis of verdween als omvormerverlies. Dat gaat eerst van de pot af. Omvormerverliezen tellen zo als huisverbruik en verlagen \(G\) met ongeveer 3–5%. Dat is bewust conservatief.
2. **Correctie.** Van de batterij-naar-net telt alleen het deel dat in de pot zit. Batterijstroom die uit PV kwam, zit niet in de pot en levert geen correctie op.
3. **Netlading pas na de correctie.** Netlading uit dit kwartier telt pas mee voor latere kwartieren. Laden en terugleveren in hetzelfde kwartier kunnen elkaar zo niet versterken.
4. **SoC-cap.** De pot kan nooit meer bevatten dan er boven de reserve in de batterij zit. Ontlaadt de batterij buiten het zicht van de tellers, of meet een teller te veel lading, dan begrenst de SoC de pot.

### De SoC-cap

- \(s_q\) is de laagste SoC in het kwartier (laagste `min` van de drie 5-minutenblokken).
- `capaciteit` is de capaciteit waarop de SoC is gebaseerd. Rapporteert het batterijmanagement een percentage van de bruto capaciteit, dan is dat bruto capaciteit × gezondheid (SOH).
- \(s_{\text{reserve}}\) is de ondergrens waaronder de batterij in de praktijk niet ontlaadt. Een hogere waarde dan de hardwaregrens geeft een lagere cap: de voorzichtige kant.
- Bedrijfsgrenzen zoals "laden tot 93%" veranderen de formule niet; de cap volgt de werkelijke SoC.

In het ontwerp komen `capaciteit`, `soc_reserve` en \(P_{\text{ontlaad,max}}\) uit de **registratie die de leverancier verifieert**, niet uit apparaatdata. In de HA-implementatie zijn het opties van de integratie.

### Ongeldig kwartier: de vervalregel

Een kwartier dat niet door de [validatie](validatie.md) komt, levert geen correctie op. De pot wordt niet op nul gezet, maar loopt leeg alsof de batterij het hele kwartier op vol vermogen naar het huis ontlaadde:

\[
K_q = 0,
\qquad
G \leftarrow \max\Bigl(0,\ G - P_{\text{ontlaad,max}} \cdot f_{\text{DC}} \cdot 0{,}25\ \text{h}\Bigr)
\]

Bij het volgende geldige kwartier wordt \(G\) eerst begrensd op \(\mathrm{cap}\) van dat kwartier, en daarna volgen de gewone stappen met de volle marge ε.

- \(f_{\text{DC}}\) (`dc_factor`, standaard 1,1) dekt dat de DC-ontlading hoger kan liggen dan het nominale AC-vermogen \(P_{\text{ontlaad,max}}\): de omvormer verliest onderweg energie. Met de standaardwaarden is de vervalstap \(9450 \cdot 1{,}1 \cdot 0{,}25 = 2598{,}75\) Wh.
- **Waarom dit conservatief is.** Het slechtste geval wordt aangenomen: alles wat in het ongeldige kwartier ontladen kon worden, ging naar het huis en uit de pot. Een fraudeur wint er niets mee een kwartier ongeldig te maken. Tegelijk wist één storing niet de lading van een hele nacht, wat bij een reset wel zo zou zijn.
- De SoC-cap na het ongeldige kwartier vangt het geval dat de batterij in die tijd verder leegliep dan de vervalstap.

!!! note "Verschil met het hoofdontwerp"
    §6.1 van het hoofdontwerp trekt \(P_{\text{ontlaad,max}} \times 0{,}25\) h af, zonder \(f_{\text{DC}}\). De implementatie neemt de vervalstap 10% ruimer.

## Minuutregel

!!! info "Gepland"
    De minuutregel is nog niet gebouwd. Ze heeft P1-data per minuut nodig, en die komt pas als de firmware P1 zelf uitleest (zie [Status en roadmap](../status.md)).

Zijn alle kritieke kanalen per minuut bekend (in de praktijk 's nachts, of overdag met `pv_dc` als enige PV), dan worden netlading en batterij-naar-net ook per minuut op P1 berekend en opgeteld. Het resultaat is **verplicht begrensd** door de kwartieruitkomst:

\[
\mathrm{NL}_q = \min\Bigl(\sum_{m} \mathrm{NL}_m,\ \mathrm{NL}_q^{\text{kwartier}}\Bigr),
\qquad
\mathrm{BN}_q = \min\Bigl(\sum_{m} \mathrm{BN}_m,\ \mathrm{BN}_q^{\text{kwartier}}\Bigr)
\]

Door de \(\max(0,\cdot)\) per minuut kan de minuutsom op zich hoger uitvallen dan de kwartierwaarde; de begrenzing garandeert dat de uitkomst nooit hoger is dan de kwartiermethode. Wat de minuutregel wel oplevert: laden en ontladen binnen één kwartier maskeren elkaar niet meer, zodat de uitkomst lager en preciezer kan worden.

## Startmoment

- De echte reeks begint op **2027-01-01 00:00 lokale tijd** met \(G = 0\). Stroom van vóór die datum viel onder de saldering en levert geen correctie op.
- De HA-implementatie rekent vóór die datum een **proefreeks** vanaf het eerste kwartier met recorderdata (zo ver als de 5-minutenstatistiek teruggaat, ruim 30 dagen). Die reeks is gemarkeerd als proef, begint ook met \(G = 0\), en telt niet mee in de totalen van 2027. Op 2027-01-01 00:00 begint \(G\) opnieuw op 0.

## Uitvoer

Per kwartier legt de implementatie vast:

| Veld | Betekenis |
|---|---|
| `afname`, `terug`, `geladen`, `ontladen`, `soc_min` | invoer (Wh, SoC als fractie) |
| `pv_max`, `pv_bron` | PV-bovengrens en hoe die bepaald is (zie [PV-bovengrens](pv-bovengrens.md)) |
| `nacht` | zekerheidsniveau: nacht of dag (zie [Validatie en zekerheid](validatie.md)) |
| `geldig`, `reden` | uitkomst van de validatie |
| `netlading`, `naar_net`, `huisdeel`, `eps` | de tussentermen \(\mathrm{NL}_q\), \(\mathrm{BN}_q\), \(H_q\), \(\varepsilon_q\) |
| `correctie` | \(K_q\) |
| `g` | \(G\) na dit kwartier |
| `nl_maand`, `bn_maand` | termen voor de [maandmethode](maandmethode.md) |
| `voorlopig`, `proef` | nog niet definitief; proefreeks van vóór 2027 |

Per periode (dag, maand, jaar) volgen de sommen: correctie totaal, nacht en dag apart, netlading, batterij-naar-net, de maandmethode ter vergelijking, het aantal ongeldige kwartieren, en het voorlopige deel. Het bedrag aan te veel betaalde energiebelasting is

\[
\text{bedrag} = \frac{\sum K_q}{1000} \cdot \text{EB-tarief}
\]

met een instelbaar tarief (standaard € 0,1065 per kWh inclusief btw, het tarief voor 2027).

**Definitief en voorlopig.** Een kwartier wordt definitief zodra de PV-stand van \(q+k\) afgelezen had kunnen zijn: einde van \(q+k\) plus 10 minuten (zie [PV-bovengrens](pv-bovengrens.md)). Tot die tijd rekent de implementatie het kwartier voorlopig door, met de nominale PV-grens waar standen ontbreken, en rekent het bij de volgende run opnieuw vanaf de laatste definitieve \(G\). Definitieve kwartieren worden niet meer herberekend.

## Parameters

| Parameter | Code | Standaard | Gebruik |
|---|---|---|---|
| capaciteit | `capaciteit_wh` | 48 000 Wh | SoC-cap |
| \(s_{\text{reserve}}\) | `soc_reserve` | 0,12 | SoC-cap |
| \(P_{\text{ontlaad,max}}\) | `p_ontlaad_max_w` | 9 450 W | vervalregel, ε, drempel te-groot |
| aansluitwaarde | `p_net_max_w` | 17 250 W | drempel te-groot |
| \(f_{\text{DC}}\) | `dc_factor` | 1,1 | vervalregel, drempel te-groot |
| \(t_{\text{scan}}\) | `scan_s` | 60 s | ε, drempel te-groot |
| stap | `stap_wh` | 100 Wh | ε, drempel te-groot |
| AC-nominaal PV | `ac_nominaal_w` | 3 800 W | nominale PV-grens |
| \(L\) | `rapportage_l_s` | 1 200 s | PV-bovengrens |
| \(f\) | `f_maand` | 1,10 | maandmethode |
| EB-tarief | `eb_per_kwh` | € 0,1065 | bedrag |

De standaardwaarden zijn die van de referentie-installatie; elke installatie stelt ze zelf in.

## Rekenvoorbeeld

Dit is scenario 1 uit de testvectoren (`testvectors/correctie/scenarios.json`): een nacht waarin de batterij uit het net laadt, teruglevert, het huis voedt en daarna weer teruglevert. Standaardparameters, start \(G = 0\), alle kwartieren nacht (dus \(P_q = 0\)) en geldig.

**Invoer** (Wh):

| Kwartier (lokaal, 1 jan 2027) | \(A_q\) | \(T_q\) | \(\Delta C_q\) | \(\Delta D_q\) | \(s_q\) |
|---|---:|---:|---:|---:|---:|
| 00:00 | 2 000 | 0 | 1 900 | 0 | 0,50 |
| 00:15 | 2 000 | 0 | 1 900 | 0 | 0,52 |
| 00:30 | 0 | 1 500 | 0 | 1 700 | 0,45 |
| 00:45 | 0 | 0 | 0 | 500 | 0,44 |
| 01:00 | 0 | 1 000 | 0 | 1 200 | 0,42 |

**Uitkomst** (Wh):

| Kwartier | \(\mathrm{NL}_q\) | \(\varepsilon_q\) | \(\mathrm{BN}_q\) | \(H_q\) | \(K_q\) | \(G\) na |
|---|---:|---:|---:|---:|---:|---:|
| 00:00 | 1 900 | 0 | 0 | 0 | 0 | 1 900 |
| 00:15 | 1 900 | 0 | 0 | 0 | 0 | 3 800 |
| 00:30 | 0 | 0 | 1 500 | 200 | 1 500 | 2 100 |
| 00:45 | 0 | 0 | 0 | 500 | 0 | 1 600 |
| 01:00 | 0 | 257,5 | 742,5 | 457,5 | 742,5 | 400 |
| **Totaal** | **3 800** | | **2 242,5** | | **2 242,5** | |

Uitgewerkt:

- **00:00 en 00:15.** \(\mathrm{NL} = \min(2000, \max(0, 1900 - 0)) = 1900\). De SoC-cap is ruim (\((0{,}50 - 0{,}12) \cdot 48\,000 = 18\,240\)), dus \(G\) groeit naar 1 900 en daarna 3 800.
- **00:30.** \(\mathrm{BN}^{\ast} = \min(1700, 1500) = 1500\). Het vorige huisdeel was 0, dus \(\varepsilon = 0\). Huisdeel \(H = 1700 - 1500 = 200\): \(G = 3800 - 200 = 3600\). Correctie \(K = \min(1500, 3600) = 1500\), \(G = 2100\).
- **00:45.** Alleen ontlading naar het huis: \(H = 500\), \(G = 1600\), geen correctie.
- **01:00.** \(\mathrm{BN}^{\ast} = \min(1200, 1000) = 1000\). Het vorige kwartier ging 500 Wh naar het huis; een deel daarvan kan door de uitleesvertraging in dit kwartier zijn beland. \(\varepsilon = \min(1000, 257{,}5, 500) = 257{,}5\), dus \(\mathrm{BN} = 742{,}5\) en \(H = 1200 - 742{,}5 = 457{,}5\). \(G = 1600 - 457{,}5 = 1142{,}5\); \(K = \min(742{,}5, 1142{,}5) = 742{,}5\); \(G = 400\).

Van de 3 800 Wh netlading is 2 242,5 Wh aantoonbaar zonder verbruik in huis teruggeleverd. Met het standaardtarief is dat \(2{,}2425 \cdot 0{,}1065 \approx\) € 0,24 aan te veel betaalde energiebelasting. De [maandmethode](maandmethode.md) komt voor dezelfde kwartieren op \(\min(3800,\ 1{,}10 \cdot 2500) = 2750\) Wh.

De andere scenario's in de testvectoren dekken af: laden uit PV dat geen correctie geeft, een ongeldig kwartier met vervalregel en SoC-cap, de geldigheidsregels, en de overgang van proefreeks naar 2027.

## Invarianten

De tests controleren naast de scenario's op 200 willekeurige dagen van 96 kwartieren dat altijd geldt:

- \(0 \le K_q \le \mathrm{BN}_q \le \Delta D_q\): nooit meer correctie dan wat de batterij naar het net stuurde;
- \(\mathrm{NL}_q \le A_q\);
- \(0 \le G \le \mathrm{cap}_q\) na elk geldig kwartier;
- \(\sum K_q \le \sum \mathrm{NL}_q\) over elke reeks: nooit meer correctie dan er netlading was.

## Verschillen tussen ontwerp en implementatie

| Onderwerp | Hoofdontwerp (§6.1) | Huidige implementatie (HA) |
|---|---|---|
| Afname en teruglevering | P4 | P1-tellers uit HA; niet controleerbaar voor een leverancier |
| Batterijtellers | DC-kanalen uit OBP-records | batterijtellers uit HA |
| Marge ε | niet aanwezig | afgetrokken van batterij-naar-net |
| Vervalstap | \(P_{\text{ontlaad,max}} \times 0{,}25\) h | \(P_{\text{ontlaad,max}} \times 1{,}1 \times 0{,}25\) h |
| Minuutregel | onderdeel van de regels | niet gebouwd (gepland) |
| Nacht | KNMI-instraling ≈ 0 | zonnehoogte onder −3° (zie [PV-bovengrens](pv-bovengrens.md)) |
| Registratiewaarden | geverifieerd door de leverancier | opties van de integratie |
| Validatie | V1–V11 | een deel, zie [Validatie en zekerheid](validatie.md) |

De HA-berekening is daarom **voorlopig**: ze laat de orde van grootte zien en test de rekenregels op echte data, maar is geen bewijs voor een leverancier.
