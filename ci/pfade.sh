#!/bin/bash
# Schreibt die festen Mac-Pfade (/Volumes/Arbeit/bau/renode_sim/larus) in Skripten/Modellen auf diesen Ordner um.
# Aufruf aus dem Repo-Wurzelordner. Nur fuer CI (Arbeitskopie wird verändert).
W=$(pwd)
find . -type f \( -name '*.resc' -o -name '*.repl' -o -name '*.py' -o -name '*.cs' -o -name '*.sh' \) -not -path './ci/*' -print0 \
  | xargs -0 sed -i "s|/Volumes/Arbeit/bau/renode_sim/larus|$W|g"
chmod +x *.sh sd/*.sh gnss/*.sh reset/*.sh 2>/dev/null || true
