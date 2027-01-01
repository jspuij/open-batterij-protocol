# Wat tijdstempels bewijzen

Het knooppunt kan elk kwartier bij onafhankelijke tijdstempeldiensten laten vastleggen dat de metingen op dat moment al bestonden. Een leverancier of de Belastingdienst kan dat later zelf controleren, zonder het knooppunt of de klant te vertrouwen. Deze pagina legt in gewone taal uit wat zo'n tijdstempel wel en niet bewijst.

!!! info "Status"
    Gebouwd in het knooppunt. Tijdstempels staan standaard **uit**: een nieuwe installatie vraagt of je ze aan wilt zetten, een bijgewerkt knooppunt wacht tot de beheerder kiest. Zie [Tijdstempels beheren](../knooppunt/tijdstempels.md).

## Waarom tijdstempels

De correctie rust op records die het meetkastje maakt en het knooppunt bewaart. Beide staan bij de klant thuis. Zonder iets extra's kan niemand van buitenaf zien of de records van vorige maand nog dezelfde zijn als toen. Iemand die P4 van de netbeheerder of de prijzen al kent, zou zijn geschiedenis achteraf kunnen aanpassen.

Daarom moeten records **tijdig verbonden** zijn: kort na elk kwartier moet ergens buiten het huis vastliggen welke records er waren. Daarna valt elke latere wijziging op. Er zijn twee manieren om dat te bereiken:

1. het knooppunt levert de records (of hun hashes) op tijd af bij een leverancier (doorsturen, nog gepland);
2. het knooppunt laat een hash van de records ondertekenen door een **tijdstempeldienst** (gebouwd).

Met tijdstempels bestaat de tijdige verbintenis dus al vóórdat er een leverancier is aangesloten. Een leverancier die later aansluit, controleert de stempels zelf en kan de geschiedenis sinds het aanzetten meetellen.

## Hoe het werkt, kort

```mermaid
flowchart LR
    R[Records van<br/>dit kwartier] --> B[Merkle-boom<br/>op het knooppunt]
    B -->|alleen de wortel:<br/>32 bytes| T1[FreeTSA]
    B --> T2[DigiCert]
    B --> T3[GlobalSign]
    T1 -->|ondertekend token:<br/>deze hash bestond<br/>op tijdstip T| K[(Knooppunt<br/>bewaart tokens)]
    T2 --> K
    T3 --> K
```

1. Elk kwartier, ruim twee minuten na de kwartiergrens, vat het knooppunt alle nieuwe records en installatieversies samen in één hash, de *wortel* van een Merkle-boom.
2. Die wortel gaat naar een paar tijdstempeldiensten (TSA's, volgens de standaard RFC 3161). Elke dienst tekent een verklaring: "deze hash bestond op of vóór tijdstip T".
3. Het knooppunt controleert die verklaring (het *token*) en bewaart haar.
4. Later kan het knooppunt per record een **bewijs** maken: de weg van het record naar de wortel, plus de tokens. Wie dat bewijs krijgt, kan het met openbare certificaten controleren. Zie [Bewijs en controle](bewijs.md).

Naar de diensten gaat alleen die ene hash. Geen meetwaarden, geen apparaatnummers, geen adres of EAN-code. Uit de hash is niets terug te rekenen.

## Wat een tijdstempel bewijst

| Bewijst wel | Bewijst niet |
|---|---|
| Het record bestond, byte voor byte, **uiterlijk** op het tijdstip in het token (plus de onnauwkeurigheid die de dienst opgeeft). Dat geldt ook voor alle eerdere records in dezelfde keten, want elk record bevat de hash van zijn voorganger. | **Dat het record echt gemeten is.** Een knooppunt of meetkastje kan records verzinnen en ze keurig op tijd laten stempelen. Records blijven verklaringen van de klant; alleen P4 bij de leverancier is een onafhankelijke meting. |
| Na dat tijdstip kan niemand het record nog veranderen zonder dat het opvalt. Geschiedenis achteraf aanpassen aan P4, aan prijzen of aan de uitkomst van de correctie is daarmee uitgesloten. | **Dat het record niet eerder gemaakt is.** Een stempel geeft alleen een bovengrens. Een record kan lang vóór het tijdstip bestaan hebben, bijvoorbeeld als iemand kwartieren vooraf verzon. |
| Een versie van de installatiebeschrijving of registratie bestond uiterlijk op dat tijdstip, en werkt dus niet met terugwerkende kracht. | **Dat er geen andere geschiedenis bestaat.** Wie een back-up terugzet en verder stempelt, of een tweede database parallel laat stempelen, heeft twee geldig gestempelde geschiedenissen en kan later kiezen welke hij laat zien. Een controleur ziet dat alleen als hij beide krijgt. |
| De stempels vormen zelf een keten: wie een stempel of een token tussen twee getoonde stempels weglaat, valt door de mand. | **Dat het knooppunt online was of de klok goed had.** De ontvangsttijden op het knooppunt blijven verklaringen van de klant. Wel geeft elk token een onafhankelijke klokcontrole. |
| Met tokens van meer diensten kan geen enkele dienst in zijn eentje een tijdstip verzinnen, als de controleur ze allemaal eist. | **Dat een dienst eerlijk is.** Wie een dienst vertrouwt, vertrouwt diens tijdstip. |

Kort gezegd: tijdstempels vervangen de leverancier als **getuige van het tijdstip**. Ze vervangen hem niet als controleur van de inhoud, en niet als de partij die vastlegt welke geschiedenis telt. De waarschuwing elders op deze site, dat records een verklaring zijn en geen bewijs, blijft gelden voor alles behalve het tijdstip.

!!! note "Echte uniciteit"
    Alleen een ontvangstbevestiging van de leverancier kan vastleggen dat er precies één geschiedenis is: wat hij op tijd ontving, telt. De [referentieverifier](bewijs.md#referentieverifier) vangt wel slordige vervalsing: over alle bewijzen die hij krijgt, eist hij één hash per record en een aaneengesloten stempelketen.

## Voor huishoudens

- **Wat kost het?** Geen geld: de standaarddiensten vragen geen account of betaling. Het knooppunt doet hoogstens één verzoek per dienst per kwartier, bij een storing een paar herpogingen. De database groeit met ongeveer 190 MB per jaar.
- **Wat gaat er naar buiten?** Per kwartier een hash van 32 bytes naar drie diensten. De diensten zien het IP-adres van je aansluiting en dat er elk kwartier een verzoek komt, maar niet van wie, wat of dat het om OBP gaat.
- **Wat merk ik ervan?** In het dagelijks gebruik niets. Het knooppunt rekent de correctie wel strenger: een kwartier waarvan de records niet op tijd gestempeld zijn, telt niet mee (reden `onverbonden`). Zie [Tijdige verbintenis](verbintenis.md).
- **Waarom aanzetten?** Zonder tijdige verbintenis kan een leverancier je geschiedenis niet gebruiken. Wie later een leverancier vindt die OBP accepteert, heeft met stempels vanaf nu al een controleerbare geschiedenis. Zonder stempels begint die pas bij de aansluiting.
- **Kan ik het weer uitzetten?** Ja, maar kwartieren na de eerste geslaagde stempel blijven de strengere regel volgen en worden dan `onverbonden`. Uitzetten kan nooit meer correctie opleveren dan aan laten staan.

## Voor leveranciers en controleurs

- Je hoeft het knooppunt niet te vertrouwen. Een bewijs bevat de recordbytes, de Merkle-paden, de tokens en de certificaten en CRL's. Je controleert het met de referentieverifier in `Obp.Core` of met standaardgereedschap (OpenSSL 3 en een kort script). Zie [Bewijs en controle](bewijs.md).
- **Je kiest zelf welke diensten je vertrouwt.** Een record is pas tijdig als **elke** dienst die jij vertrouwt het op tijd gestempeld heeft. Vertrouw je één dienst niet, laat hem dan weg; het knooppunt vraagt elk kwartier ook een extra dienst, zodat je een tweede keuze hebt.
- De termijn is een protocolconstante: een record telt voor kwartier *q* als het uiterlijk 105 minuten na het einde van *q* gestempeld is. Zie [Tijdige verbintenis](verbintenis.md#de-regel-bij-de-leverancier).
- De gebruikte diensten zijn niet gekwalificeerd in de zin van eIDAS. Volgens artikel 41 lid 1 van de eIDAS-verordening mag zo'n tijdstempel als bewijs niet worden geweigerd alleen omdat het niet gekwalificeerd is; de bewijswaarde wordt vrij gewogen. Alleen een gekwalificeerd tijdstempel heeft het wettelijk vermoeden van juistheid (lid 2). De referentieverifier stelt "gekwalificeerd" vast uit het token en een momentopname van de EU Trusted List, nooit uit een vlag in het bewijs.

!!! info "Gepland"
    Doorsturen van stempels en bewijzen naar een leverancier, een optionele dagelijkse stempel bij een gekwalificeerde dienst, OCSP naast CRL's, en herstempelen met een nieuw hashalgoritme als SHA-256 ooit zwak wordt.
