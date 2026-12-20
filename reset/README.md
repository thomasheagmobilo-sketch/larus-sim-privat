# WWDG- und Reset-Modell für den Larus-Simulator (Renode 1.17.1)

Renode kennt den Window-Watchdog (WWDG) des STM32F4 nicht, und ein CPU-Reset startet bei PC=0 (HardFault). Die Firmware löst aber
gewollte Resets aus (`reset_by_watchdog("SD card inserted")`, Firmware-Update, Absturzbehandlung, `NVIC_SystemReset`).

## Dateien
- `stm32f4_wwdg.cs` – C#-Modelle `STM32F4_WWDG` (0x40002C00, IRQ 0) und `STM32F4_BootAlias` (Flash-Spiegel bei Adresse 0).
- `wwdg.repl` – Platform-Ergänzung. `rcc_flags.py` – Reset-Flags im RCC_CSR (WWDGRSTF/SFTRSTF statt Power-On).
- `reset.resc` – bindet alles ein (nach SD/Sensoren-Includes, vor `gnss_einspeisen.resc`).
  `gesamt.resc` lädt es bei Umgebungsvariable `RESET_MODELL=1`.
- `gesamt_reset.resc` – Kopie von `gesamt.resc` mit Modell und erweitertem Bericht (`RESET reset_count=… wwdg_resets=…`).
- `reset_test.sh [A|B|AB]` – Nachweis, Exit 0 = bestanden. Nur ein Renode-Lauf gleichzeitig (Pi!).

## Was das Modell tut
- CR/CFR/SR, 7-Bit-Zähler, Takt 42 MHz / 4096 / 2^WDGTB (virtuelle Zeit), EWI-Interrupt bei 0x40, Reset bei 0x40 -> 0x3F,
  Reset bei CR mit T6=0 und bei Refresh mit Zähler > W (Fenster). Das aktivierende Schreiben ist vom Fenster ausgenommen.
- Reset = `machine.RequestReset()`. RAM/CCM/Flash bleiben erhalten (noinit-Variablen überleben), die Peripherie wird neu initialisiert.
  SD-Karten-Image und Sensorzustand bleiben (externe Bausteine).
- `STM32F4_BootAlias` spiegelt 0x08000000 nach 0x0, damit die CPU nach dem Reset SP/PC aus der Vektortabelle liest (wie BOOT0=0).
- `NVIC_SystemReset` (SYSRESETREQ, AIRCR-Schreibzugriff) löst ebenfalls den vollständigen Reset aus (Watchpoint in `reset.resc`).
- Manuell: Monitor `sysbus.wwdg TriggerReset`, Ereignis z. B. `GNSS_EREIGNISSE="12:sysbus.wwdg TriggerReset"`.

## Nachbesserungen (Renode-Eigenheiten)
- RCC_CSR meldete nach jedem Reset „Power-On“ -> Firmware setzte `reset_count` zurück. Jetzt WWDGRSTF/SFTRSTF bis RMVF.
- Nach dem Reset hängen Interrupt-Leitungen von Modellen auf „high“ (kein Reset der Leitung): einmal 1 ms nach dem Reset zurückgenommen;
  außerdem DMA1-Leitungen, bis die Firmware USART3 + DMA scharf schaltet (sonst Geister-Interrupt in `DMA1_Stream1_IRQHandler`
  vor der Task-Erzeugung -> ASSERT -> Reset-Schleife).
- UART-Empfangswarteschlange (`usart3`) wird nach dem Reset geleert, solange UE/DMAR nicht gesetzt sind.

## Gesehenes Ergebnis (17.12.2026, Pi, `reset_test.sh AB`)
- Test A (80 s Flug, Karte bei 5 s raus, bei 12 s rein): Firmware loest bei ~18,5 s Flugzeit `reset_by_watchdog("SD card inserted")` aus,
  nach dem Absturzbericht folgt `NVIC_SystemReset` (Reset 1, SYSRESETREQ). Nach dem Neustart bleibt der uSD-Task fuer ~90 s Wanduhr
  haengen (Absturzbericht wartet auf die Karte), der Watchdog-Task hungert ihn aus -> zweiter Reset durch das WWDG-Modell (0x40->0x3F).
  Dritter Start laeuft stabil: `reset_count`=3, Reset_Handler=3, kein HardFault/Error_Handler, Karte neu eingebunden, GNSS-Fix=1,
  `.lrsx` auf dem Karten-Image, Ticks laufen weiter. Erwartet war zwei Starts; der zweite Reset nach dem Neustart ist noch nicht auf
  Ursache geprueft (Simulator-Artefakt der SD-/Absturzbericht-Reihenfolge oder echtes Firmwareverhalten).
- Test B (manueller Reset bei 12 s): ein Reset, `reset_count`=2, Ticks laufen weiter (18055), kein HardFault.

## Grenzen
- Fenster-/Zeitverhalten ist ein Modell, nicht taktgenau (Zähler schrittweise, Lesen von CR liefert den Schrittwert).
- Das Aufräumen stale Interrupt-Leitungen ist heuristisch (DMA1 + alles einmalig nach dem Reset); andere Modelle (CAN, Timer) wurden nicht gezielt geprüft.
- Reset-Flags: nur WWDG/Software; IWDG, BOR usw. nicht modelliert. Kein echter Boot-Pin-Wechsel (Bootloader/DFU-Sprung im Firmware-Update nicht nachgebildet).
- Der GNSS-Einspeiser (gnss_feed.py) läuft während des Neustarts weiter, so wie ein echter Empfänger.

## Nachtrag 18.12. (Zweiter Reset nach "SD card inserted")
Der zweite WWDG-Reset nach dem Neustart war ein Artefakt des SDIO-Modells (Lesedaten + DATAEND-Interrupt vor dem Abfragen von CMDREND, HAL wartet ins Leere). Behoben in `sd/stm32f4_sdio.cs` (holdData). Details: ../BEFUNDE.md. Probe-Werkzeuge: `probe_s2.py`, `probe_s2.resc`, `probe_lauf.sh`, `ring_an.py` (im Verzeichnis larus). WWDG-Modell protokolliert zusätzlich "DIAG EWI".
