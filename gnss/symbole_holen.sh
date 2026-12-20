#!/bin/bash
# Liest Symboladressen aus dem Firmware-ELF und schreibt symbole.resc (Renode-Variablen).
E=${ELF:-/Volumes/Arbeit/bau/renode_sim/larus/firmware/larus.elf}
D=$(dirname "$0")

adr_fn() { echo "$nm" | awk '$3=="communicator_runnable(void*)" {print "0x"$1}'; }
nm=$(arm-none-eabi-nm -C "$E")
adr() { echo "$nm" | awk -v s="$1" '$3==s {print "0x"$1; exit}'; }
{
  echo "# automatisch erzeugt von symbole_holen.sh"
  echo "\$ADR_COORDINATES=$(adr coordinates)"
  echo "\$ADR_SAT_FIX_TYPE=$(printf '0x%X' $((  $(adr coordinates) + 43 )))"
  echo "\$ADR_SATS=$(printf '0x%X' $((  $(adr coordinates) + 42 )))"
  echo "\$ADR_SEMA=$(adr setup_file_handling_completed)"
  echo "\$ADR_COMM_RUNNABLE=$(echo "$nm" | awk '$3=="communicator_runnable(void*)" {print "0x"$1}')"
  echo "\$ADR_HUART3=$(adr huart3)"
} > "$D/symbole.resc"
cat "$D/symbole.resc"
{
  echo "# automatisch erzeugt von symbole_holen.sh: Kommunikations-Task wartet nicht auf die SD-Karte"
  echo "# (setzt beim Start von communicator_runnable den Zaehler der Semaphore setup_file_handling_completed auf 1)"
  echo "cpu AddHook $(adr_fn) \"b=self.Bus; b.WriteDoubleWord(b.ReadDoubleWord($(adr setup_file_handling_completed))+0x38, 1)\""
  echo "# Flash-Controller von Renode loest keinen FLASH-Interrupt aus: Quittung der Semaphore flash_isr_to_task selbst geben"
  for f in HAL_FLASHEx_Erase_IT HAL_FLASH_Program_IT; do
    echo "cpu AddHook $(adr $f) \"b=self.Bus; b.WriteDoubleWord(b.ReadDoubleWord($(adr flash_isr_to_task))+0x38, 1)\""
  done
  echo "# ... und den HAL-Zustand pFlash (Lock/ProcedureOnGoing) nach jedem Aufruf zuruecksetzen (sonst HAL_BUSY -> ASSERT -> Crashdump)"
  arm-none-eabi-objdump -d "$E" | grep -A1 -E "bl\s+[0-9a-f]+ <(HAL_FLASH_Program_IT|HAL_FLASHEx_Erase_IT)>" | awk '/^ *[0-9a-f]+:.*mov/ {gsub(":","",$1); print $1}' | while read a; do
    echo "cpu AddHook 0x$(printf '%08x' 0x$a) \"b=self.Bus; [b.WriteDoubleWord($(adr pFlash)+i, 0) for i in range(0, 32, 4)]\""
  done
} > "$D/sd_umgehen.resc"

