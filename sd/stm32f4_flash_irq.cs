// STM32F4 FLASH-Controller MIT Interrupt (EOP/ERR) fuer Renode 1.17.1.
// Ersatz fuer MTD.STM32F4_FlashController, das keinen Interrupt hat -> HAL_FLASH_Program_IT/
// HAL_FLASHEx_Erase_IT (EEPROM-Emulation der Larus-Firmware) liefen sonst ins Leere.
// Flash selbst ist im Platform ein normaler MappedMemory: Programmieren = direkter Schreibzugriff
// (ohne AND-Semantik), Loeschen macht dieses Modell (Sektor mit 0xFF fuellen).
using System;
using Antmicro.Renode.Core;
using Antmicro.Renode.Logging;
using Antmicro.Renode.Peripherals.Bus;
using Antmicro.Renode.Time;

namespace Antmicro.Renode.Peripherals.Miscellaneous
{
    public class STM32F4_FlashIrq : IDoubleWordPeripheral, IWordPeripheral, IBytePeripheral, IKnownSize
    {
        public STM32F4_FlashIrq(IMachine machine, ulong flashBase = 0x08000000)
        {
            this.machine = machine; this.flashBase = flashBase;
            IRQ = new GPIO();
            Reset();
        }
        public long Size { get { return 0x400; } }
        public GPIO IRQ { get; private set; }
        public bool Verbose { get; set; }
        public long EraseCount { get { return eraseCount; } }

        public void Reset()
        {
            acr = 0; sr = 0; cr = 0x80000000; optcr = 0x0FFFAAED; keyState = 0;
            IRQ.Unset();
        }

        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x00: return acr;
                case 0x0C: return sr;
                case 0x10: return cr;
                case 0x14: return optcr;
            }
            return 0;
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x00: acr = value; break;
                case 0x04:
                    if (keyState == 0 && value == 0x45670123) keyState = 1;
                    else if (keyState == 1 && value == 0xCDEF89AB) { keyState = 2; cr &= ~0x80000000u; }
                    else keyState = 0;
                    break;
                case 0x0C: sr &= ~(value & 0xF3); break; // EOP, OPERR, WRPERR, PGAERR, PGPERR, PGSERR
                case 0x10: WriteCr(value); break;
                case 0x14: optcr = value; break;
            }
            Update();
        }

        public byte ReadByte(long offset) { return (byte)(ReadDoubleWord(offset & ~3L) >> (int)(8 * (offset & 3))); }
        public void WriteByte(long offset, byte value)
        {
            int sh = (int)(8 * (offset & 3));
            uint old = ReadDoubleWord(offset & ~3L);
            WriteDoubleWord(offset & ~3L, (old & ~(0xFFu << sh)) | ((uint)value << sh));
        }
        public ushort ReadWord(long offset) { return (ushort)(ReadDoubleWord(offset & ~3L) >> (int)(8 * (offset & 2))); }
        public void WriteWord(long offset, ushort value)
        {
            int sh = (int)(8 * (offset & 2));
            uint old = ReadDoubleWord(offset & ~3L);
            WriteDoubleWord(offset & ~3L, (old & ~(0xFFFFu << sh)) | ((uint)value << sh));
        }

        private void WriteCr(uint v)
        {
            if (Verbose) this.Log(LogLevel.Info, "CR <= 0x{0:X8} (SR=0x{1:X}, CR alt=0x{2:X8})", v, sr, cr);
            if ((cr & 0x80000000u) != 0)
            {
                if ((v & 0x80000000u) == 0) { sr |= 0x10; } // Schreiben bei gesperrt: PGSERR-aehnlich ignorieren
                return;
            }
            bool strt = (v & 0x10000) != 0 && (cr & 0x10000) == 0;
            bool pgRise = ((v & 1) != 0 && (v & 0x1000000) != 0) && !((cr & 1) != 0 && (cr & 0x1000000) != 0); // PG und EOPIE zugleich: steigende Flanke
            cr = v & ~0x10000u;
            if ((v & 0x80000000u) != 0) { keyState = 0; return; }
            if (strt && (v & 2) != 0) // Sektor loeschen
            {
                uint sn = (v >> 3) & 0xF;
                Erase(sn);
                ScheduleEop();
            }
            else if (strt && (v & 4) != 0) // Mass erase
            {
                for (uint s = 0; s < 12; s++) Erase(s);
                ScheduleEop();
            }
            else if (pgRise) // PG im Interrupt-Betrieb (steigende Flanke)
            {
                ScheduleEop();
            }
        }

        private void Erase(uint sector)
        {
            if (sector > 11) { sr |= 0x2; return; }
            ulong off = sector < 4 ? sector * 0x4000UL : sector == 4 ? 0x10000UL : (sector - 4) * 0x20000UL;
            ulong size = sector < 4 ? 0x4000UL : sector == 4 ? 0x10000UL : 0x20000UL;
            var ff = new byte[size];
            for (int i = 0; i < ff.Length; i++) ff[i] = 0xFF;
            machine.SystemBus.WriteBytes(ff, flashBase + off);
            eraseCount++;
        }

        private void ScheduleEop()
        {
            if ((cr & 0x1000000) == 0) return; // synchrone Operation (nur BSY-Polling): kein EOP-Flag, sonst bleibt es veraltet stehen
                        if (Verbose) this.Log(LogLevel.Info, "EOP geplant");
            machine.ScheduleAction(TimeInterval.FromMicroseconds(100), _ => { if ((cr & 0x1000000) == 0) return; sr |= 1; if (Verbose) this.Log(LogLevel.Info, "EOP"); Update(); });
        }

        private void Update()
        {
            bool lvl = ((cr & 0x1000000) != 0 && (sr & 1) != 0) || ((cr & 0x2000000) != 0 && (sr & 0xF2) != 0);
            if (Verbose) this.Log(LogLevel.Info, "IRQ={0} SR=0x{1:X} CR=0x{2:X8}", lvl, sr, cr);
            IRQ.Set(lvl);
        }

        private readonly IMachine machine; private readonly ulong flashBase;
        private uint acr, sr, cr, optcr; private int keyState; private long eraseCount;
    }
}
