# Keten, epochs en gaten

Records van één meetkastje vormen een hashketen: elk record bevat de hash van zijn voorganger. Deze pagina beschrijft hoe `stream_epoch`, `seq` en `prev_hash` samenwerken, hoe verlies zichtbaar wordt via gat-records en wat het knooppunt controleert.

## Stroom, epoch en volgnummer

Een **stroom** is de reeks records van één `device_id` met één `stream_epoch`. Binnen een stroom:

- begint `seq` bij 1 en loopt het met precies 1 op per record (apparaatbeschrijvingen, kwartier- én gat-records);
- is het record met `seq` 1 normaal de apparaatbeschrijving (`d`) die voor de epoch geldt (zie [Nieuwe epoch](#nieuwe-epoch) voor de uitzondering);
- bevat elk record met `seq > 1` in `prev_hash` de [recordhash](records.md#recordhash) van het record met `seq − 1`;
- heeft het record met `seq` 1 een lege `prev_hash`;
- loopt `period_start` strikt op over de kwartierrecords.

```mermaid
flowchart LR
    R1["seq 1 · d<br/>prev_hash = leeg"] --> R2["seq 2 · q<br/>prev_hash = H(seq 1)<br/>beschrijving = H(seq 1)"]
    R2 --> R3["seq 3 · gap (tijd)<br/>prev_hash = H(seq 2)"]
    R3 --> R4["seq 4 · q<br/>prev_hash = H(seq 3)"]
    R4 --> R5["…"]
```

Een (`device_id`, `stream_epoch`, `seq`) wijst altijd naar precies één reeks bytes. Het meetkastje hergebruikt een `seq` **nooit** met andere inhoud; het knooppunt weigert een poging daartoe met `seq-conflict`.

### Wanneer een `seq` bestaat

Een `seq` wordt pas toegekend op het moment dat het record in de log-ring in flash wordt vastgelegd. Een record dat is opgebouwd maar door een stroomonderbreking niet (volledig) in de flash is gekomen, heeft nooit bestaan: de entry valt bij het opstarten af op de CRC en dezelfde `seq` wordt opnieuw gebruikt voor het volgende record. Omdat het afgebroken record nooit is verstuurd, levert dat geen conflict op.

De ring is de **enige bron van waarheid** voor de laatste `seq` en de laatste hash. Na een herstart haalt de firmware het nieuwste geldige record uit de ring en berekent de hash daarvan opnieuw. In NVS staan alleen de `stream_epoch` en het watermark (tot waar het knooppunt alles heeft bevestigd).

Daarvoor hoeft het record niet te parsen: epoch en `seq` staan ook in de (CRC-beschermde) kop van de ring-entry, en de hash gaat over de ruwe bytes. Een record dat deze firmware niet begrijpt (bijvoorbeeld na een downgrade, of groter dan ze zelf maakt) houdt de start dus niet tegen en de keten loopt gewoon door. Kunnen zelfs de ruwe bytes niet gelezen worden, dan valt de firmware **niet** terug op een ouder record (de volgende `seq` zou dan al bestaan), maar kiest ze een nieuwe epoch; zie hieronder. Gegevens in de ring worden daarbij nooit gewist.

## Herstart

Bij een gewone herstart (reset, firmware-update, kortstondige stroomuitval) blijft de epoch gelijk en loopt de keten door:

1. De firmware herstelt de ring uit de flash en vindt het laatste record.
2. Ze wacht op een geldige tijd (SNTP). Zonder geldige tijd maakt ze geen records.
3. Zijn er sinds het laatste kwartierrecord van deze epoch kwartieren niet gemeten, dan legt ze eerst een **`"tijd"`-gat-record** vast.
4. Het lopende kwartier is maar gedeeltelijk gemeten; de kanalen krijgen de status `deels`.

De samples van het lopende kwartier staan in het RAM; bij stroomuitval gaan die verloren. Hooguit het lopende kwartier gaat zo verloren.

## Nieuwe epoch

De firmware kiest een nieuwe `stream_epoch` als:

- NVS geen epoch bevat (eerste start, na `erase-flash`), of
- de ring **minder** bevat dan het watermark in NVS belooft. Dan is de toestand verloren gegaan (bijvoorbeeld een gewiste `obp_rec`-partitie), en zou doortellen het risico geven dat een `seq` met andere inhoud wordt hergebruikt, of
- het nieuwste record in de ring niet te lezen is, zodat de laatste `seq` en hash onbekend zijn. Het eerste record van de nieuwe epoch heeft dan geen sleutel 9.

De nieuwe epoch is een willekeurig 32-bits getal ongelijk aan 0, gemaakt met de hardware-RNG terwijl de radio aan staat. Een nieuwe epoch begint weer bij `seq` 1, met de apparaatbeschrijving (`d`). Die gaat in op de volgende kwartiergrens: voor het onvolledige kwartier waarin de epoch begint, komt geen kwartierrecord.

Staat het laatste record van de vorige epoch nog in de ring, dan neemt de firmware de hash daarvan op in **sleutel 9 (`vorige_epoch_hash`)** van het record met `seq` 1 van de nieuwe epoch. Zo blijven twee stromen aan elkaar te koppelen, als dat kan. Sleutel 9 mag alleen bij `seq` 1. Meestal is dat de `d`; moet de ring bij die eerste schrijfactie onbevestigde records wissen, dan neemt een `"seq"`-gat-record `seq` 1 en draagt dat sleutel 9.

Ook de recordversie (sleutel 0) wisselt alleen bij een nieuwe epoch: alle records van één epoch hebben dezelfde versie.

!!! note "Sleutel 9 wordt nog niet gecontroleerd"
    Het knooppunt controleert alleen het formaat van `vorige_epoch_hash` (32 bytes, alleen bij `seq` 1). Het koppelt epochs nog niet aan elkaar en toont geen ketenstatus over epochgrenzen heen. Records met `seq` 1 hebben altijd ketenstatus `ok`.

!!! note "Nieuwe meter of nieuwe omvormer"
    Een nieuwe slimme meter of omvormer is te zien in de apparaatbeschrijving: de P1-bron heeft een ander `meter_id`, een bron een ander serienummer. Het apparaat schrijft dan een nieuwe `d`. Verandert daardoor de betekenis van een kanaal met een rol, of past het `meter_id` niet meer bij de registratie, dan is het kwartier ongeldig voor de correctie (`config`); zie [Installatiebeschrijving](installatie.md#rollen-en-betekenis).

## Gat-records

Een gat-record maakt verlies expliciet. Het heeft zelf een plek in de keten (eigen `seq` en `prev_hash`), zodat de keten doorloopt, en het verklaart een gat elders. Zie [Records](records.md#gat-record-gap) voor de velden.

| `gat_soort` | Betekenis | `gat_van` … `gat_tot` | `gat_epoch` |
|---|---|---|---|
| `"seq"` | Records zijn verloren gegaan voordat het knooppunt ze had bevestigd. | Bereik van verloren `seq`'s (inclusief) | Verplicht: de epoch waarin de verloren records vielen (kan een eerdere epoch zijn dan die van het gat-record zelf) |
| `"tijd"` | Er is niet gemeten; er zijn voor deze tijd nooit records gemaakt. | Bereik in Unix-seconden (inclusief), van het begin van het eerste gemiste kwartier tot één seconde vóór het eerste weer gemeten kwartier | Verboden |

| `gat_reden` | Wanneer (referentiefirmware) |
|---|---|
| `ring-vol` | `"seq"`-gat: de recordring moest records wissen die nog niet bevestigd waren. |
| `stroomuitval` | `"tijd"`-gat na een start door inschakelen of brown-out. |
| `herstart` | `"tijd"`-gat na elke andere herstart (software-reset, watchdog, firmware-update). |
| `geen-tijd` | `"tijd"`-gat voor kwartieren die **tijdens het draaien** zijn overgeslagen, zonder herstart: de klok sprong vooruit (bijvoorbeeld een SNTP-correctie), of een kwartierrecord kon niet worden vastgelegd. Na een start gebruikt de firmware `herstart` of `stroomuitval`. |

### `"seq"`-gaten: ring vol

Is het knooppunt zo lang onbereikbaar dat de recordring (ongeveer 30 dagen) vol raakt, dan moet de ring de oudste sector wissen. Bevat die sector records die nog niet bevestigd zijn, dan doet de firmware eerst het volgende:

1. Ze bepaalt per epoch het bereik `[lo, hi]` van de onbevestigde records die gewist gaan worden.
2. Staat er in die sector zelf al een `"seq"`-gat-record, dan wordt het bereik daarvan meegenomen. Zo blijft de verklaring aaneengesloten: het nieuwe gat-record dekt ook wat het oude verklaarde.
3. Ze legt per epoch een `"seq"`-gat-record vast met reden `ring-vol`, in een gereserveerde ruimte van de huidige sector, **vóórdat** er iets wordt gewist.
4. Pas daarna wordt de sector gewist en het nieuwe kwartierrecord geschreven.

Stroomuitval tussen deze stappen is veilig: bij de volgende poging ziet de firmware dat het nieuwste record al een dekkend gat-record is en schrijft ze het niet opnieuw.

Voor meetblokken die uit `obp_blk` worden gewist voordat ze zijn geüpload, is er geen gat-record maar een melding via `POST /v1/blocks/lost`; zie [Meetblokken](meetblokken.md#verloren-blokken).

### `"tijd"`-gaten: niet gemeten

Na elke start bepaalt de firmware het lopende kwartier \(q_0\). Is er in de huidige epoch een laatste kwartierrecord met `period_start` \(p\) en geldt \(p + 900 < q_0\), dan legt ze een gat-record vast met

\[
\texttt{gat\_van} = p + 900, \qquad \texttt{gat\_tot} = q_0 - 1 .
\]

Het kwartier \(q_0\) zelf wordt wel (gedeeltelijk) gemeten en krijgt een kwartierrecord met status `deels`. Na een nieuwe epoch volgt geen tijdgat: er is dan geen laatste kwartierrecord in die epoch.

Dezelfde controle doet de firmware vóór **elk** kwartierrecord, ook tijdens het draaien. Ontbreken er sinds het laatste vastgelegde kwartier kwartieren, omdat de klok vooruitsprong of omdat het vastleggen van een kwartier mislukte, dan komt er eerst een `"tijd"`-gat-record met reden `geen-tijd`. Een kwartier dat al door een eerder tijdgat is verklaard, krijgt geen tweede gat, ook niet na een herstart.

## Wat het knooppunt controleert

### Bij ontvangst

| Controle | Gevolg |
|---|---|
| Canonieke CBOR en envelop | Anders definitief geweigerd (`niet-canoniek`, `schema`). Een fout in de inhoud geeft `opgeslagen-ongeldig` (zie [Records](records.md#verwerking-door-het-knooppunt)). |
| `device_id` in het record = apparaat van het token | Anders `ander-apparaat`. |
| (`device_id`, epoch, seq) bestaat al met **dezelfde** hash | Idempotent: geldt als opgeslagen. |
| (`device_id`, epoch, seq) bestaat al met een **andere** hash | `seq-conflict`; het record wordt bewaard in de tabel `rejected`. |
| Kwartier ver in de toekomst: `period_start + 900 > nu + 24 h` | Definitief geweigerd: `tijd-onmogelijk`. |
| Kwartier nog niet voorbij: `period_start + 900 > nu + 120 s` | Tijdelijk geweigerd: `kwartier-niet-voorbij`. |
| `period_start` niet strikt oplopend ten opzichte van het dichtstbijzijnde kwartierrecord met lagere én met hogere `seq` in dezelfde epoch | `tijd-niet-oplopend`. Werkt ook als records ongeordend binnenkomen. |
| De epoch bevat al records met een andere versie in sleutel 0 | `versie-gemengd`. De versie wisselt alleen bij een nieuwe epoch. |
| `prev_hash` past niet bij de opgeslagen voorganger, of een opgeslagen opvolger verwijst niet naar dit record | `keten-breuk` (definitief). |

De controle op conflict, de ketencontrole en het opslaan gebeuren in één transactie. Ook een record van een onbekende hogere versie valt onder de ketencontrole: de envelop is bevroren. Een ontbrekende buur is geen breuk maar een open gat; het knooppunt neemt het record dan gewoon op en controleert de aansluiting zodra de buur binnenkomt.

### Ketenstatus per record

De ketenstatus is afgeleide toestand: hij wordt bij het opvragen berekend, zodat de tabel `records` alleen toevoegend blijft. Een record dat te laat binnenkomt, lost een eerder open gat dus vanzelf op.

| Status | Voorwaarde |
|---|---|
| **ok** | `seq` is 1, of het record `seq − 1` is aanwezig en zijn hash is gelijk aan `prev_hash`. |
| **breuk** | Het record `seq − 1` is aanwezig, maar zijn hash is ongelijk aan `prev_hash`. Omdat het knooppunt zo'n record met `keten-breuk` weigert, hoort deze status niet voor te komen; hij blijft bestaan als controle op de opgeslagen gegevens. |
| **gat verklaard** | Het record `seq − 1` ontbreekt, maar een `"seq"`-gat-record van hetzelfde apparaat dekt het: `gat_epoch` = epoch en `gat_van ≤ seq − 1 ≤ gat_tot`. Het gat-record mag in een andere epoch staan. |
| **geweigerd** | Het record `seq − 1` ontbreekt, geen gat-record dekt het, maar het knooppunt heeft het definitief geweigerd (het staat in `rejected`, met een andere reden dan `ander-apparaat`). Het komt dus nooit meer; de reden staat in de lees-API. |
| **open** (onverklaard gat) | Het record `seq − 1` ontbreekt, geen gat-record dekt het en het is niet geweigerd. Dit kan tijdelijk zijn: het record is misschien nog onderweg. |

```mermaid
stateDiagram-v2
    [*] --> open: seq − 1 ontbreekt
    [*] --> ok: seq − 1 aanwezig, hash past
    [*] --> breuk: seq − 1 aanwezig, hash past niet
    open --> ok: seq − 1 komt binnen, hash past
    open --> breuk: seq − 1 komt binnen, hash past niet
    open --> gat_verklaard: dekkend seq-gat-record komt binnen
    gat_verklaard --> ok: seq − 1 komt alsnog binnen
```

### Ketenstatus per apparaat

`GET /v1/devices` vat dit per apparaat samen in het veld `chain`:

| Waarde | Betekenis |
|---|---|
| `breuk` | In minstens één epoch heeft een record een `prev_hash` die niet past bij zijn voorganger. Gaat voor alles; hoort niet voor te komen. |
| `onverklaard-gat` | Geen breuk, maar in minstens één epoch ontbreekt een voorganger zonder dekkend gat-record en zonder weigering. |
| `geweigerd` | Geen breuk en geen onverklaard gat, maar in minstens één epoch is een ontbrekende voorganger definitief geweigerd. |
| `ok` | Geen van de bovenstaande. Verklaarde gaten zijn `ok`. |

Per epoch staan daarnaast de tellingen `chain_open`, `chain_broken`, `gap_explained`, `chain_rejected` (met `rejected_seqs`: seq en reden) en `gap_records`, plus de aaneengesloten bereiken van opgeslagen `seq`'s. Zie [Lees-API](../knooppunt/lees-api.md).

!!! warning "Een verklaard gat is geen geldig kwartier"
    Een gat-record maakt de keten sluitend, maar de kwartieren in het gat zijn voor de correctie **ongeldig**. De rekenregels passen daar de vervalregel toe; zie [Rekenregels](../rekenregels/index.md).

## Voorbeeld

Een stroom van drie records van het apparaat `esp32:0123456789ab` in epoch 185270273. `seq` 1 is de apparaatbeschrijving uit het [voorbeeld op de pagina Records](records.md#voorbeeld) (hash `f6165542…5e12a3`). `seq` 2 is het kwartier van 00:00–00:15 UTC. Daarna valt de stroom uit tot ongeveer 00:50; bij het opstarten legt de firmware een tijdgat vast. Alle waarden zijn verzonnen; de blokhash is een plaatshouder.

=== "seq 2 (kwartier)"

    ```text
    {0: 1, 1: "q", 2: "esp32:0123456789ab", 3: 185270273, 4: 2,
     5: h'f6165542c3b1762f43942b13f1decce9fb48d22c7e5ed7095ff9992c7e5e12a3',
     6: 1798761600,
     10: {1: {0: 12345678, 1: "ok", 2: 900, 3: 0,
              10: [[1798762496800, 12345670], [1798762499000, 12345675], [1798762501100, 12345679]]},
          2: {0: 2000000, 1: "ok", 2: 900, 3: 0},
          3: {0: 120, 1: "ok", 2: 90, 11: [[1798762439000, 119], [1798762509000, 120]]},
          4: {0: 55, 1: "ok", 2: 90, 4: 54, 5: 56},
          5: {0: 1000, 1: "deels", 2: 80, 3: 10, 10: [[1798762491000, 990, 1001], [1798762501000, 995, 1006]]},
          9: {0: null, 1: "ontbreekt", 2: 0, 3: 90}},
     13: {2: h'2222222222222222222222222222222222222222222222222222222222222222'},
     14: {2: [{0: "omvormer", 1: "AB00000001"}]},
     25: h'f6165542c3b1762f43942b13f1decce9fb48d22c7e5ed7095ff9992c7e5e12a3',
     26: {0: "ntp", 1: [{0: "apparaat", 1: 1798762100000, 2: -12, 3: 40}], 2: [[1798761700000, 250]]}}
    ```

    Het kwartier uit het voorbeeld op de pagina Records, nu met de echte `prev_hash`: de hash van de `d` op `seq` 1. Sleutel 5 en sleutel 25 zijn hier gelijk, omdat de `d` de directe voorganger is.

    Recordhash: `a83fcb6540ac6c18bb2c7fbcb2ded9e0763421eb99c7b544023f0831d1159239`

=== "seq 3 (tijdgat)"

    ```text
    {0: 1, 1: "gap", 2: "esp32:0123456789ab", 3: 185270273, 4: 3,
     5: h'a83fcb6540ac6c18bb2c7fbcb2ded9e0763421eb99c7b544023f0831d1159239',
     20: "tijd", 22: 1798762500, 23: 1798764299, 24: "stroomuitval"}
    ```

    Het gat dekt de kwartieren van 00:15 en 00:30 UTC. Het kwartier van 00:45 krijgt `seq` 4 met status `deels`. Hex (104 bytes):

    ```text
    aa00010163676170027265737033323a303132333435363738396162031a0b0b
    00010403055820a83fcb6540ac6c18bb2c7fbcb2ded9e0763421eb99c7b544023f
    0831d1159239146474696a64161a6b36f004171a6b36f70b18186c7374726f6f6d
    75697476616c
    ```

    Recordhash: `70ea8d3581ecebaeac996192e8edd02e38631663c4ae70ed51e03e0af0843dc8`

Let op de volgorde van de sleutels in het gat-record: 0–5, dan 20, 22, 23, 24. Sleutel 6 ontbreekt (die hoort bij een kwartier) en sleutel 21 ontbreekt (verboden bij `"tijd"`). Sleutels vanaf 24 worden met twee bytes gecodeerd (`1818`).
