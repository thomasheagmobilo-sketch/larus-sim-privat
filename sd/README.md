# SD-Karte fuer den Larus-Simulator (Renode 1.17.1, Pi)

Stand 17.12.2026. Getestet mit der Firmware `larus_sensor_stm32_larus-fixes.elf` (Testfassung 0.8.2).

## Was geht (gesehen, siehe `sd_test.sh`)
- **SDIO-Controller** (`stm32f4_sdio.cs`, STM32F4 0x40012C00, IRQ 49, DMA2 Stream 3/6) und eine **SDHC-Karte** auf Protokollebene
  (CMD0/2/3/7/8/9/12/13/16/17/18/24/25/32/33/38, ACMD6/13/22/41/51, Status, CSD v2, SCR). Datenweg: PIO und DMA.
- **Karten-Image** `sdkarte.img` (FAT32, 256 MB, keine Partitionstabelle, Ordner `logger`, Kommentar-`larus_sensor_config.ini`),
  erzeugt mit `make_image.sh` (mtools, `mkfs.vfat` gibt es auf dem Pi nicht).
- **Kartenerkennung** PC13 wird vom Modell auf «Karte steckt» gesetzt (`sdio InsertCard`; `sdio RemoveCard` zieht sie).
- Firmware: `HAL_SD_Init`, 4-Bit-Modus, `f_mount`, Lesen/Schreiben per DMA, Datei lesen und umbenennen
  (`larus_sensor_config.ini` -> `.ini.used`), `sd_card_mounted = 1`, danach wartet der uSD-Task auf GNSS-Fix und oeffnet die `.lrsx`-Datei.
- **Flash-Controller mit Interrupt** (`stm32f4_flash_irq.cs`): Voraussetzung! Der Standard-Controller von Renode hat keinen Interrupt;
  die EEPROM-Emulation der Firmware (`HAL_FLASH_Program_IT`/`Erase_IT`) lief dadurch in einen ASSERT, der Absturz-Neustart
  (SYSRESETREQ) legte den Simulator lahm, bevor der uSD-Task die Karte ansprach. Das Modell ersetzt `flash_controller`.

## Was NICHT geht / Grenzen
- **Keine `.lrsx` im Image sichtbar.** Die Datei wird geoeffnet (`flexible_log_file open()` gesehen), aber der Eintrag landet erst beim
  ersten Sync auf der Karte, und den loest der Communicator-Task ueber `sync_logger()` aus. Der laeuft ohne Sensoren/GNSS-Daten nicht
  (`sync_logger` wurde nie aufgerufen). Sobald die Sensor-Modelle laufen: `STRICT_LRSX=1 ./sd_test.sh` verlangt die Datei.
- GNSS-Fix wird im Test **kuenstlich** gesetzt (Hook in der Warteschleife des uSD-Tasks, schreibt `coordinates.sat_fix_type` und Datum).
  Ein echter GNSS-Eingang ist nicht Teil dieser Arbeit.
- Kein SD-Protokoll-CRC, keine Erase-Wirkung (CMD38 wird nur quittiert), kein SDIO-Interrupt-Modus (SDIO-Kartenfunktionen), keine
  Zeit-/Takt-Simulation: Kommandos und Daten sind sofort fertig. Nur eine Karte, nur SDHC (kein SDSC).
- Flash-Programmieren ist ein direkter Schreibzugriff (ohne AND-Verhalten); Loeschen fuellt den Sektor mit 0xFF.
- Das Renode-DMA schiebt Schreibdaten schon beim Aktivieren des Streams (vor DTEN); das Modell puffert sie.
- Nach einem Firmware-Reset (SYSRESETREQ) bleibt der Simulator stehen (Vektortabelle bei 0x0 fehlt im Platform) - nicht SD-spezifisch.

## Einbinden (ohne `start.resc` oder `larus_ergaenzung.repl` zu aendern)
```
renode --disable-xwt --console eigenes.resc
```
mit `eigenes.resc`:
```
$sd_image = "/pfad/zu/karte.img"          # optional, Standard: sd/sdkarte.img
include @/home/thomas/renode/larus/sd/sd_start.resc
emulation RunFor "00:00:45"
sdio Statistik                             # Lese-/Schreibbloecke, Kommandos
quit
```
`sd_start.resc` laedt zuerst `start.resc`, danach `flash_irq.repl` (ersetzt `flash_controller`) und `sdio.repl`.
Zum Debuggen: `logLevel 0 sysbus.sdio` und `sdio Verbose true` (jedes Kommando im Log).
Bildschirmwarnung `spi2: Enabled SPI in slave mode` ist harmlos (SPI-Sensoren fehlen).

## Test
```
./make_image.sh [pfad] [MB]    # frisches Image
./sd_test.sh [Sekunden]        # Standard 45 simulierte Sekunden (~1 min echte Zeit), Exit 0 = bestanden, 1 = Fehler
mdir -i sdkarte.img ::         # Inhalt ansehen
```
`sd_test.sh` arbeitet auf einem Wegwerf-Image unter `/tmp/sdtest.*`, holt Adressen (coordinates, sd_card_mounted, ...) selbst aus dem ELF
und prueft: Firmware meldet «gemountet», SDIO-Lese-/Schreibzugriffe, Logger-Start nach Fix, und von aussen im Image
`.ini.used` + lesbares Dateisystem.

## Dateien
`stm32f4_sdio.cs` SDIO + Karte - `sdio.repl` Einbindung - `stm32f4_flash_irq.cs`/`flash_irq.repl` Flash mit Interrupt (+ Optionsbytes-Speicher)
- `sd_start.resc` Einstieg - `make_image.sh` - `sd_test.sh` - `sdkarte.img` (Standard-Image, wird bei Benutzung veraendert; mit `make_image.sh` neu).
