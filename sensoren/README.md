# Larus-Sensormodelle für Renode (Stufe 2)

Ergänzung zum Simulator in `~/renode/larus/`. Ändert weder `start.resc` noch `larus_ergaenzung.repl`.

## Sensoren der Firmware (aus dem Quelltext gelesen)

| Sensor | Bus / Pins | Adresse / Protokoll | Liefert | Modell |
|---|---|---|---|---|
| MS5611 (Baro) | I2C2 | 7 Bit 0x77 (Firmware 0xEE); 0x1E Reset, 0xA0..0xAE PROM, 0x48 (D1) / 0x58 (D2) Wandlung, 0x00 ADC lesen (3 Byte) | statischer Druck, Temperatur | `LarusMS5611` |
| Pitot HCLA 1 PSI | I2C1 | 0x28, nur lesen, 2 Byte (Bit 15:14 = Status, 14 Bit Wert, Offset 1638, 0,5261 Pa/Zähler) | Staudruck | `LarusPitot` |
| Xsens MTi-1 (IMU + Magnetometer) | SPI1 (Master, Mode 3), CS = PA4 (Software), DRDY = PD12 (EXTI, steigend), NRST = PD13; DMA2 Strom 0 (RX) / 5 (TX) | MTSSP: Opcodes 3 Steuer, 4 Pipe-Status, 5 Meldungen, 6 Messwerte; Xbus-Meldungen, 100 Hz, Ausgabe-Config ACC/GYRO/MAG/STATUS | Beschleunigung, Drehrate, Magnetfeld | `LarusMTi1` |
| Versorgungsspannung | ADC1 (0x40012000), Einzelwandlung | Wert = U / (11·3,3 V) · 4096 | Spannung | `LarusADC` |
| DWT-Zykluszähler | 0xE0001000 (CTRL), 0xE0001004 (CYCCNT) | 168 MHz aus der virtuellen Zeit | von der Tracealyzer-Aufzeichnung benutzt | `LarusDWT` |

Ein Magnetometer als eigener Baustein existiert nicht: das Magnetfeld kommt aus dem MTi-1. Weitere Bausteine
(ICS-43434 Mikrofon an I2S3, CAN, GNSS, SD) gehören nicht zu dieser Aufgabe.

## Einbinden

In einem eigenen `.resc` nach `start.resc` einfügen (Beispiel: `lauf_sensoren.resc`):

    include @/home/thomas/renode/larus/start.resc
    include @/home/thomas/renode/larus/sensoren/sensoren.resc
    emulation RunFor "00:00:10"

`sensoren.resc` lädt `larus_sensoren.cs` (C#, wird von Renode beim Laden übersetzt) und `sensoren.repl`
(Peripheriegeräte + GPIO-/DMA-Verdrahtung: PA4→CS, PD12←DRDY, PD13→NRST, SPI1-DMA an DMA2). Die Verdrahtung
ersetzt nur die betroffenen Zeilen von `gpioPortA`/`gpioPortD`/`spi1` der Plattform, im Original-Repl wird nichts geändert.
Die Debug-Ausgabe des MTi (`logLevel 0 sysbus.spi1.mti1`) zeigt alle SPI-Vorgänge.

## Werte ändern (Laufzeit)

Im Monitor, Name `sensoren` (Einheiten in Klammern):

    sensoren StaticPressurePa 90000     # Pa, Standard 95500
    sensoren TemperatureC 25            # Grad C, Standard 15
    sensoren DynamicPressurePa 300      # Pa Staudruck, Standard 0
    sensoren AccX 0.0 / AccY / AccZ     # m/s^2 im MTi-Rahmen, Standard (0, 0, +9,80665)
    sensoren GyroX / GyroY / GyroZ      # rad/s, Standard 0
    sensoren SetHeading 90              # Magnetfeld für Kurs in Grad (48 uT, Inklination 64 Grad)
    sensoren MagX / MagY / MagZ         # uT, MTi-Rahmen, direkt
    sensoren SupplyVoltage 13.5         # V, Standard 12
    sensoren PitotValid false           # Pitot meldet Fehlerbits -> Firmware: "Pitot nicht verfügbar"
    sensoren MtiPresent false           # MTi sendet keine Messwerte -> Firmware startet ihn neu

Per Datei: `sensoren ValueFile @/pfad/werte.txt` (Zeilen `Name=Wert`, wird bei Änderung der Datei neu gelesen).
Als Flugdatei: `sensoren LoadFlight @/pfad/flug.csv` (Kopfzeile aus Eigenschaftsnamen plus Spalte `t` in Sekunden
virtueller Zeit, lineare Interpolation; Beispiel `beispiel_flug.csv`).

Vorzeichen: Der MTi liefert Beschleunigung als Kraft pro Masse, ruhend +1 g in Z (Z oben). Die Firmware negiert X und Z
(`mti1.cpp`), also steht in `observations.acc` -9,807 in Z. Das Magnetfeld wird als MTi-"a.u." ausgegeben, 1,0 = 48 uT
(Betrag 1,0, wie ihn die Firmware erwartet). Annahme: Sensorrahmen ohne zusätzliche Einbaudrehung; die
Kalibrierung (EEPROM) der Firmware ist im Simulator leer.

## Was funktioniert (gesehen)

`./sensor_test.sh` (ca. 40 s, Exit 0/1) prüft per Renode-Monitor aus den ELF-Symbolen `system_state` und `observations`:
Flags MTi/MS5611/Pitot gesetzt, kein SYSTEM_ERROR, genau ein Reset_Handler-Durchlauf, kein HardFault/Error_Handler,
MTi nur eine Initialisierung, 100-Hz-Messrahmen, Messwerte stimmen mit den Vorgaben, Werteänderung zur Laufzeit,
Pitot- und MTi-Ausfall werden erkannt und erholen sich, Werte-Datei, DWT zählt (0,5 s = 84 Mio. Zyklen).
Letzter Lauf: BESTANDEN. Logs in `ausgabe/`.

## Was nicht geht / Einschränkungen

- Renodes I2C-Modell (`STM32F1_I2C`) quittiert nie mit NAK: ein fehlender MS5611 lässt sich zur Laufzeit nicht
  nachstellen (die Firmware erkennt ihn nur beim Neu-Init über die PROM-CRC; `Ms5611Present false` wirkt deshalb nur dort).
- Renodes `STM32SPI` behält nach Nur-Senden-DMA-Phasen veraltete Empfangsbytes. Das MTi-Modell leert deshalb per
  Reflection den privaten Puffer `receiveBuffer` von `spi1` beim ersten Datenbyte einer Lesephase (Eigenschaft
  `Flush`, Standard an). Das ist ein Umweg und hängt an Renode 1.17.1.
- MTi: nur das von der Firmware genutzte Protokoll (Wakeup, ReqOutputConfig/SetOutputConfig, GotoConfig,
  GotoMeasurement, Reset), Messrahmen ohne Rauschen, Status-Wort fest.
- MS5611-Wandlungszeit wird nicht abgebildet (Ergebnis liegt sofort an); Druck/Temperatur werden aus den Zielwerten
  durch Umkehrung der Firmware-Rechnung (inkl. 2. Ordnung, PROM-Beispielwerte des Datenblatts) bestimmt.
- DWT: nicht zwingend nötig, die Firmware läuft auch ohne (gesehen), aber ohne Modell bleibt CYCCNT 0 und die
  Tracealyzer-Zeitstempel sind wertlos. Mit Modell läuft CYCCNT mit 168 MHz der virtuellen Zeit.
- Mikrofon (I2S3), CAN, GNSS, SD sind nicht Teil dieser Ergänzung.

## Dateien

`larus_sensoren.cs` Modelle · `sensoren.repl` Verdrahtung · `sensoren.resc` Einbindung · `lauf_sensoren.resc` Beispiel ·
`sensor_test.sh` Test · `beispiel_flug.csv` Flugdatei-Beispiel · `ausgabe/` Testlogs.
