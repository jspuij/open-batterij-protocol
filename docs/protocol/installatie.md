# Installatiebeschrijving en registratie

Een **installatie** is één aansluiting (één P1-meter) met één of meer meetapparaten. Het knooppunt combineert de records van die apparaten per kwartier tot één [gecombineerd kwartier](../knooppunt/lees-api.md#get-v1installatiesidkwartieren). Twee documenten zeggen hoe:

- de **installatiebeschrijving**: welk kanaal van welk apparaat welke **rol** heeft (netafname, accu laden, PV-veld, …);
- het **registratieblok**: wat er fysiek staat (aantal accu's en PV-velden, capaciteit, reserve, vermogens, aansluitwaarde, meter-id).

Beide zijn deterministische CBOR volgens de [CBOR-regels](records.md#cbor-regels) (geen floats: een breuk is `[teller, noemer]`). Het knooppunt bewaart elke versie met de SHA-256 over de exacte bytes. Elk gecombineerd kwartier noemt de versie en de hash van beide documenten waaronder het is berekend.

!!! info "Status"
    Fase K2 van de v1-bouw. Het knooppunt bewaart en gebruikt deze documenten; je maakt ze met de [CLI of de schrijf-API](../knooppunt/configuratie.md#installaties).

## Versies en `geldig_vanaf`

Een installatie heeft een lijst versies van beide documenten. Elke versie heeft:

| Veld | Betekenis |
|---|---|
| `versie` | Volgnummer per installatie en per soort, vanaf 1. |
| `hash` | SHA-256 over de CBOR-bytes (hex in JSON). |
| `geldig_vanaf` | Unix-seconden, **op een kwartiergrens**, en minstens **aanmaken + 1 kwartier** (naar boven afgerond op een kwartiergrens). Niets werkt met terugwerkende kracht. |
| `aangemaakt` | Unix-ms van het knooppunt. |

`geldig_vanaf` staat **niet** in de CBOR maar is een eigenschap van de versie. Zo heeft dezelfde inhoud altijd dezelfde hash, en heeft de [impliciete v0-beschrijving](#impliciete-v0-beschrijving) één vaste hash.

Voor kwartier `q` geldt de versie met de grootste `geldig_vanaf ≤ q`; bij gelijke `geldig_vanaf` de hoogste `versie`. Versies worden nooit gewijzigd of verwijderd (de tabellen weigeren `UPDATE` en `DELETE`).

## Installatiebeschrijving

### Sleutels

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `versie` | uint | `1`. `0` alleen voor de [impliciete v0-beschrijving](#impliciete-v0-beschrijving). Hoger: onbekend, geweigerd. |
| 2 | `ean` | tekst | Optioneel. EAN-code van de aansluiting, ten hoogste 64 tekens. |
| 3 | `meter_id` | tekst | Optioneel. Moet gelijk zijn aan `meter_id` van de registratie, anders is elk kwartier `config`-ongeldig. |
| 4 | `apparaten` | array van tekst | `device_id`'s van de meetapparaten, **oplopend gesorteerd** (bytewise), zonder dubbele. Elk apparaat moet aan de installatie gekoppeld zijn. |
| 5 | `p1_apparaat` | tekst | Het apparaat dat de P1-meter leest. Verplicht: een installatie zonder P1-apparaat is ongeldig. |
| 6 | `net` | map | `{0: afname, 1: teruglevering}`, elk een [kanaalverwijzing](#kanaalverwijzing) naar het P1-apparaat. |
| 7 | `accus` | array van map | Per accu `{0: instantie, 1: koppeling, 2: laden, 3: ontladen, 4: soc}`, oplopend op instantie. `koppeling` is `"dc"` of `"ac"`. Laden, ontladen en SoC komen van **één** apparaat (één batterij). |
| 8 | `pv` | array van map | Per PV-veld `{0: instantie, 1: koppeling, 2: kanaal}`, oplopend op instantie. `kanaal` is een kanaalverwijzing of `null` (veld zonder meting: bovengrens nominaal × 0,25 h). |
| 9 | `hulp` | array van map | Hulpkanalen `{0: kanaal, 1: rol}`, gesorteerd op apparaat, kanaal-id en rol. Alleen ter controle, **nooit kritiek**. |

Alle sleutels behalve 2, 3, 7, 8 en 9 zijn verplicht. Een map met een onbekende sleutel wordt geweigerd (anders dan bij records is hier geen must-ignore: een beschrijving is configuratie, en een sleutel die het knooppunt niet begrijpt zou stil genegeerd worden). Het knooppunt leest alleen **canonieke** bytes: opnieuw schrijven moet precies dezelfde bytes geven; een andere volgorde van apparaten, accu's, PV-velden of hulpkanalen wordt geweigerd.

### Kanaalverwijzing

`[device_id, kanaal-id]`: een array van tekst en uint. Het kanaal-id is de sleutel in `kanalen` (sleutel 32) van de [apparaatbeschrijving](records-v1.md#kanaalbeschrijving) van dat apparaat.

### Structuurregels

Bij het opslaan controleert het knooppunt:

- elk apparaat in `apparaten` is een geldig `device_id` en aan deze installatie gekoppeld;
- `p1_apparaat` staat in `apparaten`, en beide netrollen komen van het P1-apparaat;
- afname en teruglevering zijn verschillende kanalen;
- accu- en PV-instanties zijn uniek; ten hoogste 16 accu's;
- laden, ontladen en SoC van één accu komen van één apparaat;
- elk verwezen kanaal hoort bij een apparaat uit `apparaten`;
- een kanaal heeft ten hoogste één rol (geen samengestelde of dubbele toewijzing; hulpkanalen tellen niet mee).

Wat alleen met records te controleren is (bestaat het kanaal, past de betekenis bij de rol, komt het netkanaal uit een P1-bron met het goede meter-id), controleert de combinator per kwartier: een fout maakt het kwartier `config`-ongeldig. Zie [Rollen en betekenis](#rollen-en-betekenis).

### JSON

De CLI en de schrijf-API lezen de beschrijving als JSON en slaan de canonieke CBOR op. Volgorde in de JSON doet er niet toe. Onbekende velden worden geweigerd.

```json
{
  "geldig_vanaf": 1798761600,
  "ean": "870000000000000001",
  "meter_id": "E0000000000000001",
  "apparaten": ["esp32:0123456789ab", "esp32:0000000000bb"],
  "p1_apparaat": "esp32:0123456789ab",
  "net": {
    "afname": { "apparaat": "esp32:0123456789ab", "kanaal": 1 },
    "teruglevering": { "apparaat": "esp32:0123456789ab", "kanaal": 2 }
  },
  "accus": [
    { "instantie": 0, "koppeling": "dc",
      "laden": { "apparaat": "esp32:0000000000bb", "kanaal": 1 },
      "ontladen": { "apparaat": "esp32:0000000000bb", "kanaal": 2 },
      "soc": { "apparaat": "esp32:0000000000bb", "kanaal": 3 } }
  ],
  "pv": [
    { "instantie": 0, "koppeling": "dc", "kanaal": { "apparaat": "esp32:0000000000bb", "kanaal": 4 } },
    { "instantie": 1, "koppeling": "ac", "kanaal": null }
  ],
  "hulp": [
    { "apparaat": "esp32:0000000000bb", "kanaal": 9, "rol": "omvormer-ac-uit" }
  ]
}
```

`geldig_vanaf` is optioneel; zonder geldt het vroegst mogelijke moment (aanmaken + 1 kwartier, op een kwartiergrens). `{"impliciet_v0": true}` (eventueel met `geldig_vanaf`) kiest de [impliciete v0-beschrijving](#impliciete-v0-beschrijving).

## Registratieblok

| Sleutel | Naam | CBOR-type | Regel |
|---|---|---|---|
| 0 | `versie` | uint | `1`. |
| 2 | `meter_id` | tekst | Meter-id van de P1-meter. Nodig voor v1-installaties: zonder is elk kwartier `config`-ongeldig. |
| 3 | `aansluitwaarde_w` | getal | Aansluitwaarde in W (> 0). Bovengrens voor de netlading per kwartier. |
| 4 | `accus` | array van map | Per accu, in de volgorde van oplopende instantie in de beschrijving: `{0: koppeling, 1: capaciteit_wh, 2: reserve_pct, 3: res_soc_pct, 4: p_ontlaad_w, 5: p_laad_w, 6: merk, 7: model}`. Merk en model (tekst) zijn optioneel en kiezen de η uit de [η-tabel](../rekenregels/v1.md#rendement). |
| 5 | `pv` | array van map | Per PV-veld, in de volgorde van oplopende instantie: `{0: koppeling, 1: nominaal_w}`. |
| 6 | `klok_max_ms` | getal | Optioneel. Grootste toegestane klokonzekerheid (standaard 2 000 ms). |

Een **getal** is een uint, een negatief geheel getal of `[teller, noemer]` met noemer > 1 en ggd 1 (bijvoorbeeld 2 500,5 W = `[5001, 2]`). Grenzen: capaciteit > 0 en ≤ 1 000 000 Wh; vermogens, nominaal en aansluitwaarde > 0 en ≤ 1 000 000 W; reserve en `res_soc_pct` tussen 0 en 100; `klok_max_ms` tussen 0 en 3 600 000; hoogstens 6 decimalen. Daarbuiten weigert het knooppunt de registratie (`400`).

Aantal en koppeling van accu's en PV-velden moeten gelijk zijn aan die in de beschrijving. Bij een verschil wint de registratie: het knooppunt slaat beide op (met een waarschuwing), maar elk kwartier is dan `config`-ongeldig tot de beschrijving past.

```json
{
  "geldig_vanaf": 1798761600,
  "meter_id": "E0000000000000001",
  "aansluitwaarde_w": 17250,
  "accus": [
    { "koppeling": "dc", "capaciteit_wh": 10000, "reserve_pct": 10, "res_soc_pct": 1,
      "p_ontlaad_w": 5000, "p_laad_w": 5000, "merk": "growatt", "model": "sph" }
  ],
  "pv": [
    { "koppeling": "dc", "nominaal_w": 4000 },
    { "koppeling": "ac", "nominaal_w": 2500.5 }
  ]
}
```

In JSON mag een getal een decimaal getal zijn; het knooppunt slaat het exact op als breuk.

## Impliciete v0-beschrijving

Een v0-meetkastje (`obp-…`) stuurt kanalen met vaste namen in plaats van een apparaatbeschrijving. Voor zo'n installatie met precies **één** gekoppeld v0-apparaat is er een ingebouwde beschrijving met `versie` 0. Daarin staat de plaatshouder `"v0"` voor het ene gekoppelde v0-apparaat. De bytes, en dus de hash, liggen vast:

```text
sha256 = 72a8c20ea9209e6b139fa731e00371c7da7803ba4dea8e16b1c0e8f025305ce4
```

| v0-kanaal | Kanaal-id | Rol |
|---|---|---|
| `p1_import` | 1 | `net.afname` |
| `p1_export` | 2 | `net.teruglevering` |
| `bat_charge_dc` | 3 | `accu.0.laden` (DC) |
| `bat_discharge_dc` | 4 | `accu.0.ontladen` (DC) |
| `soc` | 5 | `accu.0.soc` |
| `pv_dc` | 6 | `pv.0` (DC) |
| `pv_ac` | 7 | `pv.1` (AC, Envoy) |
| `inv_ac_out` | 8 | hulp `omvormer-ac-uit` |
| `inv_ac_in` | 9 | hulp `omvormer-ac-in` |
| `inv_grid_import` | 10 | hulp `omvormer-net-afname` |
| `inv_grid_export` | 11 | hulp `omvormer-net-teruglevering` |

v0-statussen worden omgezet: `geen-data` → `ontbreekt`, `token-verlopen` → `auth`; de andere blijven gelijk.

Een installatie met de impliciete beschrijving rekent met de **v0-regels** (pot-methode met ε, [Correctie](../rekenregels/index.md)), niet met de v1-pot. De registratie moet dan precies één DC-accu, een aansluitwaarde en de PV-velden `[dc, ac]` (voor `pv_dc` en `pv_ac`) hebben. Het v0-apparaat is het ene gekoppelde apparaat in v0-formaat; een koppeling telt vanaf haar aanmaakmoment, dus een later gekoppeld apparaat verandert eerdere kwartieren niet. v0-records hebben geen SoC-minimum: de combinator gebruikt de ondergrens `max(begin − ontladen/cap, eind − geladen/cap)`, ten hoogste `min(begin, eind)`, min één SoC-stap (`res_soc_pct`, anders 1 procentpunt). Het knooppunt maakt zo'n installatie niet vanzelf aan: v0-aanlevering en de bestaande lees-API werken zonder installatie precies zoals voorheen.

## Rollen en betekenis

Per kwartier wijst de combinator elk kanaal uit de beschrijving toe aan zijn rol en controleert met de apparaatbeschrijving (`d`) waar het kwartierrecord naar verwijst:

| Rol | Eis aan het kanaal |
|---|---|
| `net.afname` / `net.teruglevering` | `energie`, richting `afname` / `teruglevering`, meetpunt `net`, soort `teller` of `teller-geintegreerd`; de bron is een P1-bron (`dsmr…`, `p1…` of `emucs`) met het `meter_id` van de registratie. |
| `accu.i.laden` / `accu.i.ontladen` | `energie`, richting `laden` / `ontladen`, meetpunt `accu-dc` of `accu-ac` (volgens de koppeling), instantie `i`, soort `teller` of `teller-geintegreerd`. |
| `accu.i.soc` | `soc`, eenheid `%`, soort `momentwaarde` met minimum (sleutel 4), instantie `i`, meetpunt (als opgegeven) passend bij de koppeling. |
| `pv.i` | `energie`, richting `productie`, meetpunt `pv-dc` of `pv-ac` (volgens de koppeling), instantie `i`, soort `teller` of `teller-geintegreerd`. Alleen kritiek overdag. |
| `hulp.<rol>` | Alleen: de bron bestaat. Nooit kritiek. |

Energie mag in `Wh` of `kWh` staan, met exponent en factor uit de kanaalbeschrijving. Bruikbaar is een kanaal met |exponent| ≤ 9, teller en noemer van de factor ≤ 10¹⁵, een totale schaal tussen 10⁻¹² en 10¹² en geschaalde waarden (ook resolutie en wrap) ≤ 10¹⁸; anders is de rol `config`.

Verandert de betekenis van een toegewezen kanaal (grootheid, richting, meetpunt, instantie, serienummers of meter-id van de bron) onder dezelfde installatieversie, bijvoorbeeld omdat een nieuwe `d` kanaal-ids hergebruikt, dan is dat kwartier `config`-ongeldig. Eén serienummer bij twee accu's of twee PV-velden is ook `config` (V13).

## Wissel van versie

Het eerste kwartier onder een nieuwe beschrijving of registratie heeft `wissel: true`. Is de wijziging **kritiek**, dan is dat kwartier ongeldig met reden `wissel`. Kritiek is een verschil in: de accu's (rollen of registratie), de netrollen of het P1-apparaat, `ean`, `meter_id`, `aansluitwaarde_w`, `klok_max_ms`, of overdag de PV-velden. Een wijziging van alleen hulpkanalen is niet kritiek. Bij een wijziging van de accu's begint de pot opnieuw (G = 0): de nieuwe accurol kan een andere fysieke accu zijn.

## Testvectoren

`testvectors/v1/installatie.json` bevat de voorbeelden hierboven als JSON en als CBOR (hex, SHA-256, diagnostische notatie), de impliciete v0-beschrijving en drie negatieve gevallen. `testvectors/v1/installatie-kwartieren.json` bevat records van twee apparaten met hun ontvangsttijd en de verwachte gecombineerde kwartieren. Zie [Testvectoren](testvectoren.md).
