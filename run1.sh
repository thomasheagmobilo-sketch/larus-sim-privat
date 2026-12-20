#!/bin/bash
cd ~/renode/larus
timeout 300 ../renode_1.17.1-portable/renode --disable-xwt --console lauf.resc 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | sed -n '/Loading block of 65536/,$p' | head -${1:-120} | cut -c1-220
