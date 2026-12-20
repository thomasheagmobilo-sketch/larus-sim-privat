# Laeuft in Renode (include @...). Prueft: Fix gesetzt, Position/Geschwindigkeit/Zeit uebernommen, Fix-Verlust, Wiedergewinn.
import os, sys, struct
sys.path.insert(0, "/Volumes/Arbeit/bau/renode_sim/larus/gnss")
import gnss_feed

gnss_feed.init(monitor)
bus = monitor.Machine.SystemBus
sym = gnss_feed.symbole()
CSV = "/Volumes/Arbeit/bau/renode_sim/larus/gnss/fluege/synthetisch.csv"
meta, rows = gnss_feed.csv_lesen(CSV)
C = sym["ADR_COORDINATES"]


def f32(a):
    return struct.unpack("<f", struct.pack("<I", int(bus.ReadDoubleWord(a))))[0]


def f64(a):
    return struct.unpack("<d", struct.pack("<II", int(bus.ReadDoubleWord(a)), int(bus.ReadDoubleWord(a + 4))))[0]


def lies():
    return {"fix": bus.ReadByte(sym["ADR_SAT_FIX_TYPE"]), "sats": bus.ReadByte(sym["ADR_SATS"]),
            "lat": f64(C), "lon": f64(C + 8), "alt": f32(C + 16), "vn": f32(C + 20), "ve": f32(C + 24),
            "vd": f32(C + 28), "jahr": bus.ReadByte(C + 36), "monat": bus.ReadByte(C + 37),
            "tag": bus.ReadByte(C + 38), "std": bus.ReadByte(C + 39), "min": bus.ReadByte(C + 40),
            "sek": bus.ReadByte(C + 41)}


fehler = []


def pruefe(name, ok):
    print("PRUEFUNG %s: %s" % (name, "OK" if ok else "FEHLER"))
    if not ok:
        fehler.append(name)


START = 60.0  # Sekunde in der CSV (Schleppflug)
gnss_feed.fahren(monitor, CSV, "m9n", 4.0, 1.0, START)
w = lies()
print("WERTE nach 4 s Einspeisung:", w)
r = rows[int(round((START + 3.9) / 0.1))]
pruefe("SAT_FIX gesetzt (sat_fix_type bit0)", (w["fix"] & 1) == 1)
pruefe("Satellitenzahl 14", w["sats"] == 14)
pruefe("Breite stimmt (<1e-5 Grad)", abs(w["lat"] - r["lat_deg"]) < 1e-5)
pruefe("Laenge stimmt (<1e-5 Grad)", abs(w["lon"] - r["lon_deg"]) < 1e-5)
pruefe("Hoehe MSL stimmt (<1 m)", abs(w["alt"] - r["alt_m"]) < 1.0)
pruefe("Geschwindigkeit Ost ~ Fluggeschwindigkeit (Kurs 90 Grad, <0,5 m/s)", abs(w["ve"] - r["gs_mps"]) < 0.5 and abs(w["vn"]) < 0.5)
pruefe("Steigen aus NED-Down (vd ~ -3 m/s)", abs(w["vd"] + r["vario_mps"]) < 0.3)
pruefe("UTC-Datum 20.06.26", (w["jahr"], w["monat"], w["tag"]) == (26, 6, 20))
pruefe("UTC-Uhrzeit 10:01:0x", (w["std"], w["min"]) == (10, 1) and 0 <= w["sek"] <= 5)

# Fix-Verlust: PVT mit fix_type=0 / flags=0 -> Firmware muss Fix zuruecknehmen
gnss_feed.fahren(monitor, CSV, "m9n", 2.0, 0.0, START + 4.0, fix_ab=1e9, warten=False)
w = lies()
print("WERTE nach Fix-Verlust:", w)
pruefe("Fix-Verlust erkannt (sat_fix_type = 0)", w["fix"] == 0)

# Fix zurueck
gnss_feed.fahren(monitor, CSV, "m9n", 2.0, 0.0, START + 6.0, warten=False)
w = lies()
print("WERTE nach Fix-Rueckkehr:", w)
pruefe("Fix wieder da", (w["fix"] & 1) == 1 and w["sats"] == 14)

print("GNSS_TEST_ENDE fehler=%d" % len(fehler))
