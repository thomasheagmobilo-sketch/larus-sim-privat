// STM32F4 Window Watchdog (WWDG) fuer Renode 1.17.1 inkl. Reset-Ablauf (Larus-Simulator).
// Register: CR 0x00 (T[6:0], WDGA b7), CFR 0x04 (W[6:0], WDGTB[8:7], EWI b9), SR 0x08 (EWIF b0).
// Takt: PCLK1 (42 MHz) / 4096 / 2^WDGTB. Zaehler zaehlt abwaerts; EWI-Interrupt bei 0x40; Reset beim Uebergang 0x40 -> 0x3F
// bzw. bei Schreiben von CR mit T6=0 oder Refresh ausserhalb des Fensters (Zaehler > W).
// Reset-Ablauf: machine.RequestReset(); die CPU liest nach dem Reset SP/PC bei Adresse 0 -> STM32F4_BootAlias spiegelt Flash (0x08000000)
// dorthin (wie das Boot-Aliasing der echten Hardware). RAM/CCM bleibt erhalten.
using System;
using System.Linq;
using Antmicro.Renode.Core;
using Antmicro.Renode.Logging;
using Antmicro.Renode.Peripherals.Bus;
using Antmicro.Renode.Peripherals.IRQControllers;
using Antmicro.Renode.Time;

namespace Antmicro.Renode.Peripherals.Timers
{
    public class STM32F4_WWDG : IDoubleWordPeripheral, IKnownSize
    {
        public STM32F4_WWDG(IMachine machine, ulong flashBase = 0x08000000, long pclk1 = 42000000)
        {
            this.machine = machine; this.flashBase = flashBase; this.pclk1 = pclk1;
            IRQ = new GPIO();
            timer = new LimitTimer(machine.ClockSource, (ulong)(pclk1 / 4096), this, "wwdg", limit: 1, direction: Direction.Ascending, enabled: false, workMode: WorkMode.Periodic, eventEnabled: true, autoUpdate: true);
            timer.LimitReached += OnStep;
            Reset();
        }

        public long Size { get { return 0x400; } }
        public GPIO IRQ { get; private set; }
        public int ResetCount { get { return resets; } }
        public string LastCause { get; private set; }
        public bool Verbose { get; set; }
        // Reset ausloesen (auch von Hand: wwdg TriggerReset)
        public void TriggerReset() { DoReset("manuell"); }
        public void DumpFields(string name)
        {
            IPeripheral p; machine.TryGetByName(name, out p);
            for (var t = p.GetType(); t != null; t = t.BaseType)
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                    this.Log(LogLevel.Info, "FIELD {0}.{1} : {2}", t.Name, f.Name, f.FieldType);
        }
        public void TriggerSysResetReq() { DoReset("SYSRESETREQ"); }

        public void Reset()
        {
            cr = 0x7F; cfr = 0x1FF; sr = 0; armed = false;
            timer.Enabled = false;
            IRQ.Unset();
        }

        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x00: return cr;
                case 0x04: return cfr;
                case 0x08: return sr;
            }
            return 0;
        }

        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x00:
                {
                    uint t = value & 0x7F;
                    bool wdga = armed || (value & 0x80) != 0;
                    bool activating = wdga && !armed;
                    if (activating) { armed = true; ApplyDivider(); timer.Enabled = true; }
                    if (armed)
                    {
                        if ((t & 0x40) == 0) { DoReset("CR T6=0"); return; }
                        if (!activating && (cr & 0x7F) > (cfr & 0x7F)) { DoReset("Refresh ausserhalb Fenster T=0x" + t.ToString("X") + " W=0x" + (cfr & 0x7F).ToString("X") + " Zaehler=0x" + (cr & 0x7F).ToString("X")); return; }
                    }
                    if (armed && !activating) { stepsSinceRefresh = 0; lastRefreshMs = machine.LocalTimeSource.ElapsedVirtualTime.TotalMilliseconds; }
                    cr = (cr & 0x80) | t | (armed ? 0x80u : 0u);
                    break;
                }
                case 0x04:
                    cfr = value & 0x3FF;
                    if (armed) ApplyDivider();
                    UpdateIrq();
                    break;
                case 0x08:
                    sr &= value & 1; // EWIF: Schreiben 0 loescht
                    UpdateIrq();
                    break;
            }
        }

        private void ApplyDivider()
        {
            int tb = (int)((cfr >> 7) & 3);
            timer.Divider = 1; // Takt pro Schritt = pclk1/4096/2^tb
            timer.Frequency = (ulong)(pclk1 / 4096) >> tb;
        }

        private void OnStep()
        {
            if (!armed) return;
            uint t = cr & 0x7F;
            if (t == 0x40) { DoReset("Zaehler 0x40->0x3F"); return; }
            t--;
            stepsSinceRefresh++;
            cr = (cr & 0x80) | t;
            if (t == 0x40 && (cfr & 0x200) != 0) { sr |= 1; UpdateIrq(); this.Log(LogLevel.Info, "DIAG EWI bei {0:F3} ms, {1} Schritte und {2:F3} ms nach letztem Refresh (cfr=0x{3:X}, Freq={4})", machine.LocalTimeSource.ElapsedVirtualTime.TotalMilliseconds, stepsSinceRefresh, machine.LocalTimeSource.ElapsedVirtualTime.TotalMilliseconds - lastRefreshMs, cfr, timer.Frequency); }
        }

        private void UpdateIrq()
        {
            if ((sr & 1) != 0 && (cfr & 0x200) != 0) IRQ.Set(true); else IRQ.Set(false);
        }

        private void DoReset(string grund)
        {
            resets++;
            this.Log(LogLevel.Info, "WWDG-Reset #{0} ({1})", resets, grund);
            timer.Enabled = false;
            LastCause = grund;
            machine.MachineReset += OnMachineReset;
            machine.RequestReset();
        }

        // Die echte UART verliert Zeichen, solange sie nicht freigegeben ist (UE=0). Renodes Modell puffert sie dagegen und liefert nach dem
        // Wiedereinschalten alles auf einmal -> DMA-Interrupt vor der Task-Erzeugung der Firmware (NULL-Handle, ASSERT). Darum wird die
        // Empfangswarteschlange nach einem Reset geleert, solange UE=0 ist.
        public string FlushUarts { get; set; }
        private int polls;
        private void OnMachineReset(IMachine m)
        {
            machine.MachineReset -= OnMachineReset;
            polls = 0;
            if (Verbose) this.Log(LogLevel.Info, "Reset abgeschlossen, UART-Wache aktiv");
            machine.ScheduleAction(TimeInterval.FromMilliseconds(1), delegate(TimeInterval t0) { ClearStaleIrqs(); PollUarts(t0); });
        }

        // Interrupt-Leitungen (Peripherie -> NVIC), die vor dem Reset aktiv waren, bleiben in Renode auf "high" stehen, weil die Modelle sie beim
        // Reset nicht zuruecknehmen. Der NVIC wird zurueckgesetzt, die Leitung nicht -> beim ersten EnableIRQ der Firmware feuert ein Geister-Interrupt.
        private void ClearStaleIrqs() { ClearStaleIrqs(null); }
        private void ClearStaleIrqs(string nurName)
        {
            int n = 0;
            foreach (var entry in machine.GetRegisteredPeripherals())
            {
                var per = entry.Peripheral;
                if (per == null || per == this) continue;
                if (nurName != null) { string pn; machine.TryGetAnyName(per, out pn); if (pn == null || !pn.EndsWith(nurName)) continue; }
                var lines = new System.Collections.Generic.List<IGPIO>();
                var numbered = per as INumberedGPIOOutput;
                if (numbered != null) foreach (var kv in numbered.Connections) lines.Add(kv.Value);
                foreach (var pr in per.GetType().GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                    if (pr.PropertyType == typeof(GPIO) && pr.Name != "CardDetect" && pr.GetIndexParameters().Length == 0) { var g = pr.GetValue(per, null) as IGPIO; if (g != null) lines.Add(g); }
                foreach (var g in lines)
                {
                    var gp = g as GPIO;
                    if (gp == null || !gp.IsSet) continue;
                    gp.Unset(); n++;
                }
            }
            if (Verbose && nurName == null) this.Log(LogLevel.Info, "NVIC ISPR0/1/2 vorher: {0:X8} {1:X8} {2:X8}", machine.SystemBus.ReadDoubleWord(0xE000E200), machine.SystemBus.ReadDoubleWord(0xE000E204), machine.SystemBus.ReadDoubleWord(0xE000E208));
            if (nurName == null) for (uint o = 0; o < 8; o++) machine.SystemBus.WriteDoubleWord(0xE000E280 + 4 * o, 0xFFFFFFFF); // ICPR: ausstehende Interrupts loeschen
            if (Verbose && nurName == null) this.Log(LogLevel.Info, "{0} haengende Interrupt-Leitungen zurueckgenommen", n);
        }
        private void PollUarts(TimeInterval ti)
        {
            bool offen = false;
            foreach (var n in (FlushUarts ?? "usart3").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                IPeripheral p;
                if (!machine.TryGetByName("sysbus." + n.Trim(), out p)) continue;
                var u = p as IDoubleWordPeripheral;
                if (u == null) continue;
                if ((u.ReadDoubleWord(0x0C) & (1u << 13)) != 0 && (u.ReadDoubleWord(0x14) & (1u << 6)) != 0) continue; // UE und DMAR gesetzt: Firmware hat UART+DMA scharf geschaltet
                offen = true;
                // Status-Flag RXNE (readFifoNotEmpty) und DMA-Anforderung zuruecksetzen, sonst bleibt "Daten da" stehen
                var ff = p.GetType().GetField("readFifoNotEmpty", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var fl = ff == null ? null : ff.GetValue(p) as Antmicro.Renode.Core.Structure.Registers.IFlagRegisterField;
                if (Verbose && polls < 1) this.Log(LogLevel.Info, "UART {0}: readFifoNotEmpty={1} SR=0x{2:X}", n, fl == null ? "?" : fl.Value.ToString(), u.ReadDoubleWord(0));
                if (fl != null && fl.Value) { fl.Value = false; }
                var dr = p.GetType().GetProperty("DMARequest");
                var dg = dr == null ? null : dr.GetValue(p, null) as GPIO;
                if (dg != null && dg.IsSet) dg.Unset();
                foreach (var fname in new[] { "receiveFifo", "intermediateReceiveQueue" })
                {
                    var f = p.GetType().GetField(fname, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var q = f == null ? null : f.GetValue(p) as System.Collections.Generic.Queue<byte>;
                    if (q != null) lock (q) { if (q.Count > 0 && Verbose) this.Log(LogLevel.Info, "UART {0}: {1} Zeichen verworfen ({2})", n, q.Count, fname); q.Clear(); }
                }
            }
            if (offen) { ClearStaleIrqs("dma1"); machine.SystemBus.WriteDoubleWord(0xE000E280, 1u << 12); /* ICPR: DMA1_Stream1 ausstehend loeschen */ } // DMA1 (UART-RX-DMA): nach dem Reset noch eintreffende Alt-Transfers duerfen keinen Geister-Interrupt vor der Task-Erzeugung ausloesen
            if (!offen && Verbose) this.Log(LogLevel.Info, "UART-Wache beendet nach {0} ms", polls);
            if (offen && ++polls < 30000) machine.ScheduleAction(TimeInterval.FromMilliseconds(1), PollUarts);
        }

        private readonly IMachine machine;
        private readonly ulong flashBase;
        private readonly long pclk1;
        private readonly LimitTimer timer;
        private uint cr, cfr, sr;
        private int stepsSinceRefresh; private double lastRefreshMs;
        private bool armed;
        private int resets;
    }

    // Flash-Spiegel bei Adresse 0 (BOOT0=0). Lesen leitet auf flashBase+offset weiter.
    public class STM32F4_BootAlias : IDoubleWordPeripheral, IWordPeripheral, IBytePeripheral, IKnownSize
    {
        public STM32F4_BootAlias(IMachine machine, ulong flashBase = 0x08000000, long size = 0x1000)
        { this.machine = machine; this.flashBase = flashBase; this.size = size; }
        public long Size { get { return size; } }
        public void Reset() { }
        public uint ReadDoubleWord(long o) { return machine.SystemBus.ReadDoubleWord(flashBase + (ulong)o); }
        public ushort ReadWord(long o) { return machine.SystemBus.ReadWord(flashBase + (ulong)o); }
        public byte ReadByte(long o) { return machine.SystemBus.ReadByte(flashBase + (ulong)o); }
        public void WriteDoubleWord(long o, uint v) { }
        public void WriteWord(long o, ushort v) { }
        public void WriteByte(long o, byte v) { }
        private readonly IMachine machine; private readonly ulong flashBase; private readonly long size;
    }
}
