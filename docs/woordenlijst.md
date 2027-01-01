# Woordenlijst

Begrippen die op deze site steeds terugkomen.

AC / DC
:   Wisselstroom- en gelijkstroomzijde. Een hybride omvormer meet batterijladen en -ontladen aan de DC-kant; de Envoy meet zonnestroom aan de AC-kant.

Ack
:   Bevestiging van het knooppunt dat records zijn ontvangen en opgeslagen, per bereik van seq-nummers. Pas daarna mag het meetkastje ze uit zijn buffer vrijgeven.

Blok, meetblok
:   De ruwe metingen van één bron over één kwartier, op het eigen interval van die bron, deterministisch gecodeerd en gecomprimeerd. Een record verwijst naar zijn blokken via een hash.

Correctie
:   De hoeveelheid teruggeleverde stroom (kWh) die aantoonbaar eerder uit het net in de batterij is gegaan en daarom te veel belast wordt.

Envoy
:   De gateway van Enphase-micro-omvormers. OBP leest hem via de lokale API.

Epoch (`stream_epoch`)
:   Volgnummer van een reeks records. Een nieuwe epoch begint als het meetkastje zijn opgeslagen toestand kwijt is, bijvoorbeeld na een nieuwe flash.

G, pot met netstroom
:   De hoeveelheid netstroom die volgens de rekenregels aantoonbaar nog in de batterij zit.

Gat-record
:   Een record dat expliciet vastlegt dat er een periode of een reeks seq-nummers ontbreekt, zodat de keten aansluit en het gat verklaard is.

Kanaal
:   Eén meetgrootheid van een apparaat, zoals de netafname of de PV-opbrengst. De apparaatbeschrijving legt per kanaal de betekenis vast (grootheid, richting, meetpunt); een record geeft per kwartier de grensmonsters en een status. Zie [Kanalen](protocol/kanalen.md).

Knooppunt
:   De eigen dienst in het netwerk van het huishouden die records ontvangt, controleert en alleen toevoegend bewaart.

Lezer
:   Een tokenrol die alleen mag lezen, bijvoorbeeld Home Assistant.

Merkle-boom
:   Een boom van hashes waarvan alleen de wortel getekend hoeft te worden. Met een kort pad van hashes is aan te tonen dat een blad in de boom zat. OBP volgt RFC 9162. Zie [Bewijs en controle](tijdstempels/bewijs.md).

Meetkastje
:   Het ESP32-S3-apparaat dat de bronnen uitleest en records maakt.

P1
:   De klantpoort van de slimme meter. Levert ongeveer elke seconde een telegram met tellerstanden.

P4
:   De kwartierwaarden die de netbeheerder van de slimme meter ophaalt. Voor de rekenregels de betrouwbare bron voor afname en teruglevering.

Proefreeks
:   In de Home Assistant-integratie: de berekening over de periode vóór 1 januari 2027. Toen gold de saldering nog.

Saldering
:   De regeling waarbij teruglevering wordt verrekend met afname. Vervalt per 1 januari 2027.

seq
:   Oplopend volgnummer van een record binnen een epoch.

SoC
:   *State of charge*, de laadtoestand van de batterij als percentage van de capaciteit waarop het batterijbeheersysteem rekent.

SPKI-pin
:   Een SHA-256-hash van de publieke sleutel uit een TLS-certificaat. Daarmee vertrouwen meetkastje en Home Assistant precies één knooppunt, ook met een zelfondertekend certificaat.

Stempel
:   Eén Merkle-boom over de nieuwe records en installatieversies van een kwartier, met een volgnummer, waarvan de wortel bij tijdstempeldiensten is getekend. Zie [Tijdstempels](tijdstempels/index.md).

Store-id (`store_id`)
:   Willekeurige identiteit van de database van een knooppunt. Staat in de antwoorden van de lees-API en in het kopblad van elke stempel; een nieuwe `store_id` betekent een andere of teruggezette database.

Tijdige verbintenis
:   Een record of versie ligt kort na het kwartier aantoonbaar buiten het huis vast: door tijdstempels van elke vertrouwde dienst binnen `q_einde` + 105 minuten, of (gepland) door aflevering bij de leverancier. Een record dat niet tijdig verbonden is, telt niet (`onverbonden`). Zie [Tijdige verbintenis](tijdstempels/verbintenis.md).

Tijdstempeldienst (TSA)
:   Een dienst die volgens RFC 3161 ondertekent dat een hash op of vóór een tijdstip bestond. Het ondertekende antwoord heet een *token*. Het knooppunt gebruikt standaard FreeTSA, DigiCert en GlobalSign.

TOFU
:   *Trust on first use*: de pin wordt bij het eerste contact vastgelegd en daarna gecontroleerd.

Watermark
:   Het hoogste seq-nummer tot waar alles door het knooppunt bevestigd is.
