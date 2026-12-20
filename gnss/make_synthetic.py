#!/usr/bin/env python3
"""Erzeugt fluege/synthetisch.csv: Start (Flugplatz) -> Schleppflug -> Geradeausflug -> Thermik -> Landung.
Flugplatz fiktiv bei 48.0N 9.0E, Höhe 300 m, Bahn 090."""
import math, sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flugdaten as fd

DT = 0.1
R = fd.R_ERDE
lat0, lon0, h0 = 48.0, 9.0, 300.0


class Zustand:
    def __init__(s):
        s.n = 0.0; s.e = 0.0; s.h = h0; s.psi = math.radians(90.0)
        s.v = 0.0; s.sink = 0.0   # sink: Steigen +, m/s


def lauf():
    z = Zustand()
    t, lat, lon, alt, ph = [], [], [], [], []
    zeit = [0.0]

    def schritt(phase, v_soll, steigen_soll, psi_dot=0.0, tau_v=3.0, tau_h=2.0):
        z.v += (v_soll - z.v) * DT / tau_v
        z.sink += (steigen_soll - z.sink) * DT / tau_h
        z.psi += psi_dot * DT
        z.n += z.v * math.cos(z.psi) * DT
        z.e += z.v * math.sin(z.psi) * DT
        z.h += z.sink * DT
        t.append(zeit[0]); zeit[0] += DT
        lat.append(lat0 + math.degrees(z.n / R))
        lon.append(lon0 + math.degrees(z.e / (R * math.cos(math.radians(lat0)))))
        alt.append(z.h); ph.append(phase)

    def dauer(phase, sek, *a, **k):
        for _ in range(int(sek / DT)):
            schritt(phase, *a, **k)

    def bis_hoehe(phase, h_ziel, *a, **k):
        while z.h < h_ziel:
            schritt(phase, *a, **k)

    dauer("stand", 20.0, 0.0, 0.0)
    # Startrollen, dann Abheben bei ca. 20 m/s
    while z.v < 20.0:
        schritt("startlauf", 30.0, 0.0, tau_v=8.0)
    # Schleppflug: bis 500 m über Platz, leichte Rechtskurve
    while z.h < h0 + 500.0:
        schritt("schlepp", 30.0, 3.0, psi_dot=0.0, tau_h=3.0)
    dauer("ausklinken", 5.0, 28.0, 0.0, psi_dot=math.radians(-6.0))
    # Geradeaus, Gleitflug 100 km/h, Sinken 0.8
    dauer("gerade", 90.0, 28.0, -0.8)
    # Thermik: Kreisen 35 Grad Querneigung bei 24 m/s -> psi_dot = g tan(phi)/v
    pd = 9.80665 * math.tan(math.radians(35.0)) / 24.0
    dauer("thermik_einflug", 6.0, 24.0, 1.0, psi_dot=pd)
    dauer("thermik", 200.0, 24.0, 2.0, psi_dot=pd, tau_h=3.0)
    dauer("gerade", 120.0, 32.0, -0.9, psi_dot=0.0)
    # Landeanflug: Gegenanflug auf Westkurs? Wir drehen auf 270 (Gegenanflug), dann Queranflug, Endanflug 090
    soll = math.radians(270.0)
    while abs(((z.psi - soll + math.pi) % (2 * math.pi)) - math.pi) > 0.02:
        schritt("landeplatz_anflug", 30.0, -1.0, psi_dot=math.radians(8.0))
    dauer("landeplatz_anflug", 5.0, 30.0, -1.2)
    soll = math.radians(90.0)
    # Endanflug-Ausrichtung: auf Platz zu (Nord/Ost-Versatz ausgleichen ist hier nicht noetig, nur Demo)
    while abs(((z.psi - soll + math.pi) % (2 * math.pi)) - math.pi) > 0.02:
        schritt("landeplatz_anflug", 28.0, -1.5, psi_dot=math.radians(9.0))
    while z.h > h0 + 12.0:
        schritt("endanflug", 26.0, -2.0)
    while z.h > h0 + 0.3:
        schritt("abfangen", 22.0, -0.8 if z.h > h0 + 3 else -0.3, tau_h=1.0)
    z.h = h0; z.sink = 0.0
    while z.v > 0.5:
        schritt("auslauf", 0.0, 0.0, tau_v=6.0)
    dauer("stand", 15.0, 0.0, 0.0)
    return t, lat, lon, alt, ph


if __name__ == "__main__":
    t, lat, lon, alt, ph = lauf()
    rows = fd.ableiten(t, lat, lon, alt, ph, dt=DT)
    pfad = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fluege", "synthetisch.csv")
    fd.csv_schreiben(pfad, rows, "2026-06-20T10:00:00Z", "synthetisch (make_synthetic.py)")
    print("%s: %d Zeilen, %.0f s" % (pfad, len(rows), t[-1]))
