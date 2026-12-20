#!/usr/bin/env python3
"""Flug-CSV (gnss/fluege) -> Sensor-CSV fuer `sensoren LoadFlight`.
usage: flug_zu_sensoren.py ein.csv aus.csv [t0=12]   t0 = virtuelle Sekunde, in der der Flug beginnt (Boot + GNSS-Vorlauf)
Karosserie vorne-rechts-unten (CSV) -> MTi oben: (-x,y,-z), wie in sensoren/README.md.  Magnetfeld aus Kurs (yaw), 48 uT, Inklination 64 Grad, Missweisung 0."""
import sys, math
ein, aus = sys.argv[1], sys.argv[2]
t0 = float(sys.argv[3]) if len(sys.argv) > 3 else 12.0
rows = [l.rstrip().split(',') for l in open(ein) if l.strip() and not l.startswith('#')]
kopf, rows = rows[0], rows[1:]
ix = {n: i for i, n in enumerate(kopf)}
B, inc = 48.0, math.radians(64.0)
bh, bz = B*math.cos(inc), B*math.sin(inc)      # horizontal (Nord), vertikal (unten)
with open(aus, 'w') as f:
    f.write('t,StaticPressurePa,TemperatureC,DynamicPressurePa,AccX,AccY,AccZ,GyroX,GyroY,GyroZ,MagX,MagY,MagZ\n')
    for r in rows:
        g = lambda n: float(r[ix[n]])
        yaw, pitch, roll = (math.radians(g(n)) for n in ('yaw_deg', 'pitch_deg', 'roll_deg'))
        # Erdfeld (N,E,D) -> Karosserie (vorne,rechts,unten)
        mn, me, md = bh, 0.0, bz
        cy, sy, cp, sp, cr, sr = math.cos(yaw), math.sin(yaw), math.cos(pitch), math.sin(pitch), math.cos(roll), math.sin(roll)
        x1, y1 = cy*mn + sy*me, -sy*mn + cy*me
        x2, z2 = cp*x1 - sp*md, sp*x1 + cp*md
        y3, z3 = cr*y1 + sr*z2, -sr*y1 + cr*z2
        mx, my, mz = x2, y3, z3
        f.write(','.join('%.6g' % v for v in (g('t_s') + t0, g('druck_hpa')*100.0, g('temp_c'), g('staudruck_pa'),
                -g('ax'), g('ay'), -g('az'), -g('gx'), g('gy'), -g('gz'), -mx, my, -mz)) + '\n')
