#!/bin/bash
# Nachweis WWDG-/Reset-Modell. Exit 0 = alles bestanden, 1 = Fehler. Nur EIN Renode-Lauf gleichzeitig (Pi!).
# Test A: 80 s Flug, 5 s sdio RemoveCard, 12 s sdio InsertCard -> Firmware loest reset_by_watchdog("SD card inserted") aus, Box startet neu.
# Test B: 30 s, bei 12 s manueller WWDG-Reset (wwdg TriggerReset) -> Reset erkannt und ueberlebt, Ticks laufen weiter.
# Aufruf: reset_test.sh [A|B|AB]   (Standard AB)
cd "$(dirname "$0")/.." || exit 1
WAS=${1:-AB}
RENODE=$(ls ../Renode.app/Contents/MacOS/renode 2>/dev/null || ls ../renode_1.17.1-portable/renode)
FEHLER=0
lauf() { # NAME SEKUNDEN EREIGNISSE
  NAME=$1; SEK=$2; EV=$3
  mkdir -p laeufe; cp sd/sdkarte.img laeufe/$NAME.img
  export SD_IMAGE=$PWD/laeufe/$NAME.img GNSS_SEKUNDEN=$SEK GNSS_START=0 GNSS_EREIGNISSE="$EV"
  FIFO=laeufe/$NAME.in; rm -f $FIFO; mkfifo $FIFO
  sleep 200000 > $FIFO & SP=$!
  nice -n 10 "$RENODE" --disable-xwt --console reset/gesamt_reset.resc < $FIFO 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | grep -v -E "WARNING|spi2: Enabled|^\s*$" > laeufe/$NAME.log
  kill $SP 2>/dev/null; rm -f $FIFO
}
prufe() { # Beschreibung Bedingung(0=ok)
  if [ "$2" = 0 ]; then echo "  OK    $1"; else echo "  FEHLT $1"; FEHLER=1; fi
}
wert() { grep -o "$2=[0-9]*" laeufe/$1.log | tail -1 | cut -d= -f2; }
if [[ $WAS == *A* ]]; then
  echo "Test A: SD-Karte raus/rein -> Neustart durch WWDG"
  lauf reset_A 80 "5:sdio RemoveCard;12:sdio InsertCard"
  L=laeufe/reset_A.log
  n=$(grep -c "WWDG-Reset" $L); rc=$(wert reset_A reset_count)
  hf=$(grep -o "HardFault_Handler=[0-9]*\|Error_Handler=[0-9]*" $L | tail -2 | cut -d= -f2 | awk '{s+=$1} END{print s+0}')
  prufe "WWDG-Reset ausgeloest (n=$n)" $([ "${n:-0}" -ge 1 ]; echo $?)
  prufe "reset_count im CCM gestiegen (=$rc)" $([ "${rc:-0}" -ge 2 ]; echo $?)
  prufe "kein HardFault/Error_Handler (Summe=$hf)" $([ "${hf:-1}" = 0 ]; echo $?)
  prufe "SD-Karte neu eingebunden (Lese-/Schreibbloecke nach Neustart: $(grep -o 'Lesebloecke=[0-9]* Schreibbloecke=[0-9]*' $L))" $([ "$(grep -o 'Lesebloecke=[0-9]*' $L | cut -d= -f2)" -gt 0 ] && [ "$(grep -o 'Schreibbloecke=[0-9]*' $L | cut -d= -f2)" -gt 100 ]; echo $?)
  prufe "Neustart-Ticks laufen am Ende (ticks=$(wert reset_A ticks) > 5000)" $([ "$(wert reset_A ticks)" -gt 5000 ]; echo $?)
  prufe "kein offener Absturzbericht am Ende (crashfile_ptr=0x0)" $(grep -q "crashfile_ptr=0x0" $L; echo $?)
  prufe "GNSS-Fix nach Neustart (sat_fix_type=1)" $(grep -A1 "sat_fix_type" $L | grep -q "^0x01"; echo $?)
  prufe "Logdatei auf Karte" $(python3 -c "import sys;d=open('laeufe/reset_A.img','rb').read();sys.exit(0 if '.\\0l\\0r\\0s\\0x\\0'.encode('latin1') in d else 1)"; echo $?)
  prufe "Lauf vollstaendig" $(grep -q "fertig\|Renode is quitting" $L; echo $?)
  grep -E "WWDG|RESET|AUSWERTUNG" $L | cut -c1-200
fi
if [[ $WAS == *B* ]]; then
  echo "Test B: manueller Reset bei 12 s, Ticks laufen weiter"
  lauf reset_B 30 "12:sysbus.wwdg TriggerReset"
  L=laeufe/reset_B.log
  n=$(grep -c "WWDG-Reset" $L); rc=$(wert reset_B reset_count); tk=$(wert reset_B ticks)
  prufe "Reset erkannt (n=$n)" $([ "${n:-0}" -ge 1 ]; echo $?)
  prufe "reset_count >= 2 (=$rc)" $([ "${rc:-0}" -ge 2 ]; echo $?)
  prufe "Ticks nach Reset laufen (ticks=$tk > 5000)" $([ "${tk:-0}" -gt 5000 ]; echo $?)
  prufe "kein HardFault" $(grep -q "HardFault_Handler=0" $L; echo $?)
  grep -E "WWDG|RESET|AUSWERTUNG" $L | cut -c1-200
fi
[ $FEHLER = 0 ] && echo "ERGEBNIS: BESTANDEN" || echo "ERGEBNIS: FEHLGESCHLAGEN"
exit $FEHLER
