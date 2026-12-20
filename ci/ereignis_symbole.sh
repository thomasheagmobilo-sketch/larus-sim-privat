#!/bin/bash
# erzeugt gnss/symbole.resc aus dem Firmware-ELF (braucht arm-none-eabi-nm im PATH)
ELF=$PWD/firmware/larus.elf bash gnss/symbole_holen.sh > /dev/null
