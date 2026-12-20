#!/bin/bash
# Sensor-Test fuer den Larus-Simulator (Renode). Exit-Code 0 = alle Pruefungen bestanden, 1 = Fehler.
# Aufruf: ./sensor_test.sh [ELF-Datei]
HIER="$(cd "$(dirname "$0")" && pwd)"
ELF="${1:-/Volumes/Arbeit/bau/renode_sim/larus/firmware/larus.elf}"
RENODE="${RENODE:-$HIER/../../renode_1.17.1-portable/renode}"
OUT="$HIER/ausgabe"
mkdir -p "$OUT"

sym() { arm-none-eabi-nm "$ELF" | awk -v n="$1" '$3==n {print "0x"$1; exit}'; }
SS=$(sym system_state); OBS=$(sym observations)
RST=$(sym Reset_Handler); HF=$(sym HardFault_Handler); EH=$(sym Error_Handler)
if [ -z "$SS" ] || [ -z "$OBS" ] || [ -z "$RST" ]; then echo "FEHLER: Symbole im ELF nicht gefunden"; exit 1; fi
off() { printf "0x%x" $(( OBS + $1 )); }

# Werte-Datei fuer den Dateitest
printf '# Testwerte\nStaticPressurePa=85000\nTemperatureC=5\n' > "$OUT/werte_test.txt"

dump() {  # $1 = Marke
  echo "print \"MARK $1\""
  echo "sysbus ReadDoubleWord $SS"
  for o in 0 4 8 12 16 20 24 28 32 36 40 44 48; do echo "sysbus ReadDoubleWord $(off $o)"; done
}
{
echo 'include @'"$HIER"'/lauf_sensoren.resc'
echo 'logLevel 3'
echo "cpu AddHook $RST \"self.ErrorLog('HOOK_RESET')\""
echo "cpu AddHook $HF \"self.ErrorLog('HOOK_HARDFAULT')\""
echo "cpu AddHook $EH \"self.ErrorLog('HOOK_ERRORHANDLER')\""
echo 'emulation RunFor "00:00:08"'
dump A
echo 'print "MARK CTRL"'; echo 'sysbus.spi1.mti1 ControlMessages'; echo 'sysbus.spi1.mti1 MeasurementFrames'
echo 'print "MARK DWT"'; echo 'sysbus ReadDoubleWord 0xE0001000'; echo 'sysbus ReadDoubleWord 0xE0001004'
echo 'emulation RunFor "00:00:00.5"'; echo 'sysbus ReadDoubleWord 0xE0001004'
echo 'sensoren StaticPressurePa 90000'; echo 'sensoren TemperatureC 25'; echo 'sensoren DynamicPressurePa 300'
echo 'sensoren SupplyVoltage 13.5'; echo 'sensoren AccX 1.0'; echo 'sensoren GyroZ 0.1'; echo 'sensoren SetHeading 90'
echo 'emulation RunFor "00:00:01"'
dump B
echo 'sensoren PitotValid false'; echo 'emulation RunFor "00:00:01.5"'; dump C_pitot_aus
echo 'sensoren PitotValid true'; echo 'emulation RunFor "00:00:01"'; dump D_pitot_an
echo 'sensoren MtiPresent false'; echo 'emulation RunFor "00:00:02"'; dump G_mti_aus
echo 'sensoren MtiPresent true'; echo 'emulation RunFor "00:00:10"'; dump H_mti_an
echo "sensoren ValueFile @$OUT/werte_test.txt"; echo 'emulation RunFor "00:00:01"'; dump I_datei
echo 'print "MARK END"'
echo 'quit'
} > "$OUT/sensor_test.resc"

timeout 500 "$RENODE" --disable-xwt --console "$OUT/sensor_test.resc" > "$OUT/sensor_test_roh.txt" 2>&1
sed 's/\x1b\[[0-9;]*m//g' "$OUT/sensor_test_roh.txt" > "$OUT/sensor_test_log.txt"

python3 -I - "$OUT/sensor_test_log.txt" <<'PY'
import sys, re, struct
lines = open(sys.argv[1], errors='replace').read().splitlines()
marks = {}; cur = None; order = []
for l in lines:
    m = re.match(r'^MARK (\S+)', l.strip())
    if m: cur = m.group(1); marks[cur] = []; order.append(cur); continue
    if cur and re.match(r'^0x[0-9A-Fa-f]+$', l.strip()): marks[cur].append(int(l.strip(), 16))
resets = sum('HOOK_RESET' in l for l in lines)
hf = sum('HOOK_HARDFAULT' in l for l in lines)
eh = sum('HOOK_ERRORHANDLER' in l for l in lines)
ok = True
def check(name, cond, info=''):
    global ok
    print(('  OK     ' if cond else '  FEHLER ') + name + (('  [' + info + ']') if info else ''))
    if not cond: ok = False
def f(u): return struct.unpack('<f', struct.pack('<I', u))[0]
def sect(k):
    v = marks.get(k)
    if not v or len(v) < 14: return None
    ss = v[0]; fl = [f(x) for x in v[1:14]]
    return ss, fl   # acc3 gyro3 mag3 pitot static temp supply
MTI, MS, PIT, ERR = 0x10, 0x80, 0x200, 0x20000
print('Larus-Sensortest (Renode)')
check('Programm laeuft bis zum Ende', 'END' in marks)
check('keine Reset-Schleife (Reset_Handler 1x beim Start)', resets == 1, 'Resets=%d' % resets)
check('kein HardFault / Error_Handler', hf == 0 and eh == 0, 'HardFault=%d Error_Handler=%d' % (hf, eh))
a = sect('A')
if not a: check('Messwerte Abschnitt A gelesen', False)
else:
    ss, v = a
    check('Systemzustand: MTi verfuegbar', ss & MTI, hex(ss))
    check('Systemzustand: MS5611 (statischer Druck) verfuegbar', ss & MS, hex(ss))
    check('Systemzustand: Pitot verfuegbar', ss & PIT, hex(ss))
    check('Systemzustand: kein SYSTEM_ERROR-Flag', not ss & ERR, hex(ss))
    check('statischer Druck 95500 Pa', abs(v[10] - 95500) < 2, '%.1f' % v[10])
    check('Temperatur 15 C', abs(v[11] - 15.0) < 0.1, '%.2f' % v[11])
    check('Staudruck ~0 Pa', abs(v[9]) < 1.0, '%.2f' % v[9])
    check('Beschleunigung Z = 1 g (Firmware-Wert -9.807)', abs(v[2] + 9.80665) < 0.01 and abs(v[0]) < 0.01 and abs(v[1]) < 0.01, '%.3f %.3f %.3f' % tuple(v[0:3]))
    check('Drehrate 0', all(abs(x) < 1e-6 for x in v[3:6]))
    mag = (v[6]**2 + v[7]**2 + v[8]**2) ** 0.5
    check('Magnetfeld Betrag 1.0 a.u. (=48 uT)', abs(mag - 1.0) < 0.01, '%.3f' % mag)
    check('Versorgungsspannung 12 V', abs(v[12] - 12.0) < 0.05, '%.2f' % v[12])
c = marks.get('CTRL')
if c and len(c) >= 2:
    check('MTi: nur eine Initialisierung (2 Steuernachrichten)', c[0] == 2, 'Steuernachrichten=%d' % c[0])
    check('MTi: Messrahmen laufen (>=500 in 8 s)', c[1] >= 500, 'Rahmen=%d' % c[1])
else: check('MTi-Zaehler gelesen', False)
d = marks.get('DWT')
if d and len(d) >= 3:
    dt = (d[2] - d[1]) & 0xFFFFFFFF
    check('DWT: Zykluszaehler laeuft (0.5 s = ~84 Mio. Zyklen)', 80e6 < dt < 90e6, 'Delta=%d' % dt)
    check('DWT: CYCCNTENA gesetzt, NOCYCCNT=0', (d[0] & 1) and not d[0] & (1 << 25), hex(d[0]))
else: check('DWT gelesen', False)
b = sect('B')
if b:
    ss, v = b
    check('Laufzeit: statischer Druck 90000 Pa', abs(v[10] - 90000) < 2, '%.1f' % v[10])
    check('Laufzeit: Temperatur 25 C', abs(v[11] - 25) < 0.1, '%.2f' % v[11])
    check('Laufzeit: Staudruck 300 Pa', abs(v[9] - 300) < 1.0, '%.2f' % v[9])
    check('Laufzeit: Versorgung 13.5 V', abs(v[12] - 13.5) < 0.05, '%.2f' % v[12])
    check('Laufzeit: AccX (Firmware = -1.0)', abs(v[0] + 1.0) < 0.01, '%.3f' % v[0])
    check('Laufzeit: Drehrate Z (Firmware = -0.1)', abs(v[5] + 0.1) < 0.005, '%.4f' % v[5])
    check('Laufzeit: Kurs 90 Grad aendert Magnetfeld (Y != 0)', abs(v[7]) > 0.3, '%.3f' % v[7])
else: check('Abschnitt B gelesen', False)
def flag(k, bit, want, text):
    s = sect(k)
    if not s: check(text + ' (nicht gelesen)', False); return
    check(text, bool(s[0] & bit) == want, hex(s[0]))
flag('C_pitot_aus', PIT, False, 'Ausfall: Pitot-Flag faellt bei Fehlerbits')
flag('D_pitot_an', PIT, True, 'Erholung: Pitot-Flag kommt zurueck')
flag('G_mti_aus', MTI, False, 'Ausfall: MTi-Flag faellt')
flag('H_mti_an', MTI, True, 'Erholung: MTi-Flag kommt zurueck')
i = sect('I_datei')
if i:
    check('Werte-Datei: Druck 85000 Pa', abs(i[1][10] - 85000) < 2, '%.1f' % i[1][10])
    check('Werte-Datei: Temperatur 5 C', abs(i[1][11] - 5) < 0.1, '%.2f' % i[1][11])
else: check('Abschnitt I gelesen', False)
print('ERGEBNIS: ' + ('BESTANDEN' if ok else 'DURCHGEFALLEN'))
sys.exit(0 if ok else 1)
PY
exit $?
