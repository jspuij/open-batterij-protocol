# Lees-API

Deze pagina is de referentie van de HTTP-API van het knooppunt. De aanlever-endpoints voor meetkastjes staan hier kort; het protocol daarachter staat in [Transport, acks en beveiliging](../protocol/transport.md). De lees-API, waarmee Home Assistant en eigen scripts gegevens ophalen, wordt volledig beschreven.

## Algemeen

| Onderwerp | Afspraak |
|---|---|
| Basis-URL | `https://obp.example.net:8443` (alleen HTTPS) |
| Certificaat | Self-signed; vertrouw het via de SPKI-pin, niet via een CA of de hostnaam. |
| Authenticatie | `Authorization: Bearer <token>` op elk verzoek. Zie [rollen](configuratie.md#rollen). |
| Aanleveren | CBOR (`application/cbor`), alleen met een apparaattoken. |
| Lezen | JSON, alleen met een lezer- of beheertoken. Veldnamen in `snake_case`; sleutels van maps (kanaal- en bronnamen) blijven letterlijk. |
| Tijden | `period_start`, `time_from`, `time_to`, `from`, `to`: **seconden** sinds 1970 (UTC). `received_at`: **milliseconden** sinds 1970 (UTC), klok van het knooppunt. |
| Versie | Alle paden beginnen met `/v1`. |

### Endpoints

| Methode | Pad | Rol | Doel |
|---|---|---|---|
| `POST` | `/v1/records` | `device` | Batch kwartier- en gat-records aanleveren |
| `PUT` | `/v1/blocks/{sha256}` | `device` | Eén meetblok aanleveren |
| `POST` | `/v1/blocks/lost` | `device` | Melden dat meetblokken niet meer bestaan |
| `GET` | `/v1/devices` | `lezer`, `beheer` | Overzicht van alle apparaten met ketenstatus |
| `GET` | `/v1/devices/{id}/quarters` | `lezer`, `beheer` | Kwartieren en gaten van één apparaat |
| `GET` | `/v1/devices/{id}/records/{epoch}/{seq}` | `lezer`, `beheer` | De exacte bytes van één record (CBOR) |
| `GET` | `/v1/beschrijvingen/{hash}` | `lezer`, `beheer` | Een apparaatbeschrijving (v1-`d`) |
| `GET` | `/v1/installaties` | `lezer`, `beheer` | Overzicht van de installaties |
| `GET` | `/v1/installaties/{id}` | `lezer`, `beheer` | Eén installatie met apparaten en alle versies van beschrijving en registratie |
| `GET` | `/v1/installaties/{id}/kwartieren` | `lezer`, `beheer` | Gecombineerde kwartieren met correctie |
| `POST` | `/v1/installaties…` | `beheer` | Installaties beheren, zie [Configuratie](configuratie.md#installaties) |
| `GET` | `/v1/tijd` | elk token | Tijd van het knooppunt (ms) |

### Statuscodes in het kort

| Code | Wanneer |
|---|---|
| `200 OK` | Gelukt. |
| `201 Created` | Meetblok nieuw opgeslagen. |
| `204 No Content` | Verliesmelding verwerkt. |
| `400 Bad Request` | Ongeldige parameters of ongeldige CBOR. De body is een JSON-string met de reden. |
| `401 Unauthorized` | Geen `Authorization`-header, geen `Bearer`, of een onbekend token. Lege body. |
| `403 Forbidden` | Geldig token, maar de rol mag dit endpoint niet gebruiken. Lege body. |
| `404 Not Found` | Onbekend apparaat (lezen) of een blok waar geen record van dit apparaat naar verwijst (aanleveren). |
| `413 Payload Too Large` | Body of batch te groot. |
| `422 Unprocessable Entity` | De SHA-256 van een meetblok past niet bij de hash in het pad. |

## Verbinden met `curl`

Het certificaat is self-signed en noemt de hostnaam niet. Gebruik daarom `-k` (sla de CA- en naamcontrole over) **samen met** `--pinnedpubkey`, zodat curl de verbinding afbreekt als de sleutel niet de verwachte is, nog vóór er een token over de lijn gaat:

```sh
PIN='sha256//AAAA…='          # uitvoer van obp-pin, met sha256// ervoor
NODE='https://obp.example.net:8443'
read -rs TOKEN                 # lezer-token plakken

curl -sk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" "$NODE/v1/devices"
```

De pin van een draaiend knooppunt kun je ook op afstand uitrekenen en vergelijken met `obp-pin`:

```sh
openssl s_client -connect obp.example.net:8443 </dev/null 2>/dev/null \
  | openssl x509 -pubkey -noout \
  | openssl pkey -pubin -outform der \
  | openssl dgst -sha256 -binary | base64
```

!!! warning "Nooit `-k` zonder pin"
    Met alleen `-k` accepteert curl elk certificaat, ook dat van een aanvaller op het netwerk, en stuurt het je token mee.

---

## Aanleveren (meetkastje)

Deze endpoints zijn alleen voor apparaattokens. Een lezer- of beheertoken krijgt 403. Het gedrag (bereiken, weigeringen, volgorde) staat uitgebreid in [Transport, acks en beveiliging](../protocol/transport.md).

### `POST /v1/records`

Body: een CBOR-array van bytestrings; elke bytestring is één gecodeerd record. Maximaal 64 records en 256 KiB.

Antwoord (`200`, `application/cbor`): een map met vijf sleutels.

| Sleutel | Inhoud | Element |
|---|---|---|
| `0` | Bereiken: aaneengesloten opgeslagen `seq`'s, voor elke epoch die in de batch voorkwam (over alles wat het knooppunt van die epoch heeft, niet alleen deze batch). | `[epoch, seq_van, seq_tot]` (inclusief) |
| `1` | Definitief afgehandeld (geweigerd en bewaard in `rejected`); het meetkastje mag deze plekken vrijgeven. | `[epoch\|null, seq\|null, reden, index]` |
| `2` | Later opnieuw aanbieden; het knooppunt bewaart niets. | `[epoch\|null, seq\|null, reden, index]` |
| `3` | Tijd van het knooppunt (ms sinds 1970, UTC), één element. | `tijd_ms` |
| `4` | Bijzonderheden bij opgeslagen records: `opgeslagen-onbekend`, `opgeslagen-ongeldig`, `beschrijving-onbekend`. | `[epoch, seq, bijzonderheid, index]` |

Sleutels 3 en 4 zijn toegevoegd met v1; elke waarde is een array, zodat de v0-firmware ze overslaat. Zie [Transport](../protocol/transport.md#antwoord).

`index` is de positie in de verzonden array (vanaf 0).

| Reden | Lijst | Betekenis |
|---|---|---|
| `schema` | 1 | Record voldoet niet aan het schema (epoch en seq zijn dan `null`). |
| `niet-canoniek` | 1 | Geen canonieke CBOR of ongeldige UTF-8 in een tekst (epoch en seq `null`). |
| `ander-apparaat` | 1 | `device_id` in het record hoort niet bij het token. |
| `seq-conflict` | 1 | Deze `epoch`+`seq` bestaat al met andere bytes. |
| `tijd-niet-oplopend` | 1 | `period_start` loopt niet strikt op binnen de epoch. |
| `tijd-onmogelijk` | 1 | Het kwartier eindigt meer dan 24 uur na de klok van het knooppunt (bijvoorbeeld na een kloksprong in het meetkastje). |
| `kwartier-niet-voorbij` | 2 | Het kwartier eindigt meer dan 2 minuten (maar hooguit 24 uur) na de klok van het knooppunt. |
| `keten-breuk` | 1 | Alleen v1 en hoger: `prev_hash` past niet bij de opgeslagen voorganger, of de opgeslagen opvolger verwijst naar een ander record. |
| `versie-gemengd` | 1 | De epoch bevat al records van een andere recordversie. |
| `versie-onbekend` | 2 | Alleen bij een knooppunt van vóór v1. Nu: een hogere versie met een geldige envelop wordt opgeslagen met de bijzonderheid `opgeslagen-onbekend` (sleutel 4). |

Hetzelfde record (zelfde bytes) nog eens sturen is onschuldig: het telt als opgeslagen en verschijnt in de bereiken.

Fouten: `400` als de body geen geldige CBOR-array van bytestrings is of er bytes achter de array staan; `413` bij meer dan 64 records of meer dan 256 KiB.

### `PUT /v1/blocks/{sha256}`

`{sha256}` is de SHA-256 van het blok als 64 hex-tekens. Body: de ruwe bytes van het blok, maximaal 1 MiB.

| Code | Betekenis |
|---|---|
| `201` | Blok nieuw opgeslagen. |
| `200` | Blok was er al. |
| `400` | Pad is geen 64 hex-tekens. |
| `404` | Geen record van dit apparaat verwijst naar deze hash (stuur eerst het record). |
| `413` | Groter dan 1 MiB. |
| `422` | De hash van de inhoud past niet bij het pad. |

### `POST /v1/blocks/lost`

Body: een CBOR-array (met bekende lengte) van bytestrings van 32 bytes, maximaal 64 KiB. Het knooppunt noteert elk blok waar een record van dit apparaat naar verwijst als `verloren`; onbekende hashes worden genegeerd. Antwoord: `204`. Fouten: `400` (geen array, of een hash die geen 32 bytes is), `413`.

---

## `GET /v1/devices`

Overzicht van alle apparaten waarvan het knooppunt records of weigeringen heeft, met de ketenstatus per epoch.

```sh
curl -sk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" "$NODE/v1/devices"
```

```json
{
  "store_id": "0123456789abcdef0123456789abcdef",
  "devices": [
    {
      "device_id": "obp-0123456789ab",
      "current_epoch": 9,
      "last_seq": 2,
      "last_period_start": 1798781400,
      "last_received_at": 1798797747000,
      "last_rx_id": 21,
      "chain": "ok",
      "gap_records": 2,
      "firmware": "obp-fw 0.1.0",
      "channels": ["pv_ac"],
      "rejected": 0,
      "blocks": { "aanwezig": 1, "onderweg": 17, "verloren": 1 },
      "epochs": [
        {
          "epoch": 7,
          "last_seq": 19,
          "last_period_start": 1798777800,
          "ranges": [ { "from": 1, "to": 15 }, { "from": 18, "to": 19 } ],
          "chain_open": 0,
          "chain_broken": 0,
          "gap_explained": 1,
          "gap_records": 2,
          "chain_rejected": 0,
          "rejected_seqs": []
        },
        {
          "epoch": 9,
          "last_seq": 2,
          "last_period_start": 1798781400,
          "ranges": [ { "from": 1, "to": 2 } ],
          "chain_open": 0,
          "chain_broken": 0,
          "gap_explained": 0,
          "gap_records": 0,
          "chain_rejected": 0,
          "rejected_seqs": []
        }
      ]
    }
  ]
}
```

### Velden van het antwoord

| Veld | Type | Betekenis |
|---|---|---|
| `store_id` | string (32 hex) | Willekeurige id van deze database. Zie [store_id](#store_id). |
| `devices` | array | Eén element per apparaat, gesorteerd op `device_id`. |

### Velden per apparaat

| Veld | Type | Betekenis |
|---|---|---|
| `device_id` | string | Apparaat-id, `obp-` plus 12 hex-tekens. |
| `current_epoch` | int \| null | De epoch waarvan het eerste record het laatst binnenkwam (de laatste in `epochs`). Dit is niet per se het hoogste getal. `null` als er alleen weigeringen zijn. |
| `last_seq` | int \| null | Hoogste `seq` in `current_epoch`. |
| `last_period_start` | int \| null | Nieuwste `period_start` over alle epochs (s). |
| `last_received_at` | int | Ontvangsttijd (ms) van het laatst binnengekomen record; `0` als er geen is. |
| `last_rx_id` | int | `rx_id` van het laatst binnengekomen record; `0` als er geen is. |
| `chain` | string | `breuk` als een epoch een ketenbreuk heeft, anders `onverklaard-gat` als er een ontbrekende voorganger zonder gat-record is, anders `geweigerd` als een ontbrekende voorganger definitief is geweigerd, anders `ok`. Behandel elke waarde behalve `ok` als probleem; er kunnen later waarden bijkomen. |
| `gap_records` | int | Aantal gat-records over alle epochs. |
| `firmware` | string \| null | Firmwareversie uit het nieuwste kwartierrecord (op `period_start`). Kwartieren die volgens de klok van het knooppunt nog niet voorbij zijn (meer dan 2 minuten marge), tellen niet mee. |
| `channels` | array van string | Alle kanaalnamen in de kwartierrecords van de 7 dagen tot en met het nieuwste kwartier (zelfde regel voor de toekomst), alfabetisch. Een kanaal dat in één kwartier ontbreekt, blijft zo in de lijst. |
| `rejected` | int | Aantal definitief geweigerde records (tabel `rejected`). |
| `blocks.aanwezig` | int | Verschillende meetblokken waar dit apparaat naar verwijst en die het knooppunt heeft. |
| `blocks.onderweg` | int | Verwezen, nog niet ontvangen en niet als verloren gemeld. |
| `blocks.verloren` | int | Als verloren gemeld en niet (alsnog) ontvangen. |
| `epochs` | array | Per epoch, in volgorde van het eerste binnengekomen record. |

### Velden per epoch

| Veld | Type | Betekenis |
|---|---|---|
| `epoch` | int | Epoch-nummer. |
| `last_seq` | int | Hoogste opgeslagen `seq`. |
| `last_period_start` | int \| null | Nieuwste `period_start` in deze epoch. |
| `ranges` | array van `{from, to}` | Aaneengesloten bereiken van opgeslagen `seq`'s (inclusief). Meer dan één bereik betekent ontbrekende seq's. |
| `chain_open` | int | Records waarvan de voorganger ontbreekt zonder dat een `seq`-gat dat verklaart. |
| `chain_broken` | int | Records waarvan de voorganger er is, maar met een andere hash dan `prev_hash`. |
| `gap_explained` | int | Records waarvan de ontbrekende voorganger door een `seq`-gat wordt verklaard. |
| `gap_records` | int | Gat-records in deze epoch. |
| `chain_rejected` | int | Records waarvan de ontbrekende voorganger definitief is geweigerd (hij staat in `rejected`, bijvoorbeeld met `tijd-onmogelijk`). |
| `rejected_seqs` | array van `{seq, reason}` | Per zo'n geweigerde voorganger zijn `seq` en de reden van de weigering. |

Meer over epochs, ketens en gaten staat in [Keten, epochs en gaten](../protocol/keten.md).

!!! note "`chain_open` is vaak tijdelijk"
    Records komen soms ongeordend binnen, bijvoorbeeld als het meetkastje na een storing zijn ring opnieuw afspeelt. Tot de ontbrekende voorganger binnen is, telt een record als `chain_open`. Blijft het open, dan zijn er records verloren zonder gat-record.

---

## `GET /v1/devices/{id}/quarters`

Kwartier- en gat-records van één apparaat. Het endpoint heeft twee vormen:

| Vorm | Parameters | Gebruik |
|---|---|---|
| **Cursor** | `after_rx` (verplicht), `limit` (optioneel) | Incrementeel synchroniseren: alles wat ná een bepaald aankomstnummer binnenkwam, in aankomstvolgorde, gepagineerd. |
| **Tijdvenster** | `from`, `to` (beide verplicht) | Een tijdvak tonen: kwartieren in `[from, to)` plus overlappende gaten, op tijd gesorteerd, zonder paginering. |

Staat `after_rx` in de query, dan geldt de cursorvorm en worden `from` en `to` genegeerd.

Het knooppunt levert alleen feiten. Het rekent geen delta's per kwartier uit; dat doet de lezer zelf (zie [Entiteiten en statistieken](../home-assistant/entiteiten.md)).

### Cursorvorm: `?after_rx=<n>[&limit=<m>]`

| Parameter | Type | Regel |
|---|---|---|
| `after_rx` | geheel getal ≥ 0 | Geef items met `rx_id > after_rx`. Begin met `0`. |
| `limit` | geheel getal ≥ 1 | Maximaal aantal items per pagina. Standaard en maximum 2000; een grotere waarde wordt teruggebracht tot 2000. |

```sh
curl -sk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" \
  "$NODE/v1/devices/obp-0123456789ab/quarters?after_rx=0&limit=2"
```

```json
{
  "store_id": "0123456789abcdef0123456789abcdef",
  "items": [
    {
      "epoch": 7,
      "seq": 1,
      "rx_id": 1,
      "received_at": 1798797607000,
      "period_start": 1798761600,
      "sources": { "envoy": "123456789012" },
      "channels": { "pv_ac": { "end_wh": 1000, "status": "deels", "samples": 8 } },
      "blocks": { "envoy": "aanwezig" },
      "kind": "q"
    },
    {
      "epoch": 7,
      "seq": 3,
      "rx_id": 2,
      "received_at": 1798797614000,
      "period_start": 1798763400,
      "sources": { "envoy": "123456789012" },
      "channels": { "pv_ac": { "end_wh": 1010, "status": "fout", "samples": 0 } },
      "blocks": { "envoy": "onderweg" },
      "kind": "q"
    }
  ],
  "next_rx": 2,
  "more": true
}
```

| Veld | Betekenis |
|---|---|
| `items` | Items in oplopende `rx_id`-volgorde (volgorde van aankomst, niet van tijd). |
| `next_rx` | `rx_id` van het laatste item op deze pagina; bij een lege pagina de gevraagde `after_rx`. Gebruik hem als `after_rx` van het volgende verzoek. |
| `more` | `true` als er direct nog meer items klaarstaan. |

### Tijdvenster: `?from=<s>&to=<s>`

| Parameter | Type | Regel |
|---|---|---|
| `from` | geheel getal ≥ 0 (s) | Wordt **naar beneden** afgerond op een veelvoud van 900. |
| `to` | geheel getal (s) | Wordt **naar boven** afgerond op een veelvoud van 900. Exclusief. |

Na afronding moet `to > from` en `to − from ≤ 691200` (8 dagen). Voorbeelden:

| Gevraagd | Na afronding | Resultaat |
|---|---|---|
| `from=1798765500&to=1798768200` (01:05–01:50 UTC) | `[1798765200, 1798768800)` (01:00–02:00) | 200 |
| `from=0&to=691200` | `[0, 691200)` | 200 (precies 8 dagen) |
| `from=0&to=691201` | `[0, 692100)` | 400 (langer dan 8 dagen) |
| `from=900&to=900` | `[900, 900)` | 400 (leeg venster) |

Het antwoord bevat:

- elk kwartierrecord met `from ≤ period_start < to`;
- elk gat-record waarvan het tijdvak het venster overlapt (`time_from < to` en `time_to ≥ from`). Bij een `seq`-gat waarvan een buurkwartier ontbreekt, is die grens `null` en loopt het gat aan die kant open door: zonder `time_to` overlapt het elk venster dat eindigt na `time_from`, zonder `time_from` elk venster dat begint vóór of op `time_to`, en zonder beide elk venster;
- gesorteerd op tijd (`period_start` of `time_from`; een gat zonder `time_from` vooraan), dan op `epoch`, dan op `seq`;
- `more` is altijd `false`; `next_rx` is de hoogste `rx_id` in het antwoord (`0` als het leeg is).

```sh
curl -sk --pinnedpubkey "$PIN" -H "Authorization: Bearer $TOKEN" \
  "$NODE/v1/devices/obp-0123456789ab/quarters?from=1798765500&to=1798768200"
```

```json
{
  "store_id": "0123456789abcdef0123456789abcdef",
  "items": [
    {
      "epoch": 7, "seq": 5, "rx_id": 15, "received_at": 1798797705000,
      "gap_kind": "tijd", "gap_epoch": null,
      "seq_from": null, "seq_to": null,
      "time_from": 1798765200, "time_to": 1798766999,
      "reason": "stroomuitval", "kind": "gap"
    },
    {
      "epoch": 7, "seq": 6, "rx_id": 4, "received_at": 1798797628000,
      "period_start": 1798767000,
      "sources": { "envoy": "123456789012" },
      "channels": { "pv_ac": { "end_wh": 1060, "status": "deels", "samples": 9 } },
      "blocks": { "envoy": "onderweg" },
      "kind": "q"
    },
    {
      "epoch": 7, "seq": 7, "rx_id": 5, "received_at": 1798797635000,
      "period_start": 1798767900,
      "sources": { "envoy": "123456789012" },
      "channels": { "pv_ac": { "end_wh": 0, "status": "geen-data", "samples": 0 } },
      "blocks": { "envoy": "onderweg" },
      "kind": "q"
    }
  ],
  "next_rx": 15,
  "more": false
}
```

!!! warning "`next_rx` van een tijdvenster is geen synchronisatiecursor"
    In de venstervorm is `next_rx` alleen de hoogste `rx_id` binnen het venster. Records buiten het venster met een lagere `rx_id` zou je missen als je daarmee verder gaat. Gebruik voor synchronisatie altijd de cursorvorm vanaf `after_rx=0` of vanaf een eerder ontvangen `next_rx` uit de cursorvorm.

### Velden van een kwartier-item (`kind: "q"`)

| Veld | Type | Betekenis |
|---|---|---|
| `kind` | `"q"` | Kwartierrecord. |
| `epoch` | int | Epoch van het record. |
| `seq` | int | Volgnummer binnen de epoch. |
| `rx_id` | int | Aankomstnummer op dit knooppunt. Zie [rx_id](#rx_id-en-paginering). |
| `received_at` | int (ms) | Ontvangsttijd volgens de klok van het knooppunt. |
| `period_start` | int (s) | Begin van het kwartier (UTC, veelvoud van 900). |
| `sources` | object bron → string | Serienummer per bron (bijvoorbeeld `envoy`). Kan leeg zijn als het meetkastje het serienummer niet kent. |
| `channels` | object kanaal → object | Per meetkanaal de eindstand en status, zie hieronder. |
| `blocks` | object bron → string | Per bron de status van het bijbehorende meetblok: `aanwezig`, `onderweg` of `verloren`. |

Per kanaal:

| Veld | Type | Betekenis |
|---|---|---|
| `end_wh` | int | Tellerstand aan het eind van het kwartier in Wh (een lifetime-teller, geen delta). |
| `status` | string | `ok`, `deels`, `geen-data`, `reset`, `token-verlopen` of `fout`. Zie [Kanalen en statussen](../protocol/kanalen.md). |
| `samples` | int | Aantal minuten (of metingen) met geldige data in het kwartier. |

### Velden van een gat-item (`kind: "gap"`)

| Veld | Type | Betekenis |
|---|---|---|
| `kind` | `"gap"` | Gat-record. |
| `epoch`, `seq`, `rx_id`, `received_at` | | Zoals bij een kwartier; het gat-record zit zelf ook in de keten. |
| `gap_kind` | `"tijd"` \| `"seq"` | `tijd`: er zijn kwartieren niet gemeten. `seq`: er zijn records verloren gegaan (bijvoorbeeld een volle ring). |
| `gap_epoch` | int \| null | Bij `seq`: de epoch waarin de seq's ontbreken. Bij `tijd`: `null`. |
| `seq_from`, `seq_to` | int \| null | Bij `seq`: de ontbrekende seq's (inclusief). Bij `tijd`: `null`. |
| `time_from`, `time_to` | int \| null (s) | Het tijdvak van het gat, **beide inclusief** (dus `time_to` eindigt meestal op `…899` of `…999`). Bij `tijd` komen ze uit het record. Bij `seq` leidt het knooppunt ze af: `time_from` = `period_start` van het kwartier vóór het gat + 900, `time_to` = `period_start` van het kwartier erna − 1; `null` als die buur ontbreekt (het gat loopt dan aan die kant open door). |
| `reason` | string \| null | `ring-vol`, `herstart`, `geen-tijd` of `stroomuitval`. |

Voorbeeld van een `seq`-gat:

```json
{
  "epoch": 7, "seq": 18, "rx_id": 16, "received_at": 1798797712000,
  "gap_kind": "seq", "gap_epoch": 7,
  "seq_from": 16, "seq_to": 17,
  "time_from": 1798776000, "time_to": 1798777799,
  "reason": "ring-vol", "kind": "gap"
}
```

### Items van v1-records

Een apparaat met v1-firmware levert andere items. Ze hebben een eigen `kind`, zodat een lezer die alleen `q` en `gap` kent ze overslaat. Een v1-gat-record verschijnt als gewoon `gap`-item (zelfde velden, zelfde betekenis).

| `kind` | Wat | Velden naast `epoch`, `seq`, `rx_id`, `received_at` |
|---|---|---|
| `q1` | v1-kwartierrecord | `versie` (1), `period_start`, `beschrijving` (hex-hash van de geldende `d`), `beschrijving_bekend` (bool: heeft het knooppunt die `d`?), `kanalen`, `blokken` (bron-id → `aanwezig`/`onderweg`/`verloren`), `serienummers` (bron-id → `[{rol, serie}]` of `null`), `klok` (`tijdbron`, `metingen` `[{klok, tijdstip_ms, afwijking_ms, onzekerheid_ms}]`, `sntp_stappen` `[[tijdstip_ms, stap_ms]]`). |
| `d` | apparaatbeschrijving | `versie` (1), `hash`. De inhoud staat op [`GET /v1/beschrijvingen/{hash}`](#get-v1beschrijvingenhash). |
| `ongeldig` | v1-record met een inhoudsfout (opgeslagen-ongeldig) | `soort` (`q`, `gap` of `d`), `period_start` (alleen bij een leesbare kwartiergrens, anders `null`), `reden`. |
| `onbekend` | record van een onbekende versie of soort | `record_versie`, `soort`, `hash`. |

Per kanaal in `kanalen` (sleutel: het kanaal-id als tekst):

| Veld | Type | Betekenis |
|---|---|---|
| `label` | string \| null | Label uit de beschrijving, als die bekend is. |
| `eind` | int \| null | Laatste waarde in het kwartier (ruwe waarde; schaal volgens de beschrijving). |
| `status` | string | Open verzameling; alleen `ok` is bruikbaar. |
| `samples`, `mislukt` | int, int \| null | Geslaagde en mislukte uitlezingen. |
| `min`, `max` | int \| null | Bij momentwaarden. |
| `grensmonsters` | array \| null | `[t_ms, waarde]` of `[t_ms, laag, hoog]`. |
| `aflezingen` | array \| null | `[t_ms, waarde]`. |

In het venster (`from`/`to`) verschijnen `q1`-items en `ongeldig`-items met een `period_start`; `d`- en `onbekend`-items alleen in de cursorvorm. In `GET /v1/devices` komt `firmware` bij een v1-apparaat uit de geldende beschrijving, en `channels` bevat het label van elk kanaal (of het id als er geen label is).

### Foutmeldingen

| Code | Body (JSON-string) | Oorzaak |
|---|---|---|
| 400 | `"after_rx moet een geheel getal ≥ 0 zijn"` | `after_rx` negatief of geen getal. |
| 400 | `"limit moet ≥ 1 zijn"` | `limit` kleiner dan 1 of geen getal. |
| 400 | `"geef after_rx, of from en to (unix-seconden)"` | Geen `after_rx`, en `from` of `to` ontbreekt of is geen getal, of `from` is negatief. |
| 400 | `"to moet na from liggen"` | Na afronding is `to ≤ from`. |
| 400 | `"venster is langer dan 8 dagen"` | Na afronding is het venster langer dan 691200 s. |
| 401 | (leeg) | Geen of onbekend token. |
| 403 | (leeg) | Apparaattoken. |
| 404 | (leeg) | Het knooppunt kent dit apparaat niet: geen records en geen weigeringen. Een apparaat met alleen weigeringen (zoals in `/v1/devices`) geeft `200` met een lege `items`. |

---

## `GET /v1/devices/{id}/records/{epoch}/{seq}`

De exacte bytes van één opgeslagen record, van elke versie en soort (ook `onbekend` en `ongeldig`), als `application/cbor`. Daarover is de recordhash berekend; een lezer kan zo de keten en de hashes zelf controleren. Alleen opgeslagen records: een definitief geweigerd record staat niet hier.

| Code | Wanneer |
|---|---|
| `200` | Gevonden; de body is het record. |
| `400` | `epoch` of `seq` is geen geheel getal. |
| `401` / `403` | Geen of onbekend token / apparaattoken. |
| `404` | Geen opgeslagen record met dit apparaat, deze epoch en deze `seq`. |

## `GET /v1/beschrijvingen/{hash}`

Een apparaatbeschrijving (v1-`d`) op recordhash (64 hex-tekens). Antwoord in JSON:

```json
{
  "hash": "f6165542…5e12a3",
  "device_id": "esp32:0123456789ab",
  "epoch": 185270273,
  "seq": 1,
  "received_at": 1798797600000,
  "beschrijving": {
    "apparaat": { "merk": "obp", "model": "esp32-s3", "hardware": "rev-a", "firmware": "obp-fw 1.0.0" },
    "bronnen": { "1": { "type": "dsmr5", "serienummers": [], "meter_id": "E0000000000000001", "label": "p1" } },
    "kanalen": { "1": { "bron": 1, "grootheid": "energie", "richting": "afname", "meetpunt": "net",
                        "instantie": 0, "eenheid": "Wh", "exponent": 0, "resolutie": 1, "soort": "teller",
                        "reset": "geen", "interval_ms": 1000, "label": "net_afname" } },
    "tijdstip_ms": 1798761590000
  },
  "cbor": "qgABAWFk…"
}
```

- `beschrijving` gebruikt de veldnamen van [Records v1](../protocol/records-v1.md#apparaatbeschrijving-d); ontbrekende optionele velden zijn weggelaten. Vrije velden (sleutel 63) staan onder `leverancier`. Deze weergave is informatief.
- `cbor` is het volledige `d`-record in base64; de hash gaat over die bytes.
- `400` bij een hash die geen 64 hex-tekens is, `404` als het knooppunt deze beschrijving niet heeft (ook bij een ongeldige `d`), `401`/`403` zoals hierboven.

## `GET /v1/installaties`

```json
{
  "installaties": [
    { "id": "thuis", "aangemaakt": 1798758000000, "apparaten": ["esp32:0000000000bb", "esp32:0123456789ab"],
      "beschrijving_versie": 1, "registratie_versie": 1, "begin": 1798761600 }
  ]
}
```

`beschrijving_versie` en `registratie_versie` zijn de hoogste versies (of `null`); `begin` is de vroegste `geldig_vanaf` van een beschrijving (of `null`): vanaf dat kwartier rekent het knooppunt.

## `GET /v1/installaties/{id}`

De installatie met `apparaten` (`device_id`, `aangemaakt`), `beschrijvingen` en `registraties`. Elke versie heeft `versie`, `hash` (hex), `geldig_vanaf`, `aangemaakt`, `impliciet_v0`, `inhoud` (de JSON-weergave van de [beschrijving of registratie](../protocol/installatie.md), informatief), `cbor` (de opgeslagen bytes in base64; de hash gaat daarover) en `verbintenis` (gereserveerd, nu altijd `null`). `impliciete_v0_hash` is de vaste hash van de impliciete v0-beschrijving. `404` als de installatie niet bestaat.

## `GET /v1/installaties/{id}/kwartieren`

Gecombineerde kwartieren van een installatie (ontwerp v1 §7): per kwartier de records van alle apparaten, de rollen volgens de geldende installatiebeschrijving, de klok, de status en de berekening.

| Parameter | Betekenis |
|---|---|
| `van` | Begin in seconden; naar beneden afgerond op een kwartier. |
| `tot` | Einde (exclusief) in seconden; naar boven afgerond op een kwartier. Ten hoogste 8 dagen na `van`. |

Kwartieren vóór de eerste `geldig_vanaf` en kwartieren die nog niet voorbij zijn, staan er niet in.

```json
{
  "installatie": "thuis",
  "van": 1798761600,
  "tot": 1798763400,
  "kwartieren": [
    {
      "period_start": 1798761600,
      "status": "definitief",
      "geldig": true,
      "reden": null,
      "details": [],
      "definitief_op": 1798764000,
      "rekenwijze": "v1",
      "beschrijving_versie": 1,
      "beschrijving_hash": "781dea33…",
      "registratie_versie": 1,
      "registratie_hash": "f536b122…",
      "bibliotheek": "1.0.0",
      "combinator": "1.0.0",
      "eta_tabel": "2026-12-31.2",
      "nacht": true,
      "wissel": false,
      "rollen": [
        { "rol": "accu.0.ontladen", "apparaat": "esp32:0000000000bb", "kanaal": 2, "kanaal_naam": null,
          "kritiek": true, "status": "ok", "herkomst": { "apparaat": "esp32:0000000000bb", "epoch": 21, "seq": 3 },
          "begin": { "lo": 1000, "hi": 1001 }, "eind": { "lo": 1000, "hi": 1001 }, "soc_min": null, "reden": null }
      ],
      "klok": {
        "esp32:0000000000bb": { "afwijking_ms": 1500, "onzekerheid_ms": 150, "geldig": true },
        "esp32:0123456789ab": { "afwijking_ms": 0, "onzekerheid_ms": 0, "geldig": true }
      },
      "wacht_op": [],
      "resultaat": {
        "correctie": 0, "netlading": 1199, "naar_net": 0, "huisdeel": 1, "overdracht": 0, "pv": 0,
        "pv_bronnen": ["nacht"], "afname": 1199, "terug": 0, "eps": null, "nl_maand": 1199, "bn_maand": 0,
        "accus": [ { "g": 1199, "correctie": 0, "c": 1199, "d": 0, "h": 1, "cap": 4900, "deel": 1, "netlading": 1199, "m": 1000 } ]
      }
    }
  ],
  "totaal": { "correctie": 0, "nacht": 0, "dag": 0, "netlading": 1199, "naar_net": 0,
              "kwartieren": 1, "geldig": 1, "ongeldig": 0, "voorlopig": 0, "definitief": 1 }
}
```

### Velden van een gecombineerd kwartier

| Veld | Betekenis |
|---|---|
| `status` | `voorlopig` tot de definitieve termijn voorbij is (plus 5 s marge voor lopende transacties), daarna `definitief`. |
| `geldig`, `reden` | Ongeldig met de eerste reden, in deze voorrang: `conflict`, `schema`, `config`, `wissel`, `gat`, `ontbreekt`, `klok`, daarna een status van een kritiek kanaal (`auth`, `timeout`, …) of een reden uit de rekenregels (`reset`, `monsters`, `te-groot`, `soc`, …). `intern`: een onverwachte fout in het combineren of rekenen; alleen dat kwartier is ongeldig (met de vervalregel), de volgende rekenen door. |
| `details` | Alle gevonden problemen als tekst, ook die na de eerste reden; ook vlaggen die het kwartier niet ongeldig maken (bijvoorbeeld een conflict bij een hulpapparaat). Informatief. |
| `definitief_op` | Unix-seconden waarop het kwartier definitief wordt of werd: einde + de [definitieve termijn](../rekenregels/v1.md#definitieve-termijn) over de kritieke kanalen, en nooit eerder dan `definitief_op` van het vorige kwartier. |
| `rekenwijze` | `v1` (pot per accu) of `v0` (v0-regels met ε, bij de [impliciete v0-beschrijving](../protocol/installatie.md#impliciete-v0-beschrijving)). |
| `beschrijving_*`, `registratie_*` | Versie en hash van de documenten waaronder gerekend is. |
| `bibliotheek`, `combinator`, `eta_tabel` | Versies van de rekenregels, de combinator en de η-tabel. |
| `nacht` | Nacht volgens de [rekenregels](../rekenregels/v1.md#dag-en-nacht). |
| `wissel` | Eerste kwartier onder een nieuwe beschrijvings- of registratieversie. |
| `rollen` | Per rol: kanaal, of de rol kritiek is, de status van het kanaal, `herkomst` (apparaat, epoch en `seq` van het gebruikte record), de stand-intervallen `begin` en `eind` (`lo`/`hi`), bij SoC `soc_min`, en een `reden` als de rol niet bruikbaar is. Bij de impliciete beschrijving staat de v0-naam in `kanaal_naam`. |
| `klok` | Per apparaat de afwijking en onzekerheid tegenover de meter op de eindgrens (ms). |
| `wacht_op` | Apparaten waarvan een voorlopig kwartier nog een record verwacht. |
| `resultaat` | De berekening (ook bij een ongeldig kwartier: dan correctie 0 en de vervalregel op `g`). `null` als er niet gerekend kon worden (geen registratie). Velden zoals in de [uitvoer van de rekenregels](../rekenregels/v1.md#uitvoer); `eps` alleen bij `v0`. |

### Voorlopig en definitief

- Een kwartier gebruikt alleen records die **vóór zijn definitieve termijn** binnen waren (ontvangsttijd van het knooppunt). Zo is de uitkomst reproduceerbaar.
- Zolang de termijn loopt, rekent het knooppunt het kwartier bij elke vraag opnieuw uit (`voorlopig`). Ontbreekt een record van een kritiek apparaat, dan is het voorlopig ongeldig met `ontbreekt` en staat het apparaat in `wacht_op`; komt het record binnen de termijn, dan wordt het kwartier geldig.
- Na de termijn wordt het kwartier één keer uitgerekend en **bewaard** (tabel `installatie_kwartieren`, alleen toevoegen) met de toestand van de pot erna. Een definitief kwartier wordt nooit opnieuw uitgerekend, ook niet als er later records binnenkomen of een nieuwe versie van de bibliotheek komt: wat te laat is, wordt wel opgeslagen (en is te lezen via `/v1/devices`), maar telt niet meer.
- Kwartieren worden op volgorde definitief: de pot van kwartier `q` hangt af van kwartier `q − 1`. Daarom is de termijn van `q` nooit eerder dan die van `q − 1` (een nachtkwartier na een dagkwartier met een Envoy wacht dus ook 70 minuten).
- De termijn zelf hangt alleen af van records die vóór die termijn binnen waren: een record dat te laat komt, kan hem niet meer verlengen.
- Een gemeld gat (`gap`-record of een seq-gat dat de seqs van het kwartier omvat) houdt een kwartier niet tegen: het is dan ongeldig met `gat` zonder te wachten.

Statuscodes: `400` bij ontbrekende of ongeldige `van`/`tot` of een venster langer dan 8 dagen (body: JSON-string met de reden), `404` als de installatie niet bestaat, `401`/`403` zoals hierboven.

## `GET /v1/tijd`

De klok van het knooppunt in milliseconden sinds 1970 (UTC). Elk geldig token mag (ook een apparaattoken). JSON `{"tijd_ms": 1798797600000}`; met `Accept: application/cbor` de CBOR-map `{0: 1798797600000}`. Zie [Transport](../protocol/transport.md#get-v1tijd).

## `rx_id` en paginering

Elk record dat het knooppunt opslaat, krijgt in dezelfde transactie een rij in de tabel `arrivals` met een oplopend `rx_id`. Dat nummer:

- loopt strikt op in volgorde van aankomst en wordt nooit hergebruikt (`AUTOINCREMENT`);
- is ongevoelig voor kloksprongen van het knooppunt, anders dan `received_at`;
- is **globaal** voor het hele knooppunt: bij meerdere apparaten heeft de nummering per apparaat gaten. Dat is normaal;
- verandert niet als hetzelfde record nog eens wordt aangeleverd (een duplicaat krijgt geen nieuw nummer).

Omdat records ongeordend kunnen binnenkomen (een ring die opnieuw wordt afgespeeld, een gat-record dat later volgt), is `rx_id` de enige betrouwbare cursor. Een nieuw item kan een kwartier in het verleden betreffen.

### Synchronisatielus

```mermaid
sequenceDiagram
    participant C as Lezer
    participant N as Knooppunt
    C->>N: GET /v1/devices
    N-->>C: store_id, devices[]
    Note over C: store_id anders dan bewaard?<br/>Dan cursors op 0 en alles opnieuw.
    loop tot more = false
        C->>N: GET /v1/devices/{id}/quarters?after_rx=cursor
        N-->>C: items[], next_rx, more
        Note over C: items verwerken op (device_id, epoch, seq)<br/>cursor = next_rx
    end
    Note over C: cursor en store_id bewaren
```

Een schets in Python met `requests`. De pincontrole is hier weggelaten: geef in de praktijk een sessie mee die de SPKI van het certificaat controleert, zoals de Home Assistant-integratie doet.

```python
import requests

NODE = "https://obp.example.net:8443"

def sync(session: requests.Session, device_id: str, state: dict) -> list[dict]:
    overview = session.get(f"{NODE}/v1/devices", timeout=10).json()
    if state.get("store_id") != overview["store_id"]:
        state.clear()                      # andere of teruggezette database
        state["store_id"] = overview["store_id"]
    cursor = state.get("cursor", 0)
    nieuw = []
    while True:
        page = session.get(
            f"{NODE}/v1/devices/{device_id}/quarters",
            params={"after_rx": cursor}, timeout=10,
        ).json()
        nieuw.extend(page["items"])
        cursor = page["next_rx"]
        if not page["more"]:
            break
    state["cursor"] = cursor
    return nieuw
```

Richtlijnen voor lezers:

- **Sleutel** items op `(device_id, epoch, seq)`. Dat is uniek; `period_start` is dat niet (twee epochs kunnen hetzelfde kwartier hebben).
- **Bewaar** `next_rx` pas nadat je de items hebt verwerkt.
- **Vergelijk** `store_id` bij elk overzicht. Is hij anders, begin dan opnieuw bij `after_rx=0`.
- **Poll** rustig: Home Assistant vraagt elke 60 seconden. Een nieuw kwartier komt hooguit eens per 15 minuten per apparaat.

## `store_id`

Elk antwoord van de lees-API bevat `store_id`: 32 hex-tekens die willekeurig worden gekozen als de database wordt aangemaakt. Zolang de database dezelfde is, blijft hij gelijk. Een lezer gebruikt hem om te zien dat hij met een andere database praat (ander knooppunt, nieuwe installatie, of een teruggezette back-up van een andere database) en dan alles opnieuw op te halen.

Een oudere back-up van **dezelfde** database heeft dezelfde `store_id`. Zie [Back-up en herstel](opslag.md#herstel) voor wat je dan moet doen.
