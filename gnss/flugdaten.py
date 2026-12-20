"""Gemeinsame Routinen: aus Position/Höhe/Zeit alle CSV-Spalten ableiten und CSV schreiben/lesen.
Nur Standardbibliothek. Koordinatensystem Körper: x vorn, y rechts, z unten (wie Larus, NED/FRD)."""
import math

G = 9.80665
R_ERDE = 6371000.0
SPALTEN = ["t_s", "lat_deg", "lon_deg", "alt_m", "gs_mps", "track_deg", "vario_mps",
           "druck_hpa", "temp_c", "staudruck_pa", "ax", "ay", "az", "gx", "gy", "gz",
           "roll_deg", "pitch_deg", "yaw_deg", "phase"]


def druck_aus_hoehe(h):
    """ICAO-Standardatmosphäre, Höhe m -> hPa (QNH 1013.25)."""
    return 1013.25 * (1.0 - h / 44330.77) ** 5.255876


def hoehe_aus_druck(p):
    return 44330.77 * (1.0 - (p / 1013.25) ** (1.0 / 5.255876))


def dichte(h, temp_c):
    p = druck_aus_hoehe(h) * 100.0
    return p / (287.05 * (temp_c + 273.15))


def glaetten(x, n):
    """Gleitender Mittelwert (zentriert), n ungerade."""
    if n <= 1:
        return list(x)
    h = n // 2
    out = []
    N = len(x)
    s = 0.0
    for i in range(N):
        a = max(0, i - h)
        b = min(N, i + h + 1)
        out.append(sum(x[a:b]) / float(b - a))
    return out


def ableitung(x, dt):
    N = len(x)
    out = [0.0] * N
    for i in range(N):
        a = max(0, i - 1)
        b = min(N - 1, i + 1)
        out[i] = (x[b] - x[a]) / ((b - a) * dt) if b > a else 0.0
    return out


def winkel_diff(a):
    """Folge von Winkeln (rad) entfalten."""
    out = [a[0]]
    for v in a[1:]:
        d = v - out[-1]
        while d > math.pi:
            d -= 2 * math.pi
        while d < -math.pi:
            d += 2 * math.pi
        out.append(out[-1] + d)
    return out


def ableiten(t, lat, lon, alt, phasen, dt=0.1, temp_boden=20.0, glatt_s=1.0):
    """Aus t/lat/lon/alt (10 Hz) alle anderen Spalten berechnen. Gibt Liste von Dicts."""
    N = len(t)
    la0 = lat[0]
    cl = math.cos(math.radians(la0))
    # lokale Ebene (Nord/Ost in m)
    nord = [math.radians(la - la0) * R_ERDE for la in lat]
    ost = [math.radians(lo - lon[0]) * R_ERDE * cl for lo in lon]
    n_g = int(round(glatt_s / dt)) | 1
    nord_s = glaetten(nord, n_g)
    ost_s = glaetten(ost, n_g)
    alt_s = glaetten(alt, n_g)
    vn = ableitung(nord_s, dt)
    ve = ableitung(ost_s, dt)
    vd = [-v for v in ableitung(alt_s, dt)]
    vn = glaetten(vn, n_g)
    ve = glaetten(ve, n_g)
    vd = glaetten(vd, n_g)
    gs = [math.hypot(a, b) for a, b in zip(vn, ve)]
    # Kurs: bei Stillstand letzten Wert halten
    kurs = []
    last = 0.0
    for a, b, g in zip(vn, ve, gs):
        if g > 1.0:
            last = math.atan2(b, a)
            break
    for a, b, g in zip(vn, ve, gs):
        if g > 1.0:
            last = math.atan2(b, a)
        kurs.append(last)
    kurs = winkel_diff(kurs)
    kurs = glaetten(kurs, n_g)
    psi_dot = glaetten(ableitung(kurs, dt), n_g)
    # Beschleunigung im Nord/Ost/Unten-System
    an = glaetten(ableitung(vn, dt), n_g)
    ae = glaetten(ableitung(ve, dt), n_g)
    ad = glaetten(ableitung(vd, dt), n_g)
    # Lage
    roll, pitch = [], []
    for i in range(N):
        v = max(gs[i], 1.0)
        if gs[i] < 5.0:
            roll.append(0.0)
            pitch.append(0.0)
            continue
        r = math.atan(v * psi_dot[i] / G)
        r = max(-1.2, min(1.2, r))
        gam = math.atan2(-vd[i], v)  # Bahnwinkel (steigen +)
        p = gam + math.radians(3.0)   # Anstellwinkel ca. 3 Grad
        roll.append(r)
        pitch.append(p)
    roll = glaetten(roll, n_g)
    pitch = glaetten(pitch, n_g)
    rd = glaetten(ableitung(roll, dt), n_g)
    pd = glaetten(ableitung(pitch, dt), n_g)
    rows = []
    for i in range(N):
        phi, th, psi = roll[i], pitch[i], kurs[i]
        cp, sp = math.cos(phi), math.sin(phi)
        ct, st = math.cos(th), math.sin(th)
        cy, sy = math.cos(psi), math.sin(psi)
        # spezifische Kraft in NED: a - g (g zeigt nach unten: +G in D)
        fn, fe, fd = an[i], ae[i], ad[i] - G
        # NED -> Körper (Rz(psi) Ry(th) Rx(phi))^T
        # Zeilen von R^T
        bx = (ct * cy) * fn + (ct * sy) * fe + (-st) * fd
        by = (sp * st * cy - cp * sy) * fn + (sp * st * sy + cp * cy) * fe + (sp * ct) * fd
        bz = (cp * st * cy + sp * sy) * fn + (cp * st * sy - sp * cy) * fe + (cp * ct) * fd
        pdot_psi = psi_dot[i]
        gx = rd[i] - pdot_psi * st
        gy = pd[i] * cp + pdot_psi * sp * ct
        gz = -pd[i] * sp + pdot_psi * cp * ct
        h = alt[i]
        temp = temp_boden - 0.0065 * (h - alt[0])
        tas = math.sqrt(gs[i] ** 2 + vd[i] ** 2)
        q = 0.5 * dichte(h, temp) * tas * tas
        rows.append({
            "t_s": t[i], "lat_deg": lat[i], "lon_deg": lon[i], "alt_m": alt[i],
            "gs_mps": gs[i], "track_deg": math.degrees(kurs[i]) % 360.0,
            "vario_mps": -vd[i], "druck_hpa": druck_aus_hoehe(h), "temp_c": temp,
            "staudruck_pa": q, "ax": bx, "ay": by, "az": bz, "gx": gx, "gy": gy, "gz": gz,
            "roll_deg": math.degrees(phi), "pitch_deg": math.degrees(th),
            "yaw_deg": math.degrees(psi) % 360.0, "phase": phasen[i]})
    return rows


FORMATE = {"t_s": "%.2f", "lat_deg": "%.7f", "lon_deg": "%.7f", "alt_m": "%.2f", "gs_mps": "%.3f",
           "track_deg": "%.2f", "vario_mps": "%.3f", "druck_hpa": "%.3f", "temp_c": "%.2f",
           "staudruck_pa": "%.2f", "ax": "%.4f", "ay": "%.4f", "az": "%.4f", "gx": "%.5f",
           "gy": "%.5f", "gz": "%.5f", "roll_deg": "%.2f", "pitch_deg": "%.2f", "yaw_deg": "%.2f"}


def csv_schreiben(pfad, rows, start_utc, quelle):
    with open(pfad, "w") as f:
        f.write("# Larus-Simulator Flugdaten, Spalten siehe README.md\n")
        f.write("# quelle=%s\n" % quelle)
        f.write("# start_utc=%s\n" % start_utc)
        f.write("# takt_hz=10\n")
        f.write(",".join(SPALTEN) + "\n")
        for r in rows:
            f.write(",".join((FORMATE[c] % r[c]) if c in FORMATE else str(r[c]) for c in SPALTEN) + "\n")


def csv_lesen(pfad):
    """Gibt (meta, rows). meta: dict aus '# key=value'."""
    meta = {}
    rows = []
    kopf = None
    with open(pfad) as f:
        for zeile in f:
            zeile = zeile.strip()
            if not zeile:
                continue
            if zeile.startswith("#"):
                if "=" in zeile:
                    k, v = zeile[1:].strip().split("=", 1)
                    meta[k.strip()] = v.strip()
                continue
            if kopf is None:
                kopf = zeile.split(",")
                continue
            w = zeile.split(",")
            r = {}
            for k, v in zip(kopf, w):
                r[k] = v if k == "phase" else float(v)
            rows.append(r)
    return meta, rows
