# RCC_CSR (0x74) nach einem Reset: Renodes RCC meldet immer PORRSTF/BORRSTF; die Firmware setzt dann reset_count zurueck.
# Hier: nach einem WWDG-/SYSRESETREQ-Reset die richtigen Flags melden (WWDGRSTF bzw. SFTRSTF + PINRSTF), bis die Firmware RMVF schreibt.
_z = {'cleared': -1}
def _w(monitor): return monitor.Machine['sysbus.wwdg']
def lesen(monitor, value):
    w = _w(monitor); n = w.ResetCount
    if n == 0 and _z['cleared'] != 0:
        return value                            # erster Start nach Einschalten: Originalwert (POR)
    if _z['cleared'] == n:
        return 0
    elif w.LastCause == 'SYSRESETREQ':
        return 0x14000000             # SFTRSTF | PINRSTF
    else:
        return 0x44000000             # WWDGRSTF | PINRSTF
def schreiben(monitor, value):
    if value & (1 << 24):
        _z['cleared'] = _w(monitor).ResetCount
