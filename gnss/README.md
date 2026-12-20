# GNSS-Einspeisung und Flugdaten für den Larus-Simulator (Renode)

## Was die Firmware vom GNSS erwartet (aus dem Quelltext)
- Empfänger an **USART3** (PD8/PD9), 115200 Baud, 8N1, Empfang per **DMA1 Stream1** (`Communication/GNSS_driver.cpp`).
- Format: **u-blox UBX binär**, nur **UBX-NAV-PVT** (Klasse 01, ID 07, 92 Byte Nutzdaten, 100 Byte mit Rahmen). Keine NMEA.
- Die Firmware sendet im Standardfall (M9N, `GNSS_CONFIGURATION` = 1) **nichts** an den Empfänger und erwartet **keine ACKs**.
  Nur bei Typ F9P_F9P schickt sie drei CFG-MSG-Pakete (timegps/hwmon2/hwmon abschalten), ohne auf Antwort zu warten.
- Die Firmware liest genau einen Rahmen pro Durchlauf (`buffer_size` = 100 Byte; bei F9P_F9P/X20D plus Heading-Satz NAV-RELPOSNED 72 Byte bzw.
  X20D-Heading 68 Byte). Sie startet den DMA neu und wartet auf Halbzeit und Ende; der Rahmen muss also **unmittelbar nach dem DMA-Start
  beginnen** (Lücke zwischen den Rahmen).
- Fix-Status: `pvt.fix_type == 3` setzt Bit 0 von `coordinates.sat_fix_type` (`SAT_FIX`), Träger-Bits aus `flags`; `flags & 1 == 0` ->
  `report_dead_GNSS()` (Geschwindigkeit/Fix = 0). Heading (Bit 1, `SAT_HEADING`) nur mit Heading-Satz. Prüfsumme muss stimmen, sonst Fix = 0.

## Dateien
| Datei | Zweck |
|---|---|
| `gnss_einspeisen.resc` | Einspeisung in **virtueller Zeit** (je 0,1 s ein UBX-Rahmen, dann `emulation RunFor`). Auswahl per Umgebungsvariablen `GNSS_CSV`, `GNSS_MODUS` (m9n/f9p/x20d), `GNSS_SEKUNDEN`, `GNSS_START`, `GNSS_VORLAUF` |
| `lauf_gnss.resc` | Beispiel: Start, 20 s Flug einspeisen, Fix lesen |
| `gnss_test.sh` | Automatischer Test (Exit 0/1), siehe unten |
| `gnss_feed.py`, `gnss_ubx.py` | Python in Renode (IronPython): UBX-Rahmen bauen, Takt, DMA-Abgleich |
| `gnss_ergaenzung.repl` | USART3 mit korrektem Takt (42 MHz) und DMA-Anforderung an DMA1 Stream1 |
| `sd_umgehen.resc`, `symbole.resc` | von `symbole_holen.sh` aus dem ELF erzeugt (Adressen, Hilfshaken) |
| `gnss_emu.py` | Eigenständiger UBX-Emulator: `socket` (Renode-Socket-Terminal, quittiert CFG/MON-VER, Wanduhr-Takt), `datei` (UBX-Strom schreiben), `pruefen` |
| `make_synthetic.py`, `igc_nach_csv.py`, `flugdaten.py` | Flugdaten erzeugen |
| `fluege/synthetisch.csv`, `fluege/igc_2026-05-02.csv` | Beispielflüge |

## Bedienung
```
cd ~/renode/larus/gnss
./gnss_test.sh                       # Nachweis, ca. 30 s, Exit 0 = OK
GNSS_SEKUNDEN=60 GNSS_START=40 ~/renode/renode_1.17.1-portable/renode --disable-xwt --console lauf_gnss.resc
python3 make_synthetic.py            # neuer synthetischer Flug
python3 igc_nach_csv.py DATEI.igc [aus.csv] [--von S] [--bis S]   # lokale IGC -> CSV
```
Eigene Szenarien: vor `gnss_einspeisen.resc` die Dateien `start.resc`, `symbole.resc`, `sd_umgehen.resc` laden (wie in `lauf_gnss.resc`).
`start.resc` und `larus_ergaenzung.repl` bleiben unverändert; `gnss_einspeisen.resc` ersetzt nur das USART3-Objekt (`sysbus Unregister`).

## CSV-Format (10 Hz, Kommentarzeilen mit `#`, Kopfzeile, dann Daten; Dezimalpunkt)
Kopf: `# start_utc=2026-06-20T10:00:00Z` (UTC-Zeit bei t_s = 0). Koordinatensystem Körper: x vorn, y rechts, z unten (FRD), Navigation NED.

| Spalte | Einheit | Bedeutung |
|---|---|---|
| `t_s` | s | Zeit seit Start (Schritt 0,1) |
| `lat_deg`, `lon_deg` | Grad | WGS84 |
| `alt_m` | m | Höhe über MSL (GNSS) |
| `gs_mps` | m/s | Geschwindigkeit über Grund |
| `track_deg` | Grad | Kurs über Grund, 0 = Nord, im Uhrzeigersinn |
| `vario_mps` | m/s | Steigen (+) / Sinken (-) |
| `druck_hpa` | hPa | statischer Druck (ISA aus Höhe bzw. Druckhöhe der IGC) |
| `temp_c` | °C | Außentemperatur (synthetisch: 20 °C am Boden minus 6,5 K/km) |
| `staudruck_pa` | Pa | dynamischer Druck 0,5·rho·TAS² (kein Wind: TAS = Geschwindigkeit über Grund und Steigen) |
| `ax`, `ay`, `az` | m/s² | spezifische Kraft (Beschleunigungsmesser, Körper); im Stand az = -9,81 |
| `gx`, `gy`, `gz` | rad/s | Drehrate (Gyro, Körper) |
| `roll_deg`, `pitch_deg`, `yaw_deg` | Grad | Lage (Querneigung, Nick, Steuerkurs = Kurs, kein Wind/Schieben) |
| `phase` | Text | stand, startlauf, schlepp, ausklinken, gerade, thermik_einflug, thermik, landeplatz_anflug, endanflug, abfangen, auslauf (IGC: `igc`) |

Alle Spalten außer Position/Höhe/Zeit werden in `flugdaten.py` **abgeleitet** (Glättung 1–2 s, koordinierter Kurvenflug, Anstellwinkel 3°).
Magnetfeld ist nicht enthalten (kann aus Ort/Steuerkurs später ergänzt werden).

## Nachweis (Stand 17.12.2026)
`./gnss_test.sh` -> 11 Prüfungen OK, Exit 0: nach der Einspeisung steht in der Firmware `coordinates.sat_fix_type` = 1 (Symbol `coordinates`
+ 43, Adresse 0x20000833), 14 Satelliten, Breite/Länge/Höhe/Geschwindigkeit/Steigen/UTC-Zeit stimmen mit der CSV überein; bei fix_type=0 geht
`sat_fix_type` auf 0 und bei Rückkehr wieder auf 1. Die Variablen werden per Renode-Monitor über Adressen aus `arm-none-eabi-nm` gelesen.

## Grenzen und Umgehungen (ehrlich)
- **Ohne `sd_umgehen.resc` startet der GNSS-Task nicht.** Der Kommunikations-Task wartet auf die SD-Karten-Initialisierung, und die
  EEPROM/Flash-Emulation von Renode bleibt hängen: der Flash-Controller löst keinen FLASH-Interrupt aus, HAL bleibt in `HAL_BUSY`,
  das führt zu ASSERT/Crashdump. `sd_umgehen.resc` setzt deshalb (1) die Semaphore `setup_file_handling_completed` beim Start des
  Kommunikations-Tasks, (2) quittiert Flash-Erase/Program (`flash_isr_to_task`) und (3) setzt `pFlash` zurück. Das ist ein Behelf,
  kein Ersatz für echte SD-/Flash-Emulation; sobald die SD-Emulation (Ordner `../sd`) und ein Flash-IRQ funktionieren, kann die Datei entfallen.
  Die EEPROM-Konfiguration bleibt dabei Standard (M9N).
- Renodes DMA liefert keinen Halbzeit-Interrupt; das Skript pulst NVIC-Eingang 12 von Hand nach der ersten Rahmenhälfte (Firmware wartet
  zweimal getrennt). Renode rechnet UART mit 8 statt 42 MHz; `gnss_ergaenzung.repl` setzt `frequency: 42000000`.
- Die Einspeisung wartet, bis die Firmware den DMA frisch scharf geschaltet hat (NDTR = Pufferlänge), sonst Versatz im Strom. Der Takt
  ist 0,1 s; ist die Firmware langsamer, verschiebt sich ein Rahmen leicht (nie mehr als 40 ms).
- **F9P_F9P / X20D (Heading mit zweiter Antenne)**: Rahmen (NAV-RELPOSNED, X20D-Heading) werden gebaut und per `gnss_emu.py datei` geprüft,
  aber **nicht in der Firmware getestet**: der Typ steht im EEPROM (`GNSS_CONFIGURATION`), das in der Simulation nicht gesetzt wird.
  Die X20D-Satz-ID 0x45 und Layout sind aus der Firmware-Struktur übernommen, nicht gegen echte Hardware geprüft.
- `gnss_emu.py socket` (ACK/Konfig-Antworten) wurde nur gegen einen Python-Testclient geprüft, nicht gegen Renodes Socket-Terminal;
  sein Takt ist Wanduhr, nicht virtuelle Zeit.
- Heading-/Geoid-Werte sind vereinfacht (Geoidhöhe fest 47 m, hAcc 1,5 m, pDOP 1,2, Basis 1,44 m).
- IGC-Konverter: Temperatur/Staudruck/Lage sind abgeleitet, nicht gemessen; am Ende eines mit `--bis` abgeschnittenen Stücks sind die Beschleunigungen
  durch Randeffekte unsauber. Beispiel `igc_2026-05-02.csv` = erste 1800 s eines lokalen Fluges (DG-400).
- Die Renode-Warnung `spi2: Enabled SPI in slave mode` stammt aus dem Sensor-Teil, nicht von hier.
