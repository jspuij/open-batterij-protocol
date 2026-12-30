# Keten, epochs en gaten

Records van één meetkastje vormen een hashketen: elk record bevat de hash van zijn voorganger. Deze pagina beschrijft hoe `stream_epoch`, `seq` en `prev_hash` samenwerken, hoe verlies zichtbaar wordt via gat-records en wat het knooppunt controleert.

## Stroom, epoch en volgnummer

Een **stroom** is de reeks records van één `device_id` met één `stream_epoch`. Binnen een stroom:

- begint `seq` bij 1 en loopt het met precies 1 op per record (kwartier- én gat-records);
- bevat elk record met `seq > 1` in `prev_hash` de [recordhash](records.md#recordhash) van het record met `seq − 1`;
- heeft het record met `seq` 1 een lege `prev_hash`;
- loopt `period_start` strikt op over de kwartierrecords.

```mermaid
flowchart LR
    R1["seq 1 · q<br/>prev_hash = leeg"] --> R2["seq 2 · q<br/>prev_hash = H(seq 1)"]
    R2 --> R3["seq 3 · gap (tijd)<br/>prev_hash = H(seq 2)"]
    R3 --> R4["seq 4 · q<br/>prev_hash = H(seq 3)"]
    R4 --> R5["…"]
```

Een (`device_id`, `stream_epoch`, `seq`) wijst altijd naar precies één reeks bytes. Het meetkastje hergebruikt een `seq` **nooit** met andere inhoud; het knooppunt weigert een poging daartoe met `seq-conflict`.

### Wanneer een `seq` bestaat

Een `seq` wordt pas toegekend op het moment dat het record in de log-ring in flash wordt vastgelegd. Een record dat is opgebouwd maar door een stroomonderbreking niet (volledig) in de flash is gekomen, heeft nooit bestaan: de entry valt bij het opstarten af op de CRC en dezelfde `seq` wordt opnieuw gebruikt voor het volgende record. Omdat het afgebroken record nooit is verstuurd, levert dat geen conflict op.

De ring is de **enige bron van waarheid** voor de laatste `seq` en de laatste hash. Na een herstart haalt de firmware het nieuwste geldige record uit de ring en berekent de hash daarvan opnieuw. In NVS staan alleen de `stream_epoch` en het watermark (tot waar het knooppunt alles heeft bevestigd).

## Herstart

Bij een gewone herstart (reset, firmware-update, kortstondige stroomuitval) blijft de epoch gelijk en loopt de keten door:

1. De firmware herstelt de ring uit de flash en vindt het laatste record.
2. Ze wacht op een geldige tijd (SNTP). Zonder geldige tijd maakt ze geen records.
3. Zijn er sinds het laatste kwartierrecord van deze epoch kwartieren niet gemeten, dan legt ze eerst een **`"tijd"`-gat-record** vast.
4. Het lopende kwartier is maar gedeeltelijk gemeten en krijgt de kanaalstatus `deels`.

De samples van het lopende kwartier staan in het RAM; bij stroomuitval gaan die verloren. Hooguit het lopende kwartier gaat zo verloren.

## Nieuwe epoch

De firmware kiest een nieuwe `stream_epoch` als:

- NVS geen epoch bevat (eerste start, na `erase-flash`), of
- de ring **minder** bevat dan het watermark in NVS belooft. Dan is de toestand verloren gegaan (bijvoorbeeld een gewiste `obp_rec`-partitie), en zou doortellen het risico geven dat een `seq` met andere inhoud wordt hergebruikt.

De nieuwe epoch is een willekeurig 32-bits getal ongelijk aan 0, gemaakt met de hardware-RNG terwijl de radio aan staat. Een nieuwe epoch begint weer bij `seq` 1.

Staat het laatste record van de vorige epoch nog in de ring, dan neemt de firmware de hash daarvan op in **sleutel 9 (`vorige_epoch_hash`)** van het eerste kwartierrecord van de nieuwe epoch. Zo blijven twee stromen aan elkaar te koppelen, als dat kan.

!!! note "Sleutel 9 wordt nog niet gecontroleerd"
    Het knooppunt controleert alleen het formaat van `vorige_epoch_hash` (32 bytes, alleen bij `seq` 1). Het koppelt epochs nog niet aan elkaar en toont geen ketenstatus over epochgrenzen heen. Records met `seq` 1 hebben altijd ketenstatus `ok`.

!!! info "Gepland: series"
    Het ontwerp definieert een **serie** als (`device_id`, `stream_epoch`, P1-equipment-ID). Bij een nieuwe slimme meter of een nieuw apparaat begint een nieuwe serie, en het kwartier van de wissel is ongeldig voor de correctie. Dat wordt relevant zodra het P1-equipment-ID (gereserveerde sleutel 16) in het record komt (M2).

## Gat-records

Een gat-record maakt verlies expliciet. Het heeft zelf een plek in de keten (eigen `seq` en `prev_hash`), zodat de keten doorloopt, en het verklaart een gat elders. Zie [Kwartierrecords](records.md#gat-record-gap) voor de velden.

| `gat_soort` | Betekenis | `gat_van` … `gat_tot` | `gat_epoch` |
|---|---|---|---|
| `"seq"` | Records zijn verloren gegaan voordat het knooppunt ze had bevestigd. | Bereik van verloren `seq`'s (inclusief) | Verplicht: de epoch waarin de verloren records vielen (kan een eerdere epoch zijn dan die van het gat-record zelf) |
| `"tijd"` | Er is niet gemeten; er zijn voor deze tijd nooit records gemaakt. | Bereik in Unix-seconden (inclusief), van het begin van het eerste gemiste kwartier tot één seconde vóór het eerste weer gemeten kwartier | Verboden |

| `gat_reden` | Wanneer (referentiefirmware) |
|---|---|
| `ring-vol` | `"seq"`-gat: de recordring moest records wissen die nog niet bevestigd waren. |
| `stroomuitval` | `"tijd"`-gat na een start door inschakelen of brown-out. |
| `herstart` | `"tijd"`-gat na elke andere herstart (software-reset, watchdog, firmware-update). |
| `geen-tijd` | Toegestaan in het schema voor een periode zonder geldige tijd; de huidige firmware gebruikt hiervoor `herstart` of `stroomuitval`, afhankelijk van de reden van de start. |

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

## Wat het knooppunt controleert

### Bij ontvangst

| Controle | Gevolg |
|---|---|
| Schema en canonieke CBOR | Anders definitief geweigerd (`schema`, `niet-canoniek`). |
| `device_id` in het record = apparaat van het token | Anders `ander-apparaat`. |
| (`device_id`, epoch, seq) bestaat al met **dezelfde** hash | Idempotent: geldt als opgeslagen. |
| (`device_id`, epoch, seq) bestaat al met een **andere** hash | `seq-conflict`; het record wordt bewaard in de tabel `rejected`. |
| Kwartier nog niet voorbij: `period_start + 900 > nu + 120 s` | Tijdelijk geweigerd: `kwartier-niet-voorbij`. |
| `period_start` niet strikt oplopend ten opzichte van het dichtstbijzijnde kwartierrecord met lagere én met hogere `seq` in dezelfde epoch | `tijd-niet-oplopend`. Werkt ook als records ongeordend binnenkomen. |

De controle op conflict en het opslaan gebeuren in één transactie. De ketenhash (`prev_hash`) wordt bij ontvangst **niet** afgedwongen: een record met een niet-passende `prev_hash` wordt opgeslagen en daarna als `breuk` gerapporteerd. Zo gaat er geen gegeven verloren, en blijft zichtbaar dat er iets mis is.

### Ketenstatus per record

De ketenstatus is afgeleide toestand: hij wordt bij het opvragen berekend, zodat de tabel `records` alleen toevoegend blijft. Een record dat te laat binnenkomt, lost een eerder open gat dus vanzelf op.

| Status | Voorwaarde |
|---|---|
| **ok** | `seq` is 1, of het record `seq − 1` is aanwezig en zijn hash is gelijk aan `prev_hash`. |
| **breuk** | Het record `seq − 1` is aanwezig, maar zijn hash is ongelijk aan `prev_hash`. |
| **gat verklaard** | Het record `seq − 1` ontbreekt, maar een `"seq"`-gat-record van hetzelfde apparaat dekt het: `gat_epoch` = epoch en `gat_van ≤ seq − 1 ≤ gat_tot`. Het gat-record mag in een andere epoch staan. |
| **open** (onverklaard gat) | Het record `seq − 1` ontbreekt en geen gat-record dekt het. Dit kan tijdelijk zijn: het record is misschien nog onderweg. |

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
| `breuk` | In minstens één epoch heeft een record een `prev_hash` die niet past bij zijn voorganger. Gaat voor alles. |
| `onverklaard-gat` | Geen breuk, maar in minstens één epoch ontbreekt een voorganger zonder dekkend gat-record. |
| `ok` | Geen breuk en geen onverklaard gat. Verklaarde gaten zijn `ok`. |

Per epoch staan daarnaast de tellingen `chain_open`, `chain_broken`, `gap_explained` en `gap_records`, plus de aaneengesloten bereiken van opgeslagen `seq`'s. Zie [Lees-API](../knooppunt/lees-api.md).

!!! warning "Een verklaard gat is geen geldig kwartier"
    Een gat-record maakt de keten sluitend, maar de kwartieren in het gat zijn voor de correctie **ongeldig**. De rekenregels passen daar de vervalregel toe; zie [Rekenregels](../rekenregels/index.md).

## Voorbeeld

Vervolg van het voorbeeld op de pagina [Kwartierrecords](records.md#voorbeeld). Na `seq` 1 (hash `96f5f41d…7ab6b0`) volgt `seq` 2 voor het kwartier 12:15–12:30 UTC. Daarna valt de stroom uit van 12:30 tot ongeveer 13:05; de firmware legt bij het opstarten een tijdgat vast.

=== "seq 2 (kwartier)"

    ```text
    {0: 0, 1: "q", 2: "obp-0123456789ab", 3: 305419896, 4: 2,
     5: h'96f5f41d63872d82ea46966071fa8546b9c67060dd64bf418bf0eabf507ab6b0',
     6: 1800015300, 7: "ntp", 8: "obp-fw 0.1.0",
     10: {"pv_ac": [4812437, "ok", 3]},
     11: {"pv_ac": null},
     12: [[1800015310120, 4812382], [1800015370120, 4812410], [1800015430120, 4812437]],
     13: {"envoy": h'0000000000000000000000000000000000000000000000000000000000000000'},
     14: {"envoy": "123456789012"}}
    ```

    De blokhash is hier een plaatshouder van nullen. Hex (229 bytes):

    ```text
    ae000001617102706f62702d303132333435363738396162031a123456780402
    05582096f5f41d63872d82ea46966071fa8546b9c67060dd64bf418bf0eabf50
    7ab6b0061a6b4a0dc407636e7470086c6f62702d667720302e312e300aa16570
    765f6163831a00496e95626f6b030ba16570765f6163f60c83821b000001a319
    45ed281a00496e5e821b000001a31946d7881a00496e7a821b000001a31947c1
    e81a00496e950da165656e766f79582000000000000000000000000000000000
    000000000000000000000000000000000ea165656e766f796c31323334353637
    3839303132
    ```

    Recordhash: `8a6723d94e5fb308a7bebf2d3fcb49679705c5c3485b1fc28ec1998e155ce827`

=== "seq 3 (tijdgat)"

    ```text
    {0: 0, 1: "gap", 2: "obp-0123456789ab", 3: 305419896, 4: 3,
     5: h'8a6723d94e5fb308a7bebf2d3fcb49679705c5c3485b1fc28ec1998e155ce827',
     7: "ntp", 8: "obp-fw 0.1.0",
     20: "tijd", 22: 1800016200, 23: 1800017999, 24: "stroomuitval"}
    ```

    Het gat dekt de kwartieren 12:30 en 12:45 UTC. Het kwartier van 13:00 krijgt `seq` 4 met status `deels`. Hex (121 bytes):

    ```text
    ac0000016367617002706f62702d303132333435363738396162031a12345678
    04030558208a6723d94e5fb308a7bebf2d3fcb49679705c5c3485b1fc28ec199
    8e155ce82707636e7470086c6f62702d667720302e312e30146474696a64161a
    6b4a1148171a6b4a184f18186c7374726f6f6d75697476616c
    ```

    Recordhash: `47bd7995dd0d01000560b7c032170c6cb5a2107bca23869818984f7869bda3e3`

Let op de volgorde van de sleutels in het gat-record: 0–5, 7, 8, dan 20, 22, 23, 24. Sleutel 6 ontbreekt (verboden bij `"gap"`) en sleutel 21 ontbreekt (verboden bij `"tijd"`). Sleutels vanaf 24 worden met twee bytes gecodeerd (`1818`).
