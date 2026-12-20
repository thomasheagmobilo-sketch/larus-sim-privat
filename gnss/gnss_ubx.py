# u-blox UBX-Rahmen bauen/parsen. Nur Standardbibliothek; laeuft in CPython 3 und in Renodes IronPython.
import struct
import math

SYNC = bytearray([0xB5, 0x62])


def pruefsumme(daten):
    a = 0
    b = 0
    for x in daten:
        a = (a + x) & 0xFF
        b = (b + a) & 0xFF
    return a, b


def rahmen(klasse, ident, nutzdaten):
    nutzdaten = bytearray(nutzdaten)
    kern = bytearray([klasse, ident, len(nutzdaten) & 0xFF, len(nutzdaten) >> 8]) + nutzdaten
    a, b = pruefsumme(kern)
    return bytearray(SYNC) + kern + bytearray([a, b])


def _clamp(x, lo, hi):
    return max(lo, min(hi, x))


def nav_pvt(utc, nano, lat, lon, h_msl, h_ell, vn, ve, vd, gs, kurs_deg, fix_type=3, num_sv=14,
            itow_ms=0, h_acc=1500, v_acc=2500, s_acc=200, p_dop=120, flags=0x01):
    """UBX-NAV-PVT (92 Byte Nutzdaten). utc=(Jahr,Mon,Tag,Std,Min,Sek). Einheiten SI/Grad; hier in u-blox-Einheiten gewandelt."""
    y, mo, d, h, mi, s = utc
    valid = 0x07  # Datum, Zeit, voll aufgeloest
    p = struct.pack("<IHBBBBBBIiBBBBiiiiIIiiiIIIIH",
                    itow_ms & 0xFFFFFFFF, y, mo, d, h, mi, s, valid, 50, int(nano),
                    fix_type, flags, 0, num_sv,
                    int(round(lon * 1e7)), int(round(lat * 1e7)),
                    int(round(h_ell * 1000)), int(round(h_msl * 1000)),
                    h_acc, v_acc,
                    int(round(vn * 1000)), int(round(ve * 1000)), int(round(vd * 1000)),
                    int(round(gs * 1000)),
                    int(round((kurs_deg % 360.0) * 1e5)), s_acc, 100000, p_dop)
    # nach pDOP: flags3(2) + reserved(4) + headVeh(4) + magDec(2) + magAcc(2) = 14 Byte
    p = bytearray(p) + bytearray(14)
    assert len(p) == 92, len(p)
    return rahmen(0x01, 0x07, p)


def nav_relposned(rel_n, rel_e, rel_d, laenge, heading_deg, itow_ms=0, flags=0x137):
    """UBX-NAV-RELPOSNED version 1 (64 Byte), rel* in Metern."""
    def cm(x):
        return int(math.floor(x * 100.0))
    def hp(x):  # 0.1 mm Rest
        r = int(round((x * 100.0 - math.floor(x * 100.0)) * 100.0))
        return _clamp(r, -99, 99)
    p = struct.pack("<BBHIiiiiiIbbbbIIIIIII",
                    1, 0, 0, itow_ms & 0xFFFFFFFF,
                    cm(rel_n), cm(rel_e), cm(rel_d), cm(laenge),
                    int(round(heading_deg * 1e5)), 0,
                    hp(rel_n), hp(rel_e), hp(rel_d), hp(laenge),
                    5, 5, 5, 5, 50000, 0, flags)
    assert len(p) == 64, len(p)
    return rahmen(0x01, 0x3C, p)


def nav_relposned_x20d(rel_n, rel_e, rel_d, laenge, heading_deg, itow_ms=0, flags=0x45):
    """Heading-Satz der X20D (Firmware-Typ uBlox_DAHEADING, Preamble 0x450162b5 = Klasse 1, ID 0x45)."""
    def mm(x):
        return int(round(x * 1000.0))
    p = struct.pack("<BBBBIiiiiiIIIIIIII",
                    2, 0, 0, 0, itow_ms & 0xFFFFFFFF,
                    mm(rel_n), mm(rel_e), mm(rel_d), mm(laenge), int(round(heading_deg * 1e5)), 0,
                    2, 2, 2, 2, 50000, 0, flags)
    assert len(p) == 60, len(p)
    return rahmen(0x01, 0x45, p)


def ack(klasse, ident, ok=True):
    return rahmen(0x05, 0x01 if ok else 0x00, [klasse, ident])


class UbxParser(object):
    """Zerlegt einen Byte-Strom in UBX-Rahmen (prueft Pruefsumme)."""
    def __init__(self):
        self.puf = bytearray()
        self.fremd = 0  # nicht-UBX-Bytes

    def fuettern(self, daten):
        self.puf += bytearray(daten)
        aus = []
        while True:
            i = self.puf.find(SYNC)
            if i < 0:
                self.fremd += max(0, len(self.puf) - 1)
                self.puf = self.puf[-1:]
                break
            if i > 0:
                self.fremd += i
                del self.puf[:i]
            if len(self.puf) < 8:
                break
            n = self.puf[4] | (self.puf[5] << 8)
            if len(self.puf) < n + 8:
                break
            a, b = pruefsumme(self.puf[2:6 + n])
            if a == self.puf[6 + n] and b == self.puf[7 + n]:
                aus.append((self.puf[2], self.puf[3], bytes(self.puf[6:6 + n])))
                del self.puf[:n + 8]
            else:
                del self.puf[:2]
        return aus


def antwort_auf(klasse, ident, nutz):
    """Antworten, die ein echter Empfaenger gaebe (bytearray) oder None."""
    if klasse == 0x06:  # CFG-*: einfach quittieren
        return ack(klasse, ident)
    if klasse == 0x0A and ident == 0x04 and len(nutz) == 0:  # MON-VER Poll
        sw = b"EXT CORE 1.00 (simuliert)".ljust(30, b"\0")
        hw = b"00190000".ljust(10, b"\0")
        return rahmen(0x0A, 0x04, bytearray(sw + hw))
    return None
