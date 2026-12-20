#!/bin/bash
# Erzeugt ein frisches SD-Karten-Image (FAT32, 256 MB, ohne Partitionstabelle) mit Ordner logger
# und einer harmlosen larus_sensor_config.ini (nur Kommentar; die Firmware liest sie und benennt sie um in .ini.used).
# Aufruf: make_image.sh [Image-Pfad] [Groesse-in-MB]
IMG="${1:-$(dirname "$(readlink -f "$0")")/sdkarte.img}"
MB="${2:-256}"
set -e
rm -f "$IMG"
truncate -s "${MB}M" "$IMG"
mformat -i "$IMG" -F -T $((MB*2048)) -h 255 -s 63 -v LARUSSD ::
mmd -i "$IMG" ::logger
TMP="$(mktemp)"
printf '# Larus-Simulator: Test-Konfiguration (nur Kommentar)\r\n' > "$TMP"
mcopy -i "$IMG" "$TMP" ::larus_sensor_config.ini
rm -f "$TMP"
