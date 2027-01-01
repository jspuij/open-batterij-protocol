# Status en roadmap

Deze pagina laat zien wat er nu gebouwd is en wat nog komt. Alleen wat in de code zit telt als gebouwd.

## Gebouwd

| Onderdeel | Inhoud |
|---|---|
| Knooppunt, deel 1 | Ontvangen en controleren van records en ketens, apparaatbeschrijvingen, alleen toevoegende opslag in SQLite, acks per bereik, blokopslag, tokens met rollen (apparaat, lezer, beheer, installaties), TLS met SPKI-pin, lees-API voor Home Assistant |
| Installaties en rekenen | [Installatiebeschrijvingen](protocol/installatie.md), het combineren van apparaten tot gecombineerde kwartieren, de [correctie met de pot-methode](rekenregels/index.md), de PV-bovengrens, de maandmethode en de validatieregels, in de C#-bibliotheek `Obp.Core` |
| Tijdstempels | Elk kwartier een Merkle-boom (RFC 9162) over de nieuwe records en installatieversies, getekend door FreeTSA en DigiCert (primair) en GlobalSign (extra) volgens RFC 3161; de verbintenisregel in de combinator; bewijs per record en per versie; de referentieverifier met intrekkingscontrole via CRL's; beheeropdrachten en lees-API. Standaard uit. Zie [Tijdstempels](tijdstempels/index.md) |
| Firmware | Wifi, NTP, ringbuffer met watermark, deterministische CBOR, raw deflate, upload met acks en opnieuw proberen, gat-records, apparaatbeschrijving, klokmeting, en als bronnen de Enphase Envoy, de P1-poort en een Growatt-omvormer via Modbus TCP |
| Home Assistant | Integratie met kwartierwaarden, uurstatistieken, ketenbewaking, een kwartierkaart, en een **voorlopige** correctie met P1- en batterijdata uit Home Assistant zelf |
| Testvectoren | CBOR-records, acks, installaties, correctiescenario's, pins en Envoy-antwoorden (zie [Testvectoren](protocol/testvectoren.md)) |

## Gepland

In de volgorde van het ontwerp:

1. **Knooppunt, deel 2**: doorsturen naar een leverancier, enveloppen, en aflevering bij de leverancier als tweede vorm van tijdige verbintenis, met de stempels erbij.
2. **Tijdstempels, vervolg**: OCSP naast CRL's, een optionele dagelijkse stempel bij een gekwalificeerde dienst, en herstempelen met een nieuw hashalgoritme.
3. **Betrouwbare bronnen**: P4-kwartierdata van de netbeheerder en KNMI-weerdata in de controle, en de rendementscontrole (V14) toegepast door het knooppunt.
4. **Meetblokken voor P1 en omvormer**; nu levert alleen de Envoy een meetblok.
5. **Anomalierapport** en de **specificatie van OBP**.

!!! note "Wat de voorlopige correctie wel en niet is"
    De correctie in Home Assistant gebruikt dezelfde rekenregels als het ontwerp. De invoer komt alleen uit Home Assistant, en die kan een leverancier niet controleren. Ze laat de orde van grootte zien en test de rekenregels op echte data. Bewijs voor een leverancier is het nog niet.
