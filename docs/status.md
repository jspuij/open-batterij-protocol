# Status en roadmap

Deze pagina laat zien wat er nu gebouwd is en wat nog komt. Alleen wat in de code zit telt als gebouwd.

## Gebouwd

| Onderdeel | Inhoud |
|---|---|
| Knooppunt, deel 1 | Ontvangen en controleren van records en ketens, alleen toevoegende opslag in SQLite, acks per bereik, blokopslag, tokens met rollen (apparaat, lezer, beheer), TLS met SPKI-pin, lees-API voor Home Assistant |
| Firmware, deel 1 | Wifi, NTP, ringbuffer met watermark, deterministische CBOR, raw deflate, upload met acks en opnieuw proberen, gat-records, de Enphase Envoy als eerste bron |
| Home Assistant | Integratie met kwartierwaarden, uurstatistieken, ketenbewaking, een kwartierkaart, en een **voorlopige** correctie met P1- en batterijdata uit Home Assistant zelf |
| Testvectoren | CBOR-records, acks, pins, Envoy-antwoorden, delta's voor HA, correctiescenario's |

## Gepland

In de volgorde van het ontwerp:

1. **Firmware, deel 2**: de hybride omvormer via een Modbus-TCP-proxy (eerst de vraagfrequentie meten, dan de integratie), daarna P1 via een actieve splitter. Tot die tijd komt de voorlopige correctie in Home Assistant uit de P1- en omvormersensoren van Home Assistant.
2. **Knooppunt, deel 2**: doorsturen naar een leverancier, enveloppen, tijdige verbintenis.
3. **Controlebibliotheek** (C#): de rekenregels en de validatie, met P4-kwartierdata van de netbeheerder en KNMI-weerdata als betrouwbare bronnen. De Python-implementatie in Home Assistant en de testvectoren dienen als referentie.
4. **Anomalierapport** en de **specificatie OBP v0.1**.

!!! note "Wat de voorlopige correctie wel en niet is"
    De correctie in Home Assistant gebruikt dezelfde rekenregels als het ontwerp. De invoer komt alleen uit Home Assistant, en die kan een leverancier niet controleren. Ze laat de orde van grootte zien en test de rekenregels op echte data. Bewijs voor een leverancier is het nog niet.
