// STM32F4 SDIO-Controller + SD-Karte (SDHC, Image-Datei) fuer Renode 1.17.1
// Eigenbau fuer den Larus-Simulator. Karte wird auf Protokollebene (CMD/ACMD) emuliert,
// Datenweg: PIO (FIFO) oder DMA2 (Request-Leitungen DMARx/DMATx -> dma2@3 / dma2@6).
using System;
using System.IO;
using Antmicro.Renode.Core;
using Antmicro.Renode.Logging;
using Antmicro.Renode.Peripherals.Bus;

namespace Antmicro.Renode.Peripherals.Miscellaneous
{
    public class STM32F4_SDIO : IDoubleWordPeripheral, IWordPeripheral, IBytePeripheral, IKnownSize
    {
        public STM32F4_SDIO(IMachine machine, string imagePath, bool verbose = false)
        {
            this.machine = machine;
            this.imagePath = imagePath;
            this.verbose = verbose;
            IRQ = new GPIO();
            DMARx = new GPIO();
            DMATx = new GPIO();
            CardDetect = new GPIO();
            if (File.Exists(imagePath)) SetImage(imagePath);
            Reset();
        }

        public long Size { get { return 0x400; } }
        public GPIO IRQ { get; private set; }
        public GPIO DMARx { get; private set; }
        public GPIO DMATx { get; private set; }
        public GPIO CardDetect { get; private set; }

        // Image-Datei wechseln (Monitor: sdio SetImage "/pfad/karte.img")
        public void SetImage(string path)
        {
            lock (sync)
            {
                if (image != null) { image.Flush(); image.Dispose(); image = null; }
                imagePath = path;
                image = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                totalBlocks = image.Length / 512;
            }
        }
        public string ImagePathInfo { get { return imagePath; } }

        public void InsertCard() { cardInserted = true; CardDetect.Set(true); this.Log(LogLevel.Info, "SD-Karte gesteckt ({0} Sektoren)", totalBlocks); }
        public void RemoveCard() { cardInserted = false; CardDetect.Set(false); this.Log(LogLevel.Info, "SD-Karte entfernt"); }
        public string Statistik() { return string.Format("Lesebloecke={0} Schreibbloecke={1} Kommandos={2}", readBlocks, writeBlocks, cmdCount); }
        public long ReadBlocksCount { get { return readBlocks; } }
        public long WriteBlocksCount { get { return writeBlocks; } }

        public void Reset()
        {
            power = 0; clkcr = 0; arg = 0; cmd = 0; respcmd = 0;
            resp = new uint[4]; dtimer = 0; dlen = 0; dctrl = 0; dcount = 0;
            staStatic = 0; mask = 0;
            cardState = 0; appCmd = false; rca = 0; busWide = false;
            rdBuf = null; rdPos = 0; wrBuf = null; wrPos = 0; wrAddr = 0; rdActive = false; wrActive = false;
            pendingRead = false; pendingWrite = false; rdNext = 0; holdData = false;
            if (cardInserted) CardDetect.Set(true);
            UpdateIrq();
        }

        public uint ReadDoubleWord(long offset)
        {
            lock (sync)
            {
                switch (offset)
                {
                    case 0x00: return power;
                    case 0x04: return clkcr;
                    case 0x08: return arg;
                    case 0x0C: return cmd;
                    case 0x10: return respcmd;
                    case 0x14: return resp[0];
                    case 0x18: return resp[1];
                    case 0x1C: return resp[2];
                    case 0x20: return resp[3];
                    case 0x24: return dtimer;
                    case 0x28: return dlen;
                    case 0x2C: return dctrl;
                    case 0x30: return (uint)Math.Max(0, (int)dlen - (rdActive ? rdPos : wrPos));
                    case 0x34: { uint st = StatusRegister(); if (holdData && (st & F_CMDREND) != 0) holdData = false; return st; }
                    case 0x38: return 0;
                    case 0x3C: return mask;
                    case 0x48: return (uint)((rdActive && rdBuf != null) ? (rdBuf.Length - rdPos) / 4 : 0);
                }
                if (offset >= 0x80 && offset < 0xC0)
                    return FifoRead();
                return 0;
            }
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            bool kick = false;
            lock (sync)
            {
                switch (offset)
                {
                    case 0x00: power = value & 3; break;
                    case 0x04: clkcr = value; break;
                    case 0x08: arg = value; break;
                    case 0x0C: cmd = value & 0x7FFF; if ((value & 0x400) != 0) ExecuteCommand(); break;
                    case 0x24: dtimer = value; break;
                    case 0x28: dlen = value & 0x01FFFFFF; break;
                    case 0x2C: dctrl = value & 0xFF; DataControlChanged(); break;
                    case 0x38: staStatic &= ~value; break;
                    case 0x3C: mask = value & 0x7FFFFF; break;
                    default:
                        if (offset >= 0x80 && offset < 0xC0) FifoWrite(value);
                        break;
                }
                UpdateIrq();
                kick = true;
            }
            if (kick) PumpDma();
        }

        public byte ReadByte(long offset) { return (byte)(ReadDoubleWord(offset & ~3L) >> (int)(8 * (offset & 3))); }
        public void WriteByte(long offset, byte value)
        {
            int sh = (int)(8 * (offset & 3));
            uint old = (offset >= 0x80) ? 0u : ReadDoubleWord(offset & ~3L);
            WriteDoubleWord(offset & ~3L, (old & ~(0xFFu << sh)) | ((uint)value << sh));
        }
        public ushort ReadWord(long offset) { return (ushort)(ReadDoubleWord(offset & ~3L) >> (int)(8 * (offset & 2))); }
        public void WriteWord(long offset, ushort value)
        {
            int sh = (int)(8 * (offset & 2));
            uint old = (offset >= 0x80) ? 0u : ReadDoubleWord(offset & ~3L);
            WriteDoubleWord(offset & ~3L, (old & ~(0xFFFFu << sh)) | ((uint)value << sh));
        }

        // ---------------------------------------------------------------- Register / Flags
        private const uint F_CCRCFAIL = 1u << 0, F_DCRCFAIL = 1u << 1, F_CTIMEOUT = 1u << 2, F_DTIMEOUT = 1u << 3,
            F_TXUNDERR = 1u << 4, F_RXOVERR = 1u << 5, F_CMDREND = 1u << 6, F_CMDSENT = 1u << 7, F_DATAEND = 1u << 8,
            F_DBCKEND = 1u << 10, F_TXACT = 1u << 12, F_RXACT = 1u << 13, F_TXFIFOHE = 1u << 14, F_RXFIFOHF = 1u << 15,
            F_TXFIFOE = 1u << 18, F_RXFIFOE = 1u << 19, F_TXDAVL = 1u << 20, F_RXDAVL = 1u << 21;

        private uint StatusRegister()
        {
            uint s = staStatic;
            if (rdActive && rdBuf != null)
            {
                s |= F_RXACT;
                if (rdPos < rdBuf.Length) s |= F_RXDAVL | F_RXFIFOHF; else s |= F_RXFIFOE;
            }
            else s |= F_RXFIFOE;
            if (wrActive) { s |= F_TXACT | F_TXFIFOHE | F_TXFIFOE; }
            else s |= F_TXFIFOE;
            return s;
        }

        private void UpdateIrq()
        {
            bool lvl = (StatusRegister() & mask) != 0;
            IRQ.Set(lvl);
        }

        private void SetStatic(uint f) { staStatic |= f; }

        // ---------------------------------------------------------------- Kommandos
        private void Respond(int type, uint r0, uint r1 = 0, uint r2 = 0, uint r3 = 0, bool setRespCmd = true)
        {
            resp[0] = r0; resp[1] = r1; resp[2] = r2; resp[3] = r3;
            if (type == 0) { SetStatic(F_CMDSENT); return; }
            if (setRespCmd) respcmd = cmd & 0x3F;
            SetStatic(F_CMDREND);
        }

        private uint R1Status()
        {
            uint st = (uint)cardState << 9;
            if (cardState == 4 || cardState == 3 || cardState == 1) st |= 1u << 8; // READY_FOR_DATA
            if (appCmd) st |= 1u << 5;
            return st;
        }

        private void ExecuteCommand()
        {
            uint idx = cmd & 0x3F;
            uint waitresp = (cmd >> 6) & 3;
            cmdCount++;
            bool wasApp = appCmd && ((cmd & 0x3F) != 55);
            appCmd = false;
            if (verbose) this.Log(LogLevel.Info, "CMD{0}{1} arg=0x{2:X8}", wasApp ? "(A)" : "", idx, arg);
            staStatic &= ~(F_CMDREND | F_CMDSENT | F_CTIMEOUT | F_CCRCFAIL);
            if (power == 0 || !cardInserted || image == null) { SetStatic(F_CTIMEOUT); return; }
            int type = waitresp == 0 ? 0 : 1;

            if (!wasApp)
            {
                switch (idx)
                {
                    case 0: cardState = 0; rca = 0; Respond(0, 0); AbortData(); return;
                    case 8: Respond(1, arg & 0xFFF); return;
                    case 55: appCmd = true; Respond(1, R1Status() | (1u << 5)); return;
                    case 2: cardState = 2; Respond(1, 0x00534D53, 0x44313235, 0x6C000000, 0x00A00001, false); respcmd = 0x3F; return;
                    case 3: rca = 0x1234; cardState = 3; Respond(1, ((uint)rca << 16) | 0x0500); return;
                    case 7: // Select/Deselect
                        if (((arg >> 16) & 0xFFFF) == rca) { cardState = 4; Respond(1, R1Status()); }
                        else { cardState = 3; Respond(0, 0); if (waitresp != 0) SetStatic(F_CTIMEOUT); staStatic &= ~F_CMDSENT; }
                        return;
                    case 9: BuildCsd(); return;
                    case 10: Respond(1, 0x00534D53, 0x44313235, 0x6C000000, 0x00A00001, false); respcmd = 0x3F; return;
                    case 12: AbortData(); if (cardState == 5 || cardState == 6) cardState = 4; Respond(1, R1Status()); return;
                    case 13: Respond(1, R1Status()); return;
                    case 16: Respond(1, R1Status()); return;
                    case 17: case 18: StartRead(arg, idx == 18); holdData = true; Respond(1, R1Status()); return;
                    case 24: case 25: StartWrite(arg); Respond(1, R1Status()); return;
                    case 32: case 33: Respond(1, R1Status()); return;
                    case 38: DoErase(); Respond(1, R1Status()); return;
                    default:
                        this.Log(LogLevel.Warning, "unbekanntes CMD{0} arg=0x{1:X8}", idx, arg);
                        SetStatic(F_CTIMEOUT); return;
                }
            }
            else
            {
                switch (idx)
                {
                    case 41: Respond(1, 0xC0FF8000, 0, 0, 0, false); respcmd = 0x3F; cardState = 1; return;
                    case 6: busWide = (arg & 3) == 2; Respond(1, R1Status()); return;
                    case 51: StartReadBytes(new byte[] { 0x02, 0x85, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }); Respond(1, R1Status()); return;
                    case 13: StartReadBytes(new byte[64]); Respond(1, R1Status()); return;
                    case 22: { var b = new byte[4]; StartReadBytes(b); Respond(1, R1Status()); return; }
                    case 23: Respond(1, R1Status()); return;
                    default:
                        this.Log(LogLevel.Warning, "unbekanntes ACMD{0} arg=0x{1:X8}", idx, arg);
                        SetStatic(F_CTIMEOUT); return;
                }
            }
        }

        private void BuildCsd()
        {
            long cs = Math.Max(0, totalBlocks / 1024 - 1);
            uint c = (uint)cs;
            respcmd = 0x3F;
            Respond(1, 0x400E0032u, 0x5B590000u | ((c >> 16) & 0x3F), ((c & 0xFFFF) << 16) | 0x7F80u, 0x0A400001u, false);
        }

        private void DoErase()
        {
            // Erase = nichts tun (Inhalt bleibt); fuer Tests ausreichend.
            cardState = 4;
        }

        // ---------------------------------------------------------------- Datenweg
        private void AbortData()
        {
            rdActive = false; wrActive = false; rdBuf = null; wrBuf = null; pendingRead = false; pendingWrite = false;
            DMARx.Unset(); DMATx.Unset();
        }

        private void StartRead(uint a, bool multi)
        {
            long blk = a; // SDHC: Blockadresse
            int n = multi ? (int)Math.Max(1, dlen / 512) : 1;
            if (dlen != 0 && dlen % 512 == 0) n = (int)(dlen / 512);
            if (blk + n > totalBlocks) { SetStatic(F_DTIMEOUT); return; }
            var buf = new byte[n * 512];
            image.Seek(blk * 512, SeekOrigin.Begin);
            image.Read(buf, 0, buf.Length);
            readBlocks += n;
            cardState = 5;
            StartReadBytes(buf);
        }

        private void StartReadBytes(byte[] buf)
        {
            rdBuf = buf; rdPos = 0; pendingRead = true;
            DataControlChanged();
        }

        private void StartWrite(uint a)
        {
            wrAddr = a; pendingWrite = true; cardState = 6; early.Clear();
            DataControlChanged();
        }

        private void DataControlChanged()
        {
            if (verbose) this.Log(LogLevel.Info, "DCTRL=0x{0:X} pendW={1} pendR={2} dlen={3}", dctrl, pendingWrite, pendingRead, dlen);
            bool dten = (dctrl & 1) != 0;
            bool toSdio = (dctrl & 2) != 0;
            if (!dten) { return; }
            if (toSdio && pendingRead && !rdActive)
            {
                rdActive = true; pendingRead = false;
            }
            else if (!toSdio && pendingWrite && !wrActive)
            {
                wrActive = true; pendingWrite = false;
                wrBuf = new byte[Math.Max(dlen, 4u)]; wrPos = 0;
                var e = early.ToArray(); early.Clear();
                for (int i = 0; i + 3 < e.Length && wrActive; i += 4)
                    ProcessWriteWord((uint)(e[i] | (e[i + 1] << 8) | (e[i + 2] << 16) | (e[i + 3] << 24)));
            }
        }

        private uint FifoRead()
        {
                        if (!rdActive || rdBuf == null || rdPos >= rdBuf.Length) return 0;
            uint w = (uint)(rdBuf[rdPos] | (rdBuf[rdPos + 1] << 8) | (rdBuf[rdPos + 2] << 16) | (rdBuf[rdPos + 3] << 24));
            rdPos += 4;
            if ((rdPos % 512) == 0) SetStatic(F_DBCKEND);
            if (rdPos >= rdBuf.Length)
            {
                SetStatic(F_DATAEND | F_DBCKEND);
                rdActive = false; cardState = 4;
                // Daten bleiben fuer einen letzten Statuslesezugriff nicht noetig
                lastRdDone = true;
                UpdateIrq();
            }
            return w;
        }

        private void FifoWrite(uint w)
        {
            if (verbose) this.Log(LogLevel.Info, "FIFO-Write pos={0} active={1}", wrPos, wrActive);
            if (!wrActive)
            {
                // Renode-DMA schiebt die Daten schon beim Aktivieren des Streams (vor DTEN): zwischenspeichern
                if (pendingWrite && early.Count < 65536 * 4)
                {
                    early.Add((byte)w); early.Add((byte)(w >> 8)); early.Add((byte)(w >> 16)); early.Add((byte)(w >> 24));
                }
                return;
            }
            ProcessWriteWord(w);
        }

        private void ProcessWriteWord(uint w)
        {
            if (wrBuf == null) return;
            if (wrPos + 4 > wrBuf.Length) { SetStatic(F_TXUNDERR); return; }
            wrBuf[wrPos] = (byte)w; wrBuf[wrPos + 1] = (byte)(w >> 8); wrBuf[wrPos + 2] = (byte)(w >> 16); wrBuf[wrPos + 3] = (byte)(w >> 24);
            wrPos += 4;
            if ((wrPos % 512) == 0)
            {
                long blk = wrAddr + (wrPos / 512 - 1);
                if (blk < totalBlocks)
                {
                    image.Seek(blk * 512, SeekOrigin.Begin);
                    image.Write(wrBuf, wrPos - 512, 512);
                    image.Flush();
                    writeBlocks++;
                }
                else SetStatic(F_DTIMEOUT);
                SetStatic(F_DBCKEND);
            }
            if (wrPos >= wrBuf.Length)
            {
                SetStatic(F_DATAEND | F_DBCKEND);
                wrActive = false; wrBuf = null;
                cardState = 4;
                DMATx.Unset();
            }
        }

        // DMA-Anforderungen: Request-Leitung pulsen, solange Daten fliessen koennen.
        private void PumpDma()
        {
            int guard = 0;
            while (guard++ < 100000)
            {
                bool rx, tx;
                lock (sync)
                {
                    rx = !holdData && rdActive && rdBuf != null && rdPos < rdBuf.Length && (dctrl & 8) != 0;
                    tx = wrActive && wrBuf != null && wrPos < wrBuf.Length && (dctrl & 8) != 0;
                }
                if (verbose && (rx || tx)) this.Log(LogLevel.Info, "DMA-Req rx={0} tx={1}", rx, tx);
                if (!rx && !tx) break;
                int before;
                lock (sync) { before = rdPos + wrPos; }
                if (rx) { DMARx.Set(true); DMARx.Set(false); }
                if (tx) { DMATx.Set(true); DMATx.Set(false); }
                int after;
                lock (sync) { after = rdPos + wrPos; UpdateIrq(); }
                if (after == before) break;
            }
        }

        private readonly IMachine machine;
        private string imagePath;
        private bool verbose;
        public bool Verbose { get { return verbose; } set { verbose = value; } }
        private readonly object sync = new object();
        private FileStream image;
        private long totalBlocks;
        private bool cardInserted = true;
        private uint power, clkcr, arg, cmd, respcmd, dtimer, dlen, dctrl, dcount, staStatic, mask;
        private uint[] resp;
        private int cardState; private bool appCmd; private uint rca; private bool busWide;
        private byte[] rdBuf; private int rdPos; private bool rdActive, pendingRead, lastRdDone;
        private byte[] wrBuf; private int wrPos; private long wrAddr; private bool wrActive, pendingWrite; private long rdNext;
        private long readBlocks, writeBlocks, cmdCount;
        // Daten erst nach dem ersten Lesen der Antwort (STA mit CMDREND) liefern: echte Karte braucht >80 us fuer Daten, die Firmware pollt CMDREND vorher; sonst loescht der SDIO-IRQ (CmdStopTransfer) das Flag vor dem Polling
        private bool holdData;
        private System.Collections.Generic.List<byte> early = new System.Collections.Generic.List<byte>();
    }
}
