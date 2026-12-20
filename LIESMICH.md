# Larus-Simulator Stufe 1 (Renode auf dem Pi)
Start: `~/renode/larus/run1.sh [Zeilen]` (nutzt `lauf.resc`, `start.resc`, `larus_ergaenzung.repl`).
Läuft die STM32-Firmware (ELF aus der Testfassung) im Emulator Renode 1.17.1 (arm64) auf dem Platform-Modell stm32f4 + Ergänzungen (CCM-RAM, USART6).
Stand 17.12.2026: Firmware bootet, FreeRTOS-Scheduler läuft (Idle-Hook), auf USART6 kommt «AT/AT+RESET» (Bluetooth-Modul-Init).
Noch ohne: SDIO/SD-Karte, DWT-Zykluszähler, Sensoren (I2C/SPI: MS5611, IMU, Magnetometer), GNSS-Eingang (USART), CAN-Gegenstelle, WWDG.

Mac: Renode 1.17.1 arm64 läuft auch dort: `/Volumes/Arbeit/bau/renode_sim/Renode.app/Contents/MacOS/renode` (für lange Läufe/parallele Szenarien; Ordner ~/renode/larus bei Bedarf per scp/rsync hinüberkopieren).

## Stand 17.12. abends (Gesamt-Simulator)
- `gesamt.resc`: SD-Karte + Sensoren + GNSS-Flug. Einzellauf: `lauf.sh NAME SEKUNDEN "EREIGNISSE" [fluege_sensor/synthetisch_sensoren.csv|-]` → `laeufe/NAME.log` + `laeufe/NAME.img` (Karten-Image mit der geschriebenen .lrsx).
- Ereignisse (Flugzeit in s): `100:sdio RemoveCard;106:sdio InsertCard;320:fixoff;380:fixon;350:sensoren PitotValid false;360:sensoren PitotValid true;400:sensoren MtiPresent false`.
- Flugphasen der synthetischen CSV: Stand 0, Startlauf 20, Schlepp 28,8, Ausklinken 198, Geradeaus 203, Thermik 299–499, Landeanflug 619, Landung 992, Stand 1032.
- `flug_zu_sensoren.py`: Flug-CSV → Sensor-CSV (Achsen/Magnetfeld). `auswertung.py`: Zähler (Reset/HardFault/…), `xTickCount` (muss ≈ virtuelle Zeit sein), PC.
- Mac: `mac_sync.sh` kopiert alles (Pfade werden umgeschrieben) nach `/Volumes/Arbeit/bau/renode_sim/larus`; dort mit `bash ./lauf.sh …` starten (zsh!). Pi nur 1 Lauf mit nice (Hardware-Watchdog-Resets bei Last).
- SysTick im Plattformmodell auf 168 MHz korrigiert (`stm32f4_168.repl`; vorher 72 MHz → Firmware-Zeit lief 2,3× zu langsam gegenüber GNSS/Sensoren).
- Bekannt: Reset der CPU lässt den Simulator stehen; Erkennung über `ticks`/`pc` im Bericht.
- Lehre 17.12.: Renode `--console` mit geschlossenem stdin (nohup/ssh) stürzt nach ~1,5 h mit `SemaphoreFullException` ab (ConsoleIOSource). `lauf.sh` hält stdin per FIFO offen. Ohne das gehen lange Läufe verloren.
