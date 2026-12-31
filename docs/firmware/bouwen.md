# Bouwen en flashen

De firmware bouw je met puur ESP-IDF, zonder PlatformIO of Arduino. Deze pagina beschrijft de toolchain, het bouwen en flashen, de partitietabel en de hosttests.

## Vereisten

- **ESP-IDF v6.1.1** (de versie in `dependencies.lock`; het manifest vraagt `idf >= 6.1`), geïnstalleerd volgens de officiële handleiding van Espressif.
- Een ESP32-S3 met 16 MB flash en 8 MB octal PSRAM, aangesloten op de ingebouwde USB-poort.
- De enige externe component is `espressif/cjson`; de component manager van ESP-IDF haalt die bij de eerste build op.

## Bouwen

Laad eerst de ESP-IDF-omgeving in de shell:

```sh
. $HOME/esp/esp-idf/export.sh      # pad naar je eigen ESP-IDF-installatie
```

Bouw daarna vanuit de map `firmware/`:

```sh
cd firmware
idf.py set-target esp32s3          # alleen de eerste keer
idf.py build
```

`sdkconfig.defaults` legt de belangrijkste keuzes vast:

| Instelling | Waarde | Waarom |
|---|---|---|
| `CONFIG_IDF_TARGET` | `esp32s3` | doelchip |
| `CONFIG_ESPTOOLPY_FLASHSIZE_16MB` | `y` | 16 MB flash |
| `CONFIG_PARTITION_TABLE_CUSTOM_FILENAME` | `partitions.csv` | eigen partitietabel (hieronder) |
| `CONFIG_SPIRAM`, `CONFIG_SPIRAM_MODE_OCT` | `y` | 8 MB octal PSRAM |
| `CONFIG_MBEDTLS_CERTIFICATE_BUNDLE` | `y` | de bundle-hook is het aanknopingspunt voor de SPKI-pin |
| `CONFIG_MBEDTLS_EXTERNAL_MEM_ALLOC` | `y` | TLS-buffers in PSRAM |
| `CONFIG_LWIP_DHCP_GET_NTP_SRV` | `y` | NTP-server van de router via DHCP |
| `CONFIG_ESP_CONSOLE_USB_SERIAL_JTAG` | `y` | console over de ingebouwde USB |

## Flashen en monitor

```sh
idf.py -p /dev/cu.usbmodem1101 flash monitor
```

Vervang de poort door die van je eigen systeem (Linux: meestal `/dev/ttyACM0`). Afsluiten van de monitor gaat met `Ctrl+]`. Bij het opstarten toont het log het apparaat-ID, de firmwareversie, de `stream_epoch`, de laatste seq en het watermark van de records.

Het script `firmware/console.sh` opent alleen de seriële console, zonder dat de ESP-IDF-omgeving geladen hoeft te zijn. Het gebruikt de Python-omgeving die ESP-IDF heeft geïnstalleerd; pas het pad in het script aan als jouw versie anders heet.

Na het eerste flashen stel je wifi, het knooppunt en de bronnen in via de [console](console.md). Een nieuw apparaat begint bij het eerste opstarten met een nieuwe `stream_epoch` en schrijft als eerste record zijn [apparaatbeschrijving](../protocol/records.md#apparaatbeschrijving-d).

## Partitietabel

`partitions.csv` deelt de 16 MB flash zo in:

| Naam | Type | Subtype | Offset | Grootte | Inhoud |
|---|---|---|---|---|---|
| `nvs` | data | nvs | `0x9000` | 24 KiB | instellingen en toestand (epoch, watermarks) |
| `otadata` | data | ota | `0xf000` | 8 KiB | welk OTA-slot actief is |
| `phy_init` | data | phy | `0x11000` | 4 KiB | radiokalibratie |
| `ota_0` | app | ota_0 | `0x20000` | 2 MiB | firmware, slot A |
| `ota_1` | app | ota_1 | `0x220000` | 2 MiB | firmware, slot B |
| `obp_rec` | data | `0x40` | `0x420000` | 3 MiB | log-ring met records |
| `obp_blk` | data | `0x41` | `0x720000` | ca. 8,9 MiB | log-ring met meetblokken |

De twee ringen gebruiken eigen subtypes, zodat geen enkel ESP-IDF-onderdeel ze aanraakt. Zie [het meetkastje](index.md#opslag-log-ringen-en-watermarks) voor de werking.

!!! warning "Flash wissen"
    `idf.py erase-flash` wist ook NVS en de ringen. Records die het knooppunt nog niet heeft bevestigd, zijn dan weg. Bij het volgende opstarten kiest de firmware een nieuwe `stream_epoch`; het knooppunt ziet dan een nieuwe epoch in plaats van een conflict.

!!! info "Gepland"
    De twee OTA-sloten zijn gereserveerd, maar updates over de lucht zijn nog niet gebouwd. Flashen gaat voorlopig via USB.

## Hosttests

De componenten in `firmware/components/` zijn doelneutraal. Ze worden op de host getest met het linux-doel van ESP-IDF (preview) en Unity (met fixtures). De tests staan in `firmware/test_host/`:

| Bestand | Test |
|---|---|
| `test_cbor.c` | deterministische CBOR, sortering van maps, de lezer |
| `test_ring.c` | de log-ring: toevoegen, heropenen, afgebroken schrijfacties, wissen en victims |
| `test_tlspin.c` | SPKI-hash en base64-pins |
| `test_envoy.c` | opgenomen en synthetische Envoy-antwoorden, reset, JWT |
| `test_record.c` | ketentoestand, gat-records en het Envoy-meetblok tegen de [testvectoren](../protocol/testvectoren.md) |
| `test_ack.c` | batches en het toepassen van acks op het watermark |
| `test_p1.c` | DSMR-telegrammen: CRC16, framing, OBIS-codes, tijd naar UTC |
| `test_modbus.c` | Modbus-TCP-frames en de Growatt-registerkaart |
| `test_v1.c` | `d`-, `q`- en gat-records byte voor byte tegen `testvectors/v1/records.json`, acks, accumulators, klokmeting, kwartierklok en opslag |
| `test_review.c` | randgevallen: klokonzekerheid, vastpinnen van de `d`, Modbus uit de pas, de keuze van de epoch bij het opstarten, verkleinen van een te groot `q`-record |
| `test_e2e.c` | een realistische simulatie door de echte bronnen (P1 elke seconde, Growatt elke 10 s, Envoy elke minuut), accumulators, kwartierklok, klokmeting en opslag; de ring wordt vergeleken met `testvectors/fw/`, en het knooppunt haalt dezelfde records door zijn opslag |

Draaien:

```sh
. $HOME/esp/esp-idf/export.sh
firmware/test_host/run_tests.sh
```

Het script zet de eerste keer het doel op `linux` (`idf.py --preview set-target linux`), bouwt en draait `build/obp_test_host.elf`. De tests lezen de testvectoren uit `testvectors/` in de root van de repo. Op de host gebruikt deflate zlib in plaats van de ROM.

!!! tip "macOS: linkerfout met de SDK"
    Met een nieuwe Xcode/Command Line Tools kan de linker de standaard-SDK soms niet lezen (bijvoorbeeld een melding over een onbekende architectuur). `run_tests.sh` zet daarom op macOS `SDKROOT` naar een oudere SDK onder `/Library/Developer/CommandLineTools/SDKs/` als die er is. Werkt dat bij jou niet, zet dan zelf `SDKROOT` naar een SDK die wel werkt voordat je het script start.

## Zie ook

- [Het meetkastje](index.md)
- [Console en instellingen](console.md)
- [Testvectoren](../protocol/testvectoren.md)
