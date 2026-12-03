// PulseBar - taskbar system monitor (CPU, network, GPU, disk, battery power, processes, Claude usage)
// Plain .NET Framework 4.8 / C# 5 so it compiles with the csc.exe that ships with Windows (native ARM64).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("PulseBar")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace PulseBar
{
    // ------------------------------------------------------------------ program
    static class Program
    {
        public static Settings Cfg;
        public static Sampler Sys;
        public static ClaudeMon Claude;
        public static float Scale = 1f;
        public static string SnapshotDir;

        [STAThread]
        static void Main(string[] args)
        {
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--snapshot") SnapshotDir = args[i + 1];
            bool created;
            var mtx = new Mutex(true, SnapshotDir != null ? "PulseBar_Snap" : "PulseBar_SingleInstance_v1", out created);
            if (!created) return;
            try { Native.SetProcessDPIAware(); } catch { }
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            T.Load();
            Cfg = Settings.Load();
            Sys = new Sampler(); Sys.Start();
            Claude = new ClaudeMon(); Claude.Start();
            Application.Run(new BarForm());
            Sys.Stop(); Claude.Stop();
            GC.KeepAlive(mtx);
        }
        public static int S(float v) { return (int)Math.Round(v * Scale); }
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        public static readonly string[][] Catalog = {
            new[]{"cpu","CPU usage"}, new[]{"ram","Memory"}, new[]{"gpu","GPU"}, new[]{"disk","Disk activity"},
            new[]{"net","Network down / up"}, new[]{"power","Battery power (W)"}, new[]{"battery","Battery % and time left"},
            new[]{"claude","Claude usage (plan limits, or Claude Code tokens)"}, new[]{"codex","ChatGPT / Codex limits"}, new[]{"gemini","Gemini (Antigravity) limits"} };

        public List<string> Bar = new List<string> { "cpu", "ram", "gpu", "net", "power", "battery", "claude", "codex", "gemini" };
        public int Interval = 1000;
        public int OffsetX = -1;
        public bool Pill = false;
        public bool ClaudePlan = false;
        public bool CodexPlan = false;
        public bool GeminiPlan = false;
        public bool ClaudeLocal = true;
        public bool Group = true;
        public bool HideFullscreen = true;

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PulseBar"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('='); if (i < 1) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    bool b = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                    switch (k)
                    {
                        case "bar": s.Bar = v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList(); break;
                        case "interval": int.TryParse(v, out s.Interval); break;
                        case "offsetx": int.TryParse(v, out s.OffsetX); break;
                        case "pill": s.Pill = b; break;
                        case "claudeplan": s.ClaudePlan = b; break;
                        case "codexplan": s.CodexPlan = b; break;
                        case "geminiplan": s.GeminiPlan = b; break;
                        case "claudelocal": s.ClaudeLocal = b; break;
                        case "group": s.Group = b; break;
                        case "hidefullscreen": s.HideFullscreen = b; break;
                    }
                }
            }
            catch { }
            if (s.Interval < 250) s.Interval = 1000;
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[] {
                    "bar=" + string.Join(",", Bar), "interval=" + Interval, "offsetx=" + OffsetX, "pill=" + (Pill ? 1 : 0),
                    "claudeplan=" + (ClaudePlan ? 1 : 0), "codexplan=" + (CodexPlan ? 1 : 0), "geminiplan=" + (GeminiPlan ? 1 : 0), "claudelocal=" + (ClaudeLocal ? 1 : 0), "group=" + (Group ? 1 : 0),
                    "hidefullscreen=" + (HideFullscreen ? 1 : 0) });
            }
            catch { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool StartWithWindows
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("PulseBar") != null; } catch { return false; } }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue("PulseBar", "\"" + Application.ExecutablePath + "\"");
                        else k.DeleteValue("PulseBar", false);
                    }
                }
                catch { }
            }
        }
    }

    // ------------------------------------------------------------------ theme + formatting
    static class T
    {
        public static bool Dark = true, BarDark = true;
        public static Color Bg, Card, Text, Dim, Line, Accent, Green, Amber, Red, Hover;
        public static void Load()
        {
            Dark = Reg("AppsUseLightTheme") == 0;
            BarDark = Reg("SystemUsesLightTheme") == 0;
            if (Dark) { Bg = C(0x1c1c1e); Card = C(0x29292c); Text = C(0xf2f2f2); Dim = C(0x9d9da3); Line = C(0x3a3a3e); Hover = C(0x343438); }
            else { Bg = C(0xf3f3f5); Card = C(0xffffff); Text = C(0x1b1b1f); Dim = C(0x67676f); Line = C(0xdcdce2); Hover = C(0xe6e6ea); }
            Accent = Dark ? C(0x4cc2ff) : C(0x0067c0);
            Green = Dark ? C(0x6ccb5f) : C(0x0f7b0f);
            Amber = Dark ? C(0xffb900) : C(0x9d5d00);
            Red = Dark ? C(0xff6b6b) : C(0xc42b1c);
        }
        static int Reg(string name)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) { var v = k == null ? null : k.GetValue(name); return v == null ? 0 : Convert.ToInt32(v); } }
            catch { return 0; }
        }
        public static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        public static Color Heat(double v, double warn, double hot, Color normal)
        {
            if (double.IsNaN(v)) return normal;
            return v >= hot ? Red : v >= warn ? Amber : normal;
        }
        public static Color Alpha(Color c, int a) { return Color.FromArgb(a, c.R, c.G, c.B); }
        // one colour per metric, shared by the taskbar strip and the panel
        public static Color M(string id, bool dark)
        {
            switch (id)
            {
                case "cpu": return dark ? C(0x5ab8ff) : C(0x0a6fc2);
                case "ram": return dark ? C(0xb794ff) : C(0x7440d0);
                case "gpu": return dark ? C(0x37d8c2) : C(0x08857a);
                case "disk": return dark ? C(0xff8fc8) : C(0xbf2f7a);
                case "down": return dark ? C(0x5fe08c) : C(0x17883d);
                case "up": return dark ? C(0xffc35c) : C(0xa86400);
                case "power": return dark ? C(0xff9a4d) : C(0xc45a00);
                case "battery": return dark ? C(0x6fe39a) : C(0x188a3e);
                case "claude": return dark ? C(0xee9873) : C(0xc15f3c);
                case "codex": return dark ? C(0x3fd3a0) : C(0x0e8a6a);
                case "gemini": return dark ? C(0x8ab4f8) : C(0x1a5fd0);
            }
            return dark ? C(0x5ab8ff) : C(0x0a6fc2);
        }
    }

    static class F
    {
        public static string Num(double v, int dec)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "—";
            return v.ToString("F" + dec, CultureInfo.InvariantCulture);
        }
        public static string Pct(double v) { return double.IsNaN(v) ? "—" : v.ToString("F0", CultureInfo.InvariantCulture) + "%"; }
        public static string Rate(double bps)
        {
            if (double.IsNaN(bps)) return "—";
            if (bps < 1024) return bps.ToString("F0") + " B/s";
            if (bps < 1024 * 1024) return (bps / 1024).ToString(bps < 10240 ? "F1" : "F0", CultureInfo.InvariantCulture) + " KB/s";
            if (bps < 1024.0 * 1024 * 1024) return (bps / 1048576).ToString(bps < 10485760 ? "F2" : "F1", CultureInfo.InvariantCulture) + " MB/s";
            return (bps / 1073741824).ToString("F2", CultureInfo.InvariantCulture) + " GB/s";
        }
        public static string Bytes(double b)
        {
            if (b < 1048576) return (b / 1024).ToString("F0") + " KB";
            if (b < 1073741824) return (b / 1048576).ToString("F1", CultureInfo.InvariantCulture) + " MB";
            return (b / 1073741824).ToString("F2", CultureInfo.InvariantCulture) + " GB";
        }
        public static string Tok(double t)
        {
            if (t < 1000) return t.ToString("F0");
            if (t < 1e6) return (t / 1e3).ToString(t < 1e4 ? "F1" : "F0", CultureInfo.InvariantCulture) + "K";
            if (t < 1e9) return (t / 1e6).ToString(t < 1e7 ? "F2" : "F1", CultureInfo.InvariantCulture) + "M";
            return (t / 1e9).ToString("F2", CultureInfo.InvariantCulture) + "B";
        }
        public static string Dur(TimeSpan t)
        {
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            if (t.TotalDays >= 1) return string.Format("{0}d {1}h", (int)t.TotalDays, t.Hours);
            if (t.TotalHours >= 1) return string.Format("{0}h {1:D2}m", (int)t.TotalHours, t.Minutes);
            return string.Format("{0}m {1:D2}s", t.Minutes, t.Seconds);
        }
        public static string Clock(TimeSpan t) { return string.Format("{0:D2}:{1:D2}:{2:D2}", (int)t.TotalHours, t.Minutes, t.Seconds); }
    }

    // ------------------------------------------------------------------ native
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string w);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string w);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string id);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pDst, ref SIZE size, IntPtr src, ref POINT pSrc, int key, ref BLEND blend, int flags);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    }

    // ------------------------------------------------------------------ stats helpers
    class Ring
    {
        readonly double[] b; int n, h;
        public Ring(int cap) { b = new double[cap]; }
        public void Add(double v) { b[h] = double.IsNaN(v) ? 0 : v; h = (h + 1) % b.Length; if (n < b.Length) n++; }
        public double[] Values() { var r = new double[n]; for (int i = 0; i < n; i++) r[i] = b[(h - n + i + b.Length) % b.Length]; return r; }
        public void Clear() { n = 0; h = 0; }
    }

    class Stat
    {
        public double Cur = double.NaN, Min = double.NaN, Max = double.NaN;
        double sum, w;
        public void Add(double v, double weight)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return;
            Cur = v;
            if (weight <= 0) return;
            if (double.IsNaN(Min) || v < Min) Min = v;
            if (double.IsNaN(Max) || v > Max) Max = v;
            sum += v * weight; w += weight;
        }
        public double Avg { get { return w > 0 ? sum / w : double.NaN; } }
        public void Reset() { Min = Max = double.NaN; sum = w = 0; }
    }

    class ProcInfo
    {
        public string Name = "", Services = "";
        public List<int> Pids = new List<int>();
        public double Cpu, Gpu, Io, EstW = double.NaN;
        public long Mem;
        public string Impact
        {
            get
            {
                double a = Cpu + Gpu * 0.5;
                if (a < 0.3) return "Very low"; if (a < 3) return "Low"; if (a < 10) return "Moderate"; if (a < 25) return "High"; return "Very high";
            }
        }
    }

    // ------------------------------------------------------------------ system sampler
    class Sampler
    {
        public readonly object Lock = new object();
        public double Cpu = double.NaN, Ram = double.NaN, RamUsed, RamTotal, Gpu = double.NaN, Disk = double.NaN, DiskR, DiskW, Down, Up;
        public bool HasBattery, OnAC, Charging;
        public double RateW = double.NaN, Volt = double.NaN, RemainWh = double.NaN, FullWh = double.NaN, DesignWh = double.NaN, Level = double.NaN;
        public Stat sRate = new Stat(), sVolt = new Stat(), sRemain = new Stat(), sLevel = new Stat(), sCpu = new Stat(), sGpu = new Stat(), sRam = new Stat(), sDown = new Stat(), sUp = new Stat();
        public DateTime ResetAt = DateTime.Now;
        public double DrawnWh, ChargedWh;
        public Ring hCpu = new Ring(300), hRam = new Ring(300), hGpu = new Ring(300), hDisk = new Ring(300), hDown = new Ring(300), hUp = new Ring(300), hPow = new Ring(300);
        public List<ProcInfo> Procs = new List<ProcInfo>();
        public readonly int Cores = Environment.ProcessorCount;
        public string CpuName = "";

        Thread th; volatile bool stop; readonly AutoResetEvent wake = new AutoResetEvent(false);
        PerformanceCounter pcCpu, pcIdle, pcRead, pcWrite;
        PerformanceCounterCategory catProc, catGpu;
        Dictionary<int, CounterSample> prevCpu = new Dictionary<int, CounterSample>(), prevIo = new Dictionary<int, CounterSample>();
        Dictionary<string, CounterSample> prevGpu;
        Dictionary<int, double> gpuByPid = new Dictionary<int, double>();
        Dictionary<int, string> svc = new Dictionary<int, string>();
        long lastRx = -1, lastTx = -1;
        ManagementObjectSearcher batQ;

        public void Start() { th = new Thread(Run) { IsBackground = true, Name = "sampler" }; th.Start(); }
        public void Stop() { stop = true; wake.Set(); }

        public void Reset()
        {
            lock (Lock)
            {
                foreach (var s in new[] { sRate, sVolt, sRemain, sLevel, sCpu, sGpu, sRam, sDown, sUp }) s.Reset();
                ResetAt = DateTime.Now; DrawnWh = ChargedWh = 0; hPow.Clear();
            }
        }

        void Init()
        {
            try { pcCpu = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); pcCpu.NextValue(); }
            catch { try { pcCpu = new PerformanceCounter("Processor", "% Processor Time", "_Total"); pcCpu.NextValue(); } catch { pcCpu = null; } }
            try { pcIdle = new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total"); pcIdle.NextValue(); } catch { pcIdle = null; }
            try { pcRead = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total"); pcRead.NextValue(); } catch { pcRead = null; }
            try { pcWrite = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total"); pcWrite.NextValue(); } catch { pcWrite = null; }
            try { catProc = new PerformanceCounterCategory("Process"); } catch { }
            try { if (PerformanceCounterCategory.Exists("GPU Engine")) catGpu = new PerformanceCounterCategory("GPU Engine"); } catch { }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    if (k != null) CpuName = (k.GetValue("ProcessorNameString") ?? "").ToString().Trim();
            }
            catch { }
        }

        public static void Log(string m) { try { Directory.CreateDirectory(Settings.Dir); File.AppendAllText(Path.Combine(Settings.Dir, "log.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + m + Environment.NewLine); } catch { } }

        void Run()
        {
            var t0i = DateTime.Now; Init(); Log("init " + (DateTime.Now - t0i).TotalMilliseconds + " ms");
            var sw = Stopwatch.StartNew();
            double last = -1; int tick = 0;
            while (!stop)
            {
                double t0 = sw.Elapsed.TotalSeconds;
                double dt = last < 0 ? 0 : t0 - last; last = t0;
                var tq = Stopwatch.StartNew();
                if (tick % 30 == 0) { try { BatteryStatic(); } catch (Exception ex) { Log("bst: " + ex.Message); } try { Services(); } catch (Exception ex) { Log("svc: " + ex.Message); } }
                if (tick % 2 == 0) { try { Gpus(); } catch (Exception ex) { Log("gpu: " + ex.Message); } try { Processes(); } catch (Exception ex) { Log("proc: " + ex.Message); } }
                try { Fast(dt); } catch (Exception ex) { Log("fast: " + ex); }
                tick++;
                int ms = Math.Max(250, Program.Cfg.Interval) - (int)((sw.Elapsed.TotalSeconds - t0) * 1000);
                wake.WaitOne(Math.Max(50, ms));
            }
        }

        static double U(object o) { try { return o == null ? 0 : Convert.ToDouble(o); } catch { return 0; } }
        static bool B(object o) { try { return o != null && Convert.ToBoolean(o); } catch { return false; } }

        void BatteryStatic()
        {
            double full = 0, design = 0;
            using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                foreach (ManagementObject o in s.Get()) using (o) full += U(o["FullChargedCapacity"]);
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT DesignedCapacity FROM BatteryStaticData"))
                    foreach (ManagementObject o in s.Get()) using (o) design += U(o["DesignedCapacity"]);
            }
            catch { }
            lock (Lock) { FullWh = full > 0 ? full / 1000 : double.NaN; DesignWh = design > 0 ? design / 1000 : double.NaN; }
        }

        void Services()
        {
            var map = new Dictionary<int, List<string>>();
            using (var s = new ManagementObjectSearcher("SELECT Name,ProcessId FROM Win32_Service WHERE State='Running'"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        int pid = Convert.ToInt32(o["ProcessId"]); if (pid <= 0) continue;
                        List<string> l; if (!map.TryGetValue(pid, out l)) map[pid] = l = new List<string>();
                        l.Add(Convert.ToString(o["Name"]));
                    }
            var res = map.ToDictionary(kv => kv.Key, kv => string.Join(", ", kv.Value));
            lock (Lock) svc = res;
        }

        void Gpus()
        {
            if (catGpu == null) return;
            var data = catGpu.ReadCategory();
            var col = data["utilization percentage"]; if (col == null) return;
            var next = new Dictionary<string, CounterSample>();
            var eng = new Dictionary<string, double>();
            var byPid = new Dictionary<int, double>();
            foreach (InstanceData d in col.Values)
            {
                string n = d.InstanceName; next[n] = d.Sample;
                CounterSample o;
                if (prevGpu == null || !prevGpu.TryGetValue(n, out o)) continue;
                double u = CounterSample.Calculate(o, d.Sample);
                if (!(u > 0)) continue;
                int li = n.IndexOf("_luid", StringComparison.Ordinal);
                string ek = li >= 0 ? n.Substring(li) : n;
                double cur; eng.TryGetValue(ek, out cur); eng[ek] = cur + u;
                int pid = 0;
                if (n.StartsWith("pid_") && li > 4) int.TryParse(n.Substring(4, li - 4), out pid);
                if (pid > 0) { double pu; byPid.TryGetValue(pid, out pu); if (u > pu) byPid[pid] = Math.Min(100, u); }
            }
            bool first = prevGpu == null;
            prevGpu = next;
            if (first) return;
            double tot = eng.Count > 0 ? Math.Min(100, eng.Values.Max()) : 0;
            lock (Lock) { Gpu = tot; gpuByPid = byPid; }
        }

        void Processes()
        {
            if (catProc == null) return;
            var data = catProc.ReadCategory();
            var cpuC = data["% processor time"]; var pidC = data["id process"]; var wsC = data["working set - private"]; var ioC = data["io data bytes/sec"];
            if (cpuC == null || pidC == null) return;
            var nextCpu = new Dictionary<int, CounterSample>(); var nextIo = new Dictionary<int, CounterSample>();
            Dictionary<int, double> gp; Dictionary<int, string> sv; double rate; bool onAC;
            lock (Lock) { gp = gpuByPid; sv = svc; rate = RateW; onAC = OnAC; }
            var list = new List<ProcInfo>();
            foreach (InstanceData d in cpuC.Values)
            {
                string inst = d.InstanceName;
                if (inst == "_Total" || inst == "Idle") continue;
                var pd = pidC[inst]; if (pd == null) continue;
                int pid = (int)pd.RawValue; if (pid == 0) continue;
                nextCpu[pid] = d.Sample;
                double cpu = 0; CounterSample o;
                if (prevCpu.TryGetValue(pid, out o)) cpu = Math.Max(0, CounterSample.Calculate(o, d.Sample) / Cores);
                double io = 0;
                if (ioC != null && ioC[inst] != null)
                {
                    var s = ioC[inst].Sample; nextIo[pid] = s;
                    if (prevIo.TryGetValue(pid, out o)) io = Math.Max(0, CounterSample.Calculate(o, s));
                }
                long ws = (wsC != null && wsC[inst] != null) ? wsC[inst].RawValue : 0;
                string name = inst; int h = name.IndexOf('#'); if (h > 0) name = name.Substring(0, h);
                var p = new ProcInfo { Name = name, Cpu = Math.Min(100, cpu), Mem = ws, Io = io };
                p.Pids.Add(pid);
                double g; if (gp.TryGetValue(pid, out g)) p.Gpu = g;
                string s2; if (sv.TryGetValue(pid, out s2)) p.Services = s2;
                list.Add(p);
            }
            bool first = prevCpu.Count == 0;
            prevCpu = nextCpu; prevIo = nextIo;
            if (first) return;

            if (Program.Cfg.Group)
            {
                var grouped = new List<ProcInfo>();
                foreach (var grp in list.GroupBy(p => p.Name.Equals("svchost", StringComparison.OrdinalIgnoreCase) ? "svchost#" + p.Pids[0] : p.Name.ToLowerInvariant()))
                {
                    var arr = grp.ToList();
                    if (arr.Count == 1) { grouped.Add(arr[0]); continue; }
                    var m = new ProcInfo { Name = arr[0].Name };
                    foreach (var p in arr) { m.Pids.AddRange(p.Pids); m.Cpu += p.Cpu; m.Gpu += p.Gpu; m.Io += p.Io; m.Mem += p.Mem; }
                    m.Cpu = Math.Min(100, m.Cpu); m.Gpu = Math.Min(100, m.Gpu);
                    m.Services = string.Join(", ", arr.Select(p => p.Services).Where(x => x.Length > 0).Distinct());
                    grouped.Add(m);
                }
                list = grouped;
            }

            double draw = (!onAC && rate < 0) ? -rate : double.NaN;
            double total = list.Sum(p => p.Cpu + 0.5 * p.Gpu);
            foreach (var p in list) p.EstW = total > 0 ? (p.Cpu + 0.5 * p.Gpu) / total * draw : (double.IsNaN(draw) ? double.NaN : 0);
            lock (Lock) Procs = list;
        }

        void Fast(double dt)
        {
            double cpu = pcCpu != null ? Math.Min(100, Math.Max(0, pcCpu.NextValue())) : double.NaN;
            var m = new Native.MEMORYSTATUSEX();
            Native.GlobalMemoryStatusEx(m);
            double disk = pcIdle != null ? Math.Max(0, Math.Min(100, 100 - pcIdle.NextValue())) : double.NaN;
            double dr = pcRead != null ? pcRead.NextValue() : 0, dw = pcWrite != null ? pcWrite.NextValue() : 0;

            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var t = ni.NetworkInterfaceType;
                if (t == NetworkInterfaceType.Loopback || t == NetworkInterfaceType.Tunnel) continue;
                if (ni.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase) || ni.Description.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                try { var s = ni.GetIPStatistics(); rx += s.BytesReceived; tx += s.BytesSent; } catch { }
            }
            double down = (lastRx >= 0 && dt > 0) ? Math.Max(0, (rx - lastRx) / dt) : 0;
            double up = (lastTx >= 0 && dt > 0) ? Math.Max(0, (tx - lastTx) / dt) : 0;
            lastRx = rx; lastTx = tx;

            // battery (same WMI source HWiNFO uses)
            bool has = false, online = false, charging = false;
            double cr = 0, dis = 0, volt = 0, rem = 0; int nb = 0;
            try
            {
                if (batQ == null) batQ = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new ObjectQuery("SELECT ChargeRate,DischargeRate,Voltage,RemainingCapacity,PowerOnline,Charging FROM BatteryStatus"));
                foreach (ManagementObject o in batQ.Get())
                    using (o)
                    {
                        nb++; cr += U(o["ChargeRate"]); double d = U(o["DischargeRate"]); if (d < 1e6) dis += d;
                        volt += U(o["Voltage"]); rem += U(o["RemainingCapacity"]);
                        if (B(o["PowerOnline"])) online = true; if (B(o["Charging"])) charging = true;
                    }
                has = nb > 0;
            }
            catch { has = false; }
            if (!has) online = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;

            lock (Lock)
            {
                Cpu = cpu; Ram = m.dwMemoryLoad; RamTotal = m.ullTotalPhys; RamUsed = m.ullTotalPhys - m.ullAvailPhys;
                Disk = disk; DiskR = dr; DiskW = dw; Down = down; Up = up;
                HasBattery = has; OnAC = online; Charging = charging;
                if (has)
                {
                    RateW = cr > 0 ? cr / 1000.0 : -dis / 1000.0;
                    Volt = volt / nb / 1000.0;
                    RemainWh = rem / 1000.0;
                    Level = FullWh > 0 ? Math.Min(100, RemainWh / FullWh * 100) : SystemInformation.PowerStatus.BatteryLifePercent * 100;
                }
                sCpu.Add(Cpu, dt); sRam.Add(Ram, dt); sGpu.Add(Gpu, dt); sDown.Add(Down, dt); sUp.Add(Up, dt);
                if (has)
                {
                    sRate.Add(RateW, dt); sVolt.Add(Volt, dt); sRemain.Add(RemainWh, dt); sLevel.Add(Level, dt);
                    if (dt > 0) { if (RateW < 0) DrawnWh += -RateW * dt / 3600; else ChargedWh += RateW * dt / 3600; }
                    hPow.Add(-RateW);
                }
                hCpu.Add(Cpu); hRam.Add(Ram); hGpu.Add(Gpu); hDisk.Add(Disk); hDown.Add(Down); hUp.Add(Up);
            }
        }
    }

    // ------------------------------------------------------------------ Claude usage
    class Limit { public string Key, Name; public double Pct; public DateTime? Resets; }

    class ClaudeMon
    {
        public readonly object Lock = new object();
        public List<Limit> Limits = new List<Limit>(), CodexLimits = new List<Limit>();
        public string CodexStatus = ""; public DateTime CodexUpdated = DateTime.MinValue;
        public List<Limit> GeminiLimits = new List<Limit>();
        public string GeminiStatus = ""; public DateTime GeminiUpdated = DateTime.MinValue;
        DateTime lastGeminiTry = DateTime.MinValue, geminiBackoffUntil = DateTime.MinValue;
        DateTime lastCodexTry = DateTime.MinValue, codexBackoffUntil = DateTime.MinValue;
        public string PlanStatus = "", LocalStatus = "";
        public DateTime PlanUpdated = DateTime.MinValue, LocalUpdated = DateTime.MinValue;
        public long TIn, TOut, TCw, TCr, T5h; public int TMsgs;
        public List<KeyValuePair<string, long>> ByModel = new List<KeyValuePair<string, long>>();

        Thread th; volatile bool stop; readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile bool forcePlan;
        DateTime lastPlanTry = DateTime.MinValue, lastLocal = DateTime.MinValue, planBackoffUntil = DateTime.MinValue;
        class Entry { public DateTime Ts; public long In, Out, Cw, Cr; public string Model; }
        readonly Dictionary<string, long> offsets = new Dictionary<string, long>();
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        readonly JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public void Start() { th = new Thread(Run) { IsBackground = true, Name = "claude" }; th.Start(); }
        public void Stop() { stop = true; wake.Set(); }
        public void Refresh() { forcePlan = true; wake.Set(); }

        public Limit Get(string key) { lock (Lock) return Limits.FirstOrDefault(l => l.Key == key); }
        public Limit GetCodex(string key) { lock (Lock) return CodexLimits.FirstOrDefault(l => l.Key == key); }
        public Limit GetGemini(string key) { lock (Lock) return GeminiLimits.FirstOrDefault(l => l.Key == key); }

        void Run()
        {
            Thread.Sleep(1500);
            while (!stop)
            {
                var now = DateTime.Now;
                if (Program.Cfg.ClaudePlan && (forcePlan || (now - lastPlanTry).TotalSeconds > 180) && now > planBackoffUntil)
                {
                    forcePlan = false; lastPlanTry = now;
                    try { FetchPlan(); } catch (Exception ex) { lock (Lock) PlanStatus = ex.Message; }
                }
                if (Program.Cfg.CodexPlan && (forcePlan || (now - lastCodexTry).TotalSeconds > 180) && now > codexBackoffUntil)
                {
                    lastCodexTry = now;
                    try { FetchCodex(); } catch (Exception ex) { lock (Lock) CodexStatus = ex.Message; }
                }
                if (Program.Cfg.GeminiPlan && (forcePlan || (now - lastGeminiTry).TotalSeconds > 180) && now > geminiBackoffUntil)
                {
                    lastGeminiTry = now;
                    try { FetchGemini(); } catch (Exception ex) { lock (Lock) GeminiStatus = ex.Message; }
                }
                if (Program.Cfg.ClaudeLocal && (now - lastLocal).TotalSeconds > 60)
                {
                    lastLocal = now;
                    try { ScanLocal(); } catch (Exception ex) { lock (Lock) LocalStatus = ex.Message; }
                }
                wake.WaitOne(10000);
            }
        }

        static string Home { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

        void FetchPlan()
        {
            string cred = Path.Combine(Home, ".claude", ".credentials.json");
            if (!File.Exists(cred)) { lock (Lock) PlanStatus = "No Claude Code login found on this PC."; return; }
            var root = js.DeserializeObject(File.ReadAllText(cred)) as Dictionary<string, object>;
            Dictionary<string, object> o = null;
            if (root != null && root.ContainsKey("claudeAiOauth")) o = root["claudeAiOauth"] as Dictionary<string, object>;
            string tok = o != null && o.ContainsKey("accessToken") ? o["accessToken"] as string : null;
            if (string.IsNullOrEmpty(tok)) { lock (Lock) PlanStatus = "Claude Code login has no access token."; return; }
            if (o.ContainsKey("expiresAt"))
            {
                long exp = Convert.ToInt64(o["expiresAt"]);
                if (DateTimeOffset.FromUnixTimeMilliseconds(exp) < DateTimeOffset.UtcNow)
                { lock (Lock) PlanStatus = "Login expired — open Claude Code once to refresh it."; return; }
            }
            var req = (HttpWebRequest)WebRequest.Create("https://api.anthropic.com/api/oauth/usage");
            req.Headers["Authorization"] = "Bearer " + tok;
            req.Headers["anthropic-beta"] = "oauth-2025-04-20";
            req.UserAgent = "PulseBar/1.0"; req.Accept = "application/json"; req.Timeout = 15000;
            string body;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream())) body = sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                int code = r == null ? 0 : (int)r.StatusCode;
                string msg = code == 401 ? "Login rejected — open Claude Code to refresh it."
                           : code == 429 ? "Rate limited — will retry in a few minutes."
                           : "Couldn't reach Anthropic: " + ex.Message;
                if (code == 429) planBackoffUntil = DateTime.Now.AddMinutes(5);
                lock (Lock) PlanStatus = msg;
                return;
            }
            var data = js.DeserializeObject(body) as Dictionary<string, object>;
            var list = new List<Limit>();
            if (data != null)
                foreach (var kv in data)
                {
                    var d = kv.Value as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("utilization") || d["utilization"] == null) continue;
                    var l = new Limit { Key = kv.Key, Name = Pretty(kv.Key), Pct = Convert.ToDouble(d["utilization"], CultureInfo.InvariantCulture) };
                    if (d.ContainsKey("resets_at") && d["resets_at"] is string)
                    {
                        DateTime t;
                        if (DateTime.TryParse((string)d["resets_at"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) l.Resets = t.ToLocalTime();
                    }
                    list.Add(l);
                }
            var order = new[] { "five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet" };
            list = list.OrderBy(l => { int i = Array.IndexOf(order, l.Key); return i < 0 ? 99 : i; }).ToList();
            lock (Lock) { Limits = list; PlanStatus = list.Count == 0 ? "No limits reported for this account." : ""; PlanUpdated = DateTime.Now; }
        }

        // ChatGPT / Codex plan limits: the same request the Codex CLI makes for /status.
        void FetchCodex()
        {
            string home = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrEmpty(home)) home = Path.Combine(Home, ".codex");
            string auth = Path.Combine(home, "auth.json");
            if (!File.Exists(auth)) { lock (Lock) CodexStatus = "No Codex login found on this PC."; return; }
            var root = js.DeserializeObject(File.ReadAllText(auth)) as Dictionary<string, object>;
            var tokens = root != null && root.ContainsKey("tokens") ? root["tokens"] as Dictionary<string, object> : null;
            string tok = tokens != null && tokens.ContainsKey("access_token") ? tokens["access_token"] as string : null;
            string acct = tokens != null && tokens.ContainsKey("account_id") ? tokens["account_id"] as string : null;
            if (string.IsNullOrEmpty(tok)) { lock (Lock) CodexStatus = "Codex is signed in with an API key, not a ChatGPT plan."; return; }
            var req = (HttpWebRequest)WebRequest.Create("https://chatgpt.com/backend-api/wham/usage");
            req.Headers["Authorization"] = "Bearer " + tok;
            if (!string.IsNullOrEmpty(acct)) req.Headers["ChatGPT-Account-Id"] = acct;
            req.UserAgent = "codex-cli"; req.Accept = "application/json"; req.Timeout = 15000;
            string body;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream())) body = sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse; int code = r == null ? 0 : (int)r.StatusCode;
                string msg = code == 401 || code == 403 ? "Codex login expired — open Codex once to refresh it."
                           : code == 429 ? "Rate limited — will retry in a few minutes." : "Couldn't reach ChatGPT: " + ex.Message;
                if (code == 429) codexBackoffUntil = DateTime.Now.AddMinutes(5);
                lock (Lock) CodexStatus = msg; return;
            }
            var data = js.DeserializeObject(body) as Dictionary<string, object>;
            var list = new List<Limit>();
            var rl = data != null && data.ContainsKey("rate_limit") ? data["rate_limit"] as Dictionary<string, object> : null;
            if (rl != null)
                foreach (var wk in new[] { "primary_window", "secondary_window" })
                {
                    var w = rl.ContainsKey(wk) ? rl[wk] as Dictionary<string, object> : null;
                    if (w == null || !w.ContainsKey("used_percent") || w["used_percent"] == null) continue;
                    double secs = w.ContainsKey("limit_window_seconds") && w["limit_window_seconds"] != null ? Convert.ToDouble(w["limit_window_seconds"], CultureInfo.InvariantCulture) : 0;
                    bool weekly = secs > 86400;
                    var l = new Limit { Key = weekly ? "seven_day" : "five_hour", Name = weekly ? "Weekly" : "Current session (" + (secs > 0 ? Math.Round(secs / 3600) + " h" : "5 h") + ")", Pct = Convert.ToDouble(w["used_percent"], CultureInfo.InvariantCulture) };
                    if (w.ContainsKey("reset_at") && w["reset_at"] != null)
                        l.Resets = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(w["reset_at"], CultureInfo.InvariantCulture)).LocalDateTime;
                    list.Add(l);
                }
            var sc = data != null && data.ContainsKey("spend_control") ? data["spend_control"] as Dictionary<string, object> : null;
            var il = sc != null && sc.ContainsKey("individual_limit") ? sc["individual_limit"] as Dictionary<string, object> : null;
            if (il != null && il.ContainsKey("used_percent") && il["used_percent"] != null)
            {
                var l = new Limit { Key = "monthly", Name = "Monthly spend limit", Pct = Convert.ToDouble(il["used_percent"], CultureInfo.InvariantCulture) };
                if (il.ContainsKey("reset_at") && il["reset_at"] != null) l.Resets = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(il["reset_at"], CultureInfo.InvariantCulture)).LocalDateTime;
                list.Add(l);
            }
            list = list.OrderBy(l => l.Key == "five_hour" ? 0 : l.Key == "seven_day" ? 1 : 2).ToList();
            lock (Lock) { CodexLimits = list; CodexStatus = list.Count == 0 ? "No limits reported for this account." : ""; CodexUpdated = DateTime.Now; }
        }

        // ---------- Gemini / Antigravity (same approach as CodeZeno's usage monitor)
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
        [DllImport("advapi32.dll")] static extern void CredFree(IntPtr cred);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public int Flags, Type; public string TargetName, Comment; public long LastWritten;
            public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist, AttributeCount; public IntPtr Attributes;
            public string TargetAlias, UserName;
        }

        string gAccess; DateTime gExpiry = DateTime.MinValue; string gProject;
        List<KeyValuePair<string, string>> gClients; string gClientsKey;
        const string GeminiUA = "antigravity/cli/1.4.0";
        static readonly string[] GeminiBases = { "https://daily-cloudcode-pa.googleapis.com", "https://cloudcode-pa.googleapis.com", "https://daily-cloudcode-pa.sandbox.googleapis.com" };

        static string ReadCredential(string target)
        {
            IntPtr p;
            if (!CredRead(target, 1, 0, out p)) return null;
            try
            {
                var c = (CREDENTIAL)Marshal.PtrToStructure(p, typeof(CREDENTIAL));
                if (c.CredentialBlobSize <= 0) return null;
                var b = new byte[c.CredentialBlobSize]; Marshal.Copy(c.CredentialBlob, b, 0, b.Length);
                return (b.Length >= 2 && b[1] == 0) ? Encoding.Unicode.GetString(b) : Encoding.UTF8.GetString(b);
            }
            finally { CredFree(p); }
        }

        // The OAuth client id/secret aren't stored with the login; Antigravity ships them inside its binary.
        List<KeyValuePair<string, string>> GeminiClients()
        {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var cands = new[] {
                Path.Combine(Home, ".gemini", "bin", "agy.exe"),
                Path.Combine(la, "Programs", "Antigravity", "resources", "bin", "language_server.exe"),
                Path.Combine(la, "Programs", "Antigravity IDE", "resources", "bin", "language_server.exe"),
                Path.Combine(la, "agy", "bin", "agy.exe"),
                Path.Combine(pf, "Antigravity", "resources", "bin", "language_server.exe") };
            foreach (var path in cands)
            {
                if (!File.Exists(path)) continue;
                var fi = new FileInfo(path);
                string key = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (gClients != null && gClientsKey == key) return gClients;
                var ids = new HashSet<string>(); var secrets = new HashSet<string>();
                ScanBinary(path, ids, secrets);
                if (ids.Count == 0 || secrets.Count == 0) continue;
                var pairs = new List<KeyValuePair<string, string>>();
                foreach (var i in ids) foreach (var s in secrets) pairs.Add(new KeyValuePair<string, string>(i, s));
                gClients = pairs; gClientsKey = key;
                return pairs;
            }
            return new List<KeyValuePair<string, string>>();
        }

        static void ScanBinary(string path, HashSet<string> ids, HashSet<string> secrets)
        {
            byte[] idTail = Encoding.ASCII.GetBytes(".apps.googleusercontent.com"), sec = Encoding.ASCII.GetBytes("GOCSPX-");
            const int chunk = 8 << 20, overlap = 256;
            var buf = new byte[chunk + overlap];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int carry = 0, read;
                while ((read = fs.Read(buf, carry, chunk)) > 0)
                {
                    int len = carry + read;
                    for (int i = 0; i + sec.Length <= len; i++)
                    {
                        if (buf[i] == sec[0] && Match(buf, i, sec))
                        {
                            int e = i + sec.Length, n = 0;
                            while (e + n < len && n < 40 && IsTok(buf[e + n])) n++;
                            if (n >= 28) secrets.Add(Encoding.ASCII.GetString(buf, i, sec.Length + 28));
                        }
                        else if (buf[i] == idTail[0] && Match(buf, i, idTail))
                        {
                            int st = i;
                            while (st > 0 && i - st < 100 && (char.IsLetterOrDigit((char)buf[st - 1]) || buf[st - 1] == '-')) st--;
                            if (i - st >= 10) ids.Add(Encoding.ASCII.GetString(buf, st, i - st + idTail.Length));
                        }
                    }
                    carry = Math.Min(overlap, len);
                    Buffer.BlockCopy(buf, len - carry, buf, 0, carry);
                }
            }
        }
        static bool Match(byte[] b, int at, byte[] pat) { if (at + pat.Length > b.Length) return false; for (int j = 0; j < pat.Length; j++) if (b[at + j] != pat[j]) return false; return true; }
        static bool IsTok(byte c) { return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-' || c == '_'; }

        bool RefreshGemini(string refresh, out string err)
        {
            err = null;
            var pairs = GeminiClients();
            if (pairs.Count == 0) { err = "Antigravity isn't installed, so its login can't be refreshed."; return false; }
            foreach (var pr in pairs)
            {
                var req = (HttpWebRequest)WebRequest.Create("https://oauth2.googleapis.com/token");
                req.Method = "POST"; req.ContentType = "application/x-www-form-urlencoded"; req.Timeout = 15000;
                var body = Encoding.ASCII.GetBytes("client_id=" + Uri.EscapeDataString(pr.Key) + "&client_secret=" + Uri.EscapeDataString(pr.Value) +
                    "&refresh_token=" + Uri.EscapeDataString(refresh) + "&grant_type=refresh_token");
                try
                {
                    using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream()))
                    {
                        var d = js.DeserializeObject(sr.ReadToEnd()) as Dictionary<string, object>;
                        if (d == null || !d.ContainsKey("access_token")) continue;
                        gAccess = (string)d["access_token"];
                        double ttl = d.ContainsKey("expires_in") ? Convert.ToDouble(d["expires_in"], CultureInfo.InvariantCulture) : 3000;
                        gExpiry = DateTime.UtcNow.AddSeconds(ttl);
                        if (pairs.Count > 1) { gClients = new List<KeyValuePair<string, string>> { pr }; }
                        return true;
                    }
                }
                catch (WebException ex)
                {
                    string eb = "";
                    var r = ex.Response as HttpWebResponse;
                    if (r != null) try { using (var sr = new StreamReader(r.GetResponseStream())) eb = sr.ReadToEnd(); } catch { }
                    if (eb.Contains("invalid_grant")) { err = "Antigravity login expired — open Antigravity once to sign in again."; return false; }
                    err = "Couldn't refresh the Antigravity login: " + ex.Message;
                }
            }
            if (err == null) err = "Couldn't refresh the Antigravity login.";
            return false;
        }

        string GeminiPost(string url, string json, out int code)
        {
            code = 0;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST"; req.ContentType = "application/json"; req.UserAgent = GeminiUA; req.Accept = "application/json"; req.Timeout = 20000;
            req.Headers["Authorization"] = "Bearer " + gAccess;
            var b = Encoding.UTF8.GetBytes(json);
            try
            {
                using (var rs = req.GetRequestStream()) rs.Write(b, 0, b.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream())) { code = (int)resp.StatusCode; return sr.ReadToEnd(); }
            }
            catch (WebException ex) { var r = ex.Response as HttpWebResponse; code = r == null ? -1 : (int)r.StatusCode; return null; }
        }

        void FetchGemini()
        {
            string blob = ReadCredential("gemini:antigravity");
            if (blob == null) { lock (Lock) GeminiStatus = "No Antigravity login found on this PC."; return; }
            var root = js.DeserializeObject(blob.Trim('\0', ' ', '\r', '\n')) as Dictionary<string, object>;
            var tk = root != null && root.ContainsKey("token") ? root["token"] as Dictionary<string, object> : root;
            if (tk == null) { lock (Lock) GeminiStatus = "Couldn't read the Antigravity login."; return; }
            string access = tk.ContainsKey("access_token") ? tk["access_token"] as string : null;
            string refresh = tk.ContainsKey("refresh_token") ? tk["refresh_token"] as string : null;
            DateTime exp = DateTime.MinValue;
            if (tk.ContainsKey("expiry") && tk["expiry"] is string)
            {
                DateTime t; if (DateTime.TryParse((string)tk["expiry"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) exp = t;
            }
            // prefer whichever token is fresher: ours (from an earlier refresh) or the stored one
            if (string.IsNullOrEmpty(gAccess) || (exp > gExpiry && !string.IsNullOrEmpty(access))) { gAccess = access; gExpiry = exp == DateTime.MinValue ? DateTime.UtcNow.AddMinutes(30) : exp; }
            string err;
            if (string.IsNullOrEmpty(gAccess) || gExpiry < DateTime.UtcNow.AddSeconds(60))
            {
                if (string.IsNullOrEmpty(refresh)) { lock (Lock) GeminiStatus = "Antigravity login expired — open Antigravity once."; return; }
                if (!RefreshGemini(refresh, out err)) { lock (Lock) GeminiStatus = err; return; }
            }

            bool retried = false;
        again:
            int code = 0; List<Limit> list = null; string lastErr = null;
            foreach (var bse in GeminiBases)
            {
                if (gProject == null)
                {
                    string lr = GeminiPost(bse + "/v1internal:loadCodeAssist", "{\"metadata\":{\"ideType\":\"ANTIGRAVITY\"}}", out code);
                    if (code == 401 || code == 403) break;
                    var ld = lr == null ? null : js.DeserializeObject(lr) as Dictionary<string, object>;
                    if (ld != null && ld.ContainsKey("cloudaicompanionProject"))
                    {
                        var pv = ld["cloudaicompanionProject"];
                        var pd = pv as Dictionary<string, object>;
                        gProject = pd != null && pd.ContainsKey("id") ? Convert.ToString(pd["id"]) : Convert.ToString(pv);
                    }
                }
                string projJson = string.IsNullOrEmpty(gProject) ? "{}" : "{\"project\":" + js.Serialize(gProject) + "}";
                string sr = GeminiPost(bse + "/v1internal:retrieveUserQuotaSummary", projJson, out code);
                if (code == 401 || code == 403) break;
                if (sr != null) { list = ParseSummary(sr); if (list != null) break; }
                string mr = GeminiPost(bse + "/v1internal:fetchAvailableModels", projJson, out code);
                if (code == 401 || code == 403) break;
                if (mr != null) { list = ParseModels(mr); if (list != null) break; }
                lastErr = "Gemini quota service didn't answer (HTTP " + code + ").";
            }
            if ((code == 401 || code == 403) && list == null)
            {
                if (!retried && !string.IsNullOrEmpty(refresh) && RefreshGemini(refresh, out err)) { retried = true; goto again; }
                lock (Lock) GeminiStatus = "Antigravity login rejected — open Antigravity once to sign in again."; return;
            }
            if (code == 429) geminiBackoffUntil = DateTime.Now.AddMinutes(5);
            if (list == null) { lock (Lock) GeminiStatus = lastErr ?? "Couldn't read Gemini limits."; return; }
            lock (Lock) { GeminiLimits = list; GeminiStatus = list.Count == 0 ? "No Gemini limits reported for this account." : ""; GeminiUpdated = DateTime.Now; }
        }

        static double UsedPct(Dictionary<string, object> d)
        {
            if (d == null || !d.ContainsKey("remainingFraction") || d["remainingFraction"] == null) return 0;
            double rf = Convert.ToDouble(d["remainingFraction"], CultureInfo.InvariantCulture);
            return (1 - Math.Max(0, Math.Min(1, rf))) * 100;
        }
        static DateTime? ResetOf(Dictionary<string, object> d)
        {
            DateTime t;
            if (d != null && d.ContainsKey("resetTime") && d["resetTime"] is string &&
                DateTime.TryParse((string)d["resetTime"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) return t.ToLocalTime();
            return null;
        }
        static string Str(Dictionary<string, object> d, string k) { return d != null && d.ContainsKey(k) && d[k] != null ? Convert.ToString(d[k]) : ""; }

        List<Limit> ParseSummary(string json)
        {
            var d = js.DeserializeObject(json) as Dictionary<string, object>;
            var groups = d != null && d.ContainsKey("groups") ? d["groups"] as object[] : null;
            if (groups == null) return null;
            Dictionary<string, object> gemini = null, argon = null;
            var named = new List<Dictionary<string, object>>();
            foreach (var go in groups)
            {
                var g = go as Dictionary<string, object>; if (g == null) continue;
                string txt = (Str(g, "displayName") + " " + Str(g, "description")).ToLowerInvariant();
                var bks = (g.ContainsKey("buckets") ? g["buckets"] as object[] : null) ?? new object[0];
                string ids = string.Join(" ", bks.Select(b => (Str(b as Dictionary<string, object>, "bucketId") + " " + Str(b as Dictionary<string, object>, "displayName")).ToLowerInvariant()));
                if (txt.Contains("argon") || ids.Contains("argon")) argon = argon ?? g;
                else if (txt.Contains("gemini") || ids.Split(' ').Any(x => x.StartsWith("gemini-"))) gemini = gemini ?? g;
                named.Add(g);
            }
            var main = gemini ?? argon ?? (named.Count == 1 ? named[0] : null);
            var list = new List<Limit>();
            foreach (var g in named)
            {
                bool isMain = g == main;
                string gname = Str(g, "displayName"); if (gname.Length == 0) gname = "Models";
                var bks = (g.ContainsKey("buckets") ? g["buckets"] as object[] : null) ?? new object[0];
                foreach (var bo in bks)
                {
                    var b = bo as Dictionary<string, object>; if (b == null) continue;
                    string win = Str(b, "window").ToLowerInvariant();
                    bool five = win == "5h", week = win == "weekly";
                    if (!five && !week) continue;
                    string key = isMain ? (five ? "five_hour" : "seven_day") : "g:" + Str(b, "bucketId") + ":" + win;
                    var l = new Limit { Key = key, Name = gname + " — " + (five ? "5-hour" : "weekly"), Pct = UsedPct(b), Resets = ResetOf(b) };
                    var existing = list.FirstOrDefault(x => x.Key == key);
                    if (existing == null) list.Add(l);
                    else if (l.Pct > existing.Pct) { existing.Pct = l.Pct; existing.Resets = l.Resets; }
                }
            }
            return list.OrderBy(l => l.Key == "five_hour" ? 0 : l.Key == "seven_day" ? 1 : 2).ToList();
        }

        List<Limit> ParseModels(string json)
        {
            var d = js.DeserializeObject(json) as Dictionary<string, object>;
            var models = d != null && d.ContainsKey("models") ? d["models"] as Dictionary<string, object> : null;
            if (models == null) return null;
            Limit best = null;
            foreach (var kv in models)
            {
                if (!kv.Key.StartsWith("gemini", StringComparison.OrdinalIgnoreCase)) continue;
                var m = kv.Value as Dictionary<string, object>;
                var q = m != null && m.ContainsKey("quotaInfo") ? m["quotaInfo"] as Dictionary<string, object> : null;
                if (q == null) continue;
                var l = new Limit { Key = "five_hour", Name = "Busiest Gemini model (" + kv.Key + ")", Pct = UsedPct(q), Resets = ResetOf(q) };
                if (best == null || l.Pct > best.Pct) best = l;
            }
            return best == null ? new List<Limit>() : new List<Limit> { best };
        }

        static string Pretty(string k)
        {
            switch (k)
            {
                case "five_hour": return "Current session (5 h)";
                case "seven_day": return "Weekly — all models";
                case "seven_day_opus": return "Weekly — Opus";
                case "seven_day_sonnet": return "Weekly — Sonnet";
            }
            var s = k.Replace('_', ' ');
            return s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : s;
        }

        void ScanLocal()
        {
            string dir = Path.Combine(Home, ".claude", "projects");
            if (!Directory.Exists(dir)) { lock (Lock) LocalStatus = "No Claude Code history on this PC."; return; }
            var now = DateTime.Now;
            var cutoff = now.Date < now.AddHours(-5) ? now.Date : now.AddHours(-5);
            foreach (var f in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories))
            {
                FileInfo fi;
                try { fi = new FileInfo(f); } catch { continue; }
                if (fi.LastWriteTime < cutoff) continue;
                long off; offsets.TryGetValue(f, out off);
                if (fi.Length < off) off = 0;
                if (fi.Length == off) continue;
                try
                {
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        fs.Seek(off, SeekOrigin.Begin);
                        var buf = new byte[fi.Length - off];
                        int read = 0, r;
                        while (read < buf.Length && (r = fs.Read(buf, read, buf.Length - read)) > 0) read += r;
                        int lastNl = Array.LastIndexOf(buf, (byte)'\n', read - 1);
                        if (lastNl < 0) continue;
                        string text = Encoding.UTF8.GetString(buf, 0, lastNl + 1);
                        off += lastNl + 1;
                        foreach (var line in text.Split('\n')) ParseLine(line, cutoff);
                    }
                    offsets[f] = off;
                }
                catch { }
            }
            foreach (var k in entries.Where(kv => kv.Value.Ts < cutoff).Select(kv => kv.Key).ToList()) entries.Remove(k);

            long tin = 0, tout = 0, tcw = 0, tcr = 0, t5 = 0; int msgs = 0;
            var models = new Dictionary<string, long>();
            var five = now.AddHours(-5);
            foreach (var e in entries.Values)
            {
                long tot = e.In + e.Out + e.Cw + e.Cr;
                if (e.Ts >= five) t5 += tot;
                if (e.Ts < now.Date) continue;
                tin += e.In; tout += e.Out; tcw += e.Cw; tcr += e.Cr; msgs++;
                long cur; models.TryGetValue(e.Model, out cur); models[e.Model] = cur + tot;
            }
            lock (Lock)
            {
                TIn = tin; TOut = tout; TCw = tcw; TCr = tcr; T5h = t5; TMsgs = msgs;
                ByModel = models.OrderByDescending(kv => kv.Value).ToList();
                LocalStatus = ""; LocalUpdated = DateTime.Now;
            }
        }

        void ParseLine(string line, DateTime cutoff)
        {
            if (line.Length < 20 || line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0 || line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0) return;
            Dictionary<string, object> d;
            try { d = js.DeserializeObject(line) as Dictionary<string, object>; } catch { return; }
            if (d == null || !d.ContainsKey("message") || !d.ContainsKey("timestamp")) return;
            var msg = d["message"] as Dictionary<string, object>;
            if (msg == null || !msg.ContainsKey("usage")) return;
            var u = msg["usage"] as Dictionary<string, object>;
            if (u == null) return;
            DateTime ts;
            if (!DateTime.TryParse(Convert.ToString(d["timestamp"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out ts)) return;
            ts = ts.ToLocalTime();
            if (ts < cutoff) return;
            string id = (msg.ContainsKey("id") ? Convert.ToString(msg["id"]) : "") + ":" + (d.ContainsKey("requestId") ? Convert.ToString(d["requestId"]) : ts.Ticks.ToString());
            Func<string, long> g = k => u.ContainsKey(k) && u[k] != null ? Convert.ToInt64(u[k]) : 0;
            string model = msg.ContainsKey("model") ? Convert.ToString(msg["model"]) : "?";
            if (model == "<synthetic>") return;
            entries[id] = new Entry { Ts = ts, In = g("input_tokens"), Out = g("output_tokens"), Cw = g("cache_creation_input_tokens"), Cr = g("cache_read_input_tokens"), Model = model };
        }
    }

    // ------------------------------------------------------------------ drawing helpers
    static class Draw
    {
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = rad * 2;
            if (rad <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        public static void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }
        public static void Spark(Graphics g, RectangleF r, double[] v, double scale, Color c)
        {
            if (v == null || v.Length < 2) return;
            double max = scale > 0 ? scale : Math.Max(1, v.Max() * 1.15);
            var pts = new List<PointF>();
            float step = r.Width / (Math.Max(v.Length, 60) - 1);
            float x0 = r.Right - step * (v.Length - 1);
            for (int i = 0; i < v.Length; i++)
            {
                double f = Math.Max(0, Math.Min(1, v[i] / max));
                pts.Add(new PointF(x0 + i * step, (float)(r.Bottom - f * r.Height)));
            }
            var area = new List<PointF>(pts); area.Add(new PointF(pts[pts.Count - 1].X, r.Bottom)); area.Add(new PointF(pts[0].X, r.Bottom));
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), T.Alpha(c, 110), T.Alpha(c, 0), 90f)) g.FillPolygon(b, area.ToArray());
            using (var p = new Pen(c, Math.Max(1f, Program.S(1.4f)))) g.DrawLines(p, pts.ToArray());
            g.SmoothingMode = old;
        }
        public static void Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            TextRenderer.DrawText(g, s, f, new Point((int)x, (int)y), c, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        public static void TextR(Graphics g, string s, Font f, Color c, float right, float y)
        {
            var sz = TextRenderer.MeasureText(g, s, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, s, f, new Point((int)(right - sz.Width), (int)y), c, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        public static Icon MakeIcon()
        {
            int n = 32;
            using (var bmp = new Bitmap(n, n))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                    FillRound(g, new RectangleF(1, 1, n - 2, n - 2), 7, T.C(0x1f6feb));
                    using (var p = new Pen(Color.White, 3f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(p, new[] { new PointF(5, 17), new PointF(11, 17), new PointF(14, 8), new PointF(19, 25), new PointF(22, 15), new PointF(27, 15) });
                }
                IntPtr h = bmp.GetHicon();
                var ic = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return ic;
            }
        }
    }

    // ------------------------------------------------------------------ taskbar strip
    static class TaskbarProbe
    {
        public static volatile int IconsRight = -1;
        public static void Start()
        {
            var th = new Thread(() => { while (true) { try { Probe(); } catch { } Thread.Sleep(6000); } }) { IsBackground = true, Name = "probe" };
            th.SetApartmentState(ApartmentState.MTA); th.Start();
        }
        static void Probe()
        {
            IntPtr tray = Native.FindWindow("Shell_TrayWnd", null); if (tray == IntPtr.Zero) return;
            var root = System.Windows.Automation.AutomationElement.FromHandle(tray);
            var all = root.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
            double right = -1;
            foreach (System.Windows.Automation.AutomationElement e in all)
            {
                var c = e.Current; string cls = c.ClassName ?? "", id = c.AutomationId ?? "";
                bool icon = cls.Contains("TaskListButton") || id == "StartButton" || id == "SearchButton" || id == "TaskViewButton" || id == "WidgetsButton" || id == "CopilotButton";
                if (!icon) continue;
                var r = c.BoundingRectangle; if (r.IsEmpty || r.Width <= 0) continue;
                right = Math.Max(right, r.Right);
            }
            IconsRight = (int)right;
        }
    }

    class BarForm : Form
    {
        readonly System.Windows.Forms.Timer timer;
        readonly NotifyIcon tray;
        DetailForm detail;
        readonly Font fText, fGlyph;
        readonly StringFormat sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        readonly ContextMenuStrip menu;
        bool hover, down, moved; Point downPt; int downLeft;
        DateTime detailHiddenAt = DateTime.MinValue;
        int snapTicks;

        public BarForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            Text = "PulseBar"; TopMost = true;
            fText = Pick(9f, "Segoe UI Variable Text", "Segoe UI");
            fGlyph = new Font("Segoe UI Symbol", 10f);
            menu = new ContextMenuStrip();
            menu.Items.Add("Show details", null, (s, e) => ToggleDetail(true));
            menu.Items.Add("Reset power / stats", null, (s, e) => Program.Sys.Reset());
            menu.Items.Add("Settings…", null, (s, e) => OpenSettings());
            menu.Items.Add("Put back next to the tray", null, (s, e) => { Program.Cfg.OffsetX = -1; Program.Cfg.Save(); Tick(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit PulseBar", null, (s, e) => { tray.Visible = false; Application.Exit(); });
            tray = new NotifyIcon { Icon = Draw.MakeIcon(), Text = "PulseBar", Visible = Program.SnapshotDir == null, ContextMenuStrip = menu };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleDetail(null); };
            timer = new System.Windows.Forms.Timer { Interval = Program.Cfg.Interval };
            timer.Tick += (s, e) => Tick();
            Bounds = new Rectangle(-3000, -3000, 10, 10);
            TaskbarProbe.Start();
        }

        static Font Pick(float size, params string[] names)
        {
            foreach (var n in names) { var f = new Font(n, size); if (f.Name == n) return f; f.Dispose(); }
            return new Font("Segoe UI", size);
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80 /*toolwindow*/ | 0x08000000 /*noactivate*/ | 0x8 /*topmost*/ | 0x80000 /*layered*/; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); timer.Start(); Tick(); }
        public void ApplySettings() { timer.Interval = Program.Cfg.Interval; Tick(); }

        void Tick()
        {
            try
            {
                Render();
                UpdateTray();
                if (detail != null && !detail.IsDisposed && detail.Visible) detail.RefreshData();
                if (Program.SnapshotDir != null && ++snapTicks == 14) Snapshot();
            }
            catch (Exception ex) { Sampler.Log("bar: " + ex); }
        }

        void Snapshot()
        {
            Directory.CreateDirectory(Program.SnapshotDir);
            foreach (var compact in new[] { false, true })
            {
                List<Chip> chips; using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b)) chips = Build(g, compact);
                using (var bmp = RenderBitmap(chips, (int)Math.Ceiling(Total(chips)), Program.S(48), true)) bmp.Save(Path.Combine(Program.SnapshotDir, compact ? "bar_compact.png" : "bar.png"));
            }
            var d = new DetailForm(this); d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-5000, 0);
            d.Show(); d.RefreshData();
            foreach (var tab in new[] { 0, 1 })
            {
                d.SelectTab(tab); d.RefreshData(); Application.DoEvents();
                using (var bmp = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(bmp, new Rectangle(0, 0, d.Width, d.Height)); bmp.Save(Path.Combine(Program.SnapshotDir, "panel" + tab + ".png")); }
            }
            File.WriteAllText(Path.Combine(Program.SnapshotDir, "pos.txt"), Bounds.ToString() + " iconsRight=" + TaskbarProbe.IconsRight);
            Application.Exit();
        }

        void UpdateTray()
        {
            var s = Program.Sys; string t;
            lock (s.Lock) t = "CPU " + F.Pct(s.Cpu) + " · ↓" + F.Rate(s.Down) + (s.HasBattery ? " · " + F.Num(s.RateW, 1) + "W · " + F.Pct(s.Level) : "");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        // ---------------- minimal look (after CodeZeno's usage monitor): divider · label · segmented bar · value
        Color Lbl { get { return T.BarDark ? Color.FromArgb(150, 152, 158) : Color.FromArgb(105, 107, 114); } }
        Color Val { get { return T.BarDark ? Color.FromArgb(218, 220, 225) : Color.FromArgb(35, 36, 40); } }
        Color SegOff { get { return T.BarDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0); } }
        float M(Graphics g, string s, Font f) { return g.MeasureString(s, f, 4000, sf).Width; }
        float H(Graphics g, Font f) { return f.GetHeight(g); }
        static int S(float v) { return Program.S(v); }
        const int Segs = 10;
        static bool tight;
        static float SegW { get { return S(tight ? 4 : 6); } }
        static float SegGap { get { return S(tight ? 1.5f : 2); } }
        static float BarW { get { return Segs * SegW + (Segs - 1) * SegGap; } }

        class Row { public string Label, Value, Tmpl; public double Frac = double.NaN; public Color Fill, ValColor; }
        class Group { public string Glyph; public Color GlyphColor; public List<Row> Rows = new List<Row>(); }
        class Chip { public float W; public Action<Graphics, RectangleF> Paint; }

        void Txt2(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, y, sf);
        }

        void SegBar(Graphics g, float x, float cy, double frac, Color fill)
        {
            float h = S(10), y = cy - h / 2, rad = S(2);
            double filled = double.IsNaN(frac) ? 0 : Math.Max(0, Math.Min(1, frac)) * Segs;
            for (int i = 0; i < Segs; i++)
            {
                var r = new RectangleF(x + i * (SegW + SegGap), y, SegW, h);
                Draw.FillRound(g, r, rad, SegOff);
                double part = Math.Max(0, Math.Min(1, filled - i));
                if (part <= 0) continue;
                if (part >= 0.999) { Draw.FillRound(g, r, rad, fill); continue; }
                // partial segment: a sliver from the left, like the original
                var st = g.Save();
                g.SetClip(new RectangleF(r.X, r.Y, Math.Max(S(1.5f), (float)(r.Width * part)), r.Height));
                Draw.FillRound(g, r, rad, fill);
                g.Restore(st);
            }
        }

        Chip Make(Graphics g, Group grp)
        {
            float glyphW = grp.Glyph != null ? M(g, grp.Glyph, fGlyph) + S(6) : 0;
            float labW = grp.Rows.Max(r => M(g, r.Label, fText));
            bool bars = grp.Rows.Any(r => r.Fill != Color.Empty);
            float valW = grp.Rows.Max(r => Math.Max(M(g, r.Value, fText), r.Tmpl == null ? 0 : M(g, r.Tmpl, fText)));
            float w = glyphW + labW + S(7) + (bars ? BarW + S(7) : 0) + valW;
            return new Chip
            {
                W = w,
                Paint = (gg, rc) =>
                {
                    float lh = S(17);
                    float top = rc.Y + (rc.Height - lh * grp.Rows.Count) / 2f;
                    float x = rc.X;
                    if (grp.Glyph != null)
                    {
                        float gh = H(gg, fGlyph);
                        Txt2(gg, grp.Glyph, fGlyph, grp.GlyphColor, x, rc.Y + (rc.Height - gh) / 2f);
                        x += glyphW;
                    }
                    float th = H(gg, fText);
                    for (int i = 0; i < grp.Rows.Count; i++)
                    {
                        var r = grp.Rows[i];
                        float cy = top + lh * i + lh / 2f;
                        float ty = cy - th / 2f;
                        Txt2(gg, r.Label, fText, Lbl, x, ty);
                        float vx = x + labW + S(7);
                        if (bars)
                        {
                            if (r.Fill != Color.Empty) SegBar(gg, vx, cy, r.Frac, r.Fill);
                            vx += BarW + S(7);
                        }
                        Txt2(gg, r.Value, fText, r.ValColor == Color.Empty ? Val : r.ValColor, vx, ty);
                    }
                }
            };
        }

        static string Until(DateTime? t)
        {
            if (!t.HasValue) return "";
            var d = t.Value - DateTime.Now;
            if (d.TotalMinutes < 1) return "now";
            if (d.TotalHours < 1) return (int)Math.Ceiling(d.TotalMinutes) + "m";
            if (d.TotalHours < 24) return (int)Math.Round(d.TotalHours) + "h";
            return (int)Math.Round(d.TotalDays) + "d";
        }

        Row Usage(string label, Limit l, Color fill, bool compact)
        {
            var r = new Row { Label = label, Fill = fill, Tmpl = compact ? "100%" : "100% · 23h" };
            if (l == null) { r.Value = "—"; return r; }
            r.Frac = l.Pct / 100.0;
            string until = compact ? "" : Until(l.Resets);
            r.Value = F.Pct(l.Pct) + (until.Length > 0 ? " · " + until : "");
            if (l.Pct >= 90) r.ValColor = T.Red; else if (l.Pct >= 75) r.ValColor = T.Amber;
            return r;
        }

        Group Plan(string glyph, Color ac, Limit l5, Limit l7, bool compact)
        {
            var g = new Group { Glyph = glyph, GlyphColor = ac };
            g.Rows.Add(Usage("5h", l5, ac, compact));
            g.Rows.Add(Usage("7d", l7, ac, compact));
            return g;
        }

        List<Chip> Build(Graphics g, bool compact)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            tight = compact;
            var groups = new List<Group>();
            var on = Program.Cfg.Bar; var s = Program.Sys;
            lock (s.Lock)
            {
                // CPU / RAM / GPU / disk: quiet text, two per column
                var sys = new List<Row>();
                foreach (var id in new[] { "cpu", "ram", "gpu", "disk" })
                {
                    if (!on.Contains(id)) continue;
                    double v = id == "cpu" ? s.Cpu : id == "ram" ? s.Ram : id == "gpu" ? s.Gpu : s.Disk;
                    double hot = id == "ram" ? 92 : 85, warn = id == "ram" ? 80 : 60;
                    sys.Add(new Row { Label = id == "ram" ? "RAM" : id == "disk" ? "DSK" : id.ToUpperInvariant(), Value = F.Pct(v), Tmpl = "100%", ValColor = v >= hot ? T.Red : v >= warn ? T.Amber : Color.Empty });
                }
                for (int i = 0; i < sys.Count; i += 2) { var grp = new Group(); grp.Rows.AddRange(sys.Skip(i).Take(2)); groups.Add(grp); }

                if (on.Contains("net"))
                {
                    var grp = new Group();
                    grp.Rows.Add(new Row { Label = "↓", Value = F.Rate(s.Down), Tmpl = "888 KB/s" });
                    grp.Rows.Add(new Row { Label = "↑", Value = F.Rate(s.Up), Tmpl = "888 KB/s" });
                    groups.Add(grp);
                }

                if (s.HasBattery && (on.Contains("power") || on.Contains("battery")))
                {
                    var grp = new Group();
                    if (on.Contains("power"))
                    {
                        bool chg = s.RateW > 0.05;
                        string val = double.IsNaN(s.RateW) ? "—" : (chg ? "+" : s.RateW < -0.005 ? "−" : "") + Math.Abs(s.RateW).ToString("F1", CultureInfo.InvariantCulture) + " W";
                        grp.Rows.Add(new Row { Label = "PWR", Value = val, Tmpl = "−88.8 W", ValColor = chg ? T.Green : (-s.RateW >= 18 ? T.Amber : Color.Empty) });
                    }
                    if (on.Contains("battery"))
                    {
                        string left = "";
                        if (s.RateW < -0.05 && s.RemainWh > 0) { var t = TimeSpan.FromHours(s.RemainWh / -s.RateW); left = string.Format(" · {0}h{1:D2}", (int)t.TotalHours, t.Minutes); }
                        else if (s.OnAC) left = s.RateW > 0.05 ? " · ⚡" : " · AC";
                        grp.Rows.Add(new Row { Label = "BAT", Value = F.Pct(s.Level) + (compact ? "" : left), Tmpl = compact ? "100%" : "100% · 88h88", ValColor = s.Level < 15 ? T.Red : s.Level < 30 ? T.Amber : Color.Empty });
                    }
                    groups.Add(grp);
                }
            }

            var c = Program.Claude; bool dk = T.BarDark;
            if (on.Contains("claude"))
            {
                if (Program.Cfg.ClaudePlan) groups.Add(Plan("✳", T.M("claude", dk), c.Get("five_hour"), c.Get("seven_day"), compact));
                else if (Program.Cfg.ClaudeLocal)
                {
                    long tot; lock (c.Lock) tot = c.TIn + c.TOut + c.TCw + c.TCr;
                    var grp = new Group { Glyph = "✳", GlyphColor = T.M("claude", dk) };
                    grp.Rows.Add(new Row { Label = "CC", Value = F.Tok(tot) + " tok", Tmpl = "88.8M tok" });
                    groups.Add(grp);
                }
            }
            if (on.Contains("codex") && Program.Cfg.CodexPlan) groups.Add(Plan("⬡", T.M("codex", dk), c.GetCodex("five_hour"), c.GetCodex("seven_day"), compact));
            if (on.Contains("gemini") && Program.Cfg.GeminiPlan) groups.Add(Plan("✦", T.M("gemini", dk), c.GetGemini("five_hour"), c.GetGemini("seven_day"), compact));
            return groups.Select(gr => Make(g, gr)).ToList();
        }

        static float Gap { get { return S(tight ? 16 : 22); } }
        static float Lead { get { return S(14); } }
        static float Total(List<Chip> chips) { return chips.Count == 0 ? S(70) : Lead + chips.Sum(c => c.W) + Gap * (chips.Count - 1) + S(8); }

        Bitmap RenderBitmap(List<Chip> chips, int w, int h, bool snapshot)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                if (snapshot) g.Clear(T.BarDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(236, 238, 243));
                else if (Program.Cfg.Pill) Draw.FillRound(g, new RectangleF(0, S(4), w - 1, h - S(8)), S(7), T.BarDark ? Color.FromArgb(200, 22, 22, 24) : Color.FromArgb(200, 248, 248, 250));
                else g.Clear(Color.FromArgb(1, 0, 0, 0)); // nearly invisible but still clickable
                if (hover) Draw.FillRound(g, new RectangleF(0, S(4), w - 1, h - S(8)), S(7), T.BarDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
                if (chips.Count == 0) { Txt2(g, "PulseBar", fText, Lbl, S(10), (h - H(g, fText)) / 2); return bmp; }
                Color div = T.BarDark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(55, 0, 0, 0);
                float x = Lead;
                using (var pen = new Pen(div, Math.Max(1f, S(1.2f))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, S(4), h * 0.28f, S(4), h * 0.72f);
                    for (int i = 0; i < chips.Count; i++)
                    {
                        chips[i].Paint(g, new RectangleF(x, 0, chips[i].W, h));
                        x += chips[i].W;
                        if (i < chips.Count - 1) { float dx = x + Gap / 2; g.DrawLine(pen, dx, h * 0.3f, dx, h * 0.7f); x += Gap; }
                    }
                }
            }
            return bmp;
        }

        void Render()
        {
            Native.RECT tb; IntPtr trayWnd = Native.FindWindow("Shell_TrayWnd", null);
            int h, x, y; List<Chip> chips;
            using (var mb = new Bitmap(1, 1)) using (var mg = Graphics.FromImage(mb))
            {
                chips = Build(mg, false);
                if (trayWnd != IntPtr.Zero && Native.GetWindowRect(trayWnd, out tb) && (tb.Right - tb.Left) > (tb.Bottom - tb.Top))
                {
                    h = tb.Bottom - tb.Top; y = tb.Top;
                    Native.RECT nr; IntPtr notify = Native.FindWindowEx(trayWnd, IntPtr.Zero, "TrayNotifyWnd", null);
                    int trayLeft = (notify != IntPtr.Zero && Native.GetWindowRect(notify, out nr) && nr.Left > tb.Left + (tb.Right - tb.Left) / 2) ? nr.Left : tb.Right - S(330);
                    int icons = TaskbarProbe.IconsRight;
                    bool dragging = down && moved;
                    // room available: from the icons (or where you dragged it) up to the tray
                    float avail = float.MaxValue;
                    if (!dragging)
                    {
                        if (Program.Cfg.OffsetX >= 0) avail = trayLeft - (tb.Left + Program.Cfg.OffsetX) - S(4);
                        else if (icons > 0 && trayLeft > icons) avail = trayLeft - icons - S(8);
                    }
                    if (Total(chips) > avail)
                    {
                        chips = Build(mg, true);
                        while (chips.Count > 1 && Total(chips) > avail) chips.RemoveAt(chips.Count - 1);
                    }
                    int w = (int)Math.Ceiling(Total(chips));
                    if (dragging) x = Left;
                    else if (Program.Cfg.OffsetX >= 0) x = tb.Left + Program.Cfg.OffsetX;
                    else x = trayLeft - w - S(6);
                    x = Math.Max(tb.Left, Math.Min(tb.Right - w, x));
                }
                else
                {
                    var wa = Screen.PrimaryScreen.WorkingArea; h = S(48);
                    x = wa.Right - (int)Total(chips) - S(20); y = wa.Bottom - h - S(20);
                }
            }

            bool hide = Program.Cfg.HideFullscreen && ForegroundIsFullscreen();
            if (hide) { if (Visible) Visible = false; return; }
            if (!Visible) Visible = true;

            using (var bmp = RenderBitmap(chips, (int)Math.Ceiling(Total(chips)), h, false)) SetBitmap(bmp, x, y);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        static bool ForegroundIsFullscreen()
        {
            IntPtr fg = Native.GetForegroundWindow(); if (fg == IntPtr.Zero) return false;
            var sb = new StringBuilder(64); Native.GetClassName(fg, sb, 64);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            Native.RECT r; if (!Native.GetWindowRect(fg, out r)) return false;
            var scr = Screen.FromHandle(fg).Bounds;
            return r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom;
        }

        void SetBitmap(Bitmap bmp, int x, int y)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = bmp.GetHbitmap(Color.FromArgb(0)); old = Native.SelectObject(mem, hb);
                var size = new Native.SIZE { W = bmp.Width, H = bmp.Height };
                var src = new Native.POINT(); var dst = new Native.POINT { X = x, Y = y };
                var bl = new Native.BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref bl, 2);
                if (Left != x || Top != y || Width != bmp.Width || Height != bmp.Height) Bounds = new Rectangle(x, y, bmp.Width, bmp.Height);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
                if (hb != IntPtr.Zero) { Native.SelectObject(mem, old); Native.DeleteObject(hb); }
                Native.DeleteDC(mem);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Render(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Render(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; moved = false; downPt = Cursor.Position; downLeft = Left; }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (down)
            {
                int dx = Cursor.Position.X - downPt.X;
                if (Math.Abs(dx) > S(4)) moved = true;
                if (moved) { Left = downLeft + dx; Render(); }
            }
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && down)
            {
                down = false;
                if (moved)
                {
                    Native.RECT tb; IntPtr t = Native.FindWindow("Shell_TrayWnd", null);
                    if (t != IntPtr.Zero && Native.GetWindowRect(t, out tb)) { Program.Cfg.OffsetX = Math.Max(0, Left - tb.Left); Program.Cfg.Save(); }
                }
                else ToggleDetail(null);
            }
            else if (e.Button == MouseButtons.Right) menu.Show(Cursor.Position);
            base.OnMouseUp(e);
        }

        public void NoteDetailHidden() { detailHiddenAt = DateTime.Now; }

        void ToggleDetail(bool? show)
        {
            if (detail == null || detail.IsDisposed) detail = new DetailForm(this);
            bool want = show ?? !detail.Visible;
            if (!want) { detail.Hide(); return; }
            if (!show.HasValue && (DateTime.Now - detailHiddenAt).TotalMilliseconds < 350) return;
            detail.PlaceNear(Visible ? Bounds : new Rectangle(Cursor.Position, Size.Empty));
            detail.RefreshData();
            detail.Show(); detail.Activate();
        }

        public void OpenSettings()
        {
            using (var f = new SettingsForm())
                if (f.ShowDialog() == DialogResult.OK)
                {
                    ApplySettings();
                    Program.Claude.Refresh();
                    if (detail != null && !detail.IsDisposed) detail.RefreshData();
                }
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { Program.Cfg.Save(); tray.Visible = false; tray.Dispose(); base.OnFormClosed(e); }
    }

    // ------------------------------------------------------------------ header button
    class HdrButton : Control
    {
        public bool Selected, Toggle;
        bool hov;
        public HdrButton(string text) { Text = text; Cursor = Cursors.Hand; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
        protected override void OnMouseEnter(EventArgs e) { hov = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hov = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(T.Bg); g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Selected || hov) Draw.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Program.S(5), Selected ? T.Card : T.Hover);
            if (Selected && !Toggle) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, Width / 2 - Program.S(8), Height - Program.S(3), Program.S(16), Program.S(2));
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Selected ? T.Text : T.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // ------------------------------------------------------------------ detail panel
    class DetailForm : Form
    {
        readonly BarForm bar;
        readonly Panel header, overview;
        readonly MetricsView view;
        readonly ListView lv;
        readonly HdrButton tabOverview, tabProcs, btnPin;
        int sortCol = 1; bool sortDesc = true;
        bool pinned;

        public DetailForm(BarForm owner)
        {
            bar = owner;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            BackColor = T.Bg; ForeColor = T.Text; Font = new Font("Segoe UI", 9f); KeyPreview = true;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Program.S(500), Math.Min(wa.Height - Program.S(16), Program.S(760)));
            Padding = new Padding(1);

            header = new Panel { Dock = DockStyle.Top, Height = Program.S(46), BackColor = T.Bg };
            header.Paint += (s, e) => { Draw.Text(e.Graphics, "PulseBar", new Font("Segoe UI Semibold", 10.5f), T.Text, Program.S(14), Program.S(13)); };
            header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { Native.ReleaseCapture(); Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
            tabOverview = new HdrButton("Overview") { Selected = true };
            tabProcs = new HdrButton("Processes");
            var btnReset = new HdrButton("Reset");
            var btnSet = new HdrButton("⚙");
            btnPin = new HdrButton("📌") { Toggle = true };
            var btnClose = new HdrButton("✕");
            int bx = Program.S(100), by = Program.S(9), bh = Program.S(28);
            foreach (var b in new[] { tabOverview, tabProcs }) { b.Font = Font; b.SetBounds(bx, by, Program.S(b == tabOverview ? 76 : 80), bh); bx += b.Width + Program.S(2); header.Controls.Add(b); }
            int rx = Width - Program.S(10);
            foreach (var b in new[] { btnClose, btnPin, btnSet, btnReset })
            {
                b.Font = b == btnReset ? Font : new Font("Segoe UI Symbol", 9.5f);
                int bw = b == btnReset ? Program.S(52) : Program.S(30);
                rx -= bw; b.SetBounds(rx, by, bw, bh); rx -= Program.S(2);
                b.Anchor = AnchorStyles.Top | AnchorStyles.Right; header.Controls.Add(b);
            }
            tabOverview.Click += (s, e) => SelectTab(0);
            tabProcs.Click += (s, e) => SelectTab(1);
            btnReset.Click += (s, e) => { Program.Sys.Reset(); RefreshData(); };
            btnSet.Click += (s, e) => { pinned = true; bar.OpenSettings(); pinned = btnPin.Selected; Activate(); };
            btnPin.Click += (s, e) => { btnPin.Selected = !btnPin.Selected; pinned = btnPin.Selected; btnPin.Invalidate(); };
            btnClose.Click += (s, e) => Hide();
            var tip = new ToolTip();
            tip.SetToolTip(btnReset, "Reset min / max / average and energy counters");
            tip.SetToolTip(btnSet, "Settings"); tip.SetToolTip(btnPin, "Keep this panel open"); tip.SetToolTip(btnClose, "Close");

            overview = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Bg };
            view = new MetricsView { Location = new Point(0, 0), Width = Width - Program.S(20) };
            overview.Controls.Add(view);
            overview.Resize += (s, e) => { view.Width = overview.ClientSize.Width; };

            lv = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, OwnerDraw = true,
                BackColor = T.Bg, ForeColor = T.Text, HideSelection = false, MultiSelect = false, Visible = false
            };
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(lv, true, null);
            string[] cols = { "Name", "CPU", "Est. W", "Power use", "GPU", "Memory", "Disk" };
            int[] widths = { 144, 48, 48, 68, 42, 70, 60 };
            for (int i = 0; i < cols.Length; i++) lv.Columns.Add(cols[i], Program.S(widths[i]), i == 0 || i == 3 ? HorizontalAlignment.Left : HorizontalAlignment.Right);
            lv.DrawColumnHeader += DrawHeader;
            lv.DrawItem += (s, e) => { };
            lv.DrawSubItem += DrawSub;
            lv.ColumnClick += (s, e) => { if (sortCol == e.Column) sortDesc = !sortDesc; else { sortCol = e.Column; sortDesc = e.Column != 0; } RefreshProcs(); };
            lv.MouseMove += (s, e) => { var hit = lv.HitTest(e.Location); lv.Cursor = Cursors.Default; };
            var tipLv = new ToolTip(); lv.ShowItemToolTips = true;
            var pm = new ContextMenuStrip();
            pm.Items.Add("End task…", null, (s, e) => EndTask());
            pm.Items.Add("Open file location", null, (s, e) => OpenLocation());
            pm.Items.Add("Copy name", null, (s, e) => { var p = Sel(); if (p != null) Clipboard.SetText(p.Name); });
            lv.ContextMenuStrip = pm;

            Controls.Add(lv); Controls.Add(overview); Controls.Add(header);
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int v = 2; Native.DwmSetWindowAttribute(Handle, 33, ref v, 4); } catch { }
            try { if (T.Dark) { int v = 1; Native.DwmSetWindowAttribute(Handle, 20, ref v, 4); } } catch { }
            try { if (T.Dark) Native.SetWindowTheme(lv.Handle, "DarkMode_Explorer", null); } catch { }
            try { if (T.Dark) Native.SetWindowTheme(overview.Handle, "DarkMode_Explorer", null); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(T.Line)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; cp.ClassStyle |= 0x20000; return cp; } }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!pinned && Program.SnapshotDir == null) { Hide(); bar.NoteDetailHidden(); }
        }

        public void PlaceNear(Rectangle anchor)
        {
            var wa = Screen.FromRectangle(anchor).WorkingArea;
            int x = Math.Min(wa.Right - Width - Program.S(8), Math.Max(wa.Left + Program.S(8), anchor.Right - Width));
            int y = anchor.Top >= wa.Bottom - Program.S(4) ? wa.Bottom - Height - Program.S(8) : Math.Min(wa.Bottom - Height - Program.S(8), anchor.Bottom + Program.S(8));
            Location = new Point(x, Math.Max(wa.Top + Program.S(8), y));
        }

        public void SelectTab(int i)
        {
            tabOverview.Selected = i == 0; tabProcs.Selected = i == 1;
            overview.Visible = i == 0; lv.Visible = i == 1;
            tabOverview.Invalidate(); tabProcs.Invalidate();
            RefreshData();
        }

        public void RefreshData()
        {
            if (overview.Visible)
            {
                int h = view.Measure();
                if (view.Height != h) view.Height = h;
                view.Width = overview.ClientSize.Width;
                view.Invalidate();
            }
            if (lv.Visible) RefreshProcs();
        }

        ProcInfo Sel() { return lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Tag as ProcInfo : null; }

        void RefreshProcs()
        {
            List<ProcInfo> list; lock (Program.Sys.Lock) list = new List<ProcInfo>(Program.Sys.Procs);
            Func<ProcInfo, IComparable> key;
            switch (sortCol)
            {
                case 0: key = p => p.Name.ToLowerInvariant(); break;
                case 2: key = p => double.IsNaN(p.EstW) ? p.Cpu + p.Gpu * 0.5 : p.EstW; break;
                case 3: key = p => p.Cpu + p.Gpu * 0.5; break;
                case 4: key = p => p.Gpu; break;
                case 5: key = p => p.Mem; break;
                case 6: key = p => p.Io; break;
                default: key = p => p.Cpu; break;
            }
            list = (sortDesc ? list.OrderByDescending(key) : list.OrderBy(key)).ThenByDescending(p => p.Mem).Take(80).ToList();
            var sel = Sel(); string selKey = sel == null ? null : sel.Name + "|" + sel.Pids[0];
            lv.BeginUpdate();
            while (lv.Items.Count < list.Count) lv.Items.Add(new ListViewItem(new string[7]));
            while (lv.Items.Count > list.Count) lv.Items.RemoveAt(lv.Items.Count - 1);
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i]; var it = lv.Items[i];
                string nm = p.Name + (p.Pids.Count > 1 ? " (" + p.Pids.Count + ")" : "");
                if (p.Services.Length > 0) nm += " — " + p.Services;
                Set(it, 0, nm);
                Set(it, 1, p.Cpu.ToString("F1", CultureInfo.InvariantCulture) + "%");
                Set(it, 2, double.IsNaN(p.EstW) ? "—" : p.EstW.ToString("F2", CultureInfo.InvariantCulture));
                Set(it, 3, p.Impact);
                Set(it, 4, p.Gpu < 0.05 ? "0%" : p.Gpu.ToString("F1", CultureInfo.InvariantCulture) + "%");
                Set(it, 5, F.Bytes(p.Mem));
                Set(it, 6, p.Io < 1 ? "0" : F.Rate(p.Io));
                it.ToolTipText = nm + "\nPIDs: " + string.Join(", ", p.Pids.Take(12)) + (p.Pids.Count > 12 ? "…" : "");
                it.Tag = p;
                bool s = selKey != null && selKey == p.Name + "|" + p.Pids[0];
                if (it.Selected != s) it.Selected = s;
            }
            lv.EndUpdate();
        }
        static void Set(ListViewItem it, int i, string v) { if (it.SubItems[i].Text != v) it.SubItems[i].Text = v; }

        void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(T.Bg)) e.Graphics.FillRectangle(b, e.Bounds);
            string t = e.Header.Text + (e.ColumnIndex == sortCol ? (sortDesc ? " ▾" : " ▴") : "");
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            var r = new Rectangle(e.Bounds.X + Program.S(6), e.Bounds.Y, e.Bounds.Width - Program.S(10), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, t, Font, r, e.ColumnIndex == sortCol ? T.Text : T.Dim, flags);
            using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }

        void DrawSub(object sender, DrawListViewSubItemEventArgs e)
        {
            var p = e.Item.Tag as ProcInfo;
            Color bg = e.Item.Selected ? T.Hover : T.Bg;
            // heat tint on the CPU / est. W / power columns, like Task Manager
            if (p != null && !e.Item.Selected && (e.ColumnIndex == 1 || e.ColumnIndex == 2 || e.ColumnIndex == 3))
            {
                double a = p.Cpu + p.Gpu * 0.5;
                int alpha = (int)Math.Min(110, a * 4);
                if (alpha > 6) bg = Blend(T.Bg, T.Amber, alpha / 255.0);
            }
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (lv.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            var r = new Rectangle(e.Bounds.X + Program.S(6), e.Bounds.Y, e.Bounds.Width - Program.S(10), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Font, r, e.ColumnIndex == 0 ? T.Text : T.Dim, flags);
        }
        static Color Blend(Color a, Color b, double t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }

        void EndTask()
        {
            var p = Sel(); if (p == null) return;
            pinned = true;
            var msg = p.Pids.Count > 1 ? "End all " + p.Pids.Count + " \"" + p.Name + "\" processes?" : "End \"" + p.Name + "\" (PID " + p.Pids[0] + ")?";
            if (MessageBox.Show(this, msg + "\nUnsaved work in it will be lost.", "PulseBar", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            {
                int fail = 0;
                foreach (var pid in p.Pids) { try { using (var pr = Process.GetProcessById(pid)) pr.Kill(); } catch { fail++; } }
                if (fail > 0) MessageBox.Show(this, fail + " process(es) couldn't be ended (they may need admin rights).", "PulseBar");
            }
            pinned = btnPin.Selected;
        }

        void OpenLocation()
        {
            var p = Sel(); if (p == null) return;
            try { using (var pr = Process.GetProcessById(p.Pids[0])) Process.Start("explorer.exe", "/select,\"" + pr.MainModule.FileName + "\""); }
            catch { MessageBox.Show(this, "Windows won't reveal that process's file (it's protected or needs admin).", "PulseBar"); }
        }
    }

    // ------------------------------------------------------------------ overview drawing
    class MetricsView : Control
    {
        readonly Font fSec = new Font("Segoe UI Semibold", 8f), fLbl = new Font("Segoe UI", 8.5f), fVal = new Font("Segoe UI Semibold", 9f),
                      fBig = new Font("Segoe UI Semibold", 15f), fSmall = new Font("Segoe UI", 8f);
        Graphics g; int y, p, W;

        public MetricsView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = T.Bg; }

        public int Measure()
        {
            using (var bmp = new Bitmap(Math.Max(1, Width), 1)) using (var gg = Graphics.FromImage(bmp)) return RenderAll(gg);
        }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(T.Bg); RenderAll(e.Graphics); }

        int S(float v) { return Program.S(v); }

        void Sec(string title, string right)
        {
            y += S(14);
            Draw.Text(g, title.ToUpperInvariant(), fSec, T.Dim, p, y);
            if (!string.IsNullOrEmpty(right)) Draw.TextR(g, right, fSmall, T.Dim, W - p, y);
            y += S(20);
        }

        int RenderAll(Graphics gr)
        {
            g = gr; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            p = S(14); W = Width; y = S(0);
            var s = Program.Sys;
            lock (s.Lock)
            {
                // ---- live tiles
                Sec("Live", s.CpuName.Length > 0 ? s.CpuName + " · " + s.Cores + " cores" : "");
                int gap = S(8), tw = (W - 2 * p - 2 * gap) / 3, th = S(70);
                Tile(new Rectangle(p, y, tw, th), "CPU", F.Pct(s.Cpu), "", s.hCpu.Values(), 100, T.M("cpu", T.Dark));
                Tile(new Rectangle(p + tw + gap, y, tw, th), "Memory", F.Pct(s.Ram), (s.RamUsed / 1073741824.0).ToString("F1") + "/" + (s.RamTotal / 1073741824.0).ToString("F0") + " GB", s.hRam.Values(), 100, T.M("ram", T.Dark));
                Tile(new Rectangle(p + 2 * (tw + gap), y, tw, th), "GPU", F.Pct(s.Gpu), "", s.hGpu.Values(), 100, T.M("gpu", T.Dark));
                y += th + gap;
                Tile(new Rectangle(p, y, tw, th), "Disk", F.Pct(s.Disk), F.Rate(s.DiskR + s.DiskW), s.hDisk.Values(), 100, T.M("disk", T.Dark));
                Tile(new Rectangle(p + tw + gap, y, tw, th), "Download", F.Rate(s.Down), "", s.hDown.Values(), 0, T.M("down", T.Dark));
                Tile(new Rectangle(p + 2 * (tw + gap), y, tw, th), "Upload", F.Rate(s.Up), "", s.hUp.Values(), 0, T.M("up", T.Dark));
                y += th;

                // ---- battery + stats table
                var since = DateTime.Now - s.ResetAt;
                Sec("Power & stats", "since reset " + F.Clock(since) + " (" + s.ResetAt.ToString("HH:mm:ss") + ")");
                int top = y;
                int rowH = S(21);
                var rows = new List<Tuple<string, Stat, Func<double, string>>>();
                if (s.HasBattery)
                {
                    rows.Add(Tuple.Create("Charge rate", s.sRate, (Func<double, string>)(v => F.Num(v, 3) + " W")));
                    rows.Add(Tuple.Create("Voltage", s.sVolt, (Func<double, string>)(v => F.Num(v, 3) + " V")));
                    rows.Add(Tuple.Create("Remaining", s.sRemain, (Func<double, string>)(v => F.Num(v, 3) + " Wh")));
                    rows.Add(Tuple.Create("Charge level", s.sLevel, (Func<double, string>)(v => F.Num(v, 1) + " %")));
                }
                rows.Add(Tuple.Create("CPU", s.sCpu, (Func<double, string>)(v => F.Num(v, 1) + " %")));
                rows.Add(Tuple.Create("GPU", s.sGpu, (Func<double, string>)(v => F.Num(v, 1) + " %")));
                rows.Add(Tuple.Create("Memory", s.sRam, (Func<double, string>)(v => F.Num(v, 1) + " %")));
                rows.Add(Tuple.Create("Download", s.sDown, (Func<double, string>)(v => F.Rate(v))));
                rows.Add(Tuple.Create("Upload", s.sUp, (Func<double, string>)(v => F.Rate(v))));

                int cardH = rowH * (rows.Count + 1) + S(12);
                Draw.FillRound(g, new Rectangle(p, y, W - 2 * p, cardH), S(8), T.Card);
                int lx = p + S(10), colW = (W - 2 * p - S(20) - S(92)) / 4, cx0 = lx + S(92);
                string[] heads = { "Current", "Min", "Max", "Average" };
                y += S(6);
                for (int i = 0; i < 4; i++) Draw.TextR(g, heads[i], fSmall, T.Dim, cx0 + colW * (i + 1), y + S(3));
                y += rowH;
                foreach (var r in rows)
                {
                    using (var pen = new Pen(T.Line)) g.DrawLine(pen, lx, y, W - p - S(10), y);
                    Draw.Text(g, r.Item1, fLbl, T.Dim, lx, y + S(3));
                    var st = r.Item2;
                    double[] vals = { st.Cur, st.Min, st.Max, st.Avg };
                    for (int i = 0; i < 4; i++) Draw.TextR(g, r.Item3(vals[i]), i == 0 ? fVal : fLbl, i == 0 ? T.Text : T.Dim, cx0 + colW * (i + 1), y + S(3));
                    y += rowH;
                }
                y = top + cardH + S(8);

                // ---- battery facts
                if (s.HasBattery)
                {
                    var facts = new List<KeyValuePair<string, string>>();
                    string src = s.OnAC ? (s.Charging ? "Plugged in · charging" : "Plugged in") : "On battery";
                    facts.Add(new KeyValuePair<string, string>("Power source", src));
                    facts.Add(new KeyValuePair<string, string>("Energy used since reset", F.Num(s.DrawnWh, 3) + " Wh" + (s.ChargedWh > 0.0005 ? "  ·  charged " + F.Num(s.ChargedWh, 3) + " Wh" : "")));
                    if (s.RateW < -0.05)
                    {
                        string t = F.Dur(TimeSpan.FromHours(s.RemainWh / -s.RateW)) + " at current";
                        double avg = s.sRate.Avg;
                        if (avg < -0.05) t += "  ·  " + F.Dur(TimeSpan.FromHours(s.RemainWh / -avg)) + " at average";
                        facts.Add(new KeyValuePair<string, string>("Time left", t));
                    }
                    else if (s.RateW > 0.05 && s.FullWh > 0)
                        facts.Add(new KeyValuePair<string, string>("Time to full", F.Dur(TimeSpan.FromHours((s.FullWh - s.RemainWh) / s.RateW))));
                    string cap = F.Num(s.FullWh, 1) + " Wh full";
                    if (s.DesignWh > 0) cap += " / " + F.Num(s.DesignWh, 1) + " Wh design · wear " + F.Num(Math.Max(0, (1 - s.FullWh / s.DesignWh) * 100), 1) + "%";
                    facts.Add(new KeyValuePair<string, string>("Capacity", cap));
                    foreach (var kv in facts)
                    {
                        Draw.Text(g, kv.Key, fLbl, T.Dim, p + S(2), y);
                        Draw.TextR(g, kv.Value, fLbl, T.Text, W - p - S(2), y);
                        y += S(20);
                    }
                    // draw sparkline
                    y += S(4);
                    var r = new Rectangle(p, y, W - 2 * p, S(64));
                    Draw.FillRound(g, r, S(8), T.Card);
                    var hp = s.hPow.Values();
                    Draw.Spark(g, new RectangleF(r.X + S(2), r.Y + S(22), r.Width - S(4), r.Height - S(24)), hp.Select(v => Math.Max(0, v)).ToArray(), 0, T.M("power", T.Dark));
                    Draw.Text(g, "Battery draw (W) — last " + Math.Max(1, hp.Length * Program.Cfg.Interval / 60000) + " min", fSmall, T.Dim, r.X + S(10), r.Y + S(6));
                    if (hp.Length > 0) Draw.TextR(g, "peak " + F.Num(hp.Max(), 2) + " W", fSmall, T.Dim, r.Right - S(10), r.Y + S(6));
                    y += r.Height;
                }
                else { Draw.Text(g, "No battery detected.", fLbl, T.Dim, p, y); y += S(20); }
            }

            // ---- Claude
            var c = Program.Claude;
            lock (c.Lock)
            {
                Sec("Claude", Program.Cfg.ClaudePlan && c.PlanUpdated > DateTime.MinValue ? "updated " + c.PlanUpdated.ToString("HH:mm") : "");
                if (!Program.Cfg.ClaudePlan)
                {
                    Draw.Text(g, "Plan limits are off — turn them on in Settings (⚙).", fLbl, T.Dim, p, y); y += S(22);
                }
                else if (c.Limits.Count == 0)
                {
                    Draw.Text(g, c.PlanStatus.Length > 0 ? c.PlanStatus : "Loading plan usage…", fLbl, T.Dim, p, y); y += S(22);
                }
                else
                {
                    if (c.PlanStatus.Length > 0) { Draw.Text(g, c.PlanStatus, fSmall, T.Amber, p, y); y += S(18); }
                    Limits(c.Limits, T.M("claude", T.Dark));
                }
                if (Program.Cfg.ClaudeLocal)
                {
                    y += S(4);
                    long tot = c.TIn + c.TOut + c.TCw + c.TCr;
                    if (c.LocalStatus.Length > 0) { Draw.Text(g, c.LocalStatus, fSmall, T.Dim, p, y); y += S(18); }
                    else
                    {
                        Draw.Text(g, "Claude Code on this PC today", fLbl, T.Text, p, y);
                        Draw.TextR(g, F.Tok(tot) + " tokens · " + c.TMsgs + " replies", fVal, T.Text, W - p, y); y += S(20);
                        Draw.Text(g, "in " + F.Tok(c.TIn) + " · out " + F.Tok(c.TOut) + " · cache write " + F.Tok(c.TCw) + " · cache read " + F.Tok(c.TCr), fSmall, T.Dim, p, y); y += S(17);
                        string models = string.Join("  ·  ", c.ByModel.Take(3).Select(kv => kv.Key.Replace("claude-", "") + " " + F.Tok(kv.Value)));
                        Draw.Text(g, "last 5 h: " + F.Tok(c.T5h) + (models.Length > 0 ? "   |   " + models : ""), fSmall, T.Dim, p, y); y += S(17);
                    }
                }
            }
            if (Program.Cfg.GeminiPlan)
                lock (c.Lock)
                {
                    Sec("Gemini / Antigravity", c.GeminiUpdated > DateTime.MinValue ? "updated " + c.GeminiUpdated.ToString("HH:mm") : "");
                    if (c.GeminiLimits.Count == 0) { Draw.Text(g, c.GeminiStatus.Length > 0 ? c.GeminiStatus : "Loading plan usage…", fLbl, T.Dim, p, y); y += S(22); }
                    else
                    {
                        if (c.GeminiStatus.Length > 0) { Draw.Text(g, c.GeminiStatus, fSmall, T.Amber, p, y); y += S(18); }
                        Limits(c.GeminiLimits, T.M("gemini", T.Dark));
                    }
                }
            if (Program.Cfg.CodexPlan)
                lock (c.Lock)
                {
                    Sec("ChatGPT / Codex", c.CodexUpdated > DateTime.MinValue ? "updated " + c.CodexUpdated.ToString("HH:mm") : "");
                    if (c.CodexLimits.Count == 0) { Draw.Text(g, c.CodexStatus.Length > 0 ? c.CodexStatus : "Loading plan usage…", fLbl, T.Dim, p, y); y += S(22); }
                    else
                    {
                        if (c.CodexStatus.Length > 0) { Draw.Text(g, c.CodexStatus, fSmall, T.Amber, p, y); y += S(18); }
                        Limits(c.CodexLimits, T.M("codex", T.Dark));
                    }
                }
            y += S(14);
            g = null;
            return y;
        }

        void Limits(List<Limit> list, Color col)
        {
            foreach (var l in list)
            {
                Draw.Text(g, l.Name, fLbl, T.Text, p, y);
                Draw.TextR(g, F.Pct(l.Pct) + " used", fVal, T.Heat(l.Pct, 70, 90, T.Text), W - p, y);
                y += S(20);
                var bar = new RectangleF(p, y, W - 2 * p, S(6));
                Draw.FillRound(g, bar, S(3), T.Card);
                if (l.Pct > 0) Draw.FillRound(g, new RectangleF(bar.X, bar.Y, Math.Max(S(6), (float)(bar.Width * Math.Min(100, l.Pct) / 100)), bar.Height), S(3), l.Pct >= 90 ? T.Red : col);
                y += S(9);
                if (l.Resets.HasValue)
                {
                    var left = l.Resets.Value - DateTime.Now;
                    Draw.Text(g, "resets in " + F.Dur(left) + " · " + l.Resets.Value.ToString(left.TotalHours < 24 ? "HH:mm" : "ddd HH:mm"), fSmall, T.Dim, p, y);
                    y += S(18);
                }
                y += S(4);
            }
        }

        void Tile(Rectangle r, string label, string value, string sub, double[] hist, double scale, Color col)
        {
            Draw.FillRound(g, r, S(8), T.Card);
            Draw.Spark(g, new RectangleF(r.X + S(1), r.Y + r.Height * 0.52f, r.Width - S(2), r.Height * 0.48f - S(2)), hist, scale, col);
            using (var b = new SolidBrush(col)) g.FillEllipse(b, r.X + S(10), r.Y + S(11), S(6), S(6));
            Draw.Text(g, label, fSmall, T.Dim, r.X + S(21), r.Y + S(7));
            if (!string.IsNullOrEmpty(sub)) Draw.TextR(g, sub, fSmall, T.Dim, r.Right - S(8), r.Y + S(7));
            Draw.Text(g, value, fBig, T.Text, r.X + S(8), r.Y + S(20));
        }
    }

    // ------------------------------------------------------------------ settings dialog
    class SettingsForm : Form
    {
        readonly Dictionary<string, CheckBox> items = new Dictionary<string, CheckBox>();
        readonly ComboBox interval;
        readonly CheckBox pill, startup, group, hideFs, cPlan, cLocal, xPlan, gPlan;

        public SettingsForm()
        {
            Text = "PulseBar settings"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 9f); AutoScaleMode = AutoScaleMode.None; TopMost = true;
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(Program.S(14)) };
            Controls.Add(flow);
            Func<string, Label> head = t => new Label { Text = t, Font = new Font("Segoe UI Semibold", 9.5f), AutoSize = true, Margin = new Padding(0, Program.S(10), 0, Program.S(4)) };
            Func<string, Label> note = t => new Label { Text = t, AutoSize = true, MaximumSize = new Size(Program.S(400), 0), ForeColor = SystemColors.GrayText, Margin = new Padding(Program.S(18), 0, 0, Program.S(6)) };

            flow.Controls.Add(head("Show on the taskbar"));
            foreach (var it in Settings.Catalog)
            {
                var cb = new CheckBox { Text = it[1], AutoSize = true, Checked = Program.Cfg.Bar.Contains(it[0]), Margin = new Padding(Program.S(4), 0, 0, 0) };
                items[it[0]] = cb; flow.Controls.Add(cb);
            }

            flow.Controls.Add(head("Behaviour"));
            var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(Program.S(4), 0, 0, 0) };
            row.Controls.Add(new Label { Text = "Refresh every", AutoSize = true, Margin = new Padding(0, Program.S(6), Program.S(6), 0) });
            interval = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Program.S(90) };
            interval.Items.AddRange(new object[] { "0.5 s", "1 s", "2 s", "5 s" });
            interval.SelectedIndex = Program.Cfg.Interval <= 500 ? 0 : Program.Cfg.Interval <= 1000 ? 1 : Program.Cfg.Interval <= 2000 ? 2 : 3;
            row.Controls.Add(interval); flow.Controls.Add(row);
            pill = new CheckBox { Text = "Draw a background behind the taskbar text", AutoSize = true, Checked = Program.Cfg.Pill };
            group = new CheckBox { Text = "Group processes with the same name (like Task Manager)", AutoSize = true, Checked = Program.Cfg.Group };
            hideFs = new CheckBox { Text = "Hide while a full-screen app is in front", AutoSize = true, Checked = Program.Cfg.HideFullscreen };
            startup = new CheckBox { Text = "Start PulseBar when I sign in to Windows", AutoSize = true, Checked = Settings.StartWithWindows };
            foreach (var cb in new[] { pill, group, hideFs, startup }) { cb.Margin = new Padding(Program.S(4), 0, 0, 0); flow.Controls.Add(cb); }

            flow.Controls.Add(head("Claude"));
            cPlan = new CheckBox { Text = "Show my Claude plan limits (5-hour and weekly)", AutoSize = true, Checked = Program.Cfg.ClaudePlan, Margin = new Padding(Program.S(4), 0, 0, 0) };
            flow.Controls.Add(cPlan);
            flow.Controls.Add(note("Uses the Claude Code login saved on this PC (.claude\\.credentials.json) to ask Anthropic for the same numbers /usage shows. Checked every 3 minutes; nothing is sent anywhere else. Covers claude.ai, the desktop app and Claude Code, since they share one plan."));
            cLocal = new CheckBox { Text = "Count Claude Code tokens used on this PC today", AutoSize = true, Checked = Program.Cfg.ClaudeLocal, Margin = new Padding(Program.S(4), 0, 0, 0) };
            flow.Controls.Add(cLocal);
            flow.Controls.Add(note("Reads the local Claude Code history files only. No network."));

            flow.Controls.Add(head("Gemini / Antigravity"));
            gPlan = new CheckBox { Text = "Show my Gemini limits (via the Antigravity login)", AutoSize = true, Checked = Program.Cfg.GeminiPlan, Margin = new Padding(Program.S(4), 0, 0, 0) };
            flow.Controls.Add(gPlan);
            gPlan.CheckedChanged += (s, e) => { if (gPlan.Checked) items["gemini"].Checked = true; };
            cPlan.CheckedChanged += (s, e) => { if (cPlan.Checked) items["claude"].Checked = true; };
            flow.Controls.Add(note("Uses the Antigravity login in Windows Credential Manager to ask Google for your Gemini quota. When that login needs renewing, PulseBar renews it with the app keys built into Antigravity (the same way CodeZeno's monitor does). Checked every 3 minutes."));

            flow.Controls.Add(head("ChatGPT / Codex"));
            xPlan = new CheckBox { Text = "Show my ChatGPT plan limits (via the Codex login)", AutoSize = true, Checked = Program.Cfg.CodexPlan, Margin = new Padding(Program.S(4), 0, 0, 0) };
            flow.Controls.Add(xPlan);
            xPlan.CheckedChanged += (s, e) => { if (xPlan.Checked) items["codex"].Checked = true; };
            flow.Controls.Add(note("Uses the Codex login saved on this PC (.codex\\auth.json) to ask ChatGPT for the same 5-hour / weekly numbers Codex's /status shows. Checked every 3 minutes."));

            var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Program.S(48), Padding = new Padding(Program.S(10)) };
            var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = Program.S(88), Height = Program.S(28) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = Program.S(88), Height = Program.S(28) };
            btns.Controls.Add(ok); btns.Controls.Add(cancel); Controls.Add(btns);
            AcceptButton = ok; CancelButton = cancel;
            ClientSize = new Size(Program.S(460), Math.Min(Screen.PrimaryScreen.WorkingArea.Height - Program.S(40), Program.S(800)));
            ok.Click += (s, e) => SaveAll();
        }

        void SaveAll()
        {
            var c = Program.Cfg;
            c.Bar = Settings.Catalog.Select(x => x[0]).Where(id => items[id].Checked).ToList();
            c.Interval = new[] { 500, 1000, 2000, 5000 }[Math.Max(0, interval.SelectedIndex)];
            c.Pill = pill.Checked; c.Group = group.Checked; c.HideFullscreen = hideFs.Checked;
            c.ClaudePlan = cPlan.Checked; c.ClaudeLocal = cLocal.Checked;
            c.CodexPlan = xPlan.Checked; c.GeminiPlan = gPlan.Checked;
            c.Save();
            if (startup.Checked != Settings.StartWithWindows) Settings.StartWithWindows = startup.Checked;
        }
    }
}
