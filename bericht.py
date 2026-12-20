#!/usr/bin/env python3
"""Fasst laeufe/*.log zusammen. usage: bericht.py [ordner] -> stdout (Markdown)"""
import sys, os, re, glob
d = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser('~/renode/larus/laeufe')
print("| Lauf | fertig | virt. Zeit s | Ticks ms | Resets | Hard/Bus/Usage/MemFault | Error_Handler | Crashfile | SD-Blöcke (L/S) | Fix am Ende | system_state |")
print("|---|---|---|---|---|---|---|---|---|---|---|")
for f in sorted(glob.glob(d + '/*.log')):
    t = open(f, errors='replace').read()
    n = os.path.basename(f)[:-4]
    g = lambda p, default='?': (re.search(p, t) or [None, default])[1]
    z = g(r'zaehler: (.*)')
    zz = dict(re.findall(r'(\w+)=(\d+)', z)) if z != '?' else {}
    faults = '/'.join(zz.get(k, '?') for k in ('HardFault_Handler', 'BusFault_Handler', 'UsageFault_Handler', 'MemManage_Handler'))
    sd = re.search(r'Lesebloecke=(\d+) Schreibbloecke=(\d+)', t)
    fix = re.search(r'sat_fix_type \(1=Fix\):\s*\n0x(\w+)', t)
    print("| %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s |" % (
        n, 'ja' if 'fertig ' + n in t else 'NEIN', g(r'virtuelle_zeit_s=([\d.]+)'), g(r'ticks=(\d+)'), zz.get('Reset_Handler', '?'), faults,
        zz.get('Error_Handler', '?'), g(r'crashfile_ptr=(0x\w+)'), '%s/%s' % sd.groups() if sd else '?', fix.group(1) if fix else '?', g(r'system_state=(0x\w+)')))
