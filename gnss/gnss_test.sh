#!/bin/bash
# GNSS-Test: startet die Firmware in Renode, speist den synthetischen Flug per UBX-NAV-PVT ein und liest
# die Firmware-Variable coordinates.sat_fix_type (Symboladresse aus arm-none-eabi-nm) per Renode-Monitor.
# Exit-Code 0 = alle Pruefungen OK, 1 = Fehler oder Zeitueberschreitung.
D=$(cd "$(dirname "$0")" && pwd)
"$D/symbole_holen.sh" >/dev/null || { echo "symbole_holen.sh fehlgeschlagen"; exit 1; }
[ -f "$D/fluege/synthetisch.csv" ] || python3 "$D/make_synthetic.py" || exit 1
LOG=$(mktemp /tmp/gnss_test.XXXXXX.log)
( cd /tmp && timeout 420 /home/thomas/renode/renode_1.17.1-portable/renode --disable-xwt --console "$D/gnss_test.resc" </dev/null 2>&1 \
  | sed 's/\x1b\[[0-9;]*m//g' > "$LOG" )
grep -E "^(PRUEFUNG|WERTE|GNSS_)" "$LOG"
if grep -q "^GNSS_TEST_ENDE fehler=0" "$LOG" && ! grep -q "^PRUEFUNG.*FEHLER" "$LOG"; then
  echo "GNSS-TEST BESTANDEN"; rm -f "$LOG"; exit 0
fi
echo "GNSS-TEST FEHLGESCHLAGEN (Log: $LOG)"; exit 1
