#!/bin/bash
# Automatischer SD-Karten-Test fuer den Larus-Simulator (Renode). Exit 0 = alles ok, 1 = Fehler.
# Aufruf: sd_test.sh [simulierte_Sekunden (Standard 45)]
# Ablauf: frisches Image -> Renode mit sd_start.resc -> Firmware laeuft -> GNSS-Fix wird kuenstlich gesetzt
#         (Hook in der Warteschleife des uSD-Tasks) -> Pruefung von Firmware-Zustand UND Image-Inhalt.
# Umgebung: STRICT_LRSX=1 verlangt zusaetzlich eine .lrsx-Datei im Image (geht erst, wenn der Communicator-Task laeuft).
HIER="$(cd "$(dirname "$0")" && pwd)"
RENODE=/home/thomas/renode/renode_1.17.1-portable/renode
ELF=/Volumes/Arbeit/bau/renode_sim/larus/firmware/larus.elf
SEKUNDEN="${1:-45}"
WORK="$(mktemp -d /tmp/sdtest.XXXXXX)"
IMG="$WORK/karte.img"
LOG="$WORK/renode.log"
FEHLER=0
ok()   { echo "  [ OK ] $*"; }
fail() { echo "  [FAIL] $*"; FEHLER=1; }
info() { echo "  [info] $*"; }

for f in "$RENODE" "$ELF"; do [ -e "$f" ] || { echo "fehlt: $f"; exit 1; }; done
command -v arm-none-eabi-nm >/dev/null && command -v arm-none-eabi-objdump >/dev/null || { echo "arm-none-eabi-nm/objdump fehlt"; exit 1; }
command -v mdir >/dev/null && command -v mformat >/dev/null || { echo "mtools fehlt"; exit 1; }

# --- Adressen aus dem ELF (damit der Test mit anderen Firmware-Staenden funktioniert)
sym() { arm-none-eabi-nm -C "$ELF" | awk -v n="$1" '{ s=$0; sub(/^[0-9a-f]+ . /,"",s); if (s==n) { print $1; exit } }'; }
COORD=$(sym coordinates); MOUNTED=$(sym sd_card_mounted); FLEXOPEN=$(sym "flexible_log_file_implementation_t::open(char*)")
RUNN=$(sym "uSD_handler_runnable(void*)")
LOOP=$(arm-none-eabi-objdump -d -C --disassemble='uSD_handler_runnable(void*)' "$ELF" | awk '/ldrb.w\tr3, \[r3, #43\]/ { sub(":","",$1); print $1; exit }')
if [ -z "$COORD" ] || [ -z "$MOUNTED" ] || [ -z "$FLEXOPEN" ] || [ -z "$LOOP" ]; then
  echo "Symbole nicht gefunden (coordinates=$COORD sd_card_mounted=$MOUNTED flex_open=$FLEXOPEN loop=$LOOP)"; exit 1; fi
LOOPHOOK=$(printf '0x%x' $((0x$LOOP - 2)))   # die ldr-Anweisung davor (Blockanfang)
FIXADR=$(printf '0x%x' $((0x$COORD + 43)))    # D_GNSS_coordinates_t.sat_fix_type
YEAR=$(printf '0x%x' $((0x$COORD + 36)))
MOUNTADR=$(printf '0x%x' $((0x$MOUNTED)))

echo "== SD-Test: Image $IMG, $SEKUNDEN s simuliert"
"$HIER/make_image.sh" "$IMG" 256 || { echo "Image-Erzeugung fehlgeschlagen"; exit 1; }
mdir -i "$IMG" :: >/dev/null 2>&1 && ok "frisches FAT32-Image (256 MB) mit logger/ und larus_sensor_config.ini" || fail "Image nicht lesbar"

cat > "$WORK/test.resc" <<RESC
\$sd_image = "$IMG"
include @$HIER/sd_start.resc
cpu AddHook $LOOPHOOK "print 'SDTEST_FIXHOOK'; b=self.Bus; b.WriteByte($FIXADR, 1); b.WriteByte($YEAR,26); b.WriteByte($YEAR+1,12); b.WriteByte($YEAR+2,17); b.WriteByte($YEAR+3,13)"
cpu AddHook 0x$FLEXOPEN "print 'SDTEST_FLEXOPEN'"
cpu AddHook 0x$RUNN "print 'SDTEST_USDTASK'"
emulation RunFor "00:00:$(printf '%02d' $SEKUNDEN)"
print "SDTEST_MOUNTED"
sysbus ReadByte $MOUNTADR
print "SDTEST_STAT"
sdio Statistik
quit
RESC

timeout $((SEKUNDEN*4+120)) "$RENODE" --disable-xwt --console "$WORK/test.resc" > "$LOG" 2>&1
RC=$?
sed -i 's/\x1b\[[0-9;]*m//g' "$LOG"
[ $RC -eq 0 ] && ok "Renode lief durch (Exit 0)" || fail "Renode Exit-Code $RC (Timeout/Fehler), Log: $LOG"
grep -E "error executing|Error E[0-9]+|Unhandled exception" "$LOG" | head -3 | while read l; do fail "Renode-Meldung: $l"; done

grep -q SDTEST_USDTASK "$LOG" && ok "uSD-Task der Firmware gestartet" || fail "uSD-Task nie gestartet"
M=$(grep -A1 "^SDTEST_MOUNTED" "$LOG" | tail -1 | tr -d '\r')
[ "$M" = "0x01" ] && ok "Firmware meldet sd_card_mounted = 1 (Karte erkannt, f_mount + Verzeichniszugriff ok)" || fail "sd_card_mounted = '$M' (erwartet 0x01)"
STAT=$(grep -A1 "^SDTEST_STAT" "$LOG" | tail -1)
LB=$(echo "$STAT" | sed -n 's/.*Lesebloecke=\([0-9]*\).*/\1/p'); WB=$(echo "$STAT" | sed -n 's/.*Schreibbloecke=\([0-9]*\).*/\1/p')
[ "${LB:-0}" -ge 3 ] && ok "SDIO: $LB Sektoren gelesen ($STAT)" || fail "zu wenige Lesezugriffe: '$STAT'"
[ "${WB:-0}" -ge 1 ] && ok "SDIO: $WB Sektor(en) geschrieben" || fail "kein Schreibzugriff auf die Karte: '$STAT'"
grep -q SDTEST_FIXHOOK "$LOG" && ok "uSD-Task wartete auf GNSS-Fix, Fix wurde gesetzt" || fail "Warteschleife auf GNSS-Fix nie erreicht"
grep -q SDTEST_FLEXOPEN "$LOG" && ok "Logger startet nach Fix: flexible_log_file open() aufgerufen (.lrsx-Datei geoeffnet)" || fail "Logger-Datei wurde nicht geoeffnet"
grep -q "CRASHDUMP\|HardFault" "$LOG" && fail "Firmware-Absturz im Log"

# --- Image-Inhalt von aussen pruefen
ROOT=$(mdir -i "$IMG" :: 2>&1)
echo "$ROOT" | grep -qi "larus_sensor_config.ini.used" && ok "Image: larus_sensor_config.ini wurde gelesen und zu .ini.used umbenannt (Lesen+Schreiben bewiesen)" || fail "Image: .ini.used fehlt"
echo "$ROOT" | grep -qi "larus_sensor_config.ini " && fail "Image: alte .ini noch da"
mdir -i "$IMG" ::logger >/dev/null 2>&1 && ok "Image: Ordner logger vorhanden, Dateisystem lesbar (mdir)" || fail "Image: logger nicht lesbar"
LRSX=$(mdir -i "$IMG" ::logger 2>/dev/null | grep -ci "\.lrsx\|LRS ")
if [ "$LRSX" -ge 1 ]; then ok "Image: .lrsx-Logdatei vorhanden"; elif [ "${STRICT_LRSX:-0}" = 1 ]; then fail "Image: keine .lrsx-Datei (STRICT_LRSX=1)"; else info "keine .lrsx im Image sichtbar (erwartet: der Communicator-Task laeuft ohne Sensoren nicht und ruft sync_logger() nie auf; Datei wird erst beim ersten Sync angelegt)"; fi

echo "== Log: $LOG   Image: $IMG"
if [ $FEHLER -eq 0 ]; then echo "ERGEBNIS: BESTANDEN"; exit 0; else echo "ERGEBNIS: FEHLGESCHLAGEN"; exit 1; fi
