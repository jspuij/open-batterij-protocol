# Opslag en schema

Het knooppunt bewaart alles in één datamap: een SQLite-database, een map met meetblokken en het eigen certificaat. Deze pagina beschrijft het schema, de alleen-toevoegende bescherming, migraties, back-up, herstel en hoe je de integriteit controleert.

## De datamap

```text
/var/lib/obp/                 (Obp:DataDir)
├── obp.db                    SQLite-database (WAL-modus)
├── obp.db-wal                write-ahead log (hoort bij obp.db)
├── obp.db-shm                gedeeld geheugen van de WAL
├── knooppunt.pfx             TLS-certificaat met privésleutel (0600)
└── blokken/
    ├── 3f/
    │   └── 3f9a…e1.bin       meetblok, naam = SHA-256 in hex
    └── a0/
        └── a07c…42.bin
```

Meetblokken staan in een submap met de eerste twee hex-tekens van hun hash. Een blok wordt eerst naar een tijdelijk bestand (`….tmp`) geschreven, naar schijf geflusht en dan hernoemd, en pas daarna in de tabel `blocks` vastgelegd. Een achtergebleven `.tmp`-bestand na een stroomstoring is onschuldig.

## Tabellen

| Tabel | Inhoud | Alleen toevoegen |
|---|---|---|
| `records` | Elk opgeslagen record van elke versie en soort (ook `opgeslagen-onbekend` en `opgeslagen-ongeldig`): de originele CBOR-bytes, hun SHA-256 en geparste kolommen. | ja |
| `arrivals` | Aankomstvolgorde: één rij per opgeslagen record, met oplopend `rx_id`. | ja |
| `rejected` | Elk definitief geweigerd record, met reden en de originele bytes. | ja |
| `blocks` | Ontvangen meetblokken: hash, grootte, ontvangsttijd. De inhoud staat in `blokken/`. | ja |
| `block_refs` | Welk record (per bron) naar welk meetblok verwijst. | ja |
| `block_lost` | Meldingen van het meetkastje dat een blok niet meer bestaat. | ja |
| `beschrijvingen` | Geldige apparaatbeschrijvingen (v1-`d`): hash → bytes en een JSON-weergave. | ja |
| `onbekend` | Records van een onbekende versie of soort, om na een upgrade te verwerken (de bytes staan in `records`). | ja |
| `installaties` | Installaties: id en aanmaaktijd. | ja |
| `installatie_versies` | Versies van de [installatiebeschrijving](../protocol/installatie.md): canonieke CBOR, SHA-256, `geldig_vanaf`, aanmaaktijd en `verbintenis` (gereserveerd). | ja |
| `registratie` | Versies van het registratieblok, met dezelfde kolommen. | ja |
| `apparaat_installatie` | Welk apparaat bij welke installatie hoort (een apparaat hoort voorgoed bij één installatie). | ja |
| `installatie_kwartieren` | Definitieve [gecombineerde kwartieren](lees-api.md#voorlopig-en-definitief): de JSON van de lees-API, de toestand van de combinator erna, en de versies van bibliotheek, combinator en η-tabel. | ja |
| `tokens` | Hash, naam, rol en aanmaaktijd van elk token. | nee |
| `meta` | Sleutel-waardeparen; nu alleen `store_id`. | nee |

### `records`

| Kolom | Type | Betekenis |
|---|---|---|
| `device_id` | TEXT | Apparaat-id uit het record (gelijk aan de naam bij het token). |
| `epoch` | INTEGER | Epoch. |
| `seq` | INTEGER | Volgnummer binnen de epoch. |
| `kind` | TEXT | `q` (kwartier), `gap` (gat), `d` (apparaatbeschrijving, v1) of `onbekend` (onbekende versie of soort), afgedwongen met `CHECK`. |
| `period_start` | INTEGER | Begin van het kwartier (s, UTC); `NULL` bij een gat, een `d`, een onbekend record, en een ongeldig kwartier zonder leesbare kwartiergrens. |
| `hash` | BLOB, `UNIQUE` | SHA-256 over `bytes`. |
| `prev_hash` | BLOB | Hash van de voorganger in de keten (leeg bij `seq` 1). |
| `gap_kind` | TEXT | `seq` of `tijd` bij een gat. |
| `gap_epoch` | INTEGER | Epoch waarin seq's ontbreken (`seq`-gat). |
| `gap_from`, `gap_to` | INTEGER | Seq's (bij `seq`) of seconden (bij `tijd`) van het gat, inclusief. |
| `bytes` | BLOB | Het record zoals ontvangen, canonieke CBOR. **Dit is de bron van waarheid**; de andere kolommen zijn afgeleid. |
| `received_at` | INTEGER | Ontvangsttijd in ms (klok van het knooppunt). |
| `versie` | INTEGER | Recordversie (sleutel 0); `0` voor alle v0-records. Sinds schemaversie 2. |
| `status` | TEXT | `NULL`, of `ongeldig` bij een v1-record met een inhoudsfout (`opgeslagen-ongeldig`). Sinds schemaversie 2. |
| `detail` | TEXT | Bij `ongeldig` en `onbekend`: de reden. Sinds schemaversie 2. |
| `d_hash` | BLOB | Bij een geldig v1-kwartier: de hash van de geldende beschrijving (sleutel 25). Sinds schemaversie 2. |

Bij een ongeldig v1-record zijn de gatkolommen leeg: een ongeldig gat-record verklaart niets.

Primaire sleutel: `(device_id, epoch, seq)`, `WITHOUT ROWID`.

### Overige tabellen

```sql
CREATE TABLE arrivals (
    rx_id     INTEGER PRIMARY KEY AUTOINCREMENT,
    device_id TEXT    NOT NULL,
    epoch     INTEGER NOT NULL,
    seq       INTEGER NOT NULL
);

CREATE TABLE rejected (
    id          INTEGER PRIMARY KEY,
    device_id   TEXT    NOT NULL,   -- naam bij het token waarmee werd aangeleverd
    epoch       INTEGER,            -- NULL als het record niet te decoderen was
    seq         INTEGER,
    reason      TEXT    NOT NULL,   -- schema, niet-canoniek, ander-apparaat, seq-conflict, keten-breuk, versie-gemengd,
                                    -- tijd-niet-oplopend, tijd-onmogelijk
    detail      TEXT,
    hash        BLOB    NOT NULL,
    bytes       BLOB    NOT NULL,
    received_at INTEGER NOT NULL
);

CREATE TABLE blocks (
    hash        BLOB    PRIMARY KEY,
    size        INTEGER NOT NULL,
    received_at INTEGER NOT NULL
) WITHOUT ROWID;

CREATE TABLE block_refs (
    record_hash BLOB NOT NULL,
    device_id   TEXT NOT NULL,
    source      TEXT NOT NULL,      -- bron, bijvoorbeeld envoy
    block_hash  BLOB NOT NULL,
    PRIMARY KEY (record_hash, source)
) WITHOUT ROWID;

CREATE TABLE block_lost (
    device_id   TEXT    NOT NULL,
    block_hash  BLOB    NOT NULL,
    reported_at INTEGER NOT NULL,
    PRIMARY KEY (device_id, block_hash)
) WITHOUT ROWID;

CREATE TABLE tokens (
    token_hash BLOB PRIMARY KEY,    -- SHA-256 van het token
    device_id  TEXT NOT NULL,       -- apparaat-id, lezernaam of "beheer"
    created_at INTEGER NOT NULL,    -- ms
    role       TEXT NOT NULL DEFAULT 'device'   -- device | lezer | beheer (toegevoegd in schemaversie 1)
) WITHOUT ROWID;

CREATE TABLE beschrijvingen (
    hash        BLOB    PRIMARY KEY,  -- recordhash van de d
    device_id   TEXT    NOT NULL,
    epoch       INTEGER NOT NULL,
    seq         INTEGER NOT NULL,
    bytes       BLOB    NOT NULL,     -- het d-record (ook in records)
    json        TEXT    NOT NULL,     -- weergave voor GET /v1/beschrijvingen/{hash}
    received_at INTEGER NOT NULL
) WITHOUT ROWID;

CREATE TABLE onbekend (
    hash        BLOB    PRIMARY KEY,
    device_id   TEXT    NOT NULL,
    epoch       INTEGER NOT NULL,
    seq         INTEGER NOT NULL,
    versie      INTEGER NOT NULL,     -- sleutel 0
    soort       TEXT    NOT NULL,     -- sleutel 1
    received_at INTEGER NOT NULL
) WITHOUT ROWID;

CREATE TABLE meta (
    key   TEXT PRIMARY KEY,
    value TEXT NOT NULL
) WITHOUT ROWID;
```

Een geweigerd record wordt per apparaat en hash maar één keer bewaard; nog eens aanbieden voegt geen rij toe. Tijdelijke weigeringen (`kwartier-niet-voorbij`) worden niet bewaard: het meetkastje biedt die records later opnieuw aan.

### Installaties

```sql
CREATE TABLE installaties (
    id          TEXT    PRIMARY KEY,
    aangemaakt  INTEGER NOT NULL          -- ms
) WITHOUT ROWID;

CREATE TABLE installatie_versies (       -- en idem: registratie
    installatie_id TEXT    NOT NULL,
    versie         INTEGER NOT NULL,      -- 1, 2, … per installatie
    hash           BLOB    NOT NULL,      -- SHA-256 over cbor
    cbor           BLOB    NOT NULL,      -- canonieke CBOR (zonder geldig_vanaf)
    geldig_vanaf   INTEGER NOT NULL,      -- s, kwartiergrens
    aangemaakt     INTEGER NOT NULL,      -- ms
    verbintenis    BLOB,                  -- gereserveerd, nu NULL
    PRIMARY KEY (installatie_id, versie)
) WITHOUT ROWID;

CREATE TABLE apparaat_installatie (
    device_id      TEXT    PRIMARY KEY,
    installatie_id TEXT    NOT NULL,
    aangemaakt     INTEGER NOT NULL
) WITHOUT ROWID;

CREATE TABLE installatie_kwartieren (
    installatie_id TEXT    NOT NULL,
    period_start   INTEGER NOT NULL,
    bibliotheek    TEXT    NOT NULL,      -- versie van de rekenregels
    combinator     TEXT    NOT NULL,
    eta_versie     TEXT    NOT NULL,
    geldig         INTEGER NOT NULL,
    reden          TEXT,
    json           TEXT    NOT NULL,      -- het kwartier zoals de lees-API het geeft
    toestand       TEXT    NOT NULL,      -- pot en tellers na dit kwartier
    aangemaakt     INTEGER NOT NULL,
    PRIMARY KEY (installatie_id, period_start)
) WITHOUT ROWID;
```

De sleutel van `installatie_kwartieren` is (installatie, kwartier): per kwartier bestaat precies één definitieve uitkomst, ook na een nieuwe versie van de bibliotheek. Het knooppunt voegt rijen alleen in volgorde toe, met `INSERT OR IGNORE`.

### Indexen

| Index | Op | Doel |
|---|---|---|
| `records_gap` | `records(device_id, gap_epoch, gap_from) WHERE kind = 'gap'` | Gaten opzoeken bij de ketencontrole |
| `records_time` | `records(device_id, period_start) WHERE kind = 'q'` | Tijdvensters in de lees-API |
| `arrivals_dev` | `arrivals(device_id, rx_id)` | Cursor `after_rx` |
| `rejected_dev` | `rejected(device_id, hash)` | Dubbele weigeringen herkennen |
| `rejected_seq` | `rejected(device_id, epoch, seq)` | Ketenstatus `geweigerd` |
| `block_refs_hash` | `block_refs(block_hash, device_id)` | Blokstatus en uploadcontrole |
| `onbekend_dev` | `onbekend(device_id, epoch, seq)` | Onbekende records per apparaat |
| `apparaat_installatie_inst` | `apparaat_installatie(installatie_id)` | Apparaten per installatie |

## Afgeleide toestand

Geen enkele tabel wordt bijgewerkt. Alles wat verandert, wordt bij het opvragen berekend:

| Toestand | Hoe berekend |
|---|---|
| Ketenstatus | Self-join van `records` op `(device_id, epoch, seq − 1)`: ontbreekt de voorganger, dan is het record *open*, tenzij een `seq`-gat in `records` die seq dekt (*verklaard*) of de voorganger in `rejected` staat (*geweigerd*, behalve bij `ander-apparaat`); heeft de voorganger een andere hash dan `prev_hash`, dan is het een *breuk*. |
| Bereiken | "Gaps and islands" over de seq's per epoch (`seq − ROW_NUMBER()`). |
| Blokstatus | `aanwezig` als de hash in `blocks` staat, anders `verloren` als hij in `block_lost` staat, anders `onderweg` als een record ernaar verwijst. Een blok dat na een verliesmelding toch binnenkomt, is gewoon `aanwezig`. |
| Kwartier-items in de lees-API | Per verzoek gedecodeerd uit `bytes`. |
| Beschrijving bekend (v1) | Of de `d_hash` van een kwartier in `beschrijvingen` staat. Een `d` die later binnenkomt, maakt eerdere kwartieren dus vanzelf "bekend". |

## Alleen toevoegen

Dertien tabellen zijn beschermd met triggers die elke wijziging afbreken:

```sql
CREATE TRIGGER records_geen_update BEFORE UPDATE ON records
BEGIN SELECT RAISE(ABORT, 'records: alleen toevoegen'); END;
CREATE TRIGGER records_geen_delete BEFORE DELETE ON records
BEGIN SELECT RAISE(ABORT, 'records: alleen toevoegen'); END;
-- idem voor arrivals, rejected, blocks, block_refs, block_lost, beschrijvingen, onbekend,
-- installaties, installatie_versies, registratie, apparaat_installatie en installatie_kwartieren
```

```text
sqlite> DELETE FROM records;
-- mislukt met de melding: records: alleen toevoegen
```

`tokens` en `meta` zijn bewust niet beschermd: tokens moet je kunnen intrekken, en `store_id` moet je kunnen vervangen (zie [Herstel](#herstel)).

!!! warning "Een verklaring, geen bewijs"
    De triggers voorkomen vergissingen en maken de bedoeling expliciet. Wie toegang heeft tot het bestand, kan een trigger weghalen of de database vervangen. Onafhankelijk bewijs ontstaat pas als records of hun hashes tijdig bij een andere partij liggen. Zie [Overzicht](index.md).

## `store_id`

Bij het aanmaken van de database kiest het knooppunt 16 willekeurige bytes en slaat ze als 32 kleine hex-tekens op in `meta` onder `store_id`. Bij elke migratieronde (zie hieronder) wordt dat met `INSERT OR IGNORE` geprobeerd, dus een bestaande waarde blijft staan en een ontbrekende wordt opnieuw gekozen. Elk antwoord van de [lees-API](lees-api.md#store_id) bevat hem.

## Migraties

Het schema heeft een versienummer in `PRAGMA user_version`. Telkens als het knooppunt de database na de start voor het eerst opent (bij het eerste verzoek) en bij het aanmaken van een token, voert het in één transactie uit:

1. alle `CREATE TABLE/INDEX/TRIGGER IF NOT EXISTS`-opdrachten;
2. de stappen voor elke versie hoger dan de huidige `user_version`;
3. `store_id` aanmaken als hij ontbreekt.

Dat is idempotent: twee keer starten verandert niets.

| Versie | Wijziging |
|---|---|
| 0 | Oorspronkelijk schema, zonder rollen, aankomstvolgorde en `store_id`. |
| 1 | `tokens.role` toegevoegd (bestaande tokens worden `device`; het token met naam `beheer` wordt `beheer`). Tabel `arrivals` aangevuld met alle bestaande records, op volgorde van `received_at`. `store_id` gezet. |
| 2 | v1-records naast v0. `records` krijgt de kolommen `versie`, `status`, `detail` en `d_hash`, en `kind` mag ook `d` en `onbekend` zijn. Omdat SQLite een `CHECK` niet kan wijzigen, wordt `records` in dezelfde transactie opnieuw opgebouwd: alle rijen met dezelfde bytes en hashes naar een nieuwe tabel, de oude weg (een `DROP TABLE` start geen `DELETE`-triggers), de nieuwe hernoemd, indexen en triggers opnieuw aangemaakt. Nieuwe tabellen `beschrijvingen` en `onbekend`. |
| 3 | Installaties (fase K2). Alleen nieuwe tabellen: `installaties`, `installatie_versies`, `registratie`, `apparaat_installatie` en `installatie_kwartieren`, met hun triggers. Bestaande tabellen en rijen blijven precies zoals ze zijn. |

!!! note "Geen weg terug"
    Een oudere versie van het knooppunt weigert een nieuwere database niet, maar kent de nieuwe kolommen of tabellen niet. Maak vóór elke update een back-up, zodat je zo nodig de oude versie met de oude database kunt terugzetten. Staan er eenmaal v1-records in de database (soort `d`, `onbekend` of een ongeldig record), dan kan een knooppunt van vóór schemaversie 2 die niet lezen.

## Back-up

Neem de hele datamap mee: `obp.db`, `blokken/` en `knooppunt.pfx`. Zonder `knooppunt.pfx` krijgt een hersteld knooppunt een nieuwe sleutel en dus een nieuwe pin, en moeten alle meetkastjes en Home Assistant opnieuw worden ingesteld.

De database draait in WAL-modus. Kopieer `obp.db` daarom niet zomaar terwijl de dienst draait; gebruik de back-up-API van SQLite:

```sh
# 1. database (consistent, ook terwijl het knooppunt draait)
install -d -o obp -g obp -m 700 /var/backups/obp
runuser -u obp -- sqlite3 /var/lib/obp/obp.db ".backup /var/backups/obp/obp.db"

# 2. daarna pas de blokken en het certificaat
rsync -a /var/lib/obp/blokken/ /var/backups/obp/blokken/
cp -p /var/lib/obp/knooppunt.pfx /var/backups/obp/
```

De volgorde doet ertoe: een blok staat al op schijf voordat het in `blocks` wordt vastgelegd, en blokbestanden worden nooit verwijderd. Kopieer je eerst de database en dan de blokken, dan heeft elk blok in de gekopieerde database ook een bestand. Omdat er niets wordt verwijderd of overschreven, werkt een incrementele `rsync` van `blokken/` goed.

Alternatief: stop de dienst, kopieer de hele map, start de dienst weer. Records die het meetkastje in die tijd niet kwijt kan, blijven in zijn ring en komen daarna alsnog.

!!! warning "Behandel de back-up als geheim"
    `knooppunt.pfx` bevat de privésleutel zonder wachtwoord. Met die sleutel kan iemand zich voordoen als jouw knooppunt. Versleutel de back-up of bewaar hem op een plek met dezelfde bescherming als het knooppunt zelf. Tokens staan alleen als hash in de database.

## Herstel

```sh
systemctl stop obp-node
cd /var/lib/obp
rm -f obp.db obp.db-wal obp.db-shm        # oude WAL-bestanden horen niet bij de back-up
cp -p /var/backups/obp/obp.db /var/backups/obp/knooppunt.pfx .
rsync -a /var/backups/obp/blokken/ blokken/
chown -R obp:obp /var/lib/obp
systemctl start obp-node
```

Wat er daarna gebeurt, hangt af van wat je terugzet.

| Situatie | `store_id` | Gevolg |
|---|---|---|
| Nieuwe, lege installatie | nieuw | Home Assistant ziet een andere `store_id` en importeert alles opnieuw vanaf `after_rx=0`. Meetkastjes leveren alleen aan wat nog in hun ring staat. Tokens moeten opnieuw worden aangemaakt. |
| Back-up van een **andere** database | anders | Als hierboven: Home Assistant importeert volledig opnieuw. |
| Oudere back-up van **dezelfde** database | gelijk | Zie hieronder. Home Assistant (integratie 0.2.1 en later) merkt het zelf en importeert opnieuw. |

### Oudere back-up van dezelfde database

Na het terugzetten ontbreekt alles wat ná het back-upmoment binnenkwam:

- **Meetkastjes.** Records die het knooppunt na de back-up bevestigde, heeft het meetkastje al vrijgegeven. Die zijn op het knooppunt weg. Het meetkastje gaat verder met de volgende `seq`; het eerstvolgende record mist zijn voorganger en de keten krijgt de status `onverklaard-gat`. Dat is terecht: er ontbreken records. Meetblokken die het meetkastje opnieuw probeert te sturen voor verdwenen records, krijgen 404.
- **Tokens** die na de back-up zijn gemaakt, werken niet meer.
- **Home Assistant.** De teller voor `rx_id` (`AUTOINCREMENT`) staat terug op de stand van de back-up. Nieuwe records krijgen dus nummers die Home Assistant al eerder heeft gezien.
    - Vanaf versie 0.2.1 controleert de integratie bij elke ronde of haar cursor nog klopt. Is `last_rx_id` van het knooppunt lager dan de cursor, of staat op de cursorpositie een ander record dan ze daar eerder zag, dan importeert ze dat apparaat volledig opnieuw, inclusief de statistieken.
    - Oudere versies gaan verder vanaf de bewaarde cursor en **missen** de nieuwe records stilletjes, tot de nummering weer voorbij die cursor is.

Met een oudere versie van de integratie, of voor andere lezers die met `after_rx` werken, geef je de teruggezette database een nieuwe `store_id`, vóórdat je de dienst start:

```sh
systemctl stop obp-node
runuser -u obp -- sqlite3 /var/lib/obp/obp.db "DELETE FROM meta WHERE key = 'store_id';"
systemctl start obp-node      # kiest bij het eerste verzoek een nieuwe store_id
```

Elke lezer ziet dan een andere `store_id` en importeert alles opnieuw. Zie [Entiteiten en statistieken](../home-assistant/entiteiten.md) voor wat dat met de statistieken doet.

!!! tip "Eigen lezers"
    Een lezer die met de `rx_id`-cursor werkt, controleert het best op dezelfde manier: bewaar bij de cursor welk record (epoch, seq) daar stond, en vraag elke ronde `after_rx=cursor-1&limit=1` op. Een ander record of geen record betekent dat de database is teruggezet.

!!! info "Gepland"
    Het knooppunt zet `store_id` nog niet zelf opnieuw na een terugzet, en er is geen opdracht voor back-up of herstel.

## Integriteit controleren

### SQLite zelf

```sh
runuser -u obp -- sqlite3 /var/lib/obp/obp.db "PRAGMA integrity_check;"
# ok
```

### Ketenstatus

Het knooppunt rekent de keten bij elk verzoek door. `GET /v1/devices` toont per epoch `chain_open`, `chain_broken`, `gap_explained` en `chain_rejected` (zie [Lees-API](lees-api.md#get-v1devices)). `chain_broken` hoort altijd 0 te zijn.

### Hashes van records en blokken

Het knooppunt heeft (nog) geen eigen controleopdracht. Dit script controleert dat elk record en elke weigering nog bij zijn hash past, en dat elk blok in `blocks` als bestand bestaat met de juiste hash en grootte:

```python
#!/usr/bin/env python3
"""Controleert hashes in een OBP-datamap. Gebruik: controle.py /var/lib/obp"""
import hashlib
import pathlib
import sqlite3
import sys

data = pathlib.Path(sys.argv[1])
db = sqlite3.connect(f"file:{data / 'obp.db'}?mode=ro", uri=True)
fouten = 0

for tabel, sleutel in (("records", "device_id, epoch, seq"), ("rejected", "id")):
    for *key, h, b in db.execute(f"SELECT {sleutel}, hash, bytes FROM {tabel}"):
        if hashlib.sha256(b).digest() != h:
            print(f"{tabel} {key}: hash past niet")
            fouten += 1

for h, size in db.execute("SELECT hash, size FROM blocks"):
    hx = h.hex()
    f = data / "blokken" / hx[:2] / f"{hx}.bin"
    if not f.exists():
        print(f"blok {hx}: bestand ontbreekt")
        fouten += 1
        continue
    inhoud = f.read_bytes()
    if len(inhoud) != size or hashlib.sha256(inhoud).digest() != h:
        print(f"blok {hx}: inhoud past niet")
        fouten += 1

print("ok" if fouten == 0 else f"{fouten} fout(en)")
sys.exit(1 if fouten else 0)
```

```sh
runuser -u obp -- python3 controle.py /var/lib/obp
```

Draai het als gebruiker `obp`, zodat SQLite de WAL-bestanden kan lezen.

!!! info "Gepland"
    Een ingebouwde controleopdracht en de [controlebibliotheek](../rekenregels/validatie.md) die records volledig valideert (schema, keten, rekenregels) zijn gepland.
