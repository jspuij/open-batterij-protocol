# Tijdige verbintenis

Een record telt alleen voor de correctie als het kort na het kwartier aantoonbaar vastlag. Deze pagina beschrijft wanneer een record of een installatieversie "verbonden" is, welke termijnen gelden, wat de rol van de primaire diensten is en wat er gebeurt bij een storing of vóór de eerste geslaagde stempel.

## Begrippen

Stempel
:   Eén Merkle-boom over de nieuwe records en versies van een kwartier, met een volgnummer. Het knooppunt bouwt er hoogstens één per kwartier. Zie [Bewijs en controle](bewijs.md#de-boom).

Token
:   De ondertekende verklaring van een tijdstempeldienst (RFC 3161) dat de wortel van een stempel bestond op `genTime`, met een onnauwkeurigheid `accuracy`. Het knooppunt bewaart alleen tokens die alle controles doorstaan (status `geldig`), plus tokens waarvan alleen de klok afwijkt (status `afwijkend`; die tellen niet).

Dekking
:   Stempel *S* dekt record *r* (`device_id`, epoch, `seq`) als *S* een ketenblad heeft voor hetzelfde apparaat en dezelfde epoch met een top *s* ≥ `seq`, en de records `seq` … *s* een sluitende hashketen vormen die eindigt in de hash in dat blad. Een top dekt dus alle records eronder, ook records die later binnenkomen maar in de keten al vastlagen.

Verbintenistijd
:   Voor één dienst *D*: de vroegste `genTime + accuracy` van een geldig token van *D* op een stempel die het record dekt. Ontbreekt `accuracy` in het token, dan rekent iedereen met 60 s. Dat is de strenge kant: het token bewijst alleen dat de wortel vóór `genTime + accuracy` bestond.

## Protocolconstanten

Deze waarden zijn vast en niet instelbaar. Een leverancier rekent met dezelfde.

| Constante | Waarde | Gebruik |
|---|---|---|
| `VERBINTENIS_TERMIJN` | 3 600 s | Termijn na het einde van het kwartier. |
| `VERTRAGING_MAX` | 2 700 s (45 min) | Extra ruimte voor bronnen met vertraging, zoals de Envoy. |
| `ACCURACY_ONBEKEND` | 60 s | `accuracy` van een token zonder accuracy-veld. |
| `HERPOGING_MAX` | 960 s | Langste tijd tussen het bouwen van een stempel en zijn laatste token (15 min plus 60 s spreiding); gebruikt door de [verifier](bewijs.md#referentieverifier). |

## De regel bij de leverancier

Een controleur kiest een niet-lege verzameling *V* van diensten die hij vertrouwt, en publiceert die. Record *r* telt voor kwartier *q* (welk kwartier het record zelf ook beschrijft) als **elke** dienst in *V* het op tijd gestempeld heeft:

\[
\mathrm{vt}_V(r) = \max_{D \in V}\ \mathrm{vt}_D(r) \;\le\; q_{einde} + \texttt{VERBINTENIS\_TERMIJN} + \texttt{VERTRAGING\_MAX} = q_{einde} + 105\ \text{min}
\]

met \(\mathrm{vt}_D(r) = \min\{\,\mathrm{genTime}(T) + \mathrm{accuracy}(T)\,\}\) over geldige tokens *T* van *D* op stempels die *r* dekken (oneindig als er geen is).

- **Waarom het maximum.** Eén dienst kan dan in zijn eentje geen vroege tijd opleggen. Wie één dienst niet vertrouwt, laat hem uit *V*.
- **Waarom 45 minuten extra.** De Envoy-waarden voor kwartier *q* staan in records van *q* + 1 tot *q* + 3. Het laatste daarvan bestaat pas 45 minuten na het einde van *q*. Met `VERTRAGING_MAX` heeft ook dat record een vol uur.
- **Waarom een vaste constante.** De vertraging die een meetkastje zelf opgeeft, mag tot 48 uur gaan. Een termijn die daarop meegroeit, zou toestaan dat data voor *q* pas twee dagen later wordt gemaakt en gestempeld, als P4 al bekend is. Bronnen met meer vertraging dan `VERTRAGING_MAX` zijn bij de leverancier daarom niet kritiek.
- Een apparaatbeschrijving (`d`) of gat-record heeft geen eigen regel nodig: een `q`-record bevat de hash van zijn `d`, en die staat eerder in dezelfde keten.

Records die later bij het knooppunt binnenkomen dan hun stempelmoment, helpen niet: het knooppunt kan alleen stempelen wat het heeft. Een meetkastje dat een uur offline was, levert records die voor die kwartieren te laat verbonden zijn.

## De regel op het knooppunt

Het knooppunt rekent de correctie zoals een leverancier dat zou doen, met twee verschillen: *V* komt uit de stempels zelf, en alleen wat vóór de [definitieve termijn](../rekenregels/index.md#voorlopig-en-definitief) van het kwartier binnen was, telt.

### Primaire diensten bepalen *V*

Elke dienst heeft een rol (zie [Diensten](../knooppunt/tijdstempels.md#diensten)):

| Rol | Gevraagd | Telt lokaal |
|---|---|---|
| `primair` | elk kwartier | ja: *V* is de lijst van primaire diensten |
| `extra` | elk kwartier | nee; bewaard als tweede keuze voor een controleur |
| `reserve` | alleen als een primaire dienst 5 minuten na het stempelmoment nog geen geldig token gaf | nee; telt nooit als vervanging van een primaire dienst |

De primaire diensten staan in het **kopblad** van elke stempel. Voor kwartier *q* is de lokale *V* de lijst uit het kopblad van de laatste stempel met kwartier ≤ `q_einde` (anders die van de eerste stempel). Wie de primaire diensten in de configuratie wijzigt, verandert *V* pas vanaf de volgende stempel, en dat is achteraf na te rekenen. Standaard zijn FreeTSA en DigiCert primair.

### Verbonden voor kwartier *q*

Record *r* is lokaal tijdig verbonden voor *q* als voor elke primaire dienst *D* een geldig token bestaat

- op een stempel die *r* dekt, waarbij alleen records meetellen die vóór de cutoff van *q* binnen waren (*r* zelf en de records erboven tot de top);
- dat **ontvangen** is vóór de cutoff van *q* (de definitieve termijn);
- met `genTime + accuracy` ≤ `q_einde` + 105 min.

Een record dat binnen is maar (nog) niet tijdig verbonden, telt als ontbrekend. Zolang de termijn loopt, is het kwartier `voorlopig`; daarna is het ongeldig met de reden **`onverbonden`**, die in de voorrang direct na `ontbreekt` komt (zie [Validatie](../rekenregels/validatie.md#geldigheid-per-kwartier)). Voor de potten geldt dan de [vervalregel](../rekenregels/index.md#ongeldig-kwartier-de-vervalregel).

!!! note "Lokaal strenger dan bij de leverancier"
    De definitieve termijn blijft 25 minuten na het kwartier (70 minuten met een Envoy), korter dan de grens van 105 minuten. Een token dat na de definitieve termijn maar binnen 105 minuten komt, telt bij een leverancier wel en lokaal niet. Dat gebeurt alleen als een primaire dienst ruwweg 20 minuten of langer uitvalt. Bij twijfel minder correctie.

Elk gecombineerd kwartier onder de regel heeft in de [lees-API](../knooppunt/lees-api.md#velden-van-een-gecombineerd-kwartier) `verbintenisregel: true` en per rol `herkomst.verbonden`: per primaire dienst de stempel en de verbintenistijd van het gebruikte record. Zulke kwartieren noemen een nieuwere combinatorversie. Kwartieren waarvoor de regel niet geldt, blijven byte voor byte gelijk.

## Installatiebeschrijvingen en registraties

Ook een versie van de [installatiebeschrijving of registratie](../protocol/installatie.md) moet verbonden zijn voordat ze ingaat.

- **Verbonden vóór kwartier *q*:** voor elke primaire dienst is er een geldig token op een stempel die de versie dekt, met `genTime + accuracy` ≤ begin van *q* en ontvangen vóór het begin van *q*. Het blad van een versie bevat ook `geldig_vanaf`, dus het moment van ingaan ligt mee vast.
- **Welke versie geldt:** van de versies die verbonden zijn vóór *q*, die met de hoogste `geldig_vanaf` ≤ begin van *q*; bij gelijke `geldig_vanaf` de hoogste versie. Een oudere versie die later verbonden raakt, haalt een nieuwere die al gold dus nooit in. Een nieuwere die nog niet verbonden is, gaat nog niet in.
- **Aanvaarding:** met stempels aan (of als er ooit een stempel gebouwd is) aanvaardt het knooppunt een nieuwe versie alleen met `geldig_vanaf` ≥ de eerstvolgende kwartiergrens + 30 minuten. Dan zit er altijd een volledig stempelmoment met herpogingsruimte tussen. Voorbeeld: aangemaakt om 10:05, stempel rond 10:17, vroegste `geldig_vanaf` 10:45.
- **Mislukt de verbintenis** tot na `geldig_vanaf`, dan gaat de versie in op het eerste kwartier na de verbintenis; tot dan geldt de vorige versie. Een versie die nooit verbonden raakt, gaat nooit in. De lees-API toont per versie `verbintenis` en `geldig_vanaf_eff` (zie [`GET /v1/installaties/{id}`](../knooppunt/lees-api.md#get-v1installatiesid)).
- **Nieuwe installatie:** een installatie begint pas bij het eerste kwartier met een verbonden beschrijving. Daarvoor bestaan er geen kwartieren, net als vóór de eerste `geldig_vanaf`.

## Vóór de eerste geslaagde stempel

De regel geldt niet met terugwerkende kracht.

- **Wanneer de regel begint.** Neem de eerste stempel waarvan een geldig token is ontvangen, en daarvan de vroegste `genTime`. De verbintenisregel geldt voor elk kwartier dat op of na die tijd begint (en waarvan de cutoff na de ontvangst van dat token ligt). Kwartieren daarvoor rekenen zoals zonder stempels.
- **De eerste stempel dekt alles wat er al was:** alle bestaande eilandtoppen en alle bestaande versies. Oude records zijn daarmee aantoonbaar *ooit* verbonden, niet *tijdig*; dat kan niet meer.
- **Overgangsregel voor versies.** De versies die in die eerste stempel zaten, gelden voor elk kwartier onder de regel als verbonden, ook als hun tokens pas na het begin van het eerste kwartier binnenkwamen. Hun `geldig_vanaf` verandert niet. Het eerste kwartier onder de regel gebruikt dus dezelfde versie als het laatste kwartier ervoor; er ontstaat geen kwartier zonder geldende versie.
- **Definitief is definitief.** Kwartieren die al definitief waren, veranderen niet.
- **Eenmaal aan, nooit meer uit.** Uitzetten stopt alleen nieuwe stempels. De combinator blijft de regel toepassen, dus kwartieren daarna worden `onverbonden`. Uitzetten kan zo nooit meer correctie opleveren dan aan laten staan.
- **Met stempels uit** (nog nooit aangezet) blijft alles zoals het was: een versie geldt vanaf aanmaken + 1 kwartier, en er is geen verbintenisregel.

## Wanneer er gestempeld wordt

```mermaid
gantt
    dateFormat HH:mm
    axisFormat %H:%M
    section Kwartier q
    kwartier q                         :q, 10:00, 15m
    section Stempels
    stempel na q (2 min + spreiding)    :s1, 10:17, 15m
    stempel na q+1                      :s2, 10:32, 15m
    stempel na q+2                      :s3, 10:47, 15m
    section Termijnen
    definitief lokaal (25 min)          :milestone, 10:40, 0m
    grens leverancier (105 min)         :milestone, 12:00, 0m
```

- **Moment:** per kwartier `q_einde` + 120 s + een vaste spreiding van 0–60 s per knooppunt (afgeleid van de `store_id`), zodat niet alle knooppunten tegelijk aankloppen. Met 120 s wachten zit ook het record van een meetkastje waarvan de klok tot 2 minuten achterloopt nog in de eerste stempel.
- **Alleen wat nieuw is.** Een stempel bevat de toppen van alle eilanden (aaneengesloten reeksen `seq`'s) en alle versies die nog niet door **elke** primaire dienst gedekt zijn. Een kwartier zonder nieuw blad wordt overgeslagen; er wordt dan geen volgnummer gebruikt.
- **Strikt opeenvolgend.** Een stempel loopt tot elke primaire en extra dienst een geldig token gaf, of tot het volgende stempelmoment. Pas dan bouwt het knooppunt de volgende. Er is geen vertakking en geen tweede soort stempel.
- **Herpogingen** per dienst met dezelfde wortel en een nieuwe nonce: na 0; 0,5; 1,5; 3,5; 7,5 en 11,5 minuten, met een minimale tussentijd per dienst en met respect voor `Retry-After`.
- Een record van kwartier *q* heeft zo kansen op ongeveer `q_einde` + 2, 17, 32, 47, … minuten, met daartussen herpogingen.

## Bij uitval

| Situatie | Gevolg |
|---|---|
| Eén primaire dienst geeft binnen een stempel geen token | Na 5 minuten gaat de reserve mee. De bladen die die dienst nog niet dekt, gaan vanzelf mee in de volgende stempel. Haalt de dienst het vóór de definitieve termijn, dan is er lokaal niets aan de hand. |
| Een primaire dienst valt langer uit dan de definitieve termijn | Lokaal zijn die kwartieren `onverbonden`, ook al heeft de andere dienst ze gestempeld: de regel eist elke primaire dienst. Het reservetoken telt niet als vervanging. Een leverancier die alleen de andere dienst vertrouwt, kan de kwartieren wel gebruiken. |
| Het knooppunt heeft geen internet | Geen tokens, dus `onverbonden` zodra de termijn voorbij is. Na herstel dekt de eerste stempel alles wat er in de tussentijd binnenkwam: aantoonbaar verbonden, maar te laat voor die kwartieren. |
| Een stempel haalt zijn volgende stempelmoment niet | Hij wordt opgegeven, nooit opnieuw gebouwd. Zijn ongedekte bladen gaan mee in de volgende stempel. |
| Herstart tijdens een lopende stempel | Het knooppunt gaat door met dezelfde wortel voor de diensten die nog geen geldig token gaven, tot het volgende stempelmoment. |
| De klok van het knooppunt wijkt af | Ligt `genTime` meer dan de klokmarge (standaard 300 s) buiten het venster [verzenden, ontvangen], dan krijgt het token de status `afwijkend`: bewaard, maar het telt niet. Die dienst wordt voor die stempel niet opnieuw gevraagd en er komt geen nieuwe stempel tot een klokcontrole (een stempel over een willekeurige hash, niet bewaard) weer klopt. De status meldt het. |
| Een record komt te laat binnen | Geen stempel helpt: het knooppunt kan alleen stempelen wat het heeft. |

!!! warning "Geen tijdige verbintenis met terugwerkende kracht"
    Een kwartier dat niet tijdig verbonden was, is voorgoed niet tijdig verbonden. Een latere stempel bewijst dat de records bestonden, niet dat ze op tijd vastlagen.
