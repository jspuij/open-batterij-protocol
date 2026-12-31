# Testvectoren OBP v1

| Bestand | Inhoud |
|---|---|
| `correctie.json` | rekenregels v1: klokmodel, stand-intervallen, nacht, PV-bovengrens, definitieve termijn, η, pot per accu |
| `records.json` | v1-records, positief en negatief, met de verwachte uitkomst van de decoder (fase K1) |
| `installatie.json` | installatiebeschrijving en registratie: JSON-invoer, canonieke CBOR, impliciete v0-beschrijving, negatieve gevallen (fase K2) |
| `installatie-kwartieren.json` | combinator: records van twee apparaten met ontvangsttijd → verwachte gecombineerde kwartieren (fase K2) |

## records.json

Gegenereerd door `node/tests/Obp.Core.Tests/V1VectorTests.cs` (records gebouwd met de voorbeelden uit
`RecordCodecV1Tests.cs`). De test controleert eerst per geval de uitkomst van de decoder en vergelijkt daarna het
bestand met wat de code maakt. Opnieuw schrijven:

```bash
cd node && OBP_WRITE_VECTORS=1 dotnet test --filter "FullyQualifiedName~V1VectorTests"
```

Per geval: `name`, `verwacht` (`geldig`, `ongeldig` = opslaan en bevestigen als `opgeslagen-ongeldig`, `onbekend` =
`opgeslagen-onbekend`, `geweigerd` = definitief), `reden` (bij `geweigerd`: `schema` of `niet-canoniek`),
`toelichting`, `hex`, `sha256` en `diag` (diagnostische notatie, `null` als de bytes de CBOR-regels breken). De
sleutels staan in `site/docs/protocol/records-v1.md`. De `q` verwijst met sleutel 25 naar de hash van het geval `d`.
Uitkomsten die afhangen van wat het knooppunt al heeft (`seq-conflict`, `keten-breuk`, `versie-gemengd`, tijdregels,
`beschrijving-onbekend`) staan in de tests van het knooppunt (`V1NodeTests.cs`). Een echt ack met de nieuwe
sleutels 3 en 4 staat in `../ack/ack-v1.json`.

## correctie.json

Gegenereerd door `node/tests/Obp.Core.Tests/RekenenVectorTests.cs` (gevallen in `RekenenVectoren.cs`). De
test controleert elke uitkomst eerst tegen getallen die in het commentaar met de hand zijn uitgerekend en
vergelijkt daarna het bestand met wat de code maakt. Opnieuw schrijven:

```bash
cd node && OBP_WRITE_VECTORS=1 dotnet test --filter "FullyQualifiedName~RekenenVector"
```

Eenheden: energie in Wh, SoC en reserve in procent, tijden in ms sinds 1970 (UTC, meterklok), klokafwijkingen in
ms. Getallen zijn decimaal exact (geen floats); een implementatie moet ze exact halen. Verdelingen naar rato worden
naar beneden afgerond op 0,001 Wh. Monsters staan als `[t_ms, waarde]`, of `[t_ms, laag, hoog]` bij een
geïntegreerde teller.

Bovenaan: `bibliotheek` (versie van de rekenregels) en `eta_tabel` (versie van de η-tabel).

| Sectie | Wat | Invoer → verwachte uitkomst |
|---|---|---|
| `klok` | afwijking en onzekerheid op `t_ms` uit metingen (§5; drift 100 ppm, segmenten) | `apparaat_min_knooppunt`, `meter_min_knooppunt`, `t_ms`, `segment` → `apparaat`, `meter`, `tegenover_meter` |
| `standen` | `S_lo`/`S_hi` per grens uit grensmonsters (§8.1): klokafwijking, vertraging, resolutie, wrap, dagreset | `kanaal`, per grens `b_ms`, `klok`, `monsters` → `verwacht` (`stand`, `reden`, `onderbroken`). Grenzen van één reeks worden in volgorde verwerkt (de toestand loopt door). |
| `nacht` | nacht volgens de omhullende over Nederland (§8.4), of KNMI | `period_start_ms`, `knmi_instraling_nul` → `nacht` |
| `pv_ac` | AC-bovengrens per veld uit aflezingen met vertraging (Envoy) | aflezingen, `b0_ms`, `b1_ms`, `vertraging_ms`, `klok`, `resolutie`, `nominaal_w`, `zon_op` → `wh`, `bron` |
| `termijn` | definitieve termijn na het einde van het kwartier (§7) | kanalen (`vertraging_s`, `verversing_s`) → `definitief_na_s` |
| `rendement` | V14 en het opzoeken in de η-tabel (§8.3) | zie de velden |
| `pot` | pot per accu over een reeks kwartieren (§8.2–8.5) | `installatie`, `start`, per kwartier `in` → `uit`; `totaal` |

### Pot-gevallen (ontwerp v1 §13)

| Naam | Wat het laat zien | Kern van de uitkomst |
|---|---|---|
| twee apparaten met klokafwijking | grensmonsters van apparaat X op b + 1 500 ms, verbreed met u = 400 ms; daarna u = 2 500 ms > `klok_max` | correctie 470, daarna `klok`-ongeldig en vervalstap 1 375 |
| vechtende accu's | accu A ontlaadt in accu B; overdracht = huisdeel | netlading 0, correctie 0 |
| netlading in Z, PV-export uit H | AC-accu Z laadt uit het net, hybride H levert terug | correctie 0 (gedeelde pot: 410) |
| AC-accu met standby en η | η 0,85 op de bijschrijving, η_d 0,92 op de cap | correctie 494 bij netlading 640 |
| installatie zonder PV | overdag, geen velden: pv = 0 | correctie 800 |
| dagteller met reset | reset om middernacht in het grensvenster; de reset-δ telt alleen in het kwartier waarvan de grenzen in verschillende resetsegmenten liggen | D 500 en 1 000; correctie 800 |
| stilstaande teller over 12 uur | telescopische afvoer | totaal afgevoerd 100 (niet 4 800) |
| Envoy-kwartier | AC-grens met L = 1 200 s, klok 1 000 ± 500 ms | pv 1 901, netlading 599 |
| verval na ongeldig kwartier | vervalregel DC × 1,1 en AC × 1,0, cap na ongeldig, M opnieuw | G 1 625 / 700, daarna 300 / 700 |
| slechtste-geval-afvoer bij twee accu's | huisdeel bij de accu die de correctie het meest verlaagt | correctie 100 (ontwerpvolgorde: 600) |
| één DC-accu gelijk aan v0 | gedegenereerde intervallen, η = 1 | gelijk aan de v0-regels zonder ε |

Een conflict tussen epochs en de status voorlopig/definitief horen bij de combinator (fase K2, zie
`installatie-kwartieren.json` en `InstallatieTests.cs`), niet bij de
rekenregels; de `termijn`-sectie geeft alleen de rekenregel voor het tijdstip.

De v0-regels (met ε) staan in `testvectors/correctie/scenarios.json`; de C#-port haalt die exact
(`RekenenV0Tests`).

## installatie.json

Gegenereerd door `node/tests/Obp.Core.Tests/InstallatieDocumentTests.cs`. Opnieuw schrijven:

```bash
cd node && OBP_WRITE_VECTORS=1 dotnet test --filter "FullyQualifiedName~InstallatieDocumentTests"
```

`beschrijving_json` en `registratie_json` zijn de JSON-invoer (zoals voor de CLI en de schrijf-API). Per geval in
`documenten`: `name`, `soort` (`beschrijving` of `registratie`), `verwacht` (`geldig` of `ongeldig`), `toelichting`,
`hex`, `sha256` en `diag`. De gevallen `beschrijving` en `registratie` zijn de canonieke CBOR van de JSON-invoer
(`geldig_vanaf` staat niet in de CBOR). `impliciet-v0` is de ingebouwde beschrijving voor één v0-apparaat; haar hash
ligt vast (ook in de test). De sleutels staan in `site/docs/protocol/installatie.md`.

## installatie-kwartieren.json

Gegenereerd door `node/tests/Obp.Node.Tests/InstallatieTests.cs` (`Vector_gecombineerde_kwartieren`). Opnieuw
schrijven:

```bash
cd node && OBP_WRITE_VECTORS=1 dotnet test --filter "FullyQualifiedName~Vector_gecombineerde_kwartieren"
```

Scenario: een P1-apparaat (`esp32:0123456789ab`, netafname en teruglevering) en een omvormer-apparaat
(`esp32:0000000000bb`, accu laden/ontladen/SoC en een DC-PV-veld) in de winternacht van 1 januari 2027. De klok van de
omvormer loopt 1 500 ± 100 ms voor op het knooppunt, de meter 0 ± 50 ms; de grensmonsters van de omvormer staan in
zijn eigen klok. Kwartier 2 van de omvormer komt niet binnen.

Velden: `beschrijving` en `registratie` (`geldig_vanaf`, `hex`), `eta_tabel`, `nu` (leesmoment, Unix-seconden),
`records` (in ontvangstvolgorde: `device_id`, `ontvangen` in Unix-seconden van het knooppunt, `hex`) en `kwartieren`
(de verwachte uitvoer van `GET /v1/installaties/{id}/kwartieren`, zie `site/docs/knooppunt/lees-api.md`).

Met de hand nagerekend (commentaar in de test): kwartier 0 laadt 1 199 Wh uit het net (G = 1 199), kwartier 1 nog
eens (G = 2 397); kwartier 2 is `ontbreekt`-ongeldig met verval G = 2 397 − 5 000 × 1,1 / 4 = 1 022; kwartier 3 mist
zijn begingrens en vervalt naar 0; kwartier 4 en 5 zijn stil. De uitkomst hangt af van de ontvangsttijden: een
kwartier gebruikt alleen records die vóór zijn definitieve termijn binnen waren.
