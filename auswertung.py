# Zaehler und Bericht fuer Simulatorlaeufe (IronPython in Renode)
import subprocess, os
ELF = os.environ.get('LARUS_ELF', '/Volumes/Arbeit/bau/renode_sim/larus/firmware/larus.elf')
_z = {}
_sym = {}

def symbole():
    nm = os.path.join(os.path.dirname(os.path.abspath(__file__)) if '__file__' in globals() else '/Volumes/Arbeit/bau/renode_sim/larus', 'symbole.nm')
    for z in open(nm).read().splitlines():
        t = z.split()
        if len(t) == 3:
            _sym[t[2]] = int(t[0], 16)

def installieren(monitor):
    symbole()
    cpu = monitor.Machine["sysbus.cpu"]
    for name in ('Reset_Handler', 'HardFault_Handler', 'MemManage_Handler', 'BusFault_Handler', 'UsageFault_Handler',
                 'Error_Handler', 'reset_by_watchdog', 'write_crash_dump', 'vApplicationStackOverflowHook'):
        if name in _sym:
            _z[name] = 0
            adr = _sym[name] & ~1
            cpu.AddHook(adr, _haken(name))

def _haken(name):
    def f(pc, size):
        _z[name] += 1
    return f

def lesen(monitor, name, breite=4):
    bus = monitor.Machine.SystemBus
    a = _sym[name]
    return bus.ReadDoubleWord(a) if breite == 4 else bus.ReadByte(a)

def bericht(monitor):
    bus = monitor.Machine.SystemBus
    print("AUSWERTUNG zaehler: " + ", ".join("%s=%d" % (k, v) for k, v in sorted(_z.items())))
    if 'system_state' in _sym:
        print("AUSWERTUNG system_state=0x%X" % bus.ReadDoubleWord(_sym['system_state']))
    if 'crashfile' in _sym:
        print("AUSWERTUNG crashfile_ptr=0x%X" % bus.ReadDoubleWord(_sym['crashfile']))

    if 'xTickCount' in _sym:
        print("AUSWERTUNG ticks=%d (1 Tick = 1 ms Firmware-Zeit)" % bus.ReadDoubleWord(_sym['xTickCount']))
    print("AUSWERTUNG pc=0x%X" % monitor.Machine["sysbus.cpu"].PC.RawValue)
    print("AUSWERTUNG virtuelle_zeit_s=%.1f" % monitor.Machine.LocalTimeSource.ElapsedVirtualTime.TotalSeconds)


def probe(monitor, t):
    bus = monitor.Machine.SystemBus
    st = bus.ReadDoubleWord(_sym['system_state']) if 'system_state' in _sym else -1
    tk = bus.ReadDoubleWord(_sym['xTickCount']) if 'xTickCount' in _sym else -1
    fx = bus.ReadByte(_sym['coordinates'] + 43) if 'coordinates' in _sym else -1
    print("PROBE t=%.0f system_state=0x%X sat_fix_type=%d ticks=%d" % (t, st, fx, tk))
