# Kwartierrecords

Een record is een CBOR-map met kleine gehele getallen als sleutels. Er zijn twee soorten: het kwartierrecord (`"q"`), dat één kwartier beschrijft, en het gat-record (`"gap"`), dat verklaart waarom er records of kwartieren ontbreken. Deze pagina beschrijft alle velden, de exacte codering en hoe de recordhash wordt berekend.

## CBOR-regels

Records en meetblokken zijn **deterministische CBOR** volgens RFC 8949 §4.2.1, met een paar extra beperkingen. Een ontvanger moet alles weigeren wat hier niet aan voldoet.

| Regel | Toelichting |
|---|---|
| Kortste codering | Gehele getallen en lengtes in de kortst mogelijke vorm (`23` → `17`, `24` → `1818`). |
| Definite lengths | Geen indefinite-length arrays, maps of strings. |
| Maps gesorteerd | Paren gesorteerd op de **gecodeerde bytes** van de sleutel (bytewise lexicografisch). |
| Eén sleuteltype per map | Binnen één map zijn alle sleutels `uint`, of alle sleutels tekst. Gemengde sleuteltypes zijn verboden. |
| Geen dubbele sleutels | |
| Toegestane typen | `uint` (major type 0), negatieve gehele getallen (major type 1, binnen int64), tekst (3), bytes (2), array (4), map (5) en `null` (`f6`). |
| Verboden | Floats, `true`/`false`, `undefined`, tags, gehele getallen buiten int64 voor velden van type `int`. |
| Geen extra bytes | Na de bovenste waarde volgt niets meer. |
| Geldige UTF-8 | Tekst (major type 3) is geldige UTF-8. Anders: `niet-canoniek`. |
| Nesting | Maximaal 16 niveaus diep; de bovenste waarde is niveau 1. Dieper geeft `schema`. |

!!! note "Waarom één sleuteltype per map"
    Omdat alle sleutels in een map hetzelfde major type hebben, valt de volgorde "eerst op lengte, dan bytewise" (de oudere canonieke CBOR van RFC 7049) samen met de bytewise volgorde van RFC 8949 §4.2.1. Implementaties mogen dus elke van beide sorteerregels gebruiken. De .NET-referentie gebruikt `CborConformanceMode.Canonical` plus een eigen controle op gemengde sleuteltypes.

    Voor uint-sleutels betekent dit: oplopend op numerieke waarde. Voor tekstsleutels: eerst op lengte, dan bytewise (`"a"` < `"b"` < `"aa"`).

Het knooppunt controleert canoniciteit op twee manieren: het leest met een strikte decoder én codeert de gelezen waarde opnieuw. Geeft dat andere bytes, dan volgt de weigering `niet-canoniek`.

## Gemeenschappelijke velden

Elk record, van welke soort ook, heeft deze velden.

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `versie` | uint | Altijd `0` op deze pagina. Versie `1` staat op [Records v1](records-v1.md). Geen uint: `schema`. |
| 1 | `soort` | tekst | `"q"` (kwartier) of `"gap"` (gat). |
| 2 | `device_id` | tekst | `"obp-"` + precies 12 hex-cijfers in **kleine letters** (het wifi-STA-MAC-adres). Patroon `^obp-[0-9a-f]{12}$`. |
| 3 | `stream_epoch` | uint | 1 … 4294967295 (32 bits). 0 is ongeldig: `schema`. |
| 4 | `seq` | uint | ≥ 1. |
| 5 | `prev_hash` | bytes | **Leeg** (`40`) bij `seq` 1; anders precies 32 bytes: de recordhash van `seq − 1` in dezelfde epoch. |
| 7 | `tijdbron` | tekst | `"ntp"` of `"p1"`. |
| 8 | `firmware` | tekst | Niet leeg, bijvoorbeeld `"obp-fw 0.1.0"`. |
| 9 | `vorige_epoch_hash` | bytes(32) | Optioneel. Alleen toegestaan bij `seq` 1. Zie [Keten](keten.md#nieuwe-epoch). |

## Kwartierrecord (`"q"`)

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 6 | `period_start` | uint | Begin van het kwartier in **Unix-seconden UTC**; `period_start % 900 == 0`. Binnen een epoch strikt oplopend over de `"q"`-records (in `seq`-volgorde). |
| 10 | `kanalen` | map tekst → array(3) | Per kanaal `[eindstand_wh, status, samples]`. Zie [Kanalen](kanalen.md). |
| 11 | `minuten` | map tekst → array(15) of `null` | Optioneel. Per kanaal 15 Wh-verschillen per minuut (int), of `null` als het kanaal geen minuutdata heeft. |
| 12 | `envoy` | array van array(2) | Elke **geslaagde** Envoy-poll in het kwartier: `[leestijd_ms, wh_lifetime]`, beide int. Mag leeg zijn. |
| 13 | `blokken` | map tekst → bytes(32) | Per bron (`"envoy"`, …) de SHA-256 van het gecomprimeerde [meetblok](meetblokken.md). Mag een lege map zijn. |
| 14 | `serienummers` | map tekst → tekst | Per bron het serienummer, bijvoorbeeld `"envoy"` → serienummer van de Envoy. Mag een lege map zijn. |
| 15 | `ean` | tekst | Gereserveerd (M2), optioneel. |
| 16 | `p1_equipment_id` | tekst | Gereserveerd (M2), optioneel. |
| 17 | `p1_klokafwijking_ms` | int | Gereserveerd (M2), optioneel. |
| 18 | `minuutstatus` | map tekst → array(15) uint | Gereserveerd (M2), optioneel. |
| 19 | `minuut_max_w` | map tekst → array(15) int | Gereserveerd (M2), optioneel. |

Elk kanaal in sleutel 10 is een array van precies drie elementen:

| Positie | Naam | CBOR-type | Betekenis |
|---|---|---|---|
| 0 | `eindstand_wh` | int | Tellerstand in Wh aan het eind van het kwartier (de laatste geslaagde aflezing). Oplopend, mag negatief zijn in het type maar is dat in de praktijk niet. |
| 1 | `status` | tekst | `ok`, `deels`, `fout`, `geen-data`, `reset` of `token-verlopen`. |
| 2 | `samples` | uint | Aantal geslaagde aflezingen (polls) in het kwartier. |

**Verplicht bij `"q"`:** 0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 13, 14.
**Toegestaan:** daarnaast 9, 11 en 15–19.
**Verboden:** 20–24 en elke andere sleutel.

!!! info "Gepland"
    De gereserveerde sleutels 15–19 worden door de huidige firmware nog niet geschreven. Het knooppunt accepteert ze al, controleert het type (zoals in de tabel) en bewaart ze ongewijzigd. Sleutel 11 schrijft de firmware nu met `{"pv_ac": null}`: de Envoy levert geen betrouwbare minuutdata.

## Gat-record (`"gap"`)

Een gat-record staat gewoon in de keten (het heeft een eigen `seq` en `prev_hash`) en verklaart een gat elders. Zie [Keten, epochs en gaten](keten.md#gat-records) voor de betekenis.

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 20 | `gat_soort` | tekst | `"seq"`: records zijn verloren gegaan. `"tijd"`: er is niet gemeten. |
| 21 | `gat_epoch` | uint (32 bits) | **Verplicht bij `"seq"`, verboden bij `"tijd"`.** De epoch waarin de verloren records vielen; net als `stream_epoch` nooit 0. |
| 22 | `gat_van` | uint | Bij `"seq"`: eerste verloren `seq`. Bij `"tijd"`: eerste niet-gemeten seconde (Unix-s). |
| 23 | `gat_tot` | uint | Idem, **inclusief**. `gat_van ≤ gat_tot`. |
| 24 | `gat_reden` | tekst | `ring-vol`, `herstart`, `geen-tijd` of `stroomuitval`. |

**Verplicht bij `"gap"`:** 0, 1, 2, 3, 4, 5, 7, 8, 20, 22, 23, 24, plus 21 bij `"seq"`.
**Toegestaan:** daarnaast 9.
**Verboden:** 6, 10–19 en elke andere sleutel.

!!! note "Sleutel 9 bij gat-records"
    Het schema staat sleutel 9 toe bij een gat-record met `seq` 1. De referentiefirmware zet sleutel 9 in het record met `seq` 1 van een nieuwe epoch, welk soort dat ook is. Meestal is dat het eerste kwartierrecord. Moet de ring bij de eerste schrijfactie van een nieuwe epoch onbevestigde records wissen, dan krijgt het `"seq"`-gat-record `seq` 1 en draagt dat sleutel 9; het eerste kwartierrecord (`seq` 2) heeft hem dan niet. Tot en met firmware 0.1.3 liet de firmware sleutel 9 in dat geval helemaal weg.

## Tijd

| Veld | Eenheid |
|---|---|
| `period_start`, `gat_van`/`gat_tot` bij `"tijd"` | Unix-**seconden** UTC |
| `leestijd_ms` (sleutel 12) en tijdkolommen in meetblokken | Unix-**milliseconden** UTC, int64 |

De firmware gebruikt de wandklok na de eerste geslaagde SNTP-synchronisatie. Zonder geldige tijd maakt ze geen records. Een `"tijd"`-gat-record dekt het kwartier `[period_start, period_start + 899]` als `gat_van = period_start` en `gat_tot = period_start + 899`.

## Recordhash

\[
\text{recordhash} = \operatorname{SHA\text{-}256}(\text{exacte CBOR-bytes van het record})
\]

- Gehasht wordt over de bytes zoals ze op de lijn staan en in de ring zijn vastgelegd. Er is geen aparte "hashvorm"; omdat de codering deterministisch is, zijn die bytes uniek bepaald door de inhoud.
- De recordhash staat in `prev_hash` (sleutel 5) van het volgende record in dezelfde epoch.
- Het knooppunt berekent de hash altijd over de ontvangen bytes, ook als het record wordt geweigerd, en slaat hem op naast het record.
- Een JSON-weergave of de [lees-API](../knooppunt/lees-api.md) bevat nooit de bytes waarover gehasht wordt; gebruik altijd de CBOR.

## Validatie door het knooppunt

Het knooppunt controleert elk record in deze volgorde. De eerste fout bepaalt de weigering.

0. Begint het record met een map waarvan het eerste paar `0: n` is met `n` een uint ≠ 0, dan volgt het record de regels van [Records v1](records-v1.md#verwerking-door-het-knooppunt): versie 1 wordt gecontroleerd, een hogere versie alleen op envelop en CBOR-regels (en dan opgeslagen als `opgeslagen-onbekend`). Een knooppunt van vóór v1 gaf hier de **tijdelijke** weigering `versie-onbekend`.
1. CBOR is canoniek en bevat alleen toegestane typen → anders `niet-canoniek` (sortering, codering, indefinite lengths, gemengde sleuteltypes, extra bytes, ongeldige UTF-8) of `schema` (floats, tags, booleans, te diep).
2. Bovenste waarde is een map met alleen uint-sleutels.
3. Versie is de uint `0` (een andere uint is al bij stap 0 afgevangen), soort is `"q"` of `"gap"`.
4. Verplichte sleutels zijn aanwezig, geen sleutels buiten de toegestane set.
5. Typen en waardebereiken per veld zoals in de tabellen hierboven (device_id-patroon, `seq ≥ 1`, lengte van `prev_hash`, `period_start % 900`, bekende kanaalstatus, minuten precies 15 elementen, blokhashes precies 32 bytes, bekende `gat_reden`, …).

Alle schemafouten geven de weigering `schema`; die is definitief, ook bij onbekende sleutels in versie 0. Daarna volgen de controles op opslagniveau (`ander-apparaat`, `seq-conflict`, `tijd-onmogelijk`, `kwartier-niet-voorbij`, `tijd-niet-oplopend`); zie [Transport](transport.md#weigeringen).

## Voorbeeld

Het eerste kwartierrecord van een nieuwe stroom (dus `seq` 1 met een lege `prev_hash`). Het meetkastje is net gestart, daarom heeft het kanaal de status `deels` en zijn er maar 3 polls. Alle waarden zijn verzonnen.

=== "Diagnostische notatie"

    ```text
    {0: 0,
     1: "q",
     2: "obp-0123456789ab",
     3: 305419896,
     4: 1,
     5: h'',
     6: 1800014400,
     7: "ntp",
     8: "obp-fw 0.1.0",
     10: {"pv_ac": [4812355, "deels", 3]},
     11: {"pv_ac": null},
     12: [[1800014410120, 4812300], [1800014470120, 4812327], [1800014530120, 4812355]],
     13: {"envoy": h'19f24ad65743ff6b91b60065443010820e0abf7d9ac844b3855fb9a1c5b5df92'},
     14: {"envoy": "123456789012"}}
    ```

=== "JSON-weergave (informatief)"

    ```json
    {
      "versie": 0,
      "soort": "q",
      "device_id": "obp-0123456789ab",
      "stream_epoch": 305419896,
      "seq": 1,
      "prev_hash": "",
      "period_start": 1800014400,
      "tijdbron": "ntp",
      "firmware": "obp-fw 0.1.0",
      "kanalen": {
        "pv_ac": { "eindstand_wh": 4812355, "status": "deels", "samples": 3 }
      },
      "minuten": { "pv_ac": null },
      "envoy": [
        { "leestijd_ms": 1800014410120, "wh_lifetime": 4812300 },
        { "leestijd_ms": 1800014470120, "wh_lifetime": 4812327 },
        { "leestijd_ms": 1800014530120, "wh_lifetime": 4812355 }
      ],
      "blokken": { "envoy": "19f24ad65743ff6b91b60065443010820e0abf7d9ac844b3855fb9a1c5b5df92" },
      "serienummers": { "envoy": "123456789012" }
    }
    ```

    Deze weergave met namen is alleen bedoeld om te lezen. Ze is niet genormeerd en wordt nooit gehasht.

=== "CBOR (hex, 199 bytes)"

    ```text
    ae000001617102706f62702d303132333435363738396162031a123456780401
    0540061a6b4a0a4007636e7470086c6f62702d667720302e312e300aa1657076
    5f6163831a00496e43656465656c73030ba16570765f6163f60c83821b000001
    a3193831881a00496e0c821b000001a319391be81a00496e27821b000001a319
    3a06481a00496e430da165656e766f79582019f24ad65743ff6b91b600654430
    10820e0abf7d9ac844b3855fb9a1c5b5df920ea165656e766f796c3132333435
    36373839303132
    ```

    Recordhash (SHA-256):

    ```text
    96f5f41d63872d82ea46966071fa8546b9c67060dd64bf418bf0eabf507ab6b0
    ```

Een paar dingen om op te letten in de bytes:

- `ae`: map met 14 paren. Sleutel 9 en 15–19 ontbreken, dus 14 van de toegestane sleutels.
- `05 40`: sleutel 5, lege bytestring (`seq` 1).
- `03 1a 12345678`: de epoch past niet in 16 bits en wordt dus als 32-bits getal gecodeerd.
- `821b000001a3193831881a00496e0c`: een Envoy-aflezing; de milliseconden passen niet in 32 bits (`1b`, 8 bytes), de tellerstand wel (`1a`, 4 bytes).
- `0b a1 65 70765f6163 f6`: sleutel 11, map met één paar, `"pv_ac"` → `null`.

De blokhash in sleutel 13 is de echte SHA-256 van het voorbeeldblok op de pagina [Meetblokken](meetblokken.md#voorbeeld). Het vervolg van deze stroom (`seq` 2, met deze recordhash als `prev_hash`) staat op de pagina [Keten](keten.md#voorbeeld).

!!! tip "Zelf controleren"
    Decodeer de hex met een willekeurige CBOR-bibliotheek, codeer opnieuw met deterministische codering en vergelijk de bytes. Bereken daarna de SHA-256 over de hex-bytes. Voor een geautomatiseerde controle zijn er de [testvectoren](testvectoren.md).
