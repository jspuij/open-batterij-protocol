# Home Assistant-integratie

De integratie `obp` haalt kwartierwaarden van je eigen [knooppunt](../knooppunt/index.md) naar Home Assistant: sensoren, uurstatistieken voor het Energy-dashboard en twee kaarten. In een aparte correctie-entry toont ze daarnaast de [correctie](correctie.md) voor te veel betaalde energiebelasting. De integratie leest alleen; ze speelt geen rol in de bewijsketen.

## Rol: alleen lezen

```mermaid
flowchart LR
    ESP[Meetkastje] -- apparaattoken<br/>POST /v1/records --> N[Knooppunt]
    HA[Home Assistant<br/>integratie obp] -- lezer-token, alleen GET<br/>/v1/devices, /v1/devices/…/quarters,<br/>/v1/installaties/…/kwartieren --> N
    HA --> S[Sensoren en<br/>statistieken]
    HA --> K[Kaarten]
```

- De integratie gebruikt een **lezer-token**. Daarmee kan ze niets schrijven; een apparaattoken wordt geweigerd (`not_reader`).
- Elke verbinding wordt gecontroleerd met een **SPKI-pin** van het knooppuntcertificaat. De pincontrole gebeurt direct na de TLS-handshake, vóór er één byte van het verzoek (met het token) is verstuurd. Alleen `https://` is toegestaan.
- Wat de integratie berekent (delta's, uursommen, correctie), staat alleen in Home Assistant. Het knooppunt levert de feiten; zie de [Lees-API](../knooppunt/lees-api.md).

## Installatie

1. Maak op het knooppunt een lezer-token en vraag de pin op:

    ```sh
    obp-token --lezer homeassistant   # toont het token één keer
    obp-pin                           # SPKI-pin van het knooppunt
    ```

    Zie [Configuratie en tokens](../knooppunt/configuratie.md).

2. Kopieer de map `homeassistant/custom_components/obp` uit de repository naar `<config>/custom_components/obp` en herstart Home Assistant.

3. Voeg de integratie toe via **Instellingen → Apparaten en diensten → Integratie toevoegen → OBP** en kies **OBP-knooppunt**. Een [correctie](correctie.md) voeg je daarna op dezelfde manier toe, met **Correctie te veel betaalde energiebelasting**.

De integratie heeft geen extra Python-pakketten nodig en levert de kaarten zelf uit. Je hoeft geen Lovelace-resource toe te voegen.

!!! info "Gepland"
    Installatie via HACS is nog niet beschikbaar. Dat komt later, in een aparte repository.

## Instellen (config flow)

Na de keuze **OBP-knooppunt** heeft de flow drie stappen.

**1. Adres.** Vul het adres van het knooppunt in, bijvoorbeeld `https://obp.example.net:8443`: alleen schema, host en poort, zonder pad. De integratie maakt een TLS-verbinding zonder iets te versturen en leest de pin van het certificaat. Vervang een eventueel voorgevuld adres door dat van je eigen knooppunt.

**2. Pin en token.** Het scherm toont de pin die het knooppunt presenteert:

```text
Het knooppunt op https://obp.example.net:8443 toont deze pin:

AAAA…=
```

!!! warning "Vergelijk de pin"
    Dit is *trust on first use*. Vergelijk de getoonde pin teken voor teken met de uitvoer van `obp-pin` op het knooppunt voordat je verdergaat. Alleen zo weet je dat je met je eigen knooppunt praat en niet met iets ertussen.

Het veld **Pin** is vooraf gevuld met de gezien pin. Een **tweede pin** is optioneel: handig als je binnenkort een nieuw certificaat op het knooppunt zet. Plak daarna het **lezer-token**. De integratie haalt `/v1/devices` op als controle. Mogelijke fouten:

| Fout | Betekenis |
|---|---|
| `https_only` | geen `https://`-adres, of er staat een pad achter |
| `cannot_connect` | knooppunt niet bereikbaar |
| `invalid_pin` | een pin is 44 tekens base64 |
| `pin_mismatch` | het certificaat past niet bij de pin |
| `invalid_auth` | token geweigerd (401) |
| `not_reader` | het token mag niet lezen (403), bijvoorbeeld een apparaattoken |

Per knooppunt kan er één entry zijn; de `store_id` van het knooppunt is de unieke sleutel.

**3. Apparaten.** Kies welke OBP-apparaten (meetkastjes) je wilt zien. Kies je ze allemaal, dan komen apparaten die later op het knooppunt verschijnen vanzelf mee.

## Na het instellen

### Nieuw token (reauth)

Weigert het knooppunt het token (401 of 403), bijvoorbeeld omdat je het hebt ingetrokken, dan start Home Assistant een **reauth**-flow. Maak een nieuw lezer-token met `obp-token --lezer homeassistant` en plak het. Adres en pins blijven gelijk.

### Adres of pin wijzigen (herconfigureren)

Kies **Herconfigureren** bij de integratie om het adres of de pins te vervangen, bijvoorbeeld na een nieuw certificaat op het knooppunt. Het scherm toont de pin die het knooppunt nu presenteert; vergelijk die opnieuw met `obp-pin`. Het token blijft gelijk.

### Melding bij een andere pin (repair)

Presenteert het knooppunt een certificaat dat niet bij de ingestelde pin past, dan:

- verstuurt de integratie **geen** token;
- verschijnt er onder **Instellingen → Reparaties** de melding *OBP: certificaat past niet bij de pin*, met de pin die de server toonde;
- mislukken de updates tot het opgelost is.

Is het certificaat bewust vervangen, gebruik dan **Herconfigureren** en vul de nieuwe pin in. Zo niet, zoek dan uit wie er op dat adres antwoordt. De melding verdwijnt vanzelf na de eerste geslaagde update.

### Opties

Een knooppunt-entry heeft geen opties. Alleen een knooppunt-entry die zelf een correctie bevat, heeft **Configureren**: daar wijzig je die correctie of verplaats je haar naar een eigen correctie-entry; zie [Correctie in een knooppunt-entry verplaatsen](correctie.md#correctie-in-een-knooppunt-entry-verplaatsen). De instellingen van een correctie-entry staan bij die entry onder **Configureren**. **Herconfigureren** geldt alleen voor een knooppunt-entry.

### Diagnostiek

Via **Diagnostiek downloaden** krijg je een JSON-bestand met de instellingen (token en pins weggelaten), de `store_id`, of de laatste update gelukt is, en per apparaat de samenvatting van het knooppunt, het aantal items in de werkset en het aantal delta's per kanaal. Bij een correctie-entry bevat het bestand de instellingen, de modus, de totalen, het aantal voorlopige kwartieren en de laatste fout.

## Ophalen

- Elke **60 seconden** haalt de integratie `/v1/devices` op en daarna per apparaat alle nieuwe aankomsten sinds de vorige keer (cursor `after_rx`). Zo komen ook records binnen die het meetkastje laat aflevert.
- In het geheugen staat een **werkset** van 16 dagen: 7 dagen terugkijken voor de delta-regel plus 9 dagen voor kaart en statistieken. Na een herstart van Home Assistant wordt die opnieuw uit het knooppunt gevuld.
- Is het knooppunt onbereikbaar, dan wacht de integratie steeds langer tot de volgende poging (120 s, 240 s, 480 s, daarna 10 minuten).
- Verandert de `store_id` (ander knooppunt of teruggezette database), dan importeert de integratie alles opnieuw.

## Zie ook

- [Entiteiten en statistieken](entiteiten.md)
- [Correctie](correctie.md)
- [Kaarten](kaarten.md)
- [Lees-API van het knooppunt](../knooppunt/lees-api.md)
