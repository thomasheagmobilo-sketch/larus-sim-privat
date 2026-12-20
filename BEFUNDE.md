# Befunde des Larus-Simulators (Stand 17.12.2026 abends)

Firmware: STM32 `0.8.2-155-g412863f` (Testfassung, mit unseren Korrekturen), Renode 1.17.1, synthetischer Flug (17,5 min: Stand, Startlauf, Schlepp, Ausklinken, Thermik, Landeanflug, Landung).
Läufe auf dem Mac (`/Volumes/Arbeit/bau/renode_sim/larus/laeufe`), Karten-Images und Logs zum Teil nach `~/renode/larus/laeufe/mac/` kopiert.

| Lauf | Störung (Flugzeit) | Ergebnis |
|---|---|---|
| A_basis, P_ref | keine | läuft 1050 s durch, 6,4 MB Log (.lrsx), kein HardFault/Error_Handler/Reset, Firmware-Ticks = Simulationszeit |
| G1_gnss | GPS-Verlust 100–102 s, 320–380 s, 700–705 s | läuft durch, Log weicht erwartungsgemäß ab, kein Absturz |
| P_pitot / V1 (Teil) | Staudruck-Sensor fällt aus 350–380 s und 500–503 s | läuft durch, Flag verschwindet und kommt zurück (0x200), kein Absturz |
| P_mti / V1 (Teil) | Bewegungssensor (MTi) fällt 10 s aus (400–410 s) | läuft durch, kein Absturz; Endzustand weicht ab, siehe unten |
| S1_sd | SD-Karte gezogen 5–12 s, 100–106 s, 400–430 s | **Simulator-Grenze:** Firmware löst nach dem Wiedereinstecken am Boden planmäßig `reset_by_watchdog("SD card inserted")` aus; dem Simulator fehlte das Watchdog-Modell (WWDG), die CPU blieb in der Warteschleife; nur eine leere Logdatei. Wiederholung mit WWDG-Modell: siehe unten |

## Einordnung
- **Kein einziger echter Firmware-Fehler** in den Läufen ohne SD-Störung gefunden (kein Absturz, kein HardFault, keine Reset-Schleife, Uhr läuft synchron).
- **«Systemfehler»-Flag in der Thermik** (`system_state` 0x20000 und 0x8): tritt auch im Lauf ganz ohne Störung (P_ref) in der Thermik auf (320–540 s, 640–700 s). Ursache nach Code: beim Standard-GNSS-Typ M9N ist «Systemfehler» = «Magnetstörung schlecht» in der Luft (`navigator.h:get_system_error_condition`). Das simulierte Magnetfeld ist eine Annahme (MTi-«a.u.», keine Kalibrierung, aus Kurs/Neigung berechnet) → **Daten-Artefakt des Simulators**, kein Fehlerbefund.
- **MTi-Aussetzer:** Nach dem 10-s-Ausfall bleibt `SYSTEM_ERROR` bis zum Ende gesetzt (P_mti und V1 reproduzierbar), im Referenzlauf nicht. Das Flag hängt aber an dem oben beschriebenen unsicheren Magnetdaten-Modell, daher **offen, nicht als Fehler gewertet**: Prüfen mit realistischeren Magnetdaten (echte .lrsx-Rohdaten statt synthetischer Werte).
- **Pitot-Ausfälle:** folgenlos.

## Grenzen des Simulators (wichtig beim Lesen der Ergebnisse)
- Renode-I2C kennt kein NAK: «Sensor fehlt ganz» nicht nachstellbar.
- Flash-/EEPROM-Controller, SDIO, WWDG sind eigene Modelle (siehe `sd/`, `reset/`), vereinfacht (keine CRC-Prüfung, keine Zeitmodelle der Karte).
- Sensorwerte aus synthetischem Flug (keine Turbulenz, kein Rauschen, Magnetfeld = Annahme).
- Nur GNSS-Typ M9N geprüft; F9P_F9P/X20D (Heading mit zweiter Antenne) nicht.
- CAN, Bluetooth, ESP32-Kopplung nicht simuliert.

## Nachtrag 17.12. abends: Lauf S2_sd_reset (mit Neustart-Modell WWDG, Firmware 412863f)
Karte gezogen bei Flugzeit 5–12, 100–106, 400–430 s (1050 s virtuell, Mac).
- Kein HardFault/Error_Handler/BusFault in 8 Starts; Ticks laufen nach jedem Neustart; Fix bleibt (sat_fix_type=1); Logdatei vorhanden.
- Absichtlicher Neustart "SD card inserted" (SYSRESETREQ) tritt bei jedem Wieder-Einstecken im Flug-Start auf (#1, #3, #5) – wie im Quelltext vorgesehen.
- Nach jedem dieser Neustarts folgt ein zweiter Reset durch das WWDG-Modell (#2, #4, #6: Zähler 0x40->0x3F) = uSD-Task hängt ~40 s Wanduhrzeit. Ob Simulator-Artefakt (SD-Reihenfolge) oder echtes Firmware-Verhalten: NICHT geklärt.
- Reset #7 bei ~1020 s ohne Karten-Ereignis: Ursache ungeklärt (offen, Log prüfen).
- Vergleichslauf S3_nurluft (nur Kartenzug 100–106, 400–430): lief ohne Neustart (Reset_Handler=1) – RESET_MODELL war dort offenbar nicht aktiv (Kartenzug allein löst also nichts aus; Neustart kommt erst mit Reset-Modell). 
Grenze: WWDG-Modell nicht taktgenau; kein Beleg für echte Hardware.

## Nachtrag 17.12. 23:07 – S8 (Karte bei 5 s raus, nie wieder gesteckt)
Ergebnis: GPS-Fix 1, kein Reset/Fault, Firmware läuft normal ohne Karte (kein Log, wie erwartet). Damit ist „Firmware braucht Karte für den Fix“ ausgeschlossen. Der Fehler aus S1/S3 tritt nur auf, wenn die Karte 5 s nach dem Einschalten raus und schon 7 s später wieder rein geht → Hänger beim Neustart des SD-Handlers nach schnellem Wiedereinstecken (Modell-Wettlauf wahrscheinlich, Firmware-Lücke nicht ausgeschlossen). Entscheidung nur mit echter Box (Karte beim Einschalten 5–10 s ziehen, stecken, Log/Fix prüfen).

## Klärung 18.12. früh: S2_sd_reset (zweiter Reset nach "SD card inserted", Reset #7)
Methode: Quelltext (watchdog_handler.cpp, uSD_handler.cpp, uSD_helpers.cpp) + Renode-Probes (`probe_s2.py`, `probe_s2.resc`, `probe_lauf.sh`, `ring_an.py`: Funktions-Haken mit virtueller Zeit, SDIO-Register, Task-Wechsel-Ring). Firmware unverändert (412863f), nichts gepostet.

**1. Gewollter Ablauf (Firmware korrekt):** Karte rein am Boden → `reset_by_watchdog("SD card inserted")` (Endlosschleife) → Watchdog-Frühwarnung (EWI) → `handle_watchdog_trigger` → uSD-Task `write_crash_dump(user_initiated)` → `NVIC_SystemReset`. Das ist der erste Reset (#1/#3/#5), einmal pro Wiedereinstecken im Stand (im Flug nicht, wie im Code).

**2. Zweiter Reset (#2/#4/#6) = SIMULATOR-ARTEFAKT, behoben.**
- Beleg: Nach dem Neustart hängt der uSD-Task in `SDMMC_CmdReadMultiBlock` (gestapelter PC = Warteschleife auf CMDREND, SDIO-Basis in r0), `xTickCount` steht fest, WWDG läuft ab (Reset 0x40->0x3F).
- Ursache: Unser SDIO-Modell liefert die Lesedaten (CMD18, 4 Blöcke) sofort; DATAEND-Interrupt kommt vor dem ersten Abfragen des Status (Probe: `SDIO_IRQHandler` STA=0xC0540, direkt danach `SDMMC_CmdStopTransfer` löscht alle Flags inkl. CMDREND des CMD18). Die HAL wartet dann bis zum Zähler-Ablauf (~105 Mio. Schleifen). Auf echter Hardware braucht die Datenphase >80 µs, die Firmware pollt CMDREND nach <1 µs → Rennen tritt dort nicht auf.
- Fix im Modell (`sd/stm32f4_sdio.cs`, `holdData`): Lesedaten/DMA erst freigeben, wenn die Firmware CMDREND gesehen hat. Prüfung: Probe + `reset_test.sh A` (1 Reset statt 2, reset_count=2, alle Prüfungen OK) + `sd_test.sh` BESTANDEN; S2 mit Fix (Mac, 1050 s): Resets #1/#2/#3 je genau einer pro Wiedereinstecken, keine Doppelresets.

**3. Reset #7 bei ~1020 s (Flugzeit ~1018,5 s, virtuell 1025,02 s): kein geplanter Reset, aber wahrscheinlich ebenfalls Simulator-Zeitbasis (nicht endgültig bewiesen).**
- Beleg Art: `handle_watchdog_trigger` (Frühwarnung), `write_crash_dump` mit reason="-" (user_initiated=0), crashfile=WATCHDOG, unterbrochener Task = COM (communicator, normaler 100-Hz-Pfad wind_observer), nicht SD/uSD. Wiederholt sich 29,7 s nach dem Neustart (#8, dort beim Ende der GNSS-Einspeisung).
- Reproduzierbar nur nach einem Neustart im Flug (schon ein Kartenzug 400/430 s reicht, Lauf M_s2walk); NICHT im Referenzlauf mit Reset-Modell ohne Kartenzug (1060 s sauber, 0 Resets) und nicht beim Kaltstart mitten im Flug (START=600).
- Task-Ring (letzte 70 Wechsel): Watchdog-Task refresht alle 40,0 ms (Zähler 0x4C) bis 1024987,8 ms; kein Task belegt die CPU länger als ~5 ms (COM 5 ms alle 10 ms, dazwischen Idle). Das Modell meldet die Frühwarnung 48,7 ms nach dem letzten Refresh (Soll 49,2 ms), der Firmware-Zeitstempel des Interrupts liegt aber ~13 ms früher (Tick 586014, Tick hinkt der virtuellen Zeit nach 586 s um ~33 ms hinterher). Das passt zu einem Zeitbasis-Versatz zwischen WWDG-Modell (virtuelle Gesamtzeit) und CPU/SysTick in Renode, nicht zu einem hängenden Task.
- Offen: Warum der Versatz erst nach Neustart im Flug und bei ~1018 s sichtbar wird. Hinweis aus dem Code: Firmware-Reserve nur 9 ms (Refresh alle 40 ms, EWI nach 49,2 ms); ein Task ≥9 ms über Priorität des Watchdog-Tasks (+2) würde auch auf echter Hardware den "WATCHDOG"-Absturzbericht auslösen. Im Simulator nicht zu sehen, aber als Robustheits-Hinweis notiert (kein Fehlerbefund).
- Diagnose-Hilfe: WWDG-Modell protokolliert jetzt "DIAG EWI bei … ms, … Schritte … nach letztem Refresh".
