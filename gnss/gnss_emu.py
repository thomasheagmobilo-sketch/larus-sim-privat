#!/usr/bin/env python3
"""GNSS-Emulator (u-blox UBX) fuer den Larus-Simulator. Nur Standardbibliothek.

Betriebsarten
  1) socket : TCP-Server (Standard Port 4001) fuer Renodes Socket-Terminal
       emulation CreateServerSocketTerminal 4001 "gnss"
       connector Connect sysbus.usart3 gnss
     Der Emulator quittiert Konfigurationsbefehle der Firmware (UBX-CFG-* -> UBX-ACK-ACK, MON-VER-Abfrage) und
     sendet zyklisch UBX-NAV-PVT (+ Heading-Satz bei --modus f9p/x20d) im Takt der WANDUHR (--hz, Standard 10).
     ACHTUNG: Renode laeuft nicht zwingend in Echtzeit; fuer exakt virtuelle Zeit gnss_einspeisen.resc nutzen.
  2) datei  : schreibt den kompletten UBX-Strom (ein Rahmen je Zeitschritt) in eine Binaerdatei (zum Pruefen/Abspielen).
  3) pruefen: liest eine UBX-Datei und listet die Rahmen mit Pruefsumme.
"""
import argparse, datetime, math, os, socket, sys, time

HIER = os.path.dirname(os.path.abspath(__file__))
os.environ.setdefault("GNSS_DIR", HIER)
sys.path.insert(0, HIER)
import gnss_ubx as ubx
import gnss_feed as feed


def strom(csv, modus, start=0.0, sekunden=None):
    meta, rows = feed.csv_lesen(csv)
    t0 = feed.utc_start(meta)
    for r in rows:
        if r["t_s"] < start:
            continue
        if sekunden is not None and r["t_s"] > start + sekunden:
            break
        yield r["t_s"], feed.frames_fuer(r, t0 + datetime.timedelta(seconds=r["t_s"]), modus)


def socket_modus(a):
    srv = socket.socket()
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("127.0.0.1", a.port))
    srv.listen(1)
    print("GNSS-Emulator wartet auf Renode (Port %d) ..." % a.port, flush=True)
    c, _ = srv.accept()
    c.setblocking(False)
    print("verbunden", flush=True)
    p = ubx.UbxParser()
    gen = strom(a.csv, a.modus, a.start)
    naechster = time.time()
    while True:
        try:
            d = c.recv(4096)
            if not d:
                break
            for kl, ident, nutz in p.fuettern(d):
                ant = ubx.antwort_auf(kl, ident, nutz)
                print("von Firmware: UBX %02x %02x (%d Byte)%s" % (kl, ident, len(nutz), " -> Antwort" if ant else ""), flush=True)
                if ant:
                    c.sendall(bytes(ant))
        except BlockingIOError:
            pass
        if time.time() >= naechster:
            try:
                _, f = next(gen)
            except StopIteration:
                gen = strom(a.csv, a.modus, a.start)
                continue
            try:
                c.sendall(bytes(f))
            except BlockingIOError:
                pass
            naechster += 1.0 / a.hz
        time.sleep(0.002)


def datei_modus(a):
    n = 0
    with open(a.aus, "wb") as f:
        for _, fr in strom(a.csv, a.modus, a.start, a.sekunden):
            f.write(bytes(fr))
            n += 1
    print("%s: %d Zeitschritte" % (a.aus, n))


def pruefen_modus(a):
    p = ubx.UbxParser()
    z = {}
    for kl, ident, nutz in p.fuettern(open(a.aus, "rb").read()):
        z[(kl, ident)] = z.get((kl, ident), 0) + 1
    print("Rahmen (Klasse, ID): Anzahl", {"%02x %02x" % k: v for k, v in z.items()}, "fremde Bytes:", p.fremd)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("betrieb", choices=["socket", "datei", "pruefen"])
    ap.add_argument("--csv", default=os.path.join(HIER, "fluege", "synthetisch.csv"))
    ap.add_argument("--modus", default="m9n", choices=["m9n", "f9p", "x20d"])
    ap.add_argument("--port", type=int, default=4001)
    ap.add_argument("--hz", type=float, default=10.0)
    ap.add_argument("--start", type=float, default=0.0)
    ap.add_argument("--sekunden", type=float, default=60.0)
    ap.add_argument("--aus", default="/tmp/gnss_strom.ubx")
    a = ap.parse_args()
    {"socket": socket_modus, "datei": datei_modus, "pruefen": pruefen_modus}[a.betrieb](a)


main()
