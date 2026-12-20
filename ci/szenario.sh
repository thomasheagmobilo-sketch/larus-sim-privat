#!/bin/bash
# Ein Szenario in Renode (1040 s GNSS (1050 s virtuelle Zeit) Flugzeit). Aufruf: ci/szenario.sh NAME   (aus dem Repo-Wurzelordner)
# Ergebnis: laeufe/NAME.log (+ ergebnis/NAME.txt mit den Pruefwerten); Exit 1 bei Abweichung.
set -u
cd "$(dirname "$0")/.." || exit 1
NAME=$1
SENS=fluege_sensor/synthetisch_sensoren.csv
case $NAME in
  A_basis) EV="" ;;
  G1_gnss) EV="100:fixoff;102:fixon;320:fixoff;380:fixon;700:fixoff;705:fixon" ;;
  P_pitot) EV="350:sensoren PitotValid false;380:sensoren PitotValid true;500:sensoren PitotValid false;503:sensoren PitotValid true" ;;
  P_mti)   EV="400:sensoren MtiPresent false;410:sensoren MtiPresent true" ;;
  *) echo "unbekanntes Szenario $NAME"; exit 2 ;;
esac
[ -f sd/sdkarte.img ] || bash sd/make_image.sh sd/sdkarte.img
mkdir -p ergebnis
bash ci/ereignis_symbole.sh
START=$(date +%s)
export GNSS_PROBE=5
bash ./lauf.sh "$NAME" 1040 "$EV" "$SENS"
DAUER=$(( $(date +%s) - START ))
L=laeufe/$NAME.log
{
  echo "szenario=$NAME wanduhr_s=$DAUER"
  grep -E "GNSS_EINSPEISUNG_FERTIG|Lesebloecke|AUSWERTUNG" "$L"
  grep PROBE "$L" | awk 'NR%2==1' | head -300
  echo "sat_fix_type=$(grep -A1 "^sat_fix_type" "$L" | tail -1)"
} | tee ergebnis/$NAME.txt
F=0
chk() { if [ "$2" = 0 ]; then echo "OK    $1"; else echo "FEHLT $1"; F=1; fi; }
chk "keine Fault-/Error-Handler"  $(grep -q "BusFault_Handler=0, Error_Handler=0, HardFault_Handler=0, MemManage_Handler=0, Reset_Handler=1, UsageFault_Handler=0" "$L"; echo $?)
chk "GNSS-Fix am Ende (sat_fix_type=1)" $(grep -A1 "^sat_fix_type" "$L" | grep -q '^0x01'; echo $?)
chk "NMEA-Einspeisung 10400"       $(grep -q "GNSS_EINSPEISUNG_FERTIG 10400" "$L"; echo $?)
TK=$(grep -o 'ticks=[0-9]*' "$L" | tail -1 | cut -d= -f2)
chk "Ticks ~ Simulationszeit (ticks=${TK:-0}, 1040000..1060000)" $([ "${TK:-0}" -ge 1040000 ] && [ "${TK:-0}" -le 1060000 ]; echo $?)
chk "kein offener Absturzbericht" $(grep -q "crashfile_ptr=0x0" "$L"; echo $?)
# Wirkung der Stoerung muss im Lauf sichtbar sein (PROBE alle 5 s): Szenario ohne Wirkung waere wertlos
case $NAME in
  G1_gnss) chk "Fixverlust sichtbar: sat_fix_type=0 bei t=370" $(grep -q "PROBE t=370 .*sat_fix_type=0" "$L"; echo $?)
           chk "Fix zurueck bei t=710" $(grep -q "PROBE t=710 .*sat_fix_type=1" "$L"; echo $?) ;;
  P_pitot) chk "Pitot-Ausfall sichtbar: system_state=0x20099 bei t=370" $(grep -q "PROBE t=370 system_state=0x20099" "$L"; echo $?)
           chk "Pitot zurueck bei t=500" $(grep -q "PROBE t=500 system_state=0x20299" "$L"; echo $?) ;;
  P_mti)   chk "MTi-Ausfall wirkt (system_state=0x20299 am Ende)" $(grep -q "AUSWERTUNG system_state=0x20299" "$L"; echo $?) ;;
esac
exit $F
