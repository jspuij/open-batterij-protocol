# Bewijs en controle

Deze pagina beschrijft hoe een stempel is opgebouwd, hoe een bewijs per record of per installatieversie eruitziet en hoe een controleur zo'n bewijs zelf nagaat. Alles wat hier staat, is vast: tokens die eenmaal verzameld zijn, moeten met dezelfde regels te controleren blijven.

## De boom

Elk kwartier bouwt het knooppunt één boom over wat er nieuw is, en stuurt alleen de wortel naar de tijdstempeldiensten.

```mermaid
flowchart TB
    W(("wortel<br/>(naar de TSA's)"))
    W --- D1["deel · thuis<br/>deelwortel"]
    W --- D2["deel · apparaat:obp-0123456789ab<br/>deelwortel"]
    W --- V["vorige<br/>volgnummer n−1, wortel, tokenhashes"]
    W --- K["kop<br/>store_id, volgnummer n, kwartier,<br/>bouwtijd, primaire diensten"]
    D1 --- B1["keten · esp32:0123456789ab<br/>epoch 1, top seq 42, recordhash"]
    D1 --- B2["keten · esp32:0000000000bb<br/>epoch 3, top seq 17, recordhash"]
    D1 --- B3["versie · thuis<br/>beschrijving 2, hash, geldig_vanaf"]
    D2 --- B4["keten · obp-0123456789ab<br/>epoch 7, top seq 42, recordhash"]
```

- **Deelbomen.** Ketenbladen gaan in de deelboom van de installatie waaraan het apparaat bij het bouwen gekoppeld is (deelsleutel = installatie-id); versiebladen in die van hun installatie. Een ongekoppeld apparaat krijgt een eigen deelboom met deelsleutel `"apparaat:"` gevolgd door het `device_id`. Een koppeling verandert nooit.
- **Bovenboom:** het kopblad, het `vorige`-blad (behalve bij de eerste stempel) en één deelblad per niet-lege deelboom.
- **Waarom deelbomen.** Een bewijs bevat dan alleen de bladen van de eigen installatie. Andere installaties op hetzelfde knooppunt verschijnen alleen als hash.
- **Wat erin gaat.** Per (`device_id`, epoch) de top van elk eiland (aaneengesloten reeks opgeslagen `seq`'s) en elke versie van een installatiebeschrijving of registratie, zolang ze nog niet door elke primaire dienst gedekt zijn. Een top legt via `prev_hash` de hele keten eronder vast. Geweigerde records doen niet mee; records die als onbekend of ongeldig zijn opgeslagen wel, want ze staan in de keten.

### Bladen

Elk blad is een deterministische CBOR-map volgens de [CBOR-regels van Records](../protocol/records.md#cbor-regels): uint-sleutels, geen floats, kortste codering. Sleutel 0 is de soort.

| Soort | Sleutels | Waar |
|---|---|---|
| `"kop"` | `1` formaat (`1`), `2` `store_id` (16 bytes), `3` volgnummer (1, 2, …), `4` kwartier (`q_einde`, Unix-s), `5` bouwtijd (Unix-ms, klok van het knooppunt), `6` gesorteerde lijst van namen van de primaire diensten | bovenboom, precies één |
| `"vorige"` | `1` volgnummer van de **direct voorafgaande** stempel (geslaagd of niet), `2` diens wortel (32 bytes), `3` gesorteerde lijst van tokenhashes van **alle** tokens die voor die stempel ontvangen zijn (ook `afwijkend`) | bovenboom, in elke stempel behalve de eerste |
| `"deel"` | `1` deelsleutel (tekst), `2` deelwortel (32 bytes) | bovenboom, één per niet-lege deelboom |
| `"keten"` | `1` `device_id`, `2` epoch, `3` `seq` van de top, `4` recordhash (32 bytes) | deelboom |
| `"versie"` | `1` installatie-id, `2` `"beschrijving"` of `"registratie"`, `3` versie, `4` SHA-256 van de CBOR, `5` `geldig_vanaf`, en alleen bij de ingebouwde standaardbeschrijving `6` het `device_id` waarop ze slaat | deelboom van de installatie |

- **Tokenhash** = SHA-256 over de TSTInfo-bytes (de `eContent` van de SignedData). Die hangt niet af van meegestuurde certificaten en is uniek per token.
- **`geldig_vanaf` staat in het versieblad.** De hash van een versie gaat alleen over de CBOR; zonder dit veld zou een stempel de inhoud vastleggen maar niet het moment waarop die ingaat.
- **`vorige` maakt de stempels tot een keten.** Elke stempel legt ook de tokens van zijn voorganger vast. Een ongunstig token later weglaten valt op, en zolang het knooppunt draait, worden oude tokens steeds opnieuw indirect gestempeld.
- **Volgnummer en `store_id`** maken ontbrekende stempels zichtbaar en scheiden knooppunten. De `store_id` is willekeurig en geen persoonsgegeven.
- **Primaire diensten in de kop** maken de [lokale verbintenisregel](verbintenis.md#primaire-diensten-bepalen-v) reproduceerbaar zonder de configuratie te kennen.

Voorbeeld (diagnostische notatie, met een plaatshouder voor `store_id`):

```text
{0: "kop", 1: 1, 2: h'0123456789abcdef0123456789abcdef', 3: 1, 4: 1798762500,
 5: 1798762650123, 6: ["digicert", "freetsa"]}
{0: "keten", 1: "esp32:0123456789ab", 2: 1, 3: 3, 4: h'7322e1c3…58eb58'}
{0: "versie", 1: "thuis", 2: "beschrijving", 3: 2, 4: h'f7325c75…8d36dd', 5: 1798763400}
```

De testvectoren in `testvectors/stempels/boom.json` geven elke bladsoort met hex en bladhash, bomen van 1, 2, 3 en 7 bladen met wortel en paden, en een stempel met twee deelbomen. Zie [Testvectoren](../protocol/testvectoren.md#stempels).

### Hashes en volgorde

De boom volgt [RFC 9162](https://www.rfc-editor.org/rfc/rfc9162#section-2.1) (Certificate Transparency 2.0), zonder eigen variant:

\[
\text{blad\_hash} = \operatorname{SHA\text{-}256}(\texttt{0x00} \,\|\, \text{CBOR}(\text{blad})), \qquad
\text{knoop} = \operatorname{SHA\text{-}256}(\texttt{0x01} \,\|\, \text{links} \,\|\, \text{rechts})
\]

- **Domeinscheiding:** een blad kan nooit voor een knoop doorgaan. De deelwortel staat als waarde in een deelblad, dus ook de overgang deelboom → bovenboom heeft domeinscheiding.
- **Ongelijk aantal bladen:** links de grootste macht van 2 kleiner dan *n*, zoals RFC 9162. Het laatste blad wordt nooit verdubbeld.
- **Volgorde:** binnen elke (deel)boom staan de bladen gesorteerd op hun gecodeerde CBOR-bytes (bytewise). Bladen zijn uniek, dus de volgorde is eenduidig.
- **Vaste posities in de bovenboom.** Door die sortering en de CBOR-mapkoppen (deelblad `A3`, `vorige` `A4`, kop `A7`) staat in een bovenboom van *n* bladen de kop altijd op positie *n* − 1, `vorige` op *n* − 2 en elk deelblad daarvoor. Een controleur eist dat; anders zou één wortel twee kopbladen kunnen dragen.
- **Naar de TSA** gaat de wortel als `messageImprint` met `hashAlgorithm` SHA-256. `openssl ts -verify -digest <wortel>` werkt dus direct op de wortel.

Een installatie met twee apparaten geeft per kwartier typisch vijf bladen: kop, `vorige` en één deelblad in de bovenboom, twee toppen in de deelboom.

## Het bewijsformaat

Een bewijs gaat over één **onderwerp**: een record of een versie. Het is één deterministische CBOR-map (`Accept: application/cbor`, het standaardformaat) of dezelfde inhoud als JSON (bytes als hex, tokens als base64).

Welke stempels erin zitten: per dienst met een geldig token over een dekkende stempel de stempel met de vroegste verbintenistijd. Meestal is dat één stempel voor alle diensten; na een storing kunnen het er twee of drie zijn. Per stempel gaan alle geldige tokens mee.

```text
bewijs = {
  0: "obp-bewijs/1",
  1: onderwerp,
  2: [ stempelbewijs, … ],
  3: { 0: [certificaat (DER), …],          ; signer en tussen-CA's van de tokens
       1: [crl (DER), …] }                 ; per certificaat de nieuwste bewaarde CRL
}

onderwerp = { "soort": "record", "hash": bytes(32),
              "device_id": tekst, "epoch": uint, "seq": uint }
          / { "soort": "versie", "hash": bytes(32), "installatie_id": tekst,
              "versiesoort": "beschrijving" / "registratie", "versie": uint,
              "geldig_vanaf": uint, ? "device_id": tekst }

stempelbewijs = {
  1: [recordbytes, …],                     ; de records seq+1 … top, meestal 0–3 (leeg bij een versie)
  2: blad,                                 ; het keten- of versieblad (CBOR-bytes)
  3: { 0: deelsleutel, 1: [blad, …] },     ; alle bladen van de eigen deelboom, gesorteerd
  4: pad,                                  ; blad → deelwortel
  5: pad,                                  ; deelblad → wortel
  6: { 0: { 0: kopblad, 1: pad },          ; kop met pad naar de wortel
       ? 1: { 0: vorige-blad, 1: pad } },  ; ontbreekt alleen bij stempel 1
  7: { 0: volgnummer, 1: kwartier, 2: wortel },
  8: [ { 0: dienst, 1: url, 2: token, 3: ontvangen (Unix-ms) }, … ]
}

pad = { 0: leaf_index, 1: tree_size, 2: [hash (32 bytes), …] }   ; RFC 9162-inclusiebewijs
```

- Het onderwerp is een map met **tekstsleutels**; de rest heeft uint-sleutels. Beide in de canonieke volgorde.
- `token` is een RFC 3161-TimeStampToken (CMS ContentInfo) **zonder certificaten**. De certificaten staan één keer onder sleutel 3; geef ze bij het controleren mee als extra kandidaten (`-untrusted` bij OpenSSL).
- Een lezer weigert een bewijs met onbekende sleutels of een niet-canonieke codering.
- Een vertrouwensanker zit er bewust niet in: dat kiest de controleur zelf.

In JSON heten de velden `formaat`, `onderwerp`, `stempels` (met `volgnummer`, `kwartier`, `wortel`, `keten`, `blad`, `deelsleutel`, `deelbladen`, `pad_deel`, `pad_boven`, `kop`, `vorige`, `tokens`) en `validatie` (`certificaten`, `crls`). Een pad is `{"index", "grootte", "pad"}`.

```json
{
  "formaat": "obp-bewijs/1",
  "onderwerp": { "soort": "record", "hash": "32b507a2…7252b2", "device_id": "esp32:0123456789ab", "epoch": 11, "seq": 4 },
  "stempels": [
    {
      "volgnummer": 2, "kwartier": 1798763400, "wortel": "7277bde0…274b85",
      "keten": [], "blad": "a500656b6574656e…", "deelsleutel": "thuis",
      "deelbladen": ["a500656b6574656e…", "a500656b6574656e…"],
      "pad_deel": { "index": 1, "grootte": 2, "pad": ["e7a04d8a…e9d407"] },
      "pad_boven": { "index": 0, "grootte": 3, "pad": ["f74ef17f…6f895c", "e2ea27ac…ee56a0"] },
      "kop": { "blad": "a700636b6f70…", "pad": { "index": 2, "grootte": 3, "pad": ["4cb3e69f…d06416"] } },
      "vorige": { "blad": "a40066766f72…", "pad": { "index": 1, "grootte": 3, "pad": ["c70a8a58…2e20f0", "e2ea27ac…ee56a0"] } },
      "tokens": [ { "dienst": "digicert", "url": "http://timestamp.digicert.com", "token": "MIIE…", "ontvangen": 1798763551234 } ]
    }
  ],
  "validatie": { "certificaten": ["3082…"], "crls": ["3082…"] }
}
```

Een bewijs haal je op met [`GET /v1/devices/{id}/records/{epoch}/{seq}/bewijs`](../knooppunt/lees-api.md#tijdstempels) of `obp-stempels bewijs <device_id> <epoch> <seq> [--json]`. Zolang geen stempel met een geldig token het record dekt, is er geen bewijs (`404`).

## Referentieverifier

`Obp.Core` bevat in `Stempels/` de Merkle-boom, de bladcodering, de bewijscodec en de referentieverifier `StempelVerifier`. Het knooppunt gebruikt dezelfde code; een leverancier of de Home Assistant-integratie kan hem ook gebruiken.

```text
StempelVerifier.Verifieer(bewijzen, vertrouwen, opties) → uitkomst

vertrouwen : per dienstnaam het anker en de tussen-CA-pins die de controleur accepteert (zijn V)
opties     : eigen CRL's, verwachte hash per onderwerp, momentopname van de EU Trusted List
uitkomst   : geldig; per onderwerp de hash, vt per dienst en vt_V;
             per token dienst, genTime, accuracy, status, reden, intrekking, gekwalificeerd; meldingen
```

Op de opdrachtregel: `obp-stempels verifieer <bestand>… [--crl=<bestand>]…` (CBOR of JSON). Die vertrouwt de primaire diensten uit de configuratie van het knooppunt, met de ingebouwde ankers en pins, en geeft afsluitcode 0 als alles geldig is.

### Stappen

De verifier controleert alle bewijzen die hij krijgt in één keer, zodat hij ook verbanden tussen bewijzen ziet.

1. **Validatiemateriaal verzamelen:** de certificaten en CRL's uit alle bewijzen, plus de CRL's die de controleur zelf meegeeft.
2. **Structuur per stempelbewijs:**
    - blad, kop en `vorige` zijn canonieke bladen van de juiste soort; de kop noemt hetzelfde volgnummer en kwartier en formaat 1; `vorige` noemt volgnummer *n* − 1 en ontbreekt alleen bij stempel 1;
    - **keten** (record): elk meegegeven record hoort bij hetzelfde apparaat en dezelfde epoch, heeft `seq` + 1 en een `prev_hash` gelijk aan de recordhash van zijn voorganger; het ketenblad noemt de laatste `seq` en hash;
    - **versie:** geen keten, en het versieblad is precies het blad dat uit het onderwerp volgt; de deelsleutel is de installatie-id;
    - de deelbladen zijn strikt gesorteerd, het blad staat op `leaf_index`, `tree_size` is het aantal deelbladen, en het pad leidt naar de wortel van die deelbladen;
    - de paden van deelblad, kop en `vorige` leiden naar de wortel, hebben dezelfde `tree_size` en staan op de vaste posities.
    Pas als dat allemaal klopt, tellen de hashes uit dit stempelbewijs mee voor de vertakkingscontrole. Een verzonnen onderwerp met een kapotte stempel kan een echt bewijs zo niet ongeldig maken.
3. **Eén wortel per stempel:** twee bewijzen met dezelfde `store_id` en hetzelfde volgnummer maar een andere wortel zijn fataal. Tokens van dezelfde stempel uit verschillende bewijzen worden samengevoegd.
4. **Per token** (één keer per tokenhash), alles wat het knooppunt bij ontvangst controleert behalve de klokmarge, op het moment `genTime`:
    - de dienst staat in *V* van de controleur (anders: "dienst niet vertrouwd");
    - envelop: content-type `id-ct-TSTInfo`, precies één SignerInfo, ESS signing-certificate(-v2) passend bij de signer, TSTInfo versie 1, imprint SHA-256 gelijk aan de wortel, geen onbekende kritieke extensies;
    - EKU van de signer: alleen `id-kp-timeStamping`, kritiek;
    - handtekening over de TSTInfo;
    - keten naar het anker van de controleur, op `genTime`, zonder systeemvertrouwen en zonder downloads, met `id-kp-timeStamping` voor elke CA in de keten, en onder een algemene root een tussen-CA met een van de vastgepinde SPKI-hashes;
    - intrekking langs de gevalideerde keten (zie hieronder);
    - **gekwalificeerd** alleen als het token de qcStatement `esi4-qtstStatement-1` draagt én de signer in de meegegeven momentopname van de EU Trusted List staat.
5. **Volgorde:** de `genTime + accuracy` van een token van stempel *n* mag niet vóór `genTime − accuracy` liggen van een token uit het `vorige`-blad van *n*. Zo'n token telt niet.
6. **Verankering** van tokens met een gecompromitteerde sleutel (zie hieronder).
7. **Over alle stempels** per `store_id`:
    - het `vorige`-blad van stempel *n* noemt de wortel van stempel *n* − 1 (anders fataal), en elk getoond token van *n* − 1 staat in zijn tokenhashlijst (anders een melding);
    - ontbrekende volgnummers tussen de getoonde stempels worden gemeld; bij een losse selectie is dat geen fout;
    - liggen de `genTime`'s van verschillende diensten op dezelfde stempel verder uiteen dan `HERPOGING_MAX` (960 s) plus beide accuracies, dan wordt de stempel gemeld: één dienst heeft dan een tijd die niet bij de andere past;
    - meer dan één `store_id` wordt gemeld als **herstel** van het knooppunt: een teruggezette back-up is precies het vertakkingsgeval.
8. **Eén hash per record:** over alle ketenbladen en recordbytes in alle bewijzen heeft elk (`device_id`, epoch, `seq`) één hash. Twee verschillende hashes zijn een vertakking en maken alle onderwerpen van dat apparaat en die epoch vanaf dat punt ongeldig.
9. **Per onderwerp:** `vt` per dienst is de kleinste verbintenistijd over de geldige tokens op de stempels van dat onderwerp, en `vt_V` het maximum over *V* (leeg als een dienst uit *V* ontbreekt). Een onderwerp is geldig als `vt_V` bestaat, er geen vertakking is en de hash gelijk is aan de verwachte hash (als de controleur die opgaf).

De uitkomst is **geldig** als er geen fatale fout is en elk onderwerp geldig is. Of het record op tijd was voor een bepaald kwartier, beslist de controleur daarna zelf met `vt_V` ≤ `q_einde` + 105 min (zie [Tijdige verbintenis](verbintenis.md#de-regel-bij-de-leverancier)).

### Intrekking

Per token meldt de verifier het veld `intrekking`:

- **`gecontroleerd tot T`** als er voor elk certificaat onder het anker een bruikbare CRL is met `thisUpdate` ≥ `genTime`. *T* is de oudste van die `thisUpdate`'s: tot dat moment is bekend dat geen certificaat in de keten is ingetrokken.
- **`niet gecontroleerd`** als er voor minstens één certificaat zo'n CRL ontbreekt. De controleur kan dan zelf een verse CRL ophalen en meegeven (`--crl`).

Een CRL telt alleen als ze bruikbaar is voor dat ketenelement: ondertekend door het echte volgende element van de gevalideerde keten (naam én handtekening; een nagemaakte uitgever in het bewijs telt niet), geen delta-CRL, een passende `issuingDistributionPoint` (geen ander verdeelpunt, niet alleen voor CA's of alleen voor eindcertificaten als dat niet past, niet beperkt tot een deel van de redenen, niet indirect), geen onbekende kritieke extensies (ook niet bij een intrekking) en hetzelfde handtekeningalgoritme binnen en buiten.

| Intrekking gevonden | Gevolg |
|---|---|
| Reden `keyCompromise`, `cACompromise` of `aACompromise`, of zonder reden | De sleutel is gecompromitteerd: **alle** tokens van die sleutel zijn onbetrouwbaar, ongeacht hun `genTime` en de intrekkingsdatum. Wie de sleutel heeft, kan elk tijdstip tekenen. |
| Andere reden, met datum op of vóór `genTime` | Het token is ongeldig. |
| Andere reden, met datum ná `genTime` | Het token blijft geldig. |

**Verankering.** Een token *T* van een gecompromitteerde sleutel telt toch, met als tijd niet zijn eigen `genTime` maar die van het anker, als zijn tokenhash in het `vorige`-blad staat van een **latere** stempel met een geldig token van een **andere** dienst die de controleur vertrouwt. Dat token bewijst dat *T* uiterlijk toen bestond. In de praktijk kost dat één stempel, een kwartier. De verifier geeft zo'n token de status `verankerd`.

Het knooppunt haalt de CRL van elk nieuw signer- en tussencertificaat op, en daarna dagelijks zolang er tokens met dat certificaat bijkomen. Het bewaart ze, zodat een intrekking ook na het verlopen van een TSA-certificaat herkenbaar blijft.

## Controleren met standaardgereedschap

Zonder OBP-software kan een controleur een bewijs in drie stappen nagaan: keten, boom en token.

**1 en 2: keten en boom.** Het script hieronder gebruikt alleen de standaardbibliotheek van Python 3. Het rekent de keten van het onderwerp naar het ketenblad na, het pad naar de deelwortel en de paden van deelblad, kop en `vorige` naar de wortel, met de vaste posities. Daarna schrijft het de tokens als `.tst`-bestanden weg en de certificaten en CRL's als PEM.

```sh
curl -sk --pinnedpubkey "sha256//AAAA…=" -H "Authorization: Bearer $OBP_TOKEN" -H "Accept: application/json" \
  https://obp.example.net:8443/v1/devices/obp-0123456789ab/records/7/42/bewijs > bewijs.json
python3 controleer_bewijs.py bewijs.json uit/
```

??? example "controleer_bewijs.py"

    ```python
    #!/usr/bin/env python3
    """Controleert keten en Merkle-paden van een OBP-bewijs (JSON) en schrijft de tokens weg voor OpenSSL.

    Gebruik: controleer_bewijs.py bewijs.json [uitvoermap]
    Alleen de standaardbibliotheek. De tokens zelf controleer je daarna met openssl ts -verify.
    """
    import base64
    import hashlib
    import json
    import pathlib
    import sys


    def sha256(b):
        return hashlib.sha256(b).digest()


    def blad_hash(blad):
        return sha256(b"\x00" + blad)


    def knoop(links, rechts):
        return sha256(b"\x01" + links + rechts)


    def mth(hashes):
        """Wortel van een RFC 9162-boom over bladhashes."""
        n = len(hashes)
        if n == 1:
            return hashes[0]
        k = 1
        while k << 1 < n:
            k <<= 1
        return knoop(mth(hashes[:k]), mth(hashes[k:]))


    def wortel_uit_pad(h, pad):
        """RFC 9162 §2.1.3.2: wortel uit een bladhash en een inclusiebewijs, of None."""
        fn, sn = pad["index"], pad["grootte"] - 1
        if not 0 <= fn <= sn:
            return None
        r = h
        for p in (bytes.fromhex(x) for x in pad["pad"]):
            if sn == 0:
                return None
            if fn & 1 or fn == sn:
                r = knoop(p, r)
                while (fn & 1) == 0 and fn != 0:
                    fn >>= 1
                    sn >>= 1
            else:
                r = knoop(r, p)
            fn >>= 1
            sn >>= 1
        return r if sn == 0 else None


    def cbor_item(b, i):
        """Leest één CBOR-item (alleen de vormen die in records voorkomen). Geeft (waarde, volgende positie)."""
        mt, ai = b[i] >> 5, b[i] & 0x1F
        i += 1
        if ai < 24:
            n = ai
        elif ai in (24, 25, 26, 27):
            lengte = 1 << (ai - 24)
            n = int.from_bytes(b[i:i + lengte], "big")
            i += lengte
        else:
            raise ValueError("onbepaalde lengte of gereserveerde waarde")
        if mt == 0:
            return n, i
        if mt == 1:
            return -1 - n, i
        if mt == 2:
            return bytes(b[i:i + n]), i + n
        if mt == 3:
            return b[i:i + n].decode("utf-8"), i + n
        if mt == 4:
            lijst = []
            for _ in range(n):
                v, i = cbor_item(b, i)
                lijst.append(v)
            return lijst, i
        if mt == 5:
            m = {}
            for _ in range(n):
                k, i = cbor_item(b, i)
                v, i = cbor_item(b, i)
                m[k] = v
            return m, i
        if mt == 7 and ai in (20, 21, 22):
            return {20: False, 21: True, 22: None}[ai], i
        raise ValueError(f"CBOR-type {mt}/{ai} hoort niet in een record")


    def cbor(b):
        v, i = cbor_item(b, 0)
        if i != len(b):
            raise ValueError("extra bytes na het CBOR-item")
        return v


    def controleer(bewijs, uit):
        if bewijs["formaat"] != "obp-bewijs/1":
            raise SystemExit("onbekend formaat")
        o = bewijs["onderwerp"]
        fouten = []
        for s in bewijs["stempels"]:
            n = s["volgnummer"]
            wortel = bytes.fromhex(s["wortel"])
            blad = bytes.fromhex(s["blad"])
            meld = lambda tekst: fouten.append(f"stempel {n}: {tekst}")

            # 1. Keten: van het onderwerp via de meegegeven records naar het ketenblad.
            if o["soort"] == "record":
                h, seq = bytes.fromhex(o["hash"]), o["seq"]
                for hx in s["keten"]:
                    rec = bytes.fromhex(hx)
                    env = cbor(rec)
                    if (env[2], env[3], env[4]) != (o["device_id"], o["epoch"], seq + 1) or env[5] != h:
                        meld(f"keten breekt na seq {seq}")
                        break
                    h, seq = sha256(rec), seq + 1
                b = cbor(blad)
                if b != {0: "keten", 1: o["device_id"], 2: o["epoch"], 3: seq, 4: h}:
                    meld("ketenblad past niet bij de keten")
            else:
                verwacht = {0: "versie", 1: o["installatie_id"], 2: o["versiesoort"], 3: o["versie"],
                            4: bytes.fromhex(o["hash"]), 5: o["geldig_vanaf"]}
                if "device_id" in o:
                    verwacht[6] = o["device_id"]
                if s["keten"] or cbor(blad) != verwacht or s["deelsleutel"] != o["installatie_id"]:
                    meld("versieblad past niet bij het onderwerp")

            # 2. Blad -> deelwortel, met alle bladen van de deelboom (strikt oplopend gesorteerd).
            delen = [bytes.fromhex(x) for x in s["deelbladen"]]
            if any(delen[i] >= delen[i + 1] for i in range(len(delen) - 1)):
                meld("deelbladen niet gesorteerd")
            if blad not in delen or s["pad_deel"]["index"] != delen.index(blad) or s["pad_deel"]["grootte"] != len(delen):
                meld("blad staat niet op de opgegeven plek in de deelboom")
            deelwortel = mth([blad_hash(x) for x in delen])
            if wortel_uit_pad(blad_hash(blad), s["pad_deel"]) != deelwortel:
                meld("pad blad -> deelwortel klopt niet")

            # 3. Deelblad, kop en vorige -> wortel, op de vaste posities in de bovenboom.
            sleutel = s["deelsleutel"].encode("utf-8")
            kop_tekst = bytes([0x60 + len(sleutel)]) if len(sleutel) < 24 else bytes([0x78, len(sleutel)])
            deelblad = bytes([0xA3, 0x00, 0x64]) + b"deel" + b"\x01" + kop_tekst + sleutel + bytes([0x02, 0x58, 0x20]) + deelwortel
            grootte = s["pad_boven"]["grootte"]
            if wortel_uit_pad(blad_hash(deelblad), s["pad_boven"]) != wortel:
                meld("pad deelblad -> wortel klopt niet")
            kop = bytes.fromhex(s["kop"]["blad"])
            if wortel_uit_pad(blad_hash(kop), s["kop"]["pad"]) != wortel or s["kop"]["pad"]["index"] != grootte - 1 \
                    or s["kop"]["pad"]["grootte"] != grootte:
                meld("kopblad niet op de laatste plek onder de wortel")
            k = cbor(kop)
            if (k[0], k[3], k[4]) != ("kop", n, s["kwartier"]):
                meld("kopblad past niet bij volgnummer of kwartier")
            grens = grootte - 1
            if s["vorige"] is not None:
                v = bytes.fromhex(s["vorige"]["blad"])
                if wortel_uit_pad(blad_hash(v), s["vorige"]["pad"]) != wortel or s["vorige"]["pad"]["index"] != grootte - 2 \
                        or s["vorige"]["pad"]["grootte"] != grootte:
                    meld("vorige-blad niet direct voor het kopblad")
                if cbor(v)[1] != n - 1:
                    meld("vorige-blad noemt niet volgnummer n - 1")
                grens = grootte - 2
            elif n != 1:
                meld("vorige-blad ontbreekt")
            if s["pad_boven"]["index"] >= grens:
                meld("deelblad staat na vorige- of kopblad")

            # 4. Tokens wegschrijven voor openssl ts -verify -digest <wortel>.
            print(f"stempel {n}: kwartier {s['kwartier']}, wortel {s['wortel']}, primair {k[6]}")
            for t in s["tokens"]:
                f = uit / f"{n}-{t['dienst']}.tst"
                f.write_bytes(base64.b64decode(t["token"]))
                print(f"  {f}  (ontvangen {t['ontvangen']} ms)")

        for i, der in enumerate(bewijs["validatie"]["certificaten"]):
            pem = base64.encodebytes(bytes.fromhex(der)).decode().replace("\n", "")
            regels = "\n".join(pem[j:j + 64] for j in range(0, len(pem), 64))
            (uit / f"cert-{i}.pem").write_text(f"-----BEGIN CERTIFICATE-----\n{regels}\n-----END CERTIFICATE-----\n")
        for i, der in enumerate(bewijs["validatie"]["crls"]):
            pem = base64.encodebytes(bytes.fromhex(der)).decode().replace("\n", "")
            regels = "\n".join(pem[j:j + 64] for j in range(0, len(pem), 64))
            (uit / f"crl-{i}.pem").write_text(f"-----BEGIN X509 CRL-----\n{regels}\n-----END X509 CRL-----\n")

        for f in fouten:
            print("FOUT", f)
        print("keten en paden: ok" if not fouten else f"{len(fouten)} fout(en)")
        return not fouten


    if __name__ == "__main__":
        uit = pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else ".")
        uit.mkdir(parents=True, exist_ok=True)
        sys.exit(0 if controleer(json.loads(pathlib.Path(sys.argv[1]).read_text()), uit) else 1)
    ```

**3: de tokens.** Met OpenSSL 3 of nieuwer. De LibreSSL die macOS meelevert (`/usr/bin/openssl`) weigert sommige tokens met een ESS-fout.

```sh
# genTime, accuracy, policy en nonce bekijken
openssl ts -reply -token_in -in uit/2-freetsa.tst -text

# handtekening en keten, tegen de wortel van de stempel
openssl ts -verify -token_in -in uit/2-freetsa.tst -digest <wortel-hex> \
        -CAfile freetsa-cacert.pem -untrusted ketting.pem
openssl ts -verify -token_in -in uit/2-digicert.tst -digest <wortel-hex> \
        -CAfile digicert-trusted-root-g4.pem -untrusted ketting.pem
```

`ketting.pem` bevat de certificaten uit het bewijs (`cat uit/cert-*.pem > ketting.pem`); het anker haal je zelf bij de dienst of uit een [export](../knooppunt/tijdstempels.md#exporteren) van het knooppunt. Voeg `-attime <genTime in Unix-s>` toe voor de toestand op het tekenmoment, en `-crl_check -CRLfile uit/crl-0.pem` voor intrekking.

!!! warning "Wat OpenSSL niet controleert"
    `openssl ts -verify` controleert de handtekening, de imprint en de keten naar het anker dat je opgeeft. Het controleert niet dat de keten onder een algemene root (DigiCert, GlobalSign) via een TSA-specifieke tussen-CA loopt, en kent de regels voor verankering en de controles over meer stempels niet. Gebruik daarvoor de referentieverifier.
