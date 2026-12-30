# Kaarten

De integratie levert twee dashboardkaarten mee: `obp-kwartier-card` met de kwartierwaarden van een meetkastje, en `obp-correctie-card` met de voorlopige correctie per kwartier. Beide zijn losse webcomponenten zonder afhankelijkheden. De integratie registreert ze zelf; je hoeft geen Lovelace-resource toe te voegen.

Beide kaarten tonen één dag in de tijdzone van Home Assistant, met knoppen voor de vorige en volgende dag. De gegevens komen via de [websocket-commando's](entiteiten.md#websocket-commandos) van de integratie.

## obp-kwartier-card

### Configuratie

```yaml
type: custom:obp-kwartier-card
device_id: obp-0123456789ab      # verplicht
channels: [pv_ac]                # optioneel; standaard alle kanalen van het apparaat
title: Zonnepanelen              # optioneel; standaard "OBP <apparaat>"
entry_id: 0123abcd…              # optioneel; alleen nodig bij meer knooppunten met hetzelfde apparaat
```

| Sleutel | Verplicht | Betekenis |
|---|---|---|
| `device_id` | ja | het OBP-apparaat, zoals in de integratie |
| `channels` | nee | lijst met kanalen om te tonen |
| `title` | nee | titel; het apparaat-ID staat dan klein ernaast |
| `entry_id` | nee | de config-entry; zonder deze sleutel zoekt de kaart de entry die het apparaat kent |

### Wat je ziet

**Kop.** Titel en ketenstatus: *keten in orde*, *onverklaard gat* of *keten gebroken*, elk met een eigen pictogram. Daaronder het laatste kwartier en wanneer het ontvangen is. Ligt het laatste kwartier meer dan 20 minuten achter, dan verschijnt een klokje met de **achterstand**.

**Grafiek.** Per kwartier een staaf met de energie (de delta) per kanaal, gestapeld. De kanalen `p1_export` (teruglevering) en `bat_charge_dc` (batterij laden) staan onder de as, de rest erboven. Elk kanaal heeft een eigen kleur.

**Markeringen.** Status wordt niet alleen met kleur getoond, maar ook met een patroon of vorm, zodat de kaart ook zonder kleur leesbaar is:

| Legenda | Vorm | Betekenis |
|---|---|---|
| gat | grijze diagonale arcering | het kwartier valt in een gat-record |
| fout / geen data | rood met kruisarcering | het kwartier heeft alleen een ongeldige status (`fout`, `geen-data`, `token-verlopen`) |
| deels | stippen over de staaf | het kwartier is niet volledig gemeten (`deels`) |
| ingehaald | driehoekje boven de staaf, met een lijn terug | de delta bevat ook de energie van ontbrekende kwartieren ervoor |
| geen delta | ruitje op de as | er is een geldige status maar geen delta, bijvoorbeeld bij `reset` of `geen-basis` |

**Tooltip.** Beweeg over een kwartier, tik erop of gebruik de pijltjestoetsen (←/→, Home, End, Esc) als de grafiek focus heeft. Je ziet per kanaal de delta, per record de status, het aantal samples en de stand, de [reden](entiteiten.md#delta-regel) als er geen delta is, en per record de epoch, seq en ontvangsttijd. Bij een gat staan de soort (seq of tijd), de reden en de periode.

**Voet.** Het dagtotaal per kanaal in kWh en het aantal kwartieren *ok*, *deels*, *gat* en *fout*. Voor schermlezers staat er een verborgen tabel met alle kwartieren.

### Zomer- en wintertijd

Een dag heeft normaal 96 kwartieren. Op de dag van de overgang naar zomertijd zijn het er **92**, op de dag van de overgang naar wintertijd **100**. De kaart toont dan het werkelijke aantal kolommen. Onder de tijdas staat de UTC-afwijking (bijvoorbeeld `+1` en `+2`), en de tooltip vermeldt bij elk kwartier de afwijking. Zo zijn de twee keer 02:00–03:00 in oktober van elkaar te onderscheiden.

### Kleuren aanpassen

Per kanaal kun je de kleur overschrijven met een CSS-variabele `--obp-color-<kanaal>`, bijvoorbeeld in een thema:

```yaml
obp-color-pv_ac: "#f9a825"
obp-color-p1_import: "#5e35b1"
```

## obp-correctie-card

### Configuratie

```yaml
type: custom:obp-correctie-card
title: Te veel betaalde energiebelasting   # optioneel (dit is de standaard)
entry_id: 0123abcd…                        # optioneel
```

Zonder `entry_id` gebruikt de kaart de eerste geladen entry waarvoor de [correctie](correctie.md) actief is.

### Wat je ziet

**Tegels.** Correctie vandaag (of op de gekozen dag) met het bedrag aan energiebelasting en de splitsing nacht/dag; correctie deze maand met het bedrag; correctie dit jaar; en de netstroom die nu in de batterij zit (\(G\)) met de ingestelde capaciteit.

**Vergelijking.** Een regel met de maandmethode (alleen ter vergelijking, met de factor \(f\)), de netlading en batterij → net van deze maand. De maandmethode is nooit het kopgetal.

**Proefreeks.** Vóór 1 januari 2027, en op dagen met proefkwartieren, staat er een melding dat alles nog onder de saldering valt en dat \(G\) op 1 januari opnieuw op 0 begint.

**Grafiek.** Per kwartier:

- **netlading** (netstroom de batterij in) als blauwe staaf boven de as;
- **batterij → net** onder de as. Het deel dat als correctie telt (te veel belast) is **rood gevuld**; de rest is **oranje gearceerd**;
- **\(G\)** als gestreepte paarse lijn op de rechteras;
- **ongeldige** kwartieren met een grijze arcering over de hele hoogte;
- **voorlopige** kwartieren lichter weergegeven;
- een stippellijn op het huidige moment.

| Legenda | Vorm |
|---|---|
| netlading | gevulde staaf boven de as |
| correctie (te veel belast) | gevulde staaf onder de as |
| batterij → net, geen correctie | gearceerde staaf onder de as |
| G (rechteras) | gestreepte lijn |
| ongeldig | grijze arcering over het kwartier |
| voorlopig | lichtere weergave |

De tooltip per kwartier toont afname, teruglevering, geladen, ontladen, de PV-bovengrens met de bron (Envoy via OBP, Envoy via Home Assistant, nominaal maximum of nacht), netlading en batterij → net met de eventuele marge, de correctie, \(G\) en de SoC. Bij een ongeldig kwartier staat de reden erbij, bijvoorbeeld *Home Assistant of de P1-lezer lag stil*.

**Voet.** De herkomst van de gegevens, het aantal ongeldige kwartieren van de dag en het gebruikte EB-tarief.

Ook deze kaart toont op de dagen van de tijdwissel 92 of 100 kwartieren. De tijdas heeft een label om de drie uur.

Kleuren zijn aan te passen met `--obp-color-netlading`, `--obp-color-naar-net`, `--obp-color-correctie` en `--obp-color-g`.

## Zie ook

- [Entiteiten en statistieken](entiteiten.md)
- [Voorlopige correctie](correctie.md)
