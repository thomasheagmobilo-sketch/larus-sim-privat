// Larus-Sensorbox: Sensormodelle fuer Renode 1.17.1 (STM32F407)
// Hub (Werte), MS5611 (I2C2 0x77), Pitot HCLA (I2C1 0x28), Xsens MTi-1 (SPI1 + GPIO), ADC1, DWT-Zykluszaehler
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Antmicro.Renode.Core;
using Antmicro.Renode.Core.Structure.Registers;
using Antmicro.Renode.Logging;
using Antmicro.Renode.Peripherals.Bus;
using Antmicro.Renode.Peripherals.I2C;
using Antmicro.Renode.Peripherals.SPI;
using Antmicro.Renode.Time;

namespace Antmicro.Renode.Peripherals.Sensors
{
    // ------------------------------------------------------------------
    // Zentrale Wertetabelle. Alle Eigenschaften sind zur Laufzeit per Monitor aenderbar:
    //   sensoren StaticPressurePa 90000
    // ------------------------------------------------------------------
    public class LarusSensorHub : IDoubleWordPeripheral, IKnownSize
    {
        public static LarusSensorHub Instance;
        // Platzhalter-Registerblock, nur damit der Hub im Monitor unter dem Namen 'sensoren' erreichbar ist
        public long Size { get { return 0x100; } }
        public uint ReadDoubleWord(long offset) { return 0; }
        public void WriteDoubleWord(long offset, uint value) { }
        public LarusSensorHub(IMachine machine)
        {
            this.machine = machine;
            Instance = this;
            Reset();
        }
        public void Reset()
        {
            StaticPressurePa = 95500.0;   // ca. 520 m MSL, Sueddeutschland
            TemperatureC = 15.0;
            DynamicPressurePa = 0.0;
            // MTi-Sensorrahmen (Firmware negiert X und Z): Z=+1 g bei ruhendem Sensor
            AccX = 0; AccY = 0; AccZ = 9.80665;
            GyroX = 0; GyroY = 0; GyroZ = 0;
            FieldMicroTesla = 48.0; InclinationDeg = 64.0;
            SetHeading(0.0);
            SupplyVoltage = 12.0;
            PitotValid = true; Ms5611Present = true; MtiPresent = true;
            flight = null; PlayFlight = false;
        }

        public double StaticPressurePa { get; set; }
        public double TemperatureC { get; set; }
        public double DynamicPressurePa { get; set; }
        public double AccX { get; set; }
        public double AccY { get; set; }
        public double AccZ { get; set; }
        public double GyroX { get; set; }   // rad/s
        public double GyroY { get; set; }
        public double GyroZ { get; set; }
        public double MagX { get; set; }    // Mikrotesla, MTi-Sensorrahmen
        public double MagY { get; set; }
        public double MagZ { get; set; }
        public double FieldMicroTesla { get; set; }
        public double InclinationDeg { get; set; }
        public double SupplyVoltage { get; set; }
        public bool PitotValid { get; set; }     // false: Pitot meldet Fehlerbits -> "Sensor fehlt"
        public bool Ms5611Present { get; set; }  // false: MS5611 antwortet nicht (NAK-aehnlich: 0xFF)
        public bool MtiPresent { get; set; }     // false: MTi sendet keine Messwerte mehr
        public bool PlayFlight { get; set; }

        // Magnetfeld im MTi-Rahmen fuer Flugzeugnase auf Kompasskurs (Grad), Flugzeug waagerecht:
        // Firmware-Koerperrahmen (vorn, rechts, unten) = (-MagX, MagY, -MagZ)
        public void SetHeading(double headingDeg)
        {
            double inc = InclinationDeg * Math.PI / 180.0, h = headingDeg * Math.PI / 180.0;
            double north = FieldMicroTesla * Math.Cos(inc), down = FieldMicroTesla * Math.Sin(inc);
            double fwd = north * Math.Cos(h), right = -north * Math.Sin(h);
            MagX = -fwd; MagY = right; MagZ = -down;
        }

        // Werte aus Textdatei "Name=Wert" je Zeile (Kommentare mit #)
        public string ValueFile { get; set; }
        public void LoadValues(string path)
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Split('#')[0].Trim();
                var kv = line.Split('=');
                if (kv.Length != 2) continue;
                SetByName(kv[0].Trim(), kv[1].Trim());
            }
        }
        private void SetByName(string name, string val)
        {
            var p = typeof(LarusSensorHub).GetProperty(name);
            if (p == null || !p.CanWrite) { this.Log(LogLevel.Warning, "unbekannter Wert: " + name); return; }
            if (p.PropertyType == typeof(bool)) p.SetValue(this, val == "1" || val.ToLowerInvariant() == "true");
            else if (p.PropertyType == typeof(double)) p.SetValue(this, double.Parse(val, CultureInfo.InvariantCulture));
        }
        private DateTime fileStamp = DateTime.MinValue; private int lastCheck = 0;

        // Flugdatei (CSV mit Kopfzeile aus Eigenschaftsnamen, Spalte "t" = Sekunden), lineare Interpolation
        private double[] flightT; private string[] flightCols; private double[][] flight;
        public void LoadFlight(string path)
        {
            var lines = File.ReadAllLines(path).Where(l => l.Trim().Length > 0 && !l.StartsWith("#")).ToArray();
            flightCols = lines[0].Split(',').Select(s => s.Trim()).ToArray();
            var rows = lines.Skip(1).Select(l => l.Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray()).ToArray();
            int ti = Array.IndexOf(flightCols, "t");
            flightT = rows.Select(r => r[ti]).ToArray(); flight = rows; PlayFlight = true;
            this.Log(LogLevel.Info, "Flugdatei: " + rows.Length + " Zeilen");
        }
        public void Refresh()
        {
            int nowTick = Environment.TickCount;
            if (ValueFile != null && Math.Abs(nowTick - lastCheck) > 200)
            {
                lastCheck = nowTick;
                try { var t = File.GetLastWriteTimeUtc(ValueFile); if (t != fileStamp) { fileStamp = t; LoadValues(ValueFile); } } catch (Exception) { }
            }
            if (PlayFlight && flight != null)
            {
                double t = machine.LocalTimeSource.ElapsedVirtualTime.TotalSeconds;
                int i = Array.FindLastIndex(flightT, x => x <= t); if (i < 0) i = 0;
                int j = Math.Min(i + 1, flightT.Length - 1);
                double f = (j == i) ? 0 : Math.Min(1.0, (t - flightT[i]) / (flightT[j] - flightT[i]));
                for (int c = 0; c < flightCols.Length; ++c)
                {
                    if (flightCols[c] == "t") continue;
                    SetByName(flightCols[c], (flight[i][c] + f * (flight[j][c] - flight[i][c])).ToString(CultureInfo.InvariantCulture));
                }
            }
        }
        private readonly IMachine machine;
    }

    // ------------------------------------------------------------------
    // MS5611 an I2C2, Adresse 0x77 (Firmware: 0xEE)
    // ------------------------------------------------------------------
    public class LarusMS5611 : II2CPeripheral
    {
        public LarusMS5611()
        {
            prom = new ushort[8] { 0x0000, 40127, 36924, 23317, 23282, 33464, 28312, 0 };
            prom[7] = Crc4(prom);
            Reset();
        }
        public void Reset() { resp = new byte[0]; pos = 0; d1 = 0; d2 = 0; }
        private static ushort Crc4(ushort[] p)
        {   // wie get_crc4() der Firmware (PromData[7] Low-Byte = 0)
            ushort[] q = (ushort[])p.Clone(); q[7] &= 0xFF00;
            uint rem = 0;
            for (int cnt = 0; cnt < 16; ++cnt)
            {
                rem ^= (cnt % 2 == 1) ? (uint)(q[cnt >> 1] & 0xFF) : (uint)(q[cnt >> 1] >> 8);
                for (int b = 8; b > 0; --b) rem = ((rem & 0x8000) != 0) ? ((rem << 1) ^ 0x3000) : (rem << 1);
                rem &= 0xFFFFFFFF;
            }
            return (ushort)((q[7] & 0xFF00) | ((rem >> 12) & 0xF));
        }
        // Berechnung wie MS5611::calibrate() der Firmware (inkl. 2. Ordnung)
        private void Calc(long D1, long D2, out long celsius, out long praw)
        {
            long dT = D2 - ((long)prom[5] << 8);
            long OFF = ((long)prom[2] << 16) + ((dT * prom[4]) >> 7);
            long SENS = ((long)prom[1] << 15) + ((dT * prom[3]) >> 8);
            celsius = ((dT * prom[6]) >> 23) + 2000;
            if (celsius < 2000)
            {
                long T2 = (dT * dT) >> 31, TEMP = celsius - 2000;
                long OFF2 = (5 * TEMP * TEMP) >> 1, SENS2 = (5 * TEMP * TEMP) >> 2;
                if (celsius < -1500)
                {
                    TEMP = celsius + 1500;
                    OFF2 += 7 * TEMP * TEMP; SENS2 += ((11 * TEMP * TEMP) >> 1);
                }
                celsius -= T2; OFF -= OFF2; SENS -= SENS2;
            }
            praw = ((((D1 * SENS) >> 21) - OFF) >> 12);
        }
        private uint SolveD2(double tempC)
        {
            long lo = 0, hi = (1 << 24) - 1, target = (long)Math.Round(tempC * 100.0);
            while (lo < hi) { long mid = (lo + hi) / 2, c, p; Calc(8000000, mid, out c, out p); if (c < target) lo = mid + 1; else hi = mid; }
            return (uint)lo;
        }
        private uint SolveD1(double pa, uint D2)
        {
            long lo = 0, hi = (1 << 24) - 1, target = (long)Math.Round(pa * 8.0);
            while (lo < hi) { long mid = (lo + hi) / 2, c, p; Calc(mid, D2, out c, out p); if (p < target) lo = mid + 1; else hi = mid; }
            return (uint)lo;
        }
        public void Write(byte[] data)
        {
            if (data.Length == 0) return;
            var hub = LarusSensorHub.Instance;
            if (hub != null && !hub.Ms5611Present) { resp = new byte[0]; return; }
            byte cmd = data[0]; pos = 0;
            if (cmd == 0x1E) { resp = new byte[0]; }
            else if (cmd >= 0xA0 && cmd <= 0xAE) { ushort v = prom[(cmd - 0xA0) / 2]; resp = new byte[] { (byte)(v >> 8), (byte)v }; }
            else if (cmd >= 0x40 && cmd <= 0x5F)
            {
                if (hub != null) hub.Refresh();
                double t = hub != null ? hub.TemperatureC : 15.0, p = hub != null ? hub.StaticPressurePa : 95500.0;
                uint D2 = SolveD2(t);
                if ((cmd & 0x10) != 0) { d2 = D2; lastIsTemp = true; } else { d1 = SolveD1(p, D2); lastIsTemp = false; }
                resp = new byte[0];
            }
            else if (cmd == 0x00)
            {
                uint v = lastIsTemp ? d2 : d1;
                resp = new byte[] { (byte)(v >> 16), (byte)(v >> 8), (byte)v };
            }
        }
        public byte[] Read(int count = 1)
        {
            var o = new byte[count];
            for (int i = 0; i < count; ++i) o[i] = (pos < resp.Length) ? resp[pos++] : (byte)0xFF;
            var hub = LarusSensorHub.Instance;
            if (hub != null && !hub.Ms5611Present) for (int i = 0; i < count; ++i) o[i] = 0xFF;
            return o;
        }
        public void FinishTransmission() { }
        private ushort[] prom; private byte[] resp; private int pos; private uint d1, d2; private bool lastIsTemp;
    }

    // ------------------------------------------------------------------
    // Pitot (Honeywell HCLA 1 PSI, differentiell) an I2C1, Adresse 0x28
    // ------------------------------------------------------------------
    public class LarusPitot : II2CPeripheral
    {
        public void Reset() { pos = 0; }
        public void Write(byte[] data) { }
        public byte[] Read(int count = 1)
        {
            var o = new byte[count];
            for (int i = 0; i < count; ++i)
            {
                if (pos == 0)
                {
                    var hub = LarusSensorHub.Instance; if (hub != null) hub.Refresh();
                    double q = hub != null ? hub.DynamicPressurePa : 0.0;
                    int raw = 1638 + (int)Math.Round(q / 0.5261);
                    raw = Math.Max(0, Math.Min(16383, raw));
                    sample = new byte[] { (byte)(raw >> 8), (byte)raw };
                    if (hub != null && !hub.PitotValid) sample[0] |= 0xC0;   // Statusbits: Fehler
                }
                o[i] = pos < 2 ? sample[pos] : (byte)0xFF; ++pos;
            }
            return o;
        }
        public void FinishTransmission() { pos = 0; }
        private int pos; private byte[] sample = new byte[2];
    }

    // ------------------------------------------------------------------
    // Xsens MTi-1 an SPI1 (CS=PA4, DRDY=PD12, NRST=PD13), MTSSP-Protokoll
    // GPIO-Eingaenge: 0 = CS (PA4), 1 = NRST (PD13)
    // ------------------------------------------------------------------
    public class LarusMTi1 : ISPIPeripheral, IGPIOReceiver
    {
        public LarusMTi1(IMachine machine)
        {
            this.machine = machine;
            DRDY = new GPIO();
            Reset();
            // "Einschalten": auch ohne NRST-Impuls bootet der Baustein
            machine.ScheduleAction(TimeInterval.FromMilliseconds(30), _ => { if (!booted) Boot(); });
        }
        public GPIO DRDY { get; private set; }

        // Renodes STM32SPI behaelt nach Tx-only-Phasen veraltete Empfangsbytes in einer Warteschlange
        // (die HAL liest nur eines zum Loeschen des Overrun-Flags). Wir leeren sie per Reflection
        // genau beim ersten Datenbyte einer Lesephase.
        private void FlushSpiRx()
        {
            try
            {
                if (spiCtl == null)
                {
                    IPeripheral p;
                    if (machine.TryGetByName("sysbus.spi1", out p)) spiCtl = p;
                    if (spiCtl != null)
                    {
                        var fl = new List<System.Reflection.FieldInfo>();
                        var rf = spiCtl.GetType().GetField("receiveBuffer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                        if (rf != null) fl.Add(rf);
                        spiQueues = fl;
                        this.Log(LogLevel.Info, "SPI-Empfangspuffer gefunden: " + fl.Count);
                    }
                }
                if (spiQueues == null) return;
                foreach (var f in spiQueues)
                {
                    var q = f.GetValue(spiCtl);
                    if (q == null) continue;
                    var m = q.GetType().GetMethod("Clear");
                    if (m != null) m.Invoke(q, null); else this.Log(LogLevel.Warning, "receiveBuffer ohne Clear()");
                }
            }
            catch (Exception e) { this.Log(LogLevel.Warning, "SPI-Reflection: " + e.Message); }
        }
        private IPeripheral spiCtl; private List<System.Reflection.FieldInfo> spiQueues;
        // Anzahl veralteter Bytes, die Renodes STM32SPI nach der Kopfphase noch im Empfangspuffer hat
        public int RxStale { get; set; } = 3;
        public bool Flush { get; set; } = true;
        public long MeasurementFrames { get { return frames; } }
        public long ControlMessages { get { return ctrl; } }

        public void Reset()
        {
            notif.Clear(); meas = null; measuring = false; booted = false; csLow = false; idx = 0; DRDY.Unset();
            config = new byte[] { 0x40, 0x20, 0x00, 0x64, 0x80, 0x20, 0x00, 0x64, 0xC0, 0x20, 0x00, 0x64, 0xE0, 0x20, 0xFF, 0xFF };
            gen++;
        }
        private void Boot()
        {
            if (booted) return;
            booted = true;
            Queue(0x3E, new byte[0]);   // Wakeup
        }
        public void OnGPIO(int number, bool value)
        {
            this.Log(LogLevel.Noisy, "GPIO " + number + "=" + value);
            if (number == 0)
            {   // Chip-Select, aktiv low
                if (!value) { csLow = true; idx = 0; opcode = 0; ctrlBuf.Clear(); }
                else if (csLow) { csLow = false; EndTransaction(); }
            }
            else if (number == 1)
            {   // NRST
                if (!value) { Reset(); }
                else
                {
                    int g = gen;
                    machine.ScheduleAction(TimeInterval.FromMilliseconds(120), _ => { if (g == gen) Boot(); });
                }
            }
        }
        private void Queue(byte mid, byte[] data)
        {
            var m = new List<byte>(); m.Add(mid); m.Add((byte)data.Length); m.AddRange(data);
            int sum = 0xFF; foreach (var b in m) sum += b;
            m.Add((byte)(-sum));
            notif.AddRange(m); UpdateDrdy();
        }
        private void UpdateDrdy()
        {
            bool want = notif.Count > 0 || meas != null;
            if (want) DRDY.Set(); else DRDY.Unset();
        }
        private void StartMeasurement()
        {
            if (measuring) return;
            measuring = true; int g = gen;
            machine.ScheduleAction(TimeInterval.FromMilliseconds(10), _ => Tick(g));
        }
        private void Tick(int g)
        {
            if (g != gen || !measuring) return;
            var hub = LarusSensorHub.Instance;
            if (hub == null || hub.MtiPresent)
            {
                if (hub != null) hub.Refresh();
                BuildFrame(hub);
                frames++;
                UpdateDrdy();
            }
            machine.ScheduleAction(TimeInterval.FromMilliseconds(10), _ => Tick(g));
        }
        private static void PutF(List<byte> l, double v)
        {
            var b = BitConverter.GetBytes((float)v); if (BitConverter.IsLittleEndian) Array.Reverse(b); l.AddRange(b);
        }
        private void BuildFrame(LarusSensorHub h)
        {
            double ax = h != null ? h.AccX : 0, ay = h != null ? h.AccY : 0, az = h != null ? h.AccZ : 9.80665;
            double gx = h != null ? h.GyroX : 0, gy = h != null ? h.GyroY : 0, gz = h != null ? h.GyroZ : 0;
            double mx = h != null ? h.MagX : 0, my = h != null ? h.MagY : 0, mz = h != null ? h.MagZ : 0;
            double f = (h != null && h.FieldMicroTesla > 0) ? h.FieldMicroTesla : 48.0;   // MTi: a.u., 1.0 = Erdfeld
            var d = new List<byte>();
            d.Add(0x40); d.Add(0x20); d.Add(12); PutF(d, ax); PutF(d, ay); PutF(d, az);
            d.Add(0x80); d.Add(0x20); d.Add(12); PutF(d, gx); PutF(d, gy); PutF(d, gz);
            d.Add(0xC0); d.Add(0x20); d.Add(12); PutF(d, mx / f); PutF(d, my / f); PutF(d, mz / f);
            d.Add(0xE0); d.Add(0x20); d.Add(4); d.AddRange(new byte[] { 0, 0, 0, 0x03 });   // Status: Selbsttest ok, Filter ok
            var m = new List<byte>(); m.Add(0x36); m.Add((byte)d.Count); m.AddRange(d);
            int sum = 0xFF; foreach (var b in m) sum += b;
            m.Add((byte)(-sum));
            meas = m.ToArray();
        }

        // ---- SPI ----
        private byte[] outBuf = new byte[0];
        public byte Transmit(byte data)
        {
            byte ret = 0xFF;
            this.Log(LogLevel.Noisy, "Tx " + data.ToString("X2") + " cs=" + csLow + " idx=" + idx);
            if (!csLow) return ret;
            if (idx == 0) { opcode = data; PrepareRead(); }
            else
            {
                // Renode-STM32SPI-Eigenheit: das letzte Byte der Kopfphase (Tx-only-DMA) bleibt im
                // Empfangsregister und wird als erstes Byte der folgenden Empfangsphase ausgeliefert.
                // Deshalb Ausgabe um RxStale Stellen vorgezogen.
                if (idx == 4 && opcode != 0x03 && Flush) FlushSpiRx();
                if (opcode == 0x03) { if (idx >= 4) ctrlBuf.Add(data); }
                else
                {
                    int k = idx - 4 + (Flush ? 0 : RxStale);
                    if (k >= 0)
                    {
                        if (opcode >= 0x04 && opcode <= 0x06) ret = k < outBuf.Length ? outBuf[k] : (byte)0x00;
                        else if (opcode == 0x01) ret = k == 0 ? (byte)0x01 : (byte)0x0C;
                    }
                }
            }
            ++idx;
            return ret;
        }
        private void PrepareRead()
        {
            var hub = LarusSensorHub.Instance;
            switch (opcode)
            {
                case 0x04:
                    int ns = notif.Count, ms = meas != null ? meas.Length : 0;
                    outBuf = new byte[] { (byte)ns, (byte)(ns >> 8), (byte)ms, (byte)(ms >> 8) }; break;
                case 0x05: outBuf = notif.ToArray(); break;
                case 0x06: outBuf = meas != null ? meas : new byte[0]; break;
                default: outBuf = new byte[0]; break;
            }
        }
        public void FinishTransmission() { }
        private void EndTransaction()
        {
            int bytes = idx - 4;
            this.Log(LogLevel.Debug, "CS-Ende opcode=0x" + opcode.ToString("X2") + " Bytes=" + idx + " Ausgabe=" + BitConverter.ToString(outBuf) + " notif=" + notif.Count);
            if (opcode == 0x05 && bytes > 0) { notif.RemoveRange(0, Math.Min(bytes, notif.Count)); }
            else if (opcode == 0x06 && bytes > 0) { meas = null; }
            else if (opcode == 0x03 && ctrlBuf.Count >= 3) HandleControl(ctrlBuf.ToArray());
            UpdateDrdy();
        }
        private void HandleControl(byte[] msg)
        {
            ctrl++;
            this.Log(LogLevel.Debug, "Steuernachricht MID=0x" + msg[0].ToString("X2"));
            byte mid = msg[0]; int len = msg[1];
            var data = msg.Skip(2).Take(len).ToArray();
            switch (mid)
            {
                case 0xC0:   // Request/SetOutputConfig
                    if (len > 0) config = data;
                    Queue(0xC1, config); break;
                case 0x30: measuring = false; meas = null; Queue(0x31, new byte[0]); break;      // GotoConfig
                case 0x10: Queue(0x11, new byte[0]); StartMeasurement(); break;                     // GotoMeasurement
                case 0x40: Queue(0x41, new byte[0]); break;                                         // Reset
                case 0x00: Queue(0x01, new byte[] { 0x01, 0x23, 0x45, 0x67 }); break;               // ReqDid
                default: break;
            }
        }
        private readonly IMachine machine;
        private readonly List<byte> notif = new List<byte>(); private byte[] meas;
        private readonly List<byte> ctrlBuf = new List<byte>();
        private byte[] config; private bool measuring, booted, csLow; private int idx, gen; private byte opcode;
        private long frames, ctrl;
    }

    // ------------------------------------------------------------------
    // ADC1 (STM32F4), nur Einzelwandlung auf Kanal fuer die Versorgungsspannung
    // ------------------------------------------------------------------
    public class LarusADC : IDoubleWordPeripheral, IKnownSize
    {
        public long Size { get { return 0x400; } }
        public void Reset() { sr = 0; cr1 = 0; cr2 = 0; dr = 0; regs.Clear(); }
        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x00: return sr;
                case 0x04: return cr1;
                case 0x08: return cr2 & ~0x40000000u;
                case 0x4C: sr &= ~2u; return dr;
                default: uint v; return regs.TryGetValue(offset, out v) ? v : 0;
            }
        }
        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x00: sr &= value; break;
                case 0x04: cr1 = value; break;
                case 0x08:
                    cr2 = value;
                    if ((value & 1) != 0 && (value & 0x40000000u) != 0) Convert();
                    break;
                default: regs[offset] = value; break;
            }
        }
        private void Convert()
        {
            var hub = LarusSensorHub.Instance; if (hub != null) hub.Refresh();
            double v = hub != null ? hub.SupplyVoltage : 12.0;
            dr = (uint)Math.Max(0, Math.Min(4095, Math.Round(v / (11.0 * 3.3) * 4096.0)));
            sr |= 2;   // EOC
        }
        private uint sr, cr1, cr2, dr; private readonly Dictionary<long, uint> regs = new Dictionary<long, uint>();
    }

    // ------------------------------------------------------------------
    // DWT (0xE0001000): CTRL, CYCCNT, + Lock-Access-Register -- 168 MHz Zykluszaehler aus der virtuellen Zeit
    // ------------------------------------------------------------------
    public class LarusDWT : IDoubleWordPeripheral, IKnownSize
    {
        public LarusDWT(IMachine machine, ulong frequencyHz = 168000000)
        {
            this.machine = machine; this.freq = frequencyHz; Reset();
        }
        public long Size { get { return 0x1000; } }
        public void Reset() { enabled = false; baseCount = 0; startNs = 0; ctrl = 0; }
        private ulong NowNs() { return (ulong)(machine.LocalTimeSource.ElapsedVirtualTime.TotalSeconds * 1e9); }
        private uint Cyc()
        {
            if (!enabled) return (uint)baseCount;
            double s = (NowNs() - startNs) / 1e9;
            return (uint)((ulong)baseCount + (ulong)(s * freq));
        }
        public uint ReadDoubleWord(long offset)
        {
            switch (offset)
            {
                case 0x000: return (ctrl & 1u) | (4u << 28);   // NUMCOMP=4, NOCYCCNT=0
                case 0x004: return Cyc();
                case 0xFB4: return 0x1;                          // LSR: Zugriff erlaubt
                default: return 0;
            }
        }
        public void WriteDoubleWord(long offset, uint value)
        {
            switch (offset)
            {
                case 0x000:
                    {
                        uint cur = Cyc(); bool en = (value & 1) != 0;
                        if (en && !enabled) { baseCount = cur; startNs = NowNs(); }
                        else if (!en && enabled) { baseCount = cur; }
                        enabled = en; ctrl = value & 1; break;
                    }
                case 0x004: baseCount = value; startNs = NowNs(); break;
                default: break;
            }
        }
        private readonly IMachine machine; private readonly ulong freq; private bool enabled; private ulong baseCount, startNs; private uint ctrl;
    }
}
