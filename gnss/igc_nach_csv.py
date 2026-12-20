#!/usr/bin/env python3
"""Wandelt eine lokale IGC-Datei in das Simulator-CSV (10 Hz, gleiche Spalten wie synthetisch.csv).
Aufruf: igc_nach_csv.py EINGABE.igc [AUSGABE.csv] [--von SEK] [--bis SEK]  (SEK = Sekunden seit erstem B-Satz)
Es wird nichts hochgeladen; nur lokal gelesen."""
import sys, os, argparse
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flugdaten as fd

DT = 0.1


def lesen(pfad):
    datum = "000000"
    recs = []
    for z in open(pfad, errors="replace"):
        if z.startswith("HFDTE"):
            d = z.strip().split(":")[-1] if ":" in z else z[5:11]
            datum = d[:6]
        if not z.startswith("B") or len(z) < 36:
            continue
        try:
            s = int(z[1:3]) * 3600 + int(z[3:5]) * 60 + int(z[5:7])
            lat = int(z[7:9]) + int(z[9:14]) / 60000.0
            if z[14] == "S": lat = -lat
            lon = int(z[15:18]) + int(z[18:23]) / 60000.0
            if z[23] == "W": lon = -lon
            if z[24] != "A":
                continue
            palt = int(z[25:30]); galt = int(z[30:35])
        except ValueError:
            continue
        recs.append((s, lat, lon, palt, galt))
    # Mitternachtsübergang
    for i in range(1, len(recs)):
        if recs[i][0] < recs[i - 1][0] - 3600:
            recs[i:] = [(r[0] + 86400,) + r[1:] for r in recs[i:]]
            break
    return datum, recs


def interp(xs, ys, x):
    pass


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("igc"); ap.add_argument("csv", nargs="?")
    ap.add_argument("--von", type=float, default=0.0)
    ap.add_argument("--bis", type=float, default=1e9)
    a = ap.parse_args()
    datum, recs = lesen(a.igc)
    if len(recs) < 10:
        sys.exit("zu wenige B-Sätze")
    t0 = recs[0][0]
    recs = [(r[0] - t0,) + r[1:] for r in recs]
    recs = [r for r in recs if a.von <= r[0] <= a.bis]
    ts = [r[0] for r in recs]
    # Auf 10 Hz linear interpolieren
    t, lat, lon, alt, palt = [], [], [], [], []
    j = 0
    x = ts[0]
    end = ts[-1]
    n = 0
    while x <= end + 1e-9:
        while j < len(ts) - 2 and ts[j + 1] < x:
            j += 1
        a0, a1 = recs[j], recs[j + 1]
        f = 0.0 if a1[0] == a0[0] else min(1.0, max(0.0, (x - a0[0]) / (a1[0] - a0[0])))
        t.append(round(n * DT, 2))
        lat.append(a0[1] + f * (a1[1] - a0[1]))
        lon.append(a0[2] + f * (a1[2] - a0[2]))
        palt.append(a0[3] + f * (a1[3] - a0[3]))
        alt.append(a0[4] + f * (a1[4] - a0[4]))
        n += 1
        x = ts[0] + n * DT
    rows = fd.ableiten(t, lat, lon, alt, ["igc"] * len(t), dt=DT, temp_boden=15.0, glatt_s=2.0)
    for r, p in zip(rows, palt):
        r["druck_hpa"] = fd.druck_aus_hoehe(p)
    d = datum
    start = "20%s-%s-%sT%02d:%02d:%02dZ" % (d[4:6], d[2:4], d[0:2], (t0 // 3600) % 24, (t0 // 60) % 60, t0 % 60)
    ziel = a.csv or os.path.join(os.path.dirname(os.path.abspath(__file__)), "fluege",
                                  os.path.splitext(os.path.basename(a.igc))[0] + ".csv")
    fd.csv_schreiben(ziel, rows, start, "IGC " + os.path.basename(a.igc) +
                     " (Temperatur/Staudruck/Lage abgeleitet, nicht gemessen)")
    print("%s: %d Zeilen, %.0f s, Start %s" % (ziel, len(rows), t[-1], start))


main()
