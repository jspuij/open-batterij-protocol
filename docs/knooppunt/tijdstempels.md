# Tijdstempels beheren

Het knooppunt kan elk kwartier een hash van de nieuwe records laten tekenen door onafhankelijke tijdstempeldiensten (RFC 3161). Deze pagina beschrijft het aan- en uitzetten, de diensten en hun vertrouwensankers, de beheeropdrachten, de lees-API, wat er naar buiten gaat en wat het kost aan opslag. Wat een tijdstempel bewijst, staat op [Wat tijdstempels bewijzen](../tijdstempels/index.md).

## Aanzetten en uitzetten

Tijdstempels staan **standaard uit**. Er gaat pas verkeer naar een tijdstempeldienst als de beheerder daarvoor kiest.

| Situatie | Wat er gebeurt |
|---|---|
| **Nieuwe installatie** | Het hulpscript `obp-stempels` vraagt het bij de installatie (standaard ja) en legt de keuze vast. Zie [Installatie](installatie.md#stappen). |
| **Upgrade** van een bestaand knooppunt | Er is nog geen keuze: tijdstempels staan uit. De status, `obp-stempels status` en de log melden dat tot de beheerder kiest. |
| **Aanzetten** | `obp-stempels aan`, daarna de dienst herstarten. |
| **Uitzetten** | `obp-stempels uit`, daarna de dienst herstarten. Na een herstart gaan er geen verzoeken meer naar diensten. |

```sh
obp-stempels            # vraagt "Tijdstempels aanzetten? [J/n]", legt de keuze vast en herstart de dienst
obp-stempels aan        # of: aan zonder vraag
systemctl restart obp-node
obp-stempels status
```

De keuze staat in `stempels.json` in de datamap (`{"Obp": {"Stempels": {"Aan": true}}}`) en wint van de overige configuratie. Je kunt ook `Obp:Stempels:Aan` zetten in `appsettings.json`, de omgeving (`Obp__Stempels__Aan=true`) of op de opdrachtregel, zolang er geen `stempels.json` is.

Bij Docker:

```sh
docker exec obp-node dotnet Obp.Node.dll stempels aan
docker restart obp-node
```

!!! warning "Uitzetten na aanzetten"
    Uitzetten stopt alleen nieuwe stempels. De verbintenisregel blijft gelden voor elk kwartier na de eerste geslaagde stempel: zonder nieuwe stempels worden die kwartieren `onverbonden` en leveren ze geen correctie op. Zie [Tijdige verbintenis](../tijdstempels/verbintenis.md#voor-de-eerste-geslaagde-stempel).

## Diensten

Het knooppunt vraagt elk kwartier tokens bij een lijst diensten. Elke dienst heeft een rol:

| Rol | Gevraagd | Betekenis |
|---|---|---|
| `primair` | elk kwartier | Een top of versie blijft in de volgende stempels staan tot **elke** primaire dienst hem gedekt heeft. De lokale verbintenisregel eist een tijdig token van elke primaire dienst. |
| `extra` | elk kwartier | Bewaard, maar niet nodig voor de lokale regel. Een controleur die een primaire dienst niet vertrouwt, kan de extra dienst kiezen. |
| `reserve` | alleen als een primaire dienst 5 minuten na het stempelmoment nog geen geldig token gaf | Extra bewijs voor een controleur die de reserve vertrouwt. Telt nooit als vervanging van de ontbrekende primaire dienst. |
| `dag` | — | Een dagelijkse stempel bij een gekwalificeerde dienst. Nog niet gebouwd; een dienst met deze rol wordt met een waarschuwing genegeerd. |

### Het standaardvoorstel

Zonder eigen lijst gebruikt het knooppunt dit voorstel, met ingebouwde ankers en pins:

| Naam | URL | Anker | TSA-specifieke tussen-CA (pin) | Rol |
|---|---|---|---|---|
| `freetsa` | `https://freetsa.org/tsr` | `freetsa`: de eigen root van FreeTSA, die alleen voor tijdstempels dient | niet nodig | primair |
| `digicert` | `http://timestamp.digicert.com` | `digicert-g4`: DigiCert Trusted Root G4 | "DigiCert Trusted G4 TimeStamping RSA4096 SHA256 2025 CA1" (`6806f8c7…7c28`) | primair |
| `globalsign` | `http://timestamp.globalsign.com/tsa/r6advanced1` | `globalsign-r6`: GlobalSign Root R6 | "GlobalSign Timestamping Root R45" (`16b0d550…ffac`) of "GlobalSign Offline R45 Timestamping CA 2025" (`e1bd8062…7f11`) | extra |
| `sectigo` | `http://timestamp.sectigo.com` | `usertrust-rsa`: USERTrust RSA | geen ingebouwde pin | reserve, maar **niet gebruikt** |

- Twee primaire diensten van onafhankelijke beheerders met verschillende roots: geen van beide kan in zijn eentje een tijdstip verzinnen voor een controleur die beide eist, en een controleur die één van beide niet vertrouwt, heeft de andere. GlobalSign geeft zo'n controleur een tweede keuze zonder dat een storing bij GlobalSign lokaal iets kost.
- De prijs: valt één primaire dienst langer dan de definitieve termijn uit, dan zijn die kwartieren lokaal `onverbonden`, ook al heeft de andere dienst ze gestempeld.
- De standaarddiensten vragen geen account of betaling. FreeTSA staat in zijn gebruiksbeleid commercieel gebruik toe (hoogstens één verzoek per seconde per IP-adres). Voor DigiCert en GlobalSign zijn geen expliciete voorwaarden voor automatisch gebruik gevonden; ze worden op grote schaal gratis gebruikt voor codesigning.

### Vertrouwensankers en pins

Elke dienst heeft één **anker**: het enige rootcertificaat waartegen het knooppunt de tokens van die dienst controleert. Het systeemvertrouwen van het besturingssysteem speelt geen rol, en het knooppunt downloadt geen ontbrekende certificaten.

- **Ingebouwde ankers** zitten in het programma, met hun SHA-256-vingerafdruk in de code. Een ingebouwd anker met een andere vingerafdruk wordt geweigerd.
- **DigiCert Trusted Root G4, GlobalSign Root R6 en USERTrust RSA zijn algemene roots.** Daaronder hangen ook CA's voor TLS en codesigning. Het anker alleen is daar niet specifiek genoeg: een token van een willekeurige CA onder die root zou dan ook tellen. Daarom moet de gevalideerde keten bovendien een **TSA-specifieke tussen-CA** bevatten waarvan de SPKI-SHA-256 (de hash van de publieke sleutel, hex) in de lijst `TussenPins` staat, en moet elke CA in de keten tijdstempels mogen tekenen (`id-kp-timeStamping`).
- **FreeTSA** heeft een eigen root die alleen voor tijdstempels dient; daar is geen pin nodig.
- **Een dienst met een algemene root en zonder pin wordt niet gebruikt.** Het knooppunt geeft dan een waarschuwing in de status en de log.

!!! note "Waarom Sectigo uit staat"
    Het publieke endpoint van Sectigo hangt onder USERTrust RSA, een algemene root. De TSA-specifieke tussen-CA daaronder is nog niet onafhankelijk geverifieerd, dus er is geen ingebouwde pin. Zonder pin zou elke CA onder USERTrust een token kunnen leveren dat telt. Daarom staat Sectigo in het voorstel als reserve, maar gebruikt het knooppunt hem pas als de beheerder zelf een geverifieerde pin configureert. Het gekwalificeerde endpoint van Sectigo staat niet in het voorstel: kosteloos automatisch gebruik is niet bevestigd.

**Rotatie van een tussen-CA.** Een dienst wisselt zijn tussen-CA eens in de paar jaar. Een pin legt de sleutel vast, niet het certificaat: een nieuw certificaat over dezelfde sleutel werkt meteen. Een nieuwe sleutel vraagt een extra pin, in de configuratie (meteen) of in een volgende versie van het knooppunt. Tot dan zijn de tokens van die dienst ongeldig (zichtbaar als foutreeks in de status); de andere diensten werken gewoon door. Laat oude pins staan: oude tokens moeten te controleren blijven.

### Eigen dienstenlijst

Een eigen lijst onder `Obp:Stempels:Diensten` **vervangt** het hele voorstel. Voorbeeld in `appsettings.json` naast het programma, met een geverifieerde pin voor Sectigo:

```json
{
  "Obp": {
    "Stempels": {
      "Diensten": [
        { "Naam": "freetsa",    "Url": "https://freetsa.org/tsr",                         "Anker": "freetsa",       "Rol": "primair", "MinTussentijd": 1 },
        { "Naam": "digicert",   "Url": "http://timestamp.digicert.com",                   "Anker": "digicert-g4",   "Rol": "primair" },
        { "Naam": "globalsign", "Url": "http://timestamp.globalsign.com/tsa/r6advanced1", "Anker": "globalsign-r6", "Rol": "extra" },
        { "Naam": "sectigo",    "Url": "http://timestamp.sectigo.com",                    "Anker": "usertrust-rsa", "Rol": "reserve",
          "TussenPins": [ "<64 hex-tekens: SPKI-SHA-256 van de geverifieerde TSA-tussen-CA>" ] }
      ]
    }
  }
}
```

| Veld | Betekenis |
|---|---|
| `Naam` | Sleutel in de database en in het kopblad van elke stempel. `^[a-z0-9][a-z0-9._-]{0,31}$`, uniek in de lijst. |
| `Url` | `http://` of `https://`. |
| `Anker` | Een ingebouwde naam (`freetsa`, `digicert-g4`, `globalsign-r6`, `usertrust-rsa`) of het pad naar een PEM- of DER-bestand. Een relatief pad is relatief aan de map van het programma. |
| `AnkerSha256` | Verplicht bij een anker uit een bestand: de SHA-256 van het certificaat (DER, hex). Klopt hij niet, dan is dat een configuratiefout. |
| `TussenPins` | Lijst van SPKI-SHA-256's (64 hex-tekens) van TSA-specifieke tussen-CA's; één ervan moet in de keten zitten. Bij een ingebouwd anker zonder eigen lijst gelden de ingebouwde pins. |
| `AnkerTsaSpecifiek` | `true` als een anker uit een bestand zelf alleen voor tijdstempels dient (dan is geen pin nodig). |
| `MinTussentijd` | Minimale tijd tussen twee verzoeken aan deze dienst, in seconden. Standaard 15. |
| `Rol` | `primair` (standaard), `extra`, `reserve` of `dag`. |

- Er moet minstens één bruikbare primaire dienst overblijven.
- **Een naam hergebruik je niet voor een andere dienst.** Heeft het knooppunt al tokens onder die naam met een andere URL, dan wordt de dienst niet gebruikt (waarschuwing).
- Een wijziging van de primaire diensten werkt lokaal pas door via het kopblad van de volgende stempel; zie [Tijdige verbintenis](../tijdstempels/verbintenis.md#primaire-diensten-bepalen-v).
- "Gekwalificeerd" is geen instelling. Dat stelt een controleur vast uit het token en de EU Trusted List.

## Overige opties

Alle opties staan onder `Obp:Stempels`.

| Optie | Standaard | Betekenis |
|---|---|---|
| `Aan` | ontbreekt = uit | Tijdstempels aan (`true`) of uit (`false`). Ontbreekt de optie, dan is er nog niet gekozen. |
| `Vertraging` | `120` (s) | Wachttijd na het einde van het kwartier, vóór de vaste spreiding van 0–60 s. Toegestaan: 120–600. |
| `KlokMarge` | `300` (s) | Hoe ver `genTime` buiten het venster [verzenden, ontvangen] mag liggen. Daarbuiten krijgt het token de status `afwijkend` en telt het niet. |
| `TimeOut` | `30` (s) | Time-out per verzoek. Toegestaan: 1–300. |
| `Diensten` | het voorstel hierboven | Zie [Eigen dienstenlijst](#eigen-dienstenlijst). |

**Een configuratiefout** (onbekende rol, anker niet te lezen, verkeerde vingerafdruk, geen bruikbare primaire dienst, …) houdt het knooppunt alleen tegen als `Aan` = `true`: wie stempels uitdrukkelijk aanzette, moet het merken. Anders start het knooppunt met tijdstempels uit en staat de fout in de status en de log.

Dienst en beheeropdracht lezen dezelfde configuratie: `appsettings.json` naast het programma, de omgeving, de opdrachtregel en als laatste `stempels.json` in de datamap.

## Beheeropdrachten

`Obp.Node stempels …`, of op een systemd-installatie het hulpscript `obp-stempels …` (laadt `/etc/obp-node.env` en draait als gebruiker `obp`). De opdracht leest de database in de datamap rechtstreeks.

| Opdracht | Effect |
|---|---|
| `obp-stempels` | Zonder argument: vraagt of tijdstempels aan moeten (standaard ja), legt de keuze vast en herstart de dienst (alleen het hulpscript). |
| `obp-stempels status` | De status als JSON (zie [Status](#status)). Een melding, zoals "nog geen keuze gemaakt", staat ook op stderr. |
| `obp-stempels aan` / `uit` | Legt de keuze vast in `stempels.json`. Gaat in na een herstart van de dienst. |
| `obp-stempels controleer` | Haalt alle opgeslagen stempels en tokens opnieuw door de controle, tegen de configuratie van nu: de wortel uit de bladen, de sortering, het kopblad tegen de opgeslagen kolommen, het `vorige`-blad tegen de vorige stempel en zijn tokens, en per token de volledige controle. Elke fout staat op een regel `FOUT …`; tokens van een dienst die niet meer geconfigureerd is, worden gemeld als niet gecontroleerd. Afsluitcode 1 bij een fout. |
| `obp-stempels bewijs <device_id> <epoch> <seq> [--json]` | Het [bewijs](../tijdstempels/bewijs.md#het-bewijsformaat) voor één record, als CBOR op stdout of met `--json` als JSON. Afsluitcode 1 als het record niet bestaat of nog door geen stempel met een geldig token gedekt is. |
| `obp-stempels verifieer <bestand>… [--crl=<bestand>]…` | De [referentieverifier](../tijdstempels/bewijs.md#referentieverifier) over één of meer bewijzen (CBOR of JSON). Vertrouwt de primaire diensten uit de configuratie. `--crl` geeft eigen CRL's mee (DER of PEM, mag vaker). Afsluitcode 0 als alles geldig is. |
| `obp-stempels export --van=<tijd> --tot=<tijd> <map>` | Exporteert de tokens van alle stempels met een kwartier in [van, tot), zie [Exporteren](#exporteren). Tijden in Unix-seconden of ISO 8601. |

```text
$ obp-stempels bewijs obp-0123456789ab 7 42 > bewijs.cbor
$ obp-stempels verifieer bewijs.cbor
{
  "vertrouwd": [ "digicert", "freetsa" ],
  "uitkomst": {
    "geldig": true,
    "onderwerpen": [
      { "onderwerp": "record obp-0123456789ab/7/42", "vt_per_dienst": { "digicert": 1798763551000, "freetsa": 1798763548743 },
        "vt_v": 1798763551000, "geldig": true, "hash": "c53003c4…eebaacf" }
    ],
    "tokens": [ … ],
    "meldingen": [ … ]
  }
}
```

### Exporteren

`export` schrijft alles wat een controleur zonder OBP-software nodig heeft:

| Bestand | Inhoud |
|---|---|
| `<volgnummer>-<dienst>.tst` | Het token zonder certificaten. |
| `<volgnummer>-<dienst>.tsr` | Een opnieuw opgebouwd antwoord (status *granted* plus het token), voor `openssl ts -reply`. |
| `<volgnummer>-<dienst>-ketting.pem` | Signer en tussen-CA's van dat token. |
| `cert-*.pem`, `crl-*.pem` | Alle certificaten, en per certificaat de laatst opgehaalde CRL. |
| `anker-*.pem` | De ingebouwde ankers. |
| `stempels.txt` | Per token: volgnummer, kwartier, wortel (de getekende hash), dienst, `genTime` (ms) en bestandsnaam. |
| `LEESMIJ.txt` | De OpenSSL-opdrachten. |

```sh
obp-stempels export --van=2027-03-01T00:00:00Z --tot=2027-04-01T00:00:00Z /tmp/obp-export
openssl ts -verify -token_in -in /tmp/obp-export/1-freetsa.tst -digest <wortel-hex> \
        -CAfile /tmp/obp-export/anker-freetsa.pem -untrusted /tmp/obp-export/1-freetsa-ketting.pem
```

Dat een wortel een bepaald record dekt, laat het bewijs per record zien. Zie [Controleren met standaardgereedschap](../tijdstempels/bewijs.md#controleren-met-standaardgereedschap).

## Lees-API

Alle endpoints vragen een lezer- of beheertoken. De volledige beschrijving staat in de [Lees-API](lees-api.md#tijdstempels).

| Methode | Pad | Doel |
|---|---|---|
| `GET` | `/v1/stempels/status` | Of tijdstempels aan staan, per dienst het laatste geldige token, foutreeks en klokafwijking, en per dag de geslaagde, mislukte en gedeeltelijke stempels |
| `GET` | `/v1/stempels?van=&tot=` | Stempels in een venster van hoogstens 8 dagen, met hun tokens |
| `GET` | `/v1/stempels/{volgnummer}` | Eén stempel met alle bladen en het logboek van pogingen |
| `GET` | `/v1/stempels/{volgnummer}/tokens/{id}` | Het token als `application/timestamp-reply` |
| `GET` | `/v1/devices/{id}/records/{epoch}/{seq}/bewijs` | Bewijs voor één record |
| `GET` | `/v1/installaties/{id}/beschrijvingen/{versie}/bewijs`, `…/registraties/{versie}/bewijs` | Bewijs voor een versie |
| `GET` | `/v1/certificaten/{hash}` | Een bewaard certificaat (DER) |

### Status

```json
{
  "aan": true,
  "melding": null,
  "ooit_geslaagd": true,
  "laatste_volgnummer": 2817,
  "diensten": [
    { "naam": "freetsa", "rol": "primair", "url": "https://freetsa.org/tsr", "laatste_geldig": 1798797748743,
      "laatste_stempel": 2817, "foutreeks": 0, "klok_afwijking_ms": 0 },
    { "naam": "digicert", "rol": "primair", "url": "http://timestamp.digicert.com", "laatste_geldig": 1798797751000,
      "laatste_stempel": 2817, "foutreeks": 0, "klok_afwijking_ms": 0 }
  ],
  "dagen": [ { "dag": "2027-01-01", "stempels": 96, "geslaagd": 96, "mislukt": 0, "gedeeltelijk": 0 } ],
  "waarschuwingen": [ "dienst 'sectigo': geen pin van een TSA-specifieke tussen-CA (TussenPins) en het anker is een algemene root; niet gebruikt tot de beheerder een pin configureert" ],
  "fout": null
}
```

| Veld | Betekenis | Actie bij afwijking |
|---|---|---|
| `aan`, `melding` | Staan tijdstempels aan; zo niet, waarom (geen keuze, uitgezet, configuratiefout). | Kiezen met `obp-stempels`. |
| `fout` | Waarom er niet gestempeld wordt terwijl het aan staat: geen bruikbare primaire dienst, of een klokafwijking. | Bij een klokafwijking NTP op het knooppunt controleren; het stempelen gaat vanzelf door zodra een klokcontrole klopt. |
| `diensten[].foutreeks` | Aantal laatste stempels op rij zonder geldig token van die primaire of extra dienst. | Groeit hij, kijk dan in het logboek van de stempel (`GET /v1/stempels/{volgnummer}`, veld `pogingen`). |
| `diensten[].klok_afwijking_ms` | Mediaan over 24 uur van de afstand tussen `genTime` en het venster [verzenden, ontvangen]. Boven 2 s staat er een waarschuwing. | NTP controleren: de klok van het knooppunt is de tijdreferentie voor de klokmetingen van de meetkastjes. |
| `dagen[]` | Per dag (UTC, laatste 7 dagen) het aantal stempels, geslaagd (minstens één geldig token), mislukt en gedeeltelijk (een primaire dienst ontbrak). | |
| `waarschuwingen` | Diensten die niet gebruikt worden, configuratiefouten, klokwaarschuwingen. | |

Een kwartier zonder nieuwe records krijgt geen stempel: 96 stempels per dag is het maximum, niet de norm.

## Wat er naar buiten gaat

| Verkeer | Inhoud |
|---|---|
| Stempelverzoek (`POST`, `application/timestamp-query`) | Alleen de wortel (32 bytes) en een willekeurige nonce. Uit een wortel is niets af te leiden. |
| Klokcontrole, alleen na een afwijkend token | Een stempelverzoek over een willekeurige hash, eens per kwartier tot de klok weer klopt. |
| CRL ophalen (`GET`) | Bij het CRL-distributiepunt dat in het certificaat van de dienst staat; voor elk nieuw certificaat, daarna hoogstens eens per dag zolang er tokens met dat certificaat bijkomen. |

- Alle verzoeken hebben een **generieke `User-Agent`** zonder productnaam of versie, voor iedereen gelijk. Een dienst ziet niet dat het om OBP gaat.
- Een dienst ziet wel het IP-adres van de aansluiting en het ritme (elk kwartier, dus wanneer het knooppunt online is). Geen persoonsgegevens, geen EAN, geen meter- of apparaat-id.
- **HTTP zonder TLS is hier aanvaardbaar.** Het token is zelf ondertekend en gebonden aan wortel en nonce. Iemand op het pad kan alleen vertragen, blokkeren of een oud antwoord terugspelen (dat faalt op de nonce). Waar een dienst HTTPS biedt (FreeTSA), gebruikt het knooppunt HTTPS.
- **Aantallen per dienst:** normaal hoogstens één verzoek per kwartier, dus 96 per dag. Bij een volledige storing zes pogingen per kwartier (576 per dag), een reservedienst hoogstens vier (384 per dag). De spreiding van 0–60 s per knooppunt voorkomt dat alle knooppunten tegelijk aankloppen.
- Een antwoord groter dan 64 KiB (een CRL: 16 MiB) wordt niet gelezen.
- Het knooppunt blijft **onbereikbaar van buiten**: het zet zelf de verbindingen op. Een firewall die uitgaand verkeer beperkt, moet HTTPS naar `freetsa.org` en HTTP naar `timestamp.digicert.com` en `timestamp.globalsign.com` toelaten, plus de CRL-distributiepunten van die diensten.

## Opslag

Stempels staan in zeven tabellen in `obp.db`, allemaal alleen toevoegend (zie [Opslag en schema](opslag.md#tijdstempels)). Tokens worden **zonder** certificaten bewaard (ongeveer 1 KB per token); elk certificaat staat één keer in de database.

| Onderdeel | Per jaar (schatting, 96 stempels per dag) |
|---|---|
| Tokens van de twee primaire diensten | ~71 MB |
| Tokens van de extra dienst | ~39 MB |
| Overige tokenkolommen | ~14 MB |
| Bladen met indexkolommen | ~21 MB |
| Logboek van pogingen | ~11 MB |
| Certificaten en CRL's | < 1 MB |
| **Totaal, met SQLite-overhead en indexen** | **~190 MB** |

Over zeven jaar (de gebruikelijke fiscale bewaartermijn) is dat ongeveer 1,3 GB. Er wordt niets gewist. Neem de database gewoon mee in de [back-up](opslag.md#back-up); zie [Herstel](opslag.md#herstel) voor wat een teruggezette back-up met de stempelketen doet.

## Upgrade en terug

- Het knooppunt met tijdstempels gebruikt **schemaversie 4**. De migratie voegt alleen tabellen en triggers toe; bestaande records, tokens en de lees-API blijven gelijk.
- Na een upgrade staan tijdstempels uit tot je kiest (zie [Aanzetten en uitzetten](#aanzetten-en-uitzetten)).
- **Terug naar een oudere versie kan niet** met dezelfde database. Een knooppunt opent geen database met een hogere schemaversie dan het kent, en een versie van vóór schemaversie 4 kent de stempeltabellen en hun triggers niet. Terug kan alleen met een reservekopie van vóór de upgrade; stempels van daarna ben je dan kwijt.

## Problemen oplossen

| Symptoom | Oorzaak en oplossing |
|---|---|
| Status: "de keuze is nog niet gemaakt" | Upgrade zonder keuze. `obp-stempels` en de dienst herstarten. |
| De dienst start niet na het aanzetten | Configuratiefout terwijl `Aan` = `true`. De oorzaak staat in `journalctl -u obp-node`. Zet de configuratie recht, of zet tijdstempels tijdelijk uit. |
| `foutreeks` van één dienst loopt op | De dienst is onbereikbaar of geeft tokens die de controle niet doorstaan. Het logboek (`pogingen`) noemt per poging `fout` (HTTP, time-out, verbinding), `geweigerd` (PKIStatus) of `ongeldig` (controle mislukt). Na een rotatie van de tussen-CA: een nieuwe pin configureren. |
| `fout`: klokafwijking | Een dienst gaf een `genTime` buiten de klokmarge. Er komen geen nieuwe stempels tot een klokcontrole klopt. Controleer NTP. |
| Kwartieren `onverbonden` | Er was voor die kwartieren geen tijdig token van elke primaire dienst vóór de definitieve termijn. Kijk in `GET /v1/stempels` welke stempels `gedeeltelijk` of `mislukt` waren. |
| `obp-stempels bewijs` vindt niets | Het record is nog door geen stempel met een geldig token gedekt (wacht een kwartier), of het bestaat niet. |
