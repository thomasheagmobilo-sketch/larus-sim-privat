#!/bin/bash
# Kopiert den Simulator auf den Mac (Pfade werden umgeschrieben). Aufruf: ~/renode/larus/mac_sync.sh
set -e
SRC=$HOME/renode/larus
ELF=$HOME/larus-fixes/testfassung/Larus_Testfassung_0.8.2-larus-fixes/mit_unseren_Korrekturen/larus_sensor_stm32_larus-fixes.elf
MB=/Volumes/Arbeit/bau/renode_sim
T=$(mktemp -d)
rsync -a --exclude laeufe --exclude '*.img' --exclude ausgabe "$SRC/" "$T/larus/"
mkdir -p "$T/larus/firmware" "$T/larus/laeufe"; cp "$ELF" "$T/larus/firmware/larus.elf"
# Pfade umschreiben
find "$T/larus" -type f \( -name '*.resc' -o -name '*.repl' -o -name '*.py' -o -name '*.cs' -o -name '*.sh' \) | while read f; do
  sed -i \
   -e "s|/Volumes/Arbeit/bau/renode_sim/Renode.app/Contents/MacOS/platforms|$MB/Renode.app/Contents/MacOS/platforms|g" \
   -e "s|/Volumes/Arbeit/bau/renode_sim/larus|$MB/larus|g" \
   -e "s|/Volumes/Arbeit/bau/renode_sim/larus/firmware/larus.elf|$MB/larus/firmware/larus.elf|g" "$f"
done
gzip -c "$SRC/sd/sdkarte.img" > "$T/sdkarte.img.gz"
ssh mac "mkdir -p $MB/larus"
rsync -a --delete --exclude laeufe "$T/larus/" mac:$MB/larus/
scp -q "$T/sdkarte.img.gz" mac:$MB/larus/sd/
ssh mac "cd $MB/larus/sd && gunzip -f sdkarte.img.gz && mkdir -p ../laeufe"
rm -rf "$T"; echo "Mac-Sync fertig: $MB/larus"
