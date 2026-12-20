#!/bin/bash
# Probe-Lauf: probe_lauf.sh NAME SEK "EREIGNISSE"
cd "$(dirname "$0")" || exit 1
NAME=$1; SEK=$2; EV=$3; START=${4:-0}
RENODE=$(ls ../Renode.app/Contents/MacOS/renode 2>/dev/null || ls ../renode_1.17.1-portable/renode)
mkdir -p laeufe; cp sd/sdkarte.img laeufe/$NAME.img
export SD_IMAGE=$PWD/laeufe/$NAME.img GNSS_SEKUNDEN=$SEK GNSS_START=$START GNSS_EREIGNISSE="$EV"
FIFO=laeufe/$NAME.in; rm -f $FIFO; mkfifo $FIFO
sleep 200000 > $FIFO & SP=$!
nice -n 10 "$RENODE" --disable-xwt --console probe_s2.resc < $FIFO 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | grep -v -E "WARNING|spi2: Enabled|^\s*$" > laeufe/$NAME.log
kill $SP 2>/dev/null; rm -f $FIFO
echo "fertig $NAME" >> laeufe/$NAME.log
