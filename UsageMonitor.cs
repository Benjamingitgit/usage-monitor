// Usage Monitor - taskbar strip for AI plan limits, battery power and system load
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
using Microsoft.Win32.SafeHandles;

[assembly: System.Reflection.AssemblyTitle("Usage Monitor")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace UsageMonitor
{
    // ------------------------------------------------------------------ program
    static class Program
    {
        public static Settings Cfg;
        public static Sampler Sys;
        public static ClaudeMon Claude;
        public static Peripherals Devices;
        public static float Scale = 1f;
        public static string SnapshotDir;
        public const string AppName = "Usage Monitor";

        public static EventWaitHandle ShowRequest;

        [STAThread]
        static void Main(string[] args)
        {
            // Claude Code session logs can sit deeper than MAX_PATH (260); allow \\?\ long paths.
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            if (args.Length > 0 && args[0] == "--purge-memory") { Environment.Exit(MemoryTool.Purge()); return; }
            if (args.Length > 2 && args[0] == "--apply-profile") { Environment.Exit(Profiles.ApplyElevated(args[1], args[2])); return; }
            if (args.Length > 1 && args[0] == "--check-profiles") { Environment.Exit(Profiles.Check(args[1])); return; }
            if (args.Length > 1 && args[0] == "--gpu-status") { Environment.Exit(GpuProfiles.Status(args[1])); return; }
            if (args.Length > 1 && args[0] == "--gpu-read") { Environment.Exit(GpuProfiles.ChildRead(args[1])); return; }
            if (args.Length > 2 && args[0] == "--gpu-apply") { Environment.Exit(GpuProfiles.ChildApply(args[1], args[2])); return; }
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--snapshot") SnapshotDir = args[i + 1];
            bool created;
            var mtx = new Mutex(true, SnapshotDir != null ? "UsageMonitor_Snap" : "UsageMonitor_SingleInstance", out created);
            // opening the app again (say from a pinned taskbar icon) shows the running one's panel
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, SnapshotDir != null ? "UsageMonitor_SnapShow" : "UsageMonitor_Show");
            if (!created) { Native.AllowSetForegroundWindow(-1); show.Set(); return; }
            ShowRequest = show;
            try { Native.SetProcessDPIAware(); } catch { }
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            T.Load();
            Cfg = Settings.Load();
            Sys = new Sampler(); Sys.Start();
            Claude = new ClaudeMon(); Claude.Start();
            Devices = new Peripherals(); Devices.Start();
            Application.Run(new BarForm());
            Sys.Stop(); Claude.Stop(); Devices.Stop();
            GC.KeepAlive(mtx);
        }
        public static int S(float v) { return (int)Math.Round(v * Scale); }
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        // every module the strip can show (id, name in Settings)
        public static readonly string[][] Catalog = {
            new[]{"cpu","CPU usage"}, new[]{"ram","Memory"}, new[]{"gpu","GPU"}, new[]{"disk","Disk activity"},
            new[]{"cputemp","CPU temperature"}, new[]{"gputemp","GPU temperature"}, new[]{"gpufan","GPU fan (%)"}, new[]{"boardfan","CPU / case fans (%)"},
            new[]{"net","Network  ↓ / ↑"},
            new[]{"power","Power now (W)"}, new[]{"pavg","Session average (W)"}, new[]{"pmin","Session minimum (W)"}, new[]{"pmax","Session maximum (W)"}, new[]{"pall","Average since app opened (W)"},
            new[]{"mouse","Mouse battery"}, new[]{"kbd","Keyboard battery"},
            new[]{"session","Session stopwatch"}, new[]{"battery","Battery life left (at session average)"},
            new[]{"claude","Claude"}, new[]{"codex","ChatGPT / Codex"}, new[]{"gemini","Gemini (Antigravity)"} };

        // strip designs (id, name, one-line description)
        public static readonly string[][] Designs = {
            new[]{"segments","Segments","Blocky meters, like a battery indicator"},
            new[]{"pills","Pills","Smooth, thin progress bars"},
            new[]{"rings","Rings","Small circular gauges"},
            new[]{"dots","Dots","Five-dot meters"},
            new[]{"cards","Cards","Each group on its own soft tile"},
            new[]{"minimal","Minimal","Numbers only, nothing else"},
            new[]{"neon","Neon","Glowing light bars, like a night city"},
            new[]{"terminal","Terminal","Text-mode bars in green monospace"},
            new[]{"spark","Sparklines","Tiny live graphs of the last minute"},
            new[]{"dial","Dials","Half-circle speedometers with a needle"},
            new[]{"eq","Equalizer","Rising bars that warm up as they fill"},
            new[]{"glass","Glass","Frosted capsules with glossy bars"},
            new[]{"badges","Badges","Each number on a chip tinted by load"},
            new[]{"spectrum","Spectrum","Live graphs and scales, blue to red"},
            new[]{"lcd","LCD","Amber calculator screen with ghost digits"},
            new[]{"underline","Underline","Big numbers, live graphs, level lines"} };

        public List<string> Bar = new List<string> { "cpu", "cputemp", "gputemp", "gpufan", "boardfan", "ram", "mouse", "kbd", "net", "power", "pavg", "session", "battery", "claude", "codex", "gemini" };   // shown
        public List<string> Order = new List<string>();                                                                      // all, in display order
        public int Interval = 1000;
        public int OffsetX = -1;
        public string ScreenName = "";          // empty = the main screen
        public bool Pill = false;
        public bool ClaudePlan = false, CodexPlan = false, GeminiPlan = false, ClaudeLocal = true;
        public bool Group = true;
        public bool HideFullscreen = true;
        // look
        public string Design = "segments";      // see Designs
        public string ColorMode = "brand";      // brand | mono | heat
        public string TextSize = "normal";      // small | normal | large
        public bool SysGauges = false;          // gauges on CPU / RAM / GPU / disk / battery too
        // how AI usage reads
        public string UsageDir = "used";        // used | left
        public string ResetFmt = "countdown";   // countdown | clock | off
        public string Windows = "both";         // both | 5h | 7d
        public int Segs = 10;
        // sizes (percent of the design's own default, or pixels for cards)
        public int GaugePct = 100, GapPct = 100, LinePct = 100;
        public int CardH = 76, CardPad = 10, CardRadius = 6, CardAlpha = 10;
        public bool CardBorder = true;

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UsageMonitor"); } }
        static readonly string[] OldNames = { "AIBatteryUsageMonitor", "PulseBar" };
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        static bool IsId(string id) { return Catalog.Any(c => c[0] == id); }

        public List<string> FullOrder()
        {
            var l = new List<string>();
            foreach (var id in Order.Concat(Bar)) if (IsId(id) && !l.Contains(id)) l.Add(id);
            foreach (var c in Catalog) if (!l.Contains(c[0])) l.Add(c[0]);
            return l;
        }
        public List<string> Enabled() { return FullOrder().Where(id => Bar.Contains(id)).ToList(); }

        public string[] ToLines()
        {
            return new[] {
                "bar=" + string.Join(",", Bar), "order=" + string.Join(",", FullOrder()),
                "interval=" + Interval, "offsetx=" + OffsetX, "screen=" + ScreenName, "pill=" + B(Pill),
                "claudeplan=" + B(ClaudePlan), "codexplan=" + B(CodexPlan), "geminiplan=" + B(GeminiPlan), "claudelocal=" + B(ClaudeLocal),
                "group=" + B(Group), "hidefullscreen=" + B(HideFullscreen),
                "design=" + Design, "colormode=" + ColorMode, "textsize=" + TextSize, "sysgauges=" + B(SysGauges),
                "usagedir=" + UsageDir, "resetfmt=" + ResetFmt, "windows=" + Windows, "segs=" + Segs,
                "gaugepct=" + GaugePct, "gappct=" + GapPct, "linepct=" + LinePct,
                "cardh=" + CardH, "cardpad=" + CardPad, "cardradius=" + CardRadius, "cardalpha=" + CardAlpha, "cardborder=" + B(CardBorder),
                "ver=4" };
        }
        static string B(bool b) { return b ? "1" : "0"; }

        public static Settings FromLines(IEnumerable<string> lines)
        {
            var s = new Settings();
            int ver = 1;
            foreach (var line in lines)
            {
                int i = line.IndexOf('='); if (i < 1) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                bool b = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                Func<List<string>> list = () => v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                switch (k)
                {
                    case "bar": s.Bar = list(); break;
                    case "order": s.Order = list(); break;
                    case "interval": int.TryParse(v, out s.Interval); break;
                    case "screen": s.ScreenName = v; break;
                    case "offsetx": int.TryParse(v, out s.OffsetX); break;
                    case "pill": s.Pill = b; break;
                    case "claudeplan": s.ClaudePlan = b; break;
                    case "codexplan": s.CodexPlan = b; break;
                    case "geminiplan": s.GeminiPlan = b; break;
                    case "claudelocal": s.ClaudeLocal = b; break;
                    case "group": s.Group = b; break;
                    case "hidefullscreen": s.HideFullscreen = b; break;
                    case "design": if (Designs.Any(d => d[0] == v)) s.Design = v; break;
                    case "colormode": if (v == "brand" || v == "mono" || v == "heat") s.ColorMode = v; break;
                    case "textsize": if (v == "small" || v == "normal" || v == "large") s.TextSize = v; break;
                    case "sysgauges": s.SysGauges = b; break;
                    case "usagedir": if (v == "used" || v == "left") s.UsageDir = v; break;
                    case "resetfmt": if (v == "countdown" || v == "clock" || v == "off") s.ResetFmt = v; break;
                    case "windows": if (v == "both" || v == "5h" || v == "7d") s.Windows = v; break;
                    case "segs": int.TryParse(v, out s.Segs); break;
                    case "gaugepct": int.TryParse(v, out s.GaugePct); break;
                    case "gappct": int.TryParse(v, out s.GapPct); break;
                    case "linepct": int.TryParse(v, out s.LinePct); break;
                    case "cardh": int.TryParse(v, out s.CardH); break;
                    case "cardpad": int.TryParse(v, out s.CardPad); break;
                    case "cardradius": int.TryParse(v, out s.CardRadius); break;
                    case "cardalpha": int.TryParse(v, out s.CardAlpha); break;
                    case "cardborder": s.CardBorder = b; break;
                    case "ver": int.TryParse(v, out ver); break;
                }
            }
            if (ver < 2)
            {
                // version 2 added session power stats; put them right after "power" for people upgrading
                foreach (var lst in new[] { s.Bar, s.Order })
                {
                    int i = lst.IndexOf("power");
                    if (i >= 0 && !lst.Contains("pavg")) { lst.Insert(i + 1, "session"); lst.Insert(i + 1, "pavg"); }
                }
            }
            if (ver < 3)
            {
                // version 3 added temperatures and fans; switch them on, next to GPU / CPU
                foreach (var lst in new[] { s.Bar, s.Order })
                {
                    if (lst.Count == 0 || lst.Contains("cputemp")) continue;
                    // a hidden GPU item may sit at the far end, where the strip drops items first
                    int i = lst.IndexOf(s.Bar.Contains("gpu") ? "gpu" : "cpu");
                    lst.InsertRange(i + 1, new[] { "cputemp", "gputemp", "gpufan", "boardfan" });
                }
            }
            if (ver < 4)
            {
                // version 4 added mouse and keyboard batteries; switch them on, after memory
                foreach (var lst in new[] { s.Bar, s.Order })
                {
                    if (lst.Count == 0 || lst.Contains("mouse")) continue;
                    int i = lst.IndexOf("ram");
                    lst.InsertRange(i < 0 ? lst.Count : i + 1, new[] { "mouse", "kbd" });
                }
            }
            s.GaugePct = Math.Max(40, Math.Min(250, s.GaugePct)); s.GapPct = Math.Max(30, Math.Min(250, s.GapPct)); s.LinePct = Math.Max(80, Math.Min(140, s.LinePct));
            s.CardH = Math.Max(50, Math.Min(100, s.CardH)); s.CardPad = Math.Max(2, Math.Min(24, s.CardPad));
            s.CardRadius = Math.Max(0, Math.Min(16, s.CardRadius)); s.CardAlpha = Math.Max(2, Math.Min(60, s.CardAlpha));
            if (s.Interval < 250) s.Interval = 1000;
            if (s.Segs < 3 || s.Segs > 20) s.Segs = 10;
            return s;
        }

        public Settings Clone() { return FromLines(ToLines()); }

        public static Settings Load()
        {
            try
            {
                // carry settings over from the app's older names
                if (!File.Exists(FilePath))
                    foreach (var n in OldNames)
                    {
                        string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), n, "settings.ini");
                        if (File.Exists(old)) { Directory.CreateDirectory(Dir); File.Copy(old, FilePath); break; }
                    }
                if (File.Exists(FilePath)) return FromLines(File.ReadAllLines(FilePath));
            }
            catch (Exception ex) { Sampler.Log("settings load: " + ex); }
            return new Settings();
        }

        public void Save()
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllLines(FilePath, ToLines()); } catch { }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "UsageMonitor";
        public static bool StartWithWindows
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; } catch { return false; } }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        foreach (var n in OldNames) k.DeleteValue(n, false);
                        if (value) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                        else k.DeleteValue(RunName, false);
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
        public static Color Alpha(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B); }
        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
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
        public static bool Has(double v) { return !double.IsNaN(v); }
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
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int processId);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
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
            sum += v * weight; w += weight; sumAll += v * weight; wAll += weight;
        }
        double sumAll, wAll;
        public double Avg { get { return w > 0 ? sum / w : double.NaN; } }
        public double AllAvg { get { return wAll > 0 ? sumAll / wAll : double.NaN; } }   // Reset() leaves this alone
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

    // ------------------------------------------------------------------ GPU temperature and fan
    // Asks the display driver, as Task Manager does. Needs no admin rights or extra library.
    static class GpuSensor
    {
        [StructLayout(LayoutKind.Sequential)] struct AdapterInfo { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int PresentRegions; }
        [StructLayout(LayoutKind.Sequential)] struct EnumAdapters { public uint Count; public IntPtr Adapters; }
        [StructLayout(LayoutKind.Sequential)] struct Query { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
        [StructLayout(LayoutKind.Sequential)] struct PerfData { public uint PhysicalAdapter; public ulong MemFreq, MaxMemFreq, MaxMemFreqOC, MemBandwidth, PcieBandwidth; public uint FanRpm, Power, TempDeciC; public byte PowerStateOverride; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
        const int AdapterPerfData = 62, MaxAdapters = 16;

        // Hottest adapter that reports a temperature; both values stay NaN when none does.
        public static void Read(out double tempC)
        {
            tempC = double.NaN;
            int step = Marshal.SizeOf(typeof(AdapterInfo)), size = Marshal.SizeOf(typeof(PerfData));
            var list = Marshal.AllocHGlobal(step * MaxAdapters);
            var data = Marshal.AllocHGlobal(size);
            try
            {
                var e = new EnumAdapters { Count = MaxAdapters, Adapters = list };
                if (D3DKMTEnumAdapters2(ref e) != 0) return;
                for (int i = 0; i < e.Count; i++)
                {
                    var a = (AdapterInfo)Marshal.PtrToStructure(IntPtr.Add(list, i * step), typeof(AdapterInfo));
                    Marshal.StructureToPtr(new PerfData(), data, false);
                    var q = new Query { Handle = a.Handle, Type = AdapterPerfData, Data = data, Size = (uint)size };
                    if (D3DKMTQueryAdapterInfo(ref q) == 0)
                    {
                        var p = (PerfData)Marshal.PtrToStructure(data, typeof(PerfData));
                        double t = p.TempDeciC / 10.0;
                        if (t > 0 && t < 150 && (double.IsNaN(tempC) || t > tempC)) tempC = t;
                    }
                    D3DKMTCloseAdapter(ref a.Handle);
                }
            }
            finally { Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(data); }
        }
    }

    // ------------------------------------------------------------------ GPU fan, percent
    // Windows only reports the GPU fan in RPM; AMD's driver library (installed with the driver) also has percent.
    static class AmdFan
    {
        delegate IntPtr Alloc(int size);
        static readonly Alloc alloc = size => Marshal.AllocCoTaskMem(size);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Create(Alloc a, int connectedOnly, out IntPtr context);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
        [DllImport("atiadlxx.dll")] static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapter, IntPtr data);
        const int FanPercentage = 15, Size = 4 + 256 * 8;    // int size, then 256 { int supported; int value; }
        static IntPtr context, data;
        static int adapter = -1;
        static bool unavailable;

        public static double Percent()
        {
            if (unavailable) return double.NaN;
            try
            {
                if (data == IntPtr.Zero)
                {
                    int count;
                    if (ADL2_Main_Control_Create(alloc, 1, out context) != 0 || ADL2_Adapter_NumberOfAdapters_Get(context, out count) != 0) { unavailable = true; return double.NaN; }
                    data = Marshal.AllocHGlobal(Size);
                    for (int i = 0; i < count && adapter < 0; i++) if (!double.IsNaN(Query(i))) adapter = i;
                }
                return adapter < 0 ? double.NaN : Query(adapter);
            }
            catch (DllNotFoundException) { unavailable = true; }       // not an AMD GPU
            catch (EntryPointNotFoundException) { unavailable = true; } // driver too old
            return double.NaN;
        }

        static double Query(int index)
        {
            for (int k = 0; k < Size; k += 4) Marshal.WriteInt32(data, k, 0);
            if (ADL2_New_QueryPMLogData_Get(context, index, data) != 0 || Marshal.ReadInt32(data, 4 + FanPercentage * 8) == 0) return double.NaN;
            return Marshal.ReadInt32(data, 8 + FanPercentage * 8);
        }
    }

    // ------------------------------------------------------------------ CPU temperature and board fans
    // Written by the optional elevated helper (install-sensors.ps1); nothing here needs admin.
    static class BoardSensor
    {
        static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"UsageMonitorSensor\sensors.txt");

        // both stay NaN when the helper isn't installed or has stopped.
        public static void Read(out double cpuTemp, out double fanPct)
        {
            cpuTemp = fanPct = double.NaN;
            var info = new FileInfo(File_);
            if (!info.Exists || (DateTime.UtcNow - info.LastWriteTimeUtc).TotalSeconds > 15) return;
            using (var r = new StreamReader(new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                for (string line = r.ReadLine(); line != null; line = r.ReadLine())
                {
                    int eq = line.IndexOf('='); double v;
                    if (eq < 1 || !double.TryParse(line.Substring(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                    string key = line.Substring(0, eq);
                    if (key == "cpuTemp") cpuTemp = v; else if (key == "fanPct") fanPct = v;
                }
        }
    }

    // ------------------------------------------------------------------ system sampler
    class Sampler
    {
        public readonly object Lock = new object();
        public double Cpu = double.NaN, Ram = double.NaN, RamUsed, RamTotal, Gpu = double.NaN, Disk = double.NaN, DiskR, DiskW, Down, Up;
        public double GpuTemp = double.NaN, GpuFan = double.NaN, CpuTemp = double.NaN;
        public double BoardFan = double.NaN;
        public Stat sGpuTemp = new Stat(), sGpuFan = new Stat(), sCpuTemp = new Stat();
        public Ring hGpuTemp = new Ring(300), hGpuFan = new Ring(300), hCpuTemp = new Ring(300);
        public bool HasBattery, OnAC, Charging;
        public double RateW = double.NaN, Volt = double.NaN, RemainWh = double.NaN, FullWh = double.NaN, DesignWh = double.NaN, Level = double.NaN;
        public Stat sRate = new Stat(), sVolt = new Stat(), sRemain = new Stat(), sLevel = new Stat(), sCpu = new Stat(), sGpu = new Stat(), sRam = new Stat(), sDown = new Stat(), sUp = new Stat();
        public DateTime ResetAt = DateTime.Now;
        public readonly DateTime StartAt = DateTime.Now;
        public double DrawnAll, ChargedAll;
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
                foreach (var s in new[] { sRate, sVolt, sRemain, sLevel, sCpu, sGpu, sRam, sDown, sUp, sGpuTemp, sGpuFan, sCpuTemp }) s.Reset();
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
            if ((SystemInformation.PowerStatus.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0) return;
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

            double gpuTemp = double.NaN, gpuFan = double.NaN;
            try { GpuSensor.Read(out gpuTemp); } catch { }
            try { gpuFan = AmdFan.Percent(); } catch { }
            double cpuTemp = double.NaN, boardFan = double.NaN;
            try { BoardSensor.Read(out cpuTemp, out boardFan); } catch { }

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
                    if (dt > 0) { if (RateW < 0) { DrawnWh += -RateW * dt / 3600; DrawnAll += -RateW * dt / 3600; } else { ChargedWh += RateW * dt / 3600; ChargedAll += RateW * dt / 3600; } }
                    hPow.Add(-RateW);
                }
                GpuTemp = gpuTemp; GpuFan = gpuFan;
                CpuTemp = cpuTemp; BoardFan = boardFan;
                sCpuTemp.Add(CpuTemp, dt); hCpuTemp.Add(CpuTemp);
                sGpuTemp.Add(GpuTemp, dt); sGpuFan.Add(GpuFan, dt); hGpuTemp.Add(GpuTemp); hGpuFan.Add(GpuFan);
                hCpu.Add(Cpu); hRam.Add(Ram); hGpu.Add(Gpu); hDisk.Add(Disk); hDown.Add(Down); hUp.Add(Up);
            }
        }
    }

    // ------------------------------------------------------------------ mouse and keyboard batteries
    // Both are asked directly over their USB receivers (read-only HID requests, no vendor app needed):
    // Logitech devices with HID++ 2.0 "unified battery", and mice on Compx receivers (vendor 3554,
    // e.g. QPAD Mark Model 5) with that chip's battery command.
    class Peripheral
    {
        public string Id, Name, Short;
        public double RatedHours;              // maker's "up to" figure, used until the drain has been measured
        public int Level = -1;                 // percent, -1 = never read
        public bool Charging;
        public double Volts = double.NaN;
        public DateTime Seen = DateTime.MinValue;
        public double Hours, Drop;             // measured use: hours awake and percent spent in them
        double pending; int anchor = -1; bool stepSeen; DateTime last = DateTime.MinValue;

        public bool Fresh { get { return Level >= 0 && (DateTime.Now - Seen).TotalMinutes < 10; } }
        public bool Measured { get { return Drop >= 3 && Hours > 0; } }
        public double HoursLeft { get { return Level < 0 ? double.NaN : Measured ? Level * Hours / Drop : Level * RatedHours / 100; } }
        public string Left
        {
            get
            {
                double h = HoursLeft;
                if (double.IsNaN(h)) return "—";
                string t = h >= 72 ? (int)Math.Round(h / 24) + "d" : (int)Math.Round(h) + "h";
                return Measured ? t : "~" + t;
            }
        }

        // Counts only time the device answered without a long break, from one percent step to the next.
        public void Add(int level, bool charging, DateTime now)
        {
            double gap = (now - last).TotalHours;
            last = now; Level = level; Charging = charging; Seen = now;
            if (charging || anchor < 0 || gap > 0.1 || level > anchor + 2) { anchor = charging ? -1 : level; pending = 0; stepSeen = false; return; }
            pending += gap;
            if (level >= anchor) return;
            // the first step after a break started somewhere inside a percent, so it isn't counted
            if (stepSeen) { Hours += pending; Drop += anchor - level; }
            stepSeen = true; anchor = level; pending = 0;
            if (Drop > 60) { Drop /= 2; Hours /= 2; }   // lean towards recent habits
        }
    }

    class Peripherals
    {
        public readonly object Lock = new object();
        public readonly Peripheral Mouse = new Peripheral { Id = "mouse", Name = "Mouse", Short = "MSE", RatedHours = 88 };
        public readonly Peripheral Keyboard = new Peripheral { Id = "kbd", Name = "Keyboard", Short = "KBD", RatedHours = 42 };
        Thread th; volatile bool stop; readonly AutoResetEvent wake = new AutoResetEvent(false);
        static string FilePath { get { return Path.Combine(Settings.Dir, "peripherals.ini"); } }

        public void Start() { Load(); th = new Thread(Run) { IsBackground = true, Name = "peripherals" }; th.Start(); }
        public void Stop() { stop = true; wake.Set(); }

        void Run()
        {
            while (!stop)
            {
                bool mouse = false, kbd = false;
                try { mouse = ReadMouse(); } catch (Exception ex) { Sampler.Log("mouse battery: " + ex.Message); }
                try { kbd = ReadKeyboard(); } catch (Exception ex) { Sampler.Log("keyboard battery: " + ex.Message); }
                if (mouse || kbd) Save();
                wake.WaitOne(mouse && kbd ? 60000 : 20000);
            }
        }

        void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var a = line.Split(new[] { '=', ',' });
                    var p = a[0] == "mouse" ? Mouse : a[0] == "kbd" ? Keyboard : null;
                    if (p == null || a.Length < 5) continue;
                    var c = CultureInfo.InvariantCulture;
                    p.Level = int.Parse(a[1], c); p.Hours = double.Parse(a[2], c); p.Drop = double.Parse(a[3], c);
                    p.Seen = new DateTime(long.Parse(a[4], c));
                }
            }
            catch (Exception ex) { Sampler.Log("peripherals load: " + ex.Message); }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                lock (Lock) File.WriteAllLines(FilePath, new[] { Mouse, Keyboard }.Select(p => string.Format(CultureInfo.InvariantCulture, "{0}={1},{2},{3},{4}", p.Id, p.Level, p.Hours, p.Drop, p.Seen.Ticks)));
            }
            catch { }
        }

        bool ReadMouse()
        {
            foreach (var path in Hid.Find("vid_3554", 0xFF02, 2, 17))
                using (var d = new Hid(path, 17))
                {
                    var r = d.Ask(Compx(4), x => x[0] == 8 && x[1] == 4, 700);
                    // r[5] = 2 data bytes, r[6] = percent, r[7] = charging, r[8..9] = millivolts
                    if (r == null || r[2] != 0 || r[6] > 100 || r[6] == 0) continue;
                    lock (Lock) { Mouse.Add(r[6], r[7] != 0, DateTime.Now); Mouse.Volts = (r[8] << 8 | r[9]) / 1000.0; }
                    return true;
                }
            return false;
        }

        static byte[] Compx(byte command)
        {
            var m = new byte[17]; m[0] = 8; m[1] = command;
            m[16] = (byte)(0x55 - m.Take(16).Sum(b => b));
            return m;
        }

        const byte Swid = 0x07;   // tags our HID++ replies, so G HUB's traffic isn't mistaken for them

        bool ReadKeyboard()
        {
            foreach (var path in Hid.Find("vid_046d", 0xFF00, 2, 20))
                using (var d = new Hid(path, 20))
                    for (byte dev = 1; dev <= 2; dev++)   // slot on the receiver
                    {
                        // ask where the unified battery feature (0x1004) sits, then read its status
                        var f = HidPP(d, dev, 0x00, 0x00, 0x10, 0x04);
                        if (f == null || f[4] == 0) continue;
                        var s = HidPP(d, dev, f[4], 0x10);
                        if (s == null || s[4] == 0 || s[4] > 100) continue;
                        lock (Lock) Keyboard.Add(s[4], s[6] == 1 || s[6] == 2, DateTime.Now);
                        return true;
                    }
            return false;
        }

        static byte[] HidPP(Hid d, byte dev, byte feature, byte function, params byte[] args)
        {
            var m = new byte[20]; m[0] = 0x11; m[1] = dev; m[2] = feature; m[3] = (byte)(function | Swid);
            Array.Copy(args, 0, m, 4, args.Length);
            return d.Ask(m, x => x[0] == 0x11 && x[1] == dev && x[2] == feature && x[3] == m[3], 700);
        }
    }

    // one HID collection, opened shared so the vendor's own app keeps working
    sealed class Hid : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct IfData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct Caps { public ushort Usage, UsagePage, InLen, OutLen, FeatLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest; }
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int i, ref IfData d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref IfData d, IntPtr detail, int size, out int need, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);

        static SafeFileHandle Open(string path, uint access) { return CreateFile(path, access, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero); }

        public static List<string> Find(string vendor, int usagePage, int usage, int outLen)
        {
            var res = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            var set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);   // present, device interfaces
            if (set == new IntPtr(-1)) return res;
            try
            {
                var d = new IfData(); d.Size = Marshal.SizeOf(typeof(IfData));
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
                {
                    int need; SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    var buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(IntPtr.Add(buf, 4));
                        if (path.IndexOf(vendor, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        using (var h = Open(path, 0))
                        {
                            IntPtr pp; if (h.IsInvalid || !HidD_GetPreparsedData(h, out pp)) continue;
                            Caps c; HidP_GetCaps(pp, out c); HidD_FreePreparsedData(pp);
                            if (c.UsagePage == usagePage && c.Usage == usage && c.OutLen == outLen) res.Add(path);
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        readonly FileStream fs; readonly int len; byte[] buffer; IAsyncResult reading;

        public Hid(string path, int reportLength)
        {
            len = reportLength;
            var h = Open(path, 0xC0000000);
            if (h.IsInvalid) throw new IOException("can't open the device");
            fs = new FileStream(h, FileAccess.ReadWrite, len, true);
        }

        // sends one report and waits for the reply that matches; null if the device stays quiet
        public byte[] Ask(byte[] message, Func<byte[], bool> isReply, int ms)
        {
            if (reading == null) { buffer = new byte[len]; reading = fs.BeginRead(buffer, 0, len, null, null); }
            fs.Write(message, 0, message.Length); fs.Flush();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (!reading.AsyncWaitHandle.WaitOne(Math.Max(1, ms - (int)sw.ElapsedMilliseconds))) break;
                int n = fs.EndRead(reading); var got = buffer;
                buffer = new byte[len]; reading = fs.BeginRead(buffer, 0, len, null, null);
                if (n > 0 && isReply(got)) return got;
            }
            return null;
        }

        public void Dispose() { try { fs.Dispose(); } catch { } }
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
                // a new login (Claude Code ran, or you signed in again): read the limits right away
                var cw = File.GetLastWriteTimeUtc(Path.Combine(Home, ".claude", ".credentials.json"));
                if (cw != credSeen) { credSeen = cw; lastPlanTry = DateTime.MinValue; }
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

        // Claude Code's login token lasts a few hours, so after a night off it has expired until Claude Code
        // next runs. Its own "/usage" command renews it without sending anything to a model.
        DateTime lastRenew = DateTime.MinValue, credSeen = DateTime.MinValue;

        bool RenewClaudeLogin()
        {
            if ((DateTime.Now - lastRenew).TotalMinutes < 10) return false;
            string exe = Path.Combine(Home, ".local", "bin", "claude.exe");
            string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd");
            const string args = "-p \"/usage\" --output-format json --no-session-persistence";
            ProcessStartInfo psi;
            if (File.Exists(exe)) psi = new ProcessStartInfo(exe, args);
            else if (File.Exists(npm)) psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"\"" + npm + "\" " + args + "\"");
            else return false;
            lastRenew = DateTime.Now;
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            Directory.CreateDirectory(Settings.Dir); psi.WorkingDirectory = Settings.Dir;
            // don't inherit another session's login or endpoint
            foreach (var k in psi.EnvironmentVariables.Keys.Cast<string>().ToList())
                if (k.StartsWith("claude", StringComparison.OrdinalIgnoreCase) || k.StartsWith("anthropic", StringComparison.OrdinalIgnoreCase)) psi.EnvironmentVariables.Remove(k);
            try
            {
                using (var p = Process.Start(psi))
                {
                    p.StandardInput.Close();
                    p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } Sampler.Log("claude login renewal timed out"); return false; }
                    Sampler.Log("claude login renewal: exit " + p.ExitCode);
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex) { Sampler.Log("claude login renewal: " + ex.Message); return false; }
        }

        // no network yet (just after sign-in): try again in 20 s instead of 3 minutes
        static DateTime SoonAgain { get { return DateTime.Now.AddSeconds(-160); } }

        void FetchPlan() { FetchPlan(true); }

        void FetchPlan(bool mayRenew)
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
                {
                    if (mayRenew && RenewClaudeLogin()) { FetchPlan(false); return; }
                    lock (Lock) PlanStatus = "Login expired — open Claude Code once to refresh it."; return;
                }
            }
            var req = (HttpWebRequest)WebRequest.Create("https://api.anthropic.com/api/oauth/usage");
            req.Headers["Authorization"] = "Bearer " + tok;
            req.Headers["anthropic-beta"] = "oauth-2025-04-20";
            req.UserAgent = "UsageMonitor/1.0"; req.Accept = "application/json"; req.Timeout = 15000;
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
                if (code == 401 && mayRenew && RenewClaudeLogin()) { FetchPlan(false); return; }
                if (r == null) lastPlanTry = SoonAgain;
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
                if (r == null) lastCodexTry = SoonAgain;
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

        // Antigravity's own CLI: `agy usage --json` prints the same quota groups the app shows. No keys, no token handling.
        static string FindAgy()
        {
            var c = new List<string> {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe"),
                Path.Combine(Home, ".gemini", "bin", "agy.exe") };
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if (d.Trim().Length > 0) try { c.Add(Path.Combine(d.Trim(), "agy.exe")); } catch { }
            return c.FirstOrDefault(File.Exists);
        }

        List<Limit> AgyUsage(string exe, out string err)
        {
            err = null;
            var psi = new ProcessStartInfo(exe, "usage --json")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Home
            };
            // agy's own update check spawns a separate updater with a visible console window (it popped up
            // every few minutes). Only "true" is accepted; agy still updates itself when you use it directly.
            psi.EnvironmentVariables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
            using (var p = Process.Start(psi))
            {
                var outTask = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } err = "agy usage timed out."; return null; }
                string o = outTask.Result;
                int i = o.IndexOf('{');
                if (i < 0) { err = "agy usage gave no data" + (p.ExitCode != 0 ? " (exit " + p.ExitCode + ")" : "") + "."; return null; }
                var d = js.DeserializeObject(o.Substring(i)) as Dictionary<string, object>;
                string status = Str(d, "status");
                if (status.Length > 0 && status != "SUCCESS") { err = "agy: " + (Str(d, "response").Length > 0 ? Str(d, "response").Trim() : status); return null; }
                var cmd = d != null && d.ContainsKey("command") ? d["command"] as Dictionary<string, object> : null;
                var data = cmd != null && cmd.ContainsKey("data") ? cmd["data"] as Dictionary<string, object> : null;
                var list = ParseGroups(data != null && data.ContainsKey("groups") ? data["groups"] as object[] : null);
                if (list == null) err = "agy usage didn't include quota groups — try signing in to Antigravity.";
                return list;
            }
        }

        void FetchGemini()
        {
            string agyErr = null;
            string agy = FindAgy();
            if (agy != null)
            {
                List<Limit> al = null;
                try { al = AgyUsage(agy, out agyErr); } catch (Exception ex) { agyErr = "agy: " + ex.Message; }
                if (al != null)
                {
                    lock (Lock) { GeminiLimits = al; GeminiStatus = al.Count == 0 ? "No Gemini limits reported for this account." : ""; GeminiUpdated = DateTime.Now; }
                    return;
                }
                Sampler.Log("gemini via agy failed: " + agyErr);
            }

            string blob = ReadCredential("gemini:antigravity");
            if (blob == null) { lock (Lock) GeminiStatus = agyErr ?? "Install Antigravity's agy CLI or sign in to Antigravity."; return; }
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
            string k = d == null ? null : d.ContainsKey("remainingFraction") ? "remainingFraction" : d.ContainsKey("remaining_fraction") ? "remaining_fraction" : null;
            if (k == null || d[k] == null) return 0;
            double rf = Convert.ToDouble(d[k], CultureInfo.InvariantCulture);
            return (1 - Math.Max(0, Math.Min(1, rf))) * 100;
        }
        static DateTime? ResetOf(Dictionary<string, object> d)
        {
            string v = Str(d, "resetTime");
            DateTime t;
            if (v.Length > 0 && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) && t.Year > 2000) return t.ToLocalTime();
            return null;   // unused pools report 1970
        }        static readonly Dictionary<string, string> Alias = new Dictionary<string, string> {
            { "displayName", "name" }, { "bucketId", "id" }, { "resetTime", "reset_time" }, { "remainingFraction", "remaining_fraction" } };
        static string Str(Dictionary<string, object> d, string k)
        {
            if (d == null) return "";
            if (d.ContainsKey(k) && d[k] != null) return Convert.ToString(d[k], CultureInfo.InvariantCulture);
            string a; if (Alias.TryGetValue(k, out a) && d.ContainsKey(a) && d[a] != null) return Convert.ToString(d[a], CultureInfo.InvariantCulture);
            return "";
        }

        List<Limit> ParseSummary(string json)
        {
            var d = js.DeserializeObject(json) as Dictionary<string, object>;
            return ParseGroups(d != null && d.ContainsKey("groups") ? d["groups"] as object[] : null);
        }

        List<Limit> ParseGroups(object[] groups)
        {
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
            if (!dir.StartsWith(@"\\")) dir = @"\\?\" + dir;   // session folders can exceed MAX_PATH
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
        static List<PointF> SparkPoints(RectangleF r, double[] v, double scale)
        {
            double max = scale > 0 ? scale : Math.Max(1, v.Max() * 1.15);
            var pts = new List<PointF>();
            float step = r.Width / (Math.Max(v.Length, 60) - 1);
            float x0 = r.Right - step * (v.Length - 1);
            for (int i = 0; i < v.Length; i++)
            {
                double f = Math.Max(0, Math.Min(1, v[i] / max));
                pts.Add(new PointF(x0 + i * step, (float)(r.Bottom - f * r.Height)));
            }
            return pts;
        }
        public static void Spark(Graphics g, RectangleF r, double[] v, double scale, Color c)
        {
            if (v == null || v.Length < 2) return;
            var pts = SparkPoints(r, v, scale);
            var area = new List<PointF>(pts); area.Add(new PointF(pts[pts.Count - 1].X, r.Bottom)); area.Add(new PointF(pts[0].X, r.Bottom));
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), T.Alpha(c, 110), T.Alpha(c, 0), 90f)) g.FillPolygon(b, area.ToArray());
            using (var p = new Pen(c, Math.Max(1f, Program.S(1.4f)))) g.DrawLines(p, pts.ToArray());
            g.SmoothingMode = old;
        }
        // a sparkline coloured by height: cols[0] at the bottom of the box, the last colour at the top
        public static void SparkGrad(Graphics g, RectangleF r, double[] v, double scale, Color[] cols, float[] pos)
        {
            if (v == null || v.Length < 2) return;
            var pts = SparkPoints(r, v, scale);
            var area = new List<PointF>(pts); area.Add(new PointF(pts[pts.Count - 1].X, r.Bottom)); area.Add(new PointF(pts[0].X, r.Bottom));
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2);
            // angle 270: the first colour sits at the bottom, the last at the top
            using (var b = new LinearGradientBrush(box, Color.Black, Color.White, 270f))
            {
                b.InterpolationColors = new ColorBlend { Colors = cols.Select(c => T.Alpha(c, 75)).ToArray(), Positions = pos };
                g.FillPolygon(b, area.ToArray());
                b.InterpolationColors = new ColorBlend { Colors = cols, Positions = pos };
                using (var p = new Pen(b, Math.Max(1f, Program.S(1.5f))) { LineJoin = LineJoin.Round }) g.DrawLines(p, pts.ToArray());
            }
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
            // the real icon is baked into the exe by build.ps1; the drawn one below is only a fallback
            try
            {
                var st = typeof(Draw).Assembly.GetManifestResourceStream("UsageMonitor.ico");
                if (st != null) using (st) return new Icon(st, SystemInformation.SmallIconSize);
            }
            catch { }
            int n = 32;
            using (var bmp = new Bitmap(n, n))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                    FillRound(g, new RectangleF(0.5f, 0.5f, n - 1, n - 1), 8, T.C(0x202024));
                    using (var p = new Pen(Color.FromArgb(236, 236, 240), 2f)) using (var path = Round(new RectangleF(5, 10, 19, 12), 3)) g.DrawPath(p, path);
                    FillRound(g, new RectangleF(25, 13.5f, 2.5f, 5), 1, Color.FromArgb(236, 236, 240));
                    var seg = new[] { T.C(0xee9873), T.C(0xee9873), Color.FromArgb(70, 255, 255, 255) };
                    for (int i = 0; i < 3; i++) FillRound(g, new RectangleF(8 + i * 5, 13, 3.6f, 6), 1, seg[i]);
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
        public const int Unknown = int.MinValue;   // screens left of the main one have negative x
        public static volatile int IconsRight = Unknown, TrayLeft = Unknown;
        static IntPtr target;
        static readonly AutoResetEvent wake = new AutoResetEvent(false);

        // the taskbar on that screen, or the main one if the screen is gone or has none
        public static IntPtr On(string screen)
        {
            if (!string.IsNullOrEmpty(screen) && screen != Screen.PrimaryScreen.DeviceName)
                for (IntPtr h = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null); h != IntPtr.Zero; h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null))
                    if (Screen.FromHandle(h).DeviceName == screen) return h;
            return Native.FindWindow("Shell_TrayWnd", null);
        }

        // screens that have a taskbar, left to right
        public static List<string> Screens()
        {
            var main = Native.FindWindow("Shell_TrayWnd", null);
            return Screen.AllScreens.OrderBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top)
                .Where(s => s.Primary || On(s.DeviceName) != main).Select(s => s.DeviceName).ToList();
        }

        public static void Watch(IntPtr taskbar)
        {
            if (taskbar == target) return;
            target = taskbar; IconsRight = TrayLeft = Unknown; wake.Set();
        }

        public static void Start()
        {
            var th = new Thread(() => { while (true) { try { Probe(); } catch { } wake.WaitOne(6000); } }) { IsBackground = true, Name = "probe" };
            th.SetApartmentState(ApartmentState.MTA); th.Start();
        }
        static void Probe()
        {
            IntPtr tray = target != IntPtr.Zero ? target : Native.FindWindow("Shell_TrayWnd", null); if (tray == IntPtr.Zero) return;
            var root = System.Windows.Automation.AutomationElement.FromHandle(tray);
            var all = root.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
            int right = Unknown, left = int.MaxValue;
            foreach (System.Windows.Automation.AutomationElement e in all)
            {
                var c = e.Current; string cls = c.ClassName ?? "", id = c.AutomationId ?? "";
                bool icon = cls.Contains("TaskListButton") || id == "StartButton" || id == "SearchButton" || id == "TaskViewButton" || id == "WidgetsButton" || id == "CopilotButton";
                bool clock = id == "SystemTrayIcon";
                if (!icon && !clock) continue;
                var r = c.BoundingRectangle; if (r.IsEmpty || r.Width <= 0) continue;
                if (icon) right = Math.Max(right, (int)r.Right);
                else left = Math.Min(left, (int)r.Left);
            }
            if (target != IntPtr.Zero && tray != target) return;
            IconsRight = right; TrayLeft = left == int.MaxValue ? Unknown : left;
        }
    }

    class BarForm : Form
    {
        readonly System.Windows.Forms.Timer timer;
        readonly NotifyIcon tray;
        DetailForm detail;
        Font fText, fGlyph;
        readonly StringFormat sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        readonly ContextMenuStrip menu;
        readonly System.Windows.Forms.Timer menuGuard;
        IntPtr menuFront;      // the window in front when the menu opened
        bool gpuReading;
        Action<GpuState, string> gpuFill;   // updates the GPU menu that's showing now
        bool hover, down, moved; Point downPt; int downLeft;
        DateTime detailHiddenAt = DateTime.MinValue;
        int snapTicks;

        public BarForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            Text = Program.AppName; TopMost = true;
            fText = Pick(9f, "Segoe UI Variable Text", "Segoe UI");
            fGlyph = new Font("Segoe UI Symbol", 10f);
            menu = new ContextMenuStrip();
            menu.Items.Add("Show details", null, (s, e) => ToggleDetail(true));
            menu.Items.Add("Reset power / stats", null, (s, e) => Program.Sys.Reset());
            // quick design switcher, right on the strip's menu
            var designs = new ToolStripMenuItem("Design");
            foreach (var dz in Settings.Designs)
            {
                string id = dz[0];
                var it = new ToolStripMenuItem(dz[1]) { Tag = id, ToolTipText = dz[2] };
                it.Click += (s, e) => { Program.Cfg.Design = id; Program.Cfg.Save(); Tick(); };
                designs.DropDownItems.Add(it);
            }
            designs.DropDownOpening += (s, e) => { foreach (ToolStripMenuItem it in designs.DropDownItems) it.Checked = (string)it.Tag == Program.Cfg.Design; };
            menu.Items.Add(designs);
            // tweak profiles (Stock / Gaming / ...), filled each time the menu opens
            var profs = new ToolStripMenuItem("Profiles");
            profs.DropDownItems.Add("…");
            profs.DropDownOpening += (s, e) => FillProfiles(profs);
            menu.Items.Add(profs);
            var gpuMenu = new ToolStripMenuItem("GPU overclock");
            gpuMenu.DropDownItems.Add("…");
            gpuMenu.DropDownOpening += (s, e) => FillGpu(gpuMenu);
            menu.Items.Add(gpuMenu);
            menu.Items.Add("Settings…", null, (s, e) => OpenSettings());
            menu.Items.Add("Free up memory (like RAMMap)", null, (s, e) =>
                MemoryTool.Run(this, (msg, ok) => tray.ShowBalloonTip(6000, "Usage Monitor", msg, ok ? ToolTipIcon.Info : ToolTipIcon.Warning)));
            menu.Items.Add("Put back next to the tray", null, (s, e) => { Program.Cfg.OffsetX = -1; Program.Cfg.Save(); Tick(); });
            menu.Items.Add("Move to the other screen", null, (s, e) =>
            {
                if (!MoveScreen()) tray.ShowBalloonTip(6000, Program.AppName, NoOtherTaskbar, ToolTipIcon.Info);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => { tray.Visible = false; Application.Exit(); });
            tray = new NotifyIcon { Icon = Draw.MakeIcon(), Text = Program.AppName, Visible = Program.SnapshotDir == null, ContextMenuStrip = menu };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleDetail(null); };
            menuGuard = new System.Windows.Forms.Timer { Interval = 40 };
            menuGuard.Tick += (s, e) => GuardMenu();
            menu.Opened += (s, e) => { menuFront = Native.GetForegroundWindow(); MousePressed(); menuGuard.Start(); };
            menu.Closed += (s, e) => menuGuard.Stop();
            timer = new System.Windows.Forms.Timer { Interval = Program.Cfg.Interval };
            timer.Tick += (s, e) => Tick();
            Bounds = new Rectangle(-3000, -3000, 10, 10);
            TaskbarProbe.Start();
        }

        // The strip never takes focus, so Windows may not tell its menu about clicks elsewhere and it
        // would stay open. While it's open, close it on a press outside it or when another app comes forward.
        void GuardMenu()
        {
            if (!menu.Visible) { menuGuard.Stop(); return; }
            IntPtr fg = Native.GetForegroundWindow(); int pid = 0;
            if (fg != IntPtr.Zero) Native.GetWindowThreadProcessId(fg, out pid);
            bool switched = fg != IntPtr.Zero && fg != menuFront && pid != Process.GetCurrentProcess().Id;
            if (switched || (MousePressed() && !InMenu(menu, Cursor.Position))) menu.Close(ToolStripDropDownCloseReason.AppClicked);
        }

        // any mouse button down now, or pressed since the last call
        static bool MousePressed()
        {
            bool any = false;
            foreach (int vk in new[] { 1, 2, 4 }) any |= Native.GetAsyncKeyState(vk) != 0;
            return any;
        }

        static bool InMenu(ToolStripDropDown d, Point p)
        {
            if (d.Visible && d.Bounds.Contains(p)) return true;
            foreach (ToolStripItem i in d.Items)
            {
                var m = i as ToolStripDropDownItem;
                if (m != null && m.HasDropDownItems && m.DropDown.Visible && InMenu(m.DropDown, p)) return true;
            }
            return false;
        }

        void Note(string msg, bool ok) { tray.ShowBalloonTip(8000, Program.AppName, msg, ok ? ToolTipIcon.Info : ToolTipIcon.Warning); }

        void FillProfiles(ToolStripMenuItem root)
        {
            root.DropDownItems.Clear();
            var all = Profiles.LoadAll();
            foreach (var p in all)
            {
                var prof = p;
                int diffs = Profiles.Differences(p).Count;
                var it = new ToolStripMenuItem(p.Name + (diffs == 0 ? "" : "   (" + diffs + " to change)")) { Checked = diffs == 0, ToolTipText = p.Description };
                it.Click += (s, e) => SwitchProfile(prof);
                root.DropDownItems.Add(it);
            }
            if (all.Count == 0) root.DropDownItems.Add(new ToolStripMenuItem("No profiles yet") { Enabled = false });
            root.DropDownItems.Add(new ToolStripSeparator());
            string last = Profiles.NewestBackup();
            var undo = new ToolStripMenuItem("Undo last switch") { Enabled = last != null };
            if (last != null)
            {
                undo.ToolTipText = "Puts back the values saved before: " + Path.GetFileNameWithoutExtension(last);
                undo.Click += (s, e) => { try { SwitchProfile(Profiles.Load(last)); } catch (Exception ex) { Note("Couldn't read the backup: " + ex.Message, false); } };
            }
            root.DropDownItems.Add(undo);
            var save = new ToolStripMenuItem("Save current settings as a profile…") { Enabled = all.Count > 0, ToolTipText = "Records today's value of every setting the other profiles change" };
            save.Click += (s, e) =>
            {
                string name = Ask.Text(this, Program.AppName, "Name for the new profile:", "My settings " + DateTime.Now.ToString("d MMM", CultureInfo.InvariantCulture));
                if (name == null) return;
                try
                {
                    var cap = Profiles.Capture(name, "Saved from this PC on " + DateTime.Now.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) + ".", Profiles.LoadAll());
                    Profiles.Save(cap, Path.Combine(Profiles.Dir, Profiles.Safe(name) + ".json"));
                    Note("Saved profile " + name + " (" + cap.Items.Count + " settings).", true);
                }
                catch (Exception ex) { Note("Couldn't save: " + ex.Message, false); }
            };
            root.DropDownItems.Add(save);
            root.DropDownItems.Add("Open profiles folder", null, (s, e) =>
            {
                try { Directory.CreateDirectory(Profiles.Dir); Process.Start("explorer.exe", "\"" + Profiles.Dir + "\""); } catch { }
            });
        }

        void FillGpu(ToolStripMenuItem root)
        {
            root.DropDownItems.Clear();
            var all = GpuProfiles.LoadAll(); var items = new List<ToolStripMenuItem>();
            foreach (var p in all)
            {
                var prof = p;
                var it = new ToolStripMenuItem(p.Name) { ToolTipText = GpuProfiles.Describe(p) + (p.Description.Length > 0 ? "\n" + p.Description : "") };
                it.Click += (s, e) => SwitchGpu(prof);
                root.DropDownItems.Add(it); items.Add(it);
            }
            if (all.Count == 0) root.DropDownItems.Add(new ToolStripMenuItem("No GPU profiles yet") { Enabled = false });
            root.DropDownItems.Add(new ToolStripSeparator());
            var status = new ToolStripMenuItem("Reading the GPU…") { Enabled = false };
            root.DropDownItems.Add(status);
            root.DropDownItems.Add("Open GPU profiles folder", null, (s, e) =>
            {
                try { Directory.CreateDirectory(GpuProfiles.Dir); Process.Start("explorer.exe", "\"" + GpuProfiles.Dir + "\""); } catch { }
            });

            // the driver takes about a second to answer, so ask in the background: the menu must not freeze
            gpuFill = (now, err) =>
            {
                if (status.IsDisposed) return;
                for (int i = 0; i < items.Count; i++) { items[i].Checked = now != null && GpuProfiles.Matches(all[i], now); items[i].Enabled = now != null; }
                status.Text = err != null ? "Can't read the GPU: " + err : "Now: " + now;
                var dd = root.DropDown; var wa = Screen.FromPoint(dd.Bounds.Location).WorkingArea;
                if (dd.Visible && dd.Right > wa.Right) dd.Left = Math.Max(wa.Left, wa.Right - dd.Width);
            };
            if (gpuReading) return;
            gpuReading = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                GpuState now = null; string err = null;
                try { now = GpuProfiles.Read(); } catch (Exception ex) { err = ex.Message; }
                try { BeginInvoke((Action)(() => { gpuReading = false; gpuFill(now, err); })); } catch { gpuReading = false; }
            });
        }

        void SwitchGpu(GpuProfile p)
        {
            string q = "Switch the GPU to " + p.Name + "?\n\n" + GpuProfiles.Describe(p) + "\n\n" +
                (p.Factory ? "This resets clocks, voltage, VRAM, power and fan to AMD's defaults." :
                 "If games crash or the screen goes black with this profile, switch back to Factory (Adrenalin also resets to factory after a driver crash).");
            if (MessageBox.Show(q, Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string msg; bool ok = false;
                try { msg = GpuProfiles.Apply(p, out ok); }
                catch (Exception ex) { msg = "GPU: couldn't apply " + p.Name + ": " + ex.Message; }
                try { BeginInvoke((Action)(() => Note(msg, ok))); } catch { }
            });
        }

        void SwitchProfile(TweakProfile p)
        {
            var d = Profiles.Differences(p);
            if (d.Count == 0) { Note("Already on " + p.Name + ": nothing to change.", true); return; }
            var b = new StringBuilder("Switch to " + p.Name + "?\n\n");
            if (p.Description.Length > 0) b.Append(p.Description).Append("\n\n");
            b.Append(d.Count).Append(d.Count == 1 ? " change:\n" : " changes:\n");
            foreach (var x in d) b.Append("•  ").Append(x.Label).Append(":  ").Append(x.Now).Append("  →  ").Append(x.Want).Append('\n');
            b.Append("\nYour GPU overclock profile is not changed.");
            b.Append("\nWindows will ask for admin permission. The current values are saved first, so you can undo this from the Profiles menu.");
            if (d.Any(x => x.Restart)) b.Append("\n\nService and memory changes take effect after a restart.");
            if (MessageBox.Show(b.ToString(), Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Profiles.Apply(this, p, Note);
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
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e); timer.Start(); Tick();
            var ui = SynchronizationContext.Current;
            ThreadPool.RegisterWaitForSingleObject(Program.ShowRequest, (state, timedOut) => ui.Post(_ => ToggleDetail(true), null), null, -1, false);
        }
        public const string NoOtherTaskbar = "No other screen has a taskbar. In Windows Settings > Personalisation > Taskbar > Taskbar behaviours, turn on \"Show my taskbar on all displays\".";

        // next screen with a taskbar, next to its clock
        public bool MoveScreen()
        {
            var screens = TaskbarProbe.Screens();
            if (screens.Count < 2) return false;
            string cur = screens.Contains(Program.Cfg.ScreenName) ? Program.Cfg.ScreenName : Screen.PrimaryScreen.DeviceName;
            SetScreen(screens[(screens.IndexOf(cur) + 1) % screens.Count], -1);
            return true;
        }

        void SetScreen(string screen, int offsetX)
        {
            Program.Cfg.ScreenName = screen == Screen.PrimaryScreen.DeviceName ? "" : screen;
            Program.Cfg.OffsetX = offsetX; Program.Cfg.Save(); Tick();
        }

        public void ApplySettings() { timer.Interval = Program.Cfg.Interval; Tick(); }

        void Tick()
        {
            try
            {
                Render();
                UpdateTray();
                if (detail != null && !detail.IsDisposed && detail.Visible) detail.RefreshData();
                if (Program.SnapshotDir != null && ++snapTicks == 22) Snapshot();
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
            foreach (var dz in Settings.Designs)
            {
                var s2 = Program.Cfg.Clone(); s2.Design = dz[0];
                using (var bmp = RenderPreview(s2, false)) bmp.Save(Path.Combine(Program.SnapshotDir, "design_" + dz[0] + ".png"));
            }
            var sfm = new SettingsForm(this); sfm.StartPosition = FormStartPosition.Manual; sfm.Location = new Point(-6000, 0); sfm.Show();
            foreach (var pg in new[] { "design", "layout", "usage", "accounts", "general" })
            {
                sfm.ShowPage(pg); Application.DoEvents();
                using (var bmp = new Bitmap(sfm.Width, sfm.Height)) { sfm.DrawToBitmap(bmp, new Rectangle(0, 0, sfm.Width, sfm.Height)); bmp.Save(Path.Combine(Program.SnapshotDir, "settings_" + pg + ".png")); }
                if (pg == "design") { sfm.ScrollToEnd(); Application.DoEvents(); using (var bmp = new Bitmap(sfm.Width, sfm.Height)) { sfm.DrawToBitmap(bmp, new Rectangle(0, 0, sfm.Width, sfm.Height)); bmp.Save(Path.Combine(Program.SnapshotDir, "settings_design_end.png")); } }
            }
            sfm.Close();
            File.WriteAllText(Path.Combine(Program.SnapshotDir, "pos.txt"), Bounds.ToString() + " iconsRight=" + TaskbarProbe.IconsRight);
            Application.Exit();
        }

        void UpdateTray()
        {
            var s = Program.Sys; string t;
            lock (s.Lock) t = "CPU " + F.Pct(s.Cpu) + " · ↓" + F.Rate(s.Down) + (s.HasBattery ? " · " + F.Num(s.RateW, 1) + "W · " + F.Pct(s.Level) : "");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        // ---------------- strip rendering: modular designs
        // A strip is a row of groups. A group is an optional glyph plus one or two rows.
        // A row is: label · gauge (per design) · value. Designs only change the gauge and how groups are separated.
        Color Lbl { get { return T.BarDark ? Color.FromArgb(150, 152, 158) : Color.FromArgb(105, 107, 114); } }
        Color Val { get { return T.BarDark ? Color.FromArgb(222, 224, 229) : Color.FromArgb(32, 33, 37); } }
        Color Track { get { return T.BarDark ? Color.FromArgb(58, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0); } }
        float M(Graphics g, string s, Font f) { return g.MeasureString(s, f, 4000, sf).Width; }
        float H(Graphics g, Font f) { return f.GetHeight(g); }
        static int S(float v) { return Program.S(v); }
        static Settings C { get { return Program.Cfg; } }

        bool tight;          // shrunk to fit
        // from the design: gauge = segments|pills|rings|dots|neon|ascii|spark|dial|eq|glass|badge|spectrum|lcd|underline|none,
        // deco = divider|cards|glass|lcd|space
        string gauge, deco, dz;
        bool themed;         // terminal and LCD use one colour of their own for everything
        Font fLab, fVal;     // label and value fonts (same as fText except in a few designs)
        string fontKey;
        float asciiW, rowH;

        class Row { public string Label = "", Value = "", Tmpl; public bool LabelIsGlyph, Gauge; public double Frac = double.NaN, Used = double.NaN; public Color Accent = Color.Empty, LabelColor = Color.Empty, ValColor = Color.Empty; public double[] Hist; public double HistMax; }
        class Group { public string Glyph; public Color GlyphColor; public List<Row> Rows = new List<Row>(); }
        class Chip { public float W; public Action<Graphics, RectangleF> Paint; }
        class Snap { public double BoardFan, CpuTemp, GpuTemp, GpuFan, Cpu, Ram, Gpu, Disk, Down, Up, RateW, Level, RemainWh, FullWh, AvgRate, MinRate, MaxRate, AllRate; public bool HasBattery, OnAC; public DateTime ResetAt;
                     public double[] HCpu, HRam, HGpu, HDisk, HDown, HUp, HCpuT, HGpuT, HGpuF; }

        void Fonts()
        {
            float sz = C.TextSize == "small" ? 8.25f : C.TextSize == "large" ? 10f : 9f;
            string d = C.Design, key = sz.ToString(CultureInfo.InvariantCulture) + "|" + d;
            if (fText != null && key == fontKey) return;
            fontKey = key;
            if (d == "terminal") fText = Pick(sz, "Cascadia Mono", "Consolas");
            else if (d == "lcd") fText = new Font(Pick(sz, "Consolas", "Cascadia Mono"), FontStyle.Bold);
            else fText = Pick(sz, "Segoe UI Variable Text", "Segoe UI");
            fGlyph = new Font("Segoe UI Symbol", sz + 1f);
            fLab = d == "underline" ? Pick(sz - 1.25f, "Segoe UI Variable Small", "Segoe UI") : fText;
            fVal = d == "underline" ? Pick(sz + 1.75f, "Segoe UI Semibold", "Segoe UI") : fText;
        }

        // the single colour of the terminal and LCD designs
        Color Theme { get { return dz == "lcd" ? T.C(0xffb43c) : T.BarDark ? T.C(0x4ff07a) : T.C(0x127a30); } }
        Color LblFor(Row r) { return themed ? T.Alpha(Theme, 150) : r.LabelColor == Color.Empty ? Lbl : r.LabelColor; }
        Color ValFor(Row r)
        {
            if (r.ValColor != Color.Empty) return r.ValColor;
            if (themed) return Theme;
            if (dz == "neon" && r.Accent != Color.Empty && C.ColorMode != "mono") return T.BarDark ? T.Mix(r.Accent, Color.White, 0.45) : r.Accent;
            return Val;
        }
        static double Clamp01(double f) { return double.IsNaN(f) ? 0 : Math.Max(0, Math.Min(1, f)); }
        // a row's own colour, or green / amber / red by level when it has none (temperatures, fans)
        Color LevelCol(Row r)
        {
            if (r.Accent != Color.Empty || C.ColorMode != "brand" || themed) return FillFor(r);
            double u = Clamp01(double.IsNaN(r.Used) ? r.Frac : r.Used);
            return u >= 0.85 ? T.Red : u >= 0.6 ? T.Amber : T.Green;
        }

        void Txt2(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, y, sf);
        }

        // ---- gauges
        int SegCount { get { return Math.Max(3, Math.Min(20, C.Segs)); } }
        float GaugeW()
        {
            switch (gauge)
            {
                case "segments": { int n = SegCount; float sw = S((tight ? 3.5f : 5) * GK), sg = S(1.5f); return n * sw + (n - 1) * sg; }
                case "pills": return S((tight ? 34 : 48) * GK);
                case "dots": return 5 * S(6) + 4 * S(3 * GK);
                case "rings": return S(13);
                case "neon": return S((tight ? 32 : 44) * GK);
                case "ascii": return asciiW;
                case "spark": case "underline": return S((tight ? 30 : 42) * GK);
                case "dial": return S(20);
                case "eq": { float bw = Math.Max(2f, S(3 * GK)); return 6 * bw + 5 * S(1.5f); }
                case "glass": case "spectrum": return S((tight ? 34 : 48) * GK);
                case "lcd": { float sw = Math.Max(2f, S(2.5f * GK)); return 10 * sw + 9 * S(1); }
            }
            return 0;   // none, badge and underline sit on the value itself
        }

        Color FillFor(Row r)
        {
            if (themed && C.ColorMode != "heat") return Theme;
            if (C.ColorMode == "mono") return Val;
            if (C.ColorMode == "heat")
            {
                double u = double.IsNaN(r.Used) ? r.Frac : r.Used;
                return u >= 0.85 ? T.Red : u >= 0.6 ? T.Amber : T.Green;
            }
            return r.Accent == Color.Empty ? Val : r.Accent;
        }

        void DrawGauge(Graphics g, float x, float cy, Row r)
        {
            Color fill = FillFor(r);
            double f = double.IsNaN(r.Frac) ? 0 : Math.Max(0, Math.Min(1, r.Frac));
            switch (gauge)
            {
                case "segments":
                    {
                        int n = SegCount; float sw = S((tight ? 3.5f : 5) * GK), sg = S(1.5f), h = S(9), y = cy - h / 2, rad = S(1.75f);
                        double filled = f * n;
                        for (int i = 0; i < n; i++)
                        {
                            var rc = new RectangleF(x + i * (sw + sg), y, sw, h);
                            Draw.FillRound(g, rc, rad, Track);
                            double part = Math.Max(0, Math.Min(1, filled - i));
                            if (part <= 0) continue;
                            if (part >= 0.999) { Draw.FillRound(g, rc, rad, fill); continue; }
                            var st = g.Save();
                            g.SetClip(new RectangleF(rc.X, rc.Y, Math.Max(S(1.5f), (float)(rc.Width * part)), rc.Height));
                            Draw.FillRound(g, rc, rad, fill);
                            g.Restore(st);
                        }
                        break;
                    }
                case "pills":
                    {
                        float w = GaugeW(), h = S(5);
                        var rc = new RectangleF(x, cy - h / 2, w, h);
                        Draw.FillRound(g, rc, h / 2, Track);
                        if (f > 0) Draw.FillRound(g, new RectangleF(x, rc.Y, Math.Max(h, (float)(w * f)), h), h / 2, fill);
                        break;
                    }
                case "dots":
                    {
                        float d = S(6), gp = S(3 * GK); double filled = f * 5;
                        for (int i = 0; i < 5; i++)
                        {
                            var rc = new RectangleF(x + i * (d + gp), cy - d / 2, d, d);
                            double part = Math.Max(0, Math.Min(1, filled - i));
                            using (var b = new SolidBrush(part >= 0.5 ? fill : part > 0.08 ? T.Alpha(fill, 120) : Track)) g.FillEllipse(b, rc);
                        }
                        break;
                    }
                case "rings":
                    {
                        float d = S(13), th = S(2.4f);
                        var rc = new RectangleF(x + th / 2, cy - d / 2 + th / 2, d - th, d - th);
                        using (var p = new Pen(Track, th)) g.DrawEllipse(p, rc);
                        if (f > 0.005)
                            using (var p = new Pen(fill, th) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawArc(p, rc, -90, (float)(f * 360));
                        break;
                    }
                case "neon":
                    {
                        // a bright core with a soft halo and a hot tip
                        float w = GaugeW(), h = Math.Max(2f, S(3));
                        var rc = new RectangleF(x, cy - h / 2, w, h);
                        Draw.FillRound(g, rc, h / 2, T.Alpha(fill, 45));
                        if (f <= 0) break;
                        var fr = new RectangleF(x, rc.Y, Math.Max(h, (float)(w * f)), h);
                        for (int k = 3; k >= 1; k--)
                        {
                            var gr = RectangleF.Inflate(fr, k * S(1.1f), k * S(1.1f));
                            Draw.FillRound(g, gr, gr.Height / 2, T.Alpha(fill, T.BarDark ? 26 : 18));
                        }
                        Draw.FillRound(g, fr, h / 2, T.BarDark ? T.Mix(fill, Color.White, 0.3) : fill);
                        float tip = S(2.4f);
                        using (var b = new SolidBrush(T.BarDark ? T.Mix(fill, Color.White, 0.75) : fill)) g.FillEllipse(b, fr.Right - tip, cy - tip, tip * 2, tip * 2);
                        break;
                    }
                case "ascii":
                    {
                        // [█████░░░] in the terminal font
                        int n = 8, lit = (int)Math.Round(f * n);
                        string a = new string('█', lit), b = new string('█', n - lit);   // the empty part is the same block, dimmed
                        float th = H(g, fText), ty = cy - th / 2, bx = x;
                        Color br = T.Alpha(fill, 120);
                        Txt2(g, "[", fText, br, bx, ty); bx += M(g, "[", fText);
                        if (lit > 0) { Txt2(g, a, fText, fill, bx, ty); bx += M(g, a, fText); }
                        if (n - lit > 0) { Txt2(g, b, fText, T.Alpha(fill, 42), bx, ty); bx += M(g, b, fText); }
                        Txt2(g, "]", fText, br, bx, ty);
                        break;
                    }
                case "spark":
                    {
                        float w = GaugeW(), sh = Math.Max(S(8), Math.Min(rowH - S(3), S(14)));
                        var rc = new RectangleF(x, cy - sh / 2, w, sh);
                        using (var p = new Pen(Track, 1f)) g.DrawLine(p, rc.X, rc.Bottom, rc.Right, rc.Bottom);
                        if (r.Hist != null && r.Hist.Length >= 2) Draw.Spark(g, rc, r.Hist, r.HistMax, LevelCol(r));
                        else
                        {
                            // no history (AI limits): a thin level line instead
                            float h = Math.Max(2f, S(2.5f));
                            var lr = new RectangleF(x, cy - h / 2, w, h);
                            Draw.FillRound(g, lr, h / 2, Track);
                            if (f > 0) Draw.FillRound(g, new RectangleF(x, lr.Y, Math.Max(h, (float)(w * f)), h), h / 2, fill);
                        }
                        break;
                    }
                case "dial":
                    {
                        float w = S(20), th = Math.Max(1.5f, S(2.2f)), rad = w / 2 - th / 2;
                        float ccx = x + w / 2, ccy = cy + rad * 0.45f;
                        var arc = new RectangleF(ccx - rad, ccy - rad, rad * 2, rad * 2);
                        using (var p = new Pen(Track, th)) g.DrawArc(p, arc, 180, 180);
                        if (f > 0.005)
                            using (var p = new Pen(fill, th) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, arc, 180, (float)(f * 180));
                        double ang = Math.PI * (1 + f);
                        float nl = rad * 0.8f;
                        using (var p = new Pen(Val, Math.Max(1f, S(1.3f))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(p, ccx, ccy, ccx + (float)Math.Cos(ang) * nl, ccy + (float)Math.Sin(ang) * nl);
                        float hub = S(1.8f);
                        using (var b = new SolidBrush(Val)) g.FillEllipse(b, ccx - hub, ccy - hub, hub * 2, hub * 2);
                        break;
                    }
                case "eq":
                    {
                        // six bars of rising height; the higher ones run warmer
                        int n = 6; float bw = Math.Max(2f, S(3 * GK)), gp = S(1.5f), mh = S(12), bottom = cy + mh / 2;
                        double filled = f * n;
                        bool mono = C.ColorMode == "mono";
                        for (int i = 0; i < n; i++)
                        {
                            float bh = mh * (0.35f + 0.65f * i / (n - 1));
                            var rc = new RectangleF(x + i * (bw + gp), bottom - bh, bw, bh);
                            double t = i / (double)(n - 1);
                            Color c = mono ? Val : themed && C.ColorMode != "heat" ? Theme
                                    : t < 0.6 ? T.Mix(fill, T.Amber, t / 0.6) : T.Mix(T.Amber, T.Red, (t - 0.6) / 0.4);
                            double part = filled - i;
                            Draw.FillRound(g, rc, S(1), part >= 0.5 ? c : part > 0.1 ? T.Alpha(c, 130) : Track);
                        }
                        break;
                    }
                case "glass":
                    {
                        float w = GaugeW(), h = S(6);
                        var rc = new RectangleF(x, cy - h / 2, w, h);
                        Draw.FillRound(g, rc, h / 2, Track);
                        if (f <= 0) break;
                        var fr = new RectangleF(x, rc.Y, Math.Max(h, (float)(w * f)), h);
                        using (var b = new LinearGradientBrush(new RectangleF(fr.X, fr.Y - 1, fr.Width, fr.Height + 2), T.Mix(fill, Color.White, 0.5), fill, 90f))
                        using (var p = Draw.Round(fr, h / 2)) g.FillPath(b, p);
                        if (fr.Width > h)
                            using (var p = new Pen(Color.FromArgb(120, 255, 255, 255), 1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawLine(p, fr.X + h / 2, fr.Y + S(1.3f), fr.Right - h / 2, fr.Y + S(1.3f));
                        break;
                    }
                case "spectrum":
                    {
                        // full cool-to-hot scale, dim beyond the level, with a marker at the level
                        float w = GaugeW(), h = Math.Max(3f, S(4));
                        var rc = new RectangleF(x, cy - h / 2, w, h);
                        bool mono = C.ColorMode == "mono";
                        Color[] cols = mono ? new[] { T.Alpha(Val, 70), T.Alpha(Val, 140), T.Alpha(Val, 200), Val }
                                            : new[] { T.C(0x3fa9ff), T.C(0x4fd88a), T.C(0xffc23d), T.C(0xff5252) };
                        float[] pos = { 0f, 0.45f, 0.75f, 1f };
                        if (r.Hist != null)
                        {
                            // a live graph on the same cool-to-hot scale: low stretches blue, peaks run red
                            float sh = Math.Max(S(8), Math.Min(rowH - S(3), S(14)));
                            var sr = new RectangleF(x, cy - sh / 2, w, sh);
                            using (var p = new Pen(Track, 1f)) g.DrawLine(p, sr.X, sr.Bottom, sr.Right, sr.Bottom);
                            Draw.SparkGrad(g, sr, r.Hist, r.HistMax, cols, pos);
                            break;
                        }
                        using (var path = Draw.Round(rc, h / 2))
                        {
                            using (var b = new LinearGradientBrush(new RectangleF(rc.X - 1, rc.Y, rc.Width + 2, rc.Height), Color.Black, Color.White, 0f))
                            {
                                b.InterpolationColors = new ColorBlend { Colors = cols.Select(c => T.Alpha(c, 70)).ToArray(), Positions = pos };
                                g.FillPath(b, path);
                                b.InterpolationColors = new ColorBlend { Colors = cols, Positions = pos };
                                var st = g.Save();
                                g.SetClip(new RectangleF(rc.X, rc.Y - 1, (float)(w * f), rc.Height + 2));
                                g.FillPath(b, path);
                                g.Restore(st);
                            }
                        }
                        float mx = x + (float)(w * f), mw = Math.Max(2f, S(2.5f)), mhh = S(11);
                        var mr = new RectangleF(mx - mw / 2, cy - mhh / 2, mw, mhh);
                        Draw.FillRound(g, RectangleF.Inflate(mr, 1, 1), mw / 2 + 1, T.BarDark ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(120, 255, 255, 255));
                        Draw.FillRound(g, mr, mw / 2, Val);
                        break;
                    }
                case "underline":
                    {
                        // only rows with a history get here: a sparkline next to the big number
                        float w = GaugeW(), sh = Math.Max(S(8), Math.Min(rowH - S(3), S(14)));
                        var sr = new RectangleF(x, cy - sh / 2, w, sh);
                        using (var p = new Pen(Track, 1f)) g.DrawLine(p, sr.X, sr.Bottom, sr.Right, sr.Bottom);
                        if (r.Hist != null) Draw.Spark(g, sr, r.Hist, r.HistMax, LevelCol(r));
                        break;
                    }
                case "lcd":
                    {
                        int n = 10; float sw = Math.Max(2f, S(2.5f * GK)), gp = S(1), h = S(8);
                        int lit = (int)Math.Round(f * n);
                        for (int i = 0; i < n; i++)
                            using (var b = new SolidBrush(i < lit ? fill : T.Alpha(fill, 38)))
                                g.FillRectangle(b, x + i * (sw + gp), cy - h / 2, sw, h);
                        break;
                    }
            }
        }

        // backing behind each group for the card, glass and LCD designs
        void PaintPanel(Graphics gg, RectangleF rc)
        {
            if (deco == "cards")
            {
                float ch = rc.Height * C.CardH / 100f;
                var cr = new RectangleF(rc.X, rc.Y + (rc.Height - ch) / 2f, rc.Width, ch);
                float rad = Math.Min(ch / 2f, S(C.CardRadius));
                int a = (int)Math.Round(C.CardAlpha * 2.55);
                Draw.FillRound(gg, cr, rad, T.BarDark ? Color.FromArgb(a, 255, 255, 255) : Color.FromArgb(Math.Min(255, 60 + a * 3), 255, 255, 255));
                if (C.CardBorder)
                    using (var path = Draw.Round(cr, rad)) using (var pen = new Pen(T.BarDark ? Color.FromArgb(Math.Min(255, 14 + a), 255, 255, 255) : Color.FromArgb(28, 0, 0, 0))) gg.DrawPath(pen, path);
            }
            else if (deco == "glass")
            {
                float ch = rc.Height * 0.74f;
                var cr = new RectangleF(rc.X, rc.Y + (rc.Height - ch) / 2f, rc.Width, ch);
                var gr = new RectangleF(cr.X, cr.Y - 1, cr.Width, cr.Height + 2);
                using (var path = Draw.Round(cr, ch / 2))
                {
                    Color top = T.BarDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(235, 255, 255, 255);
                    Color bot = T.BarDark ? Color.FromArgb(12, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255);
                    using (var b = new LinearGradientBrush(gr, top, bot, 90f)) gg.FillPath(b, path);
                    Color e1 = T.BarDark ? Color.FromArgb(95, 255, 255, 255) : Color.FromArgb(255, 255, 255, 255);
                    Color e2 = T.BarDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
                    using (var b = new LinearGradientBrush(gr, e1, e2, 90f)) using (var pen = new Pen(b, 1f)) gg.DrawPath(pen, path);
                }
            }
            else if (deco == "lcd")
            {
                float ch = rc.Height * 0.72f;
                var cr = new RectangleF(rc.X, rc.Y + (rc.Height - ch) / 2f, rc.Width, ch);
                using (var path = Draw.Round(cr, S(4)))
                {
                    using (var b = new LinearGradientBrush(new RectangleF(cr.X, cr.Y - 1, cr.Width, cr.Height + 2), T.C(0x1f190c), T.C(0x110d05), 90f)) gg.FillPath(b, path);
                    using (var pen = new Pen(T.C(0x4a3a17), 1f)) gg.DrawPath(pen, path);
                }
                using (var pen = new Pen(Color.FromArgb(120, 0, 0, 0), 1f)) gg.DrawLine(pen, cr.X + S(4), cr.Y + 1.5f, cr.Right - S(4), cr.Y + 1.5f);
            }
        }

        float GK { get { return Math.Max(0.4f, C.GaugePct / 100f); } }
        float IconSz { get { return S(14) * (fText == null ? 1f : fText.SizeInPoints / 9f); } }

        // Small vector marks for each AI, drawn so they stay crisp at any size.
        void DrawBrand(Graphics g, string id, RectangleF r, Color col)
        {
            var st = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, z = r.Width;
            bool brand = C.ColorMode != "mono" && !themed;
            if (id == "claude")
            {
                // radiating spark: 12 tapered rays of uneven length
                float[] len = { 0.50f, 0.40f, 0.47f, 0.36f, 0.50f, 0.42f, 0.46f, 0.37f, 0.50f, 0.40f, 0.45f, 0.38f };
                using (var b = new SolidBrush(col))
                    for (int i = 0; i < 12; i++)
                    {
                        double a = (i * 30 + 8) * Math.PI / 180;
                        float L = len[i] * z, w = 0.085f * z;
                        double px = -Math.Sin(a), py = Math.Cos(a);
                        var pts = new[] {
                            new PointF((float)(cx + px * w * 0.25), (float)(cy + py * w * 0.25)),
                            new PointF((float)(cx + Math.Cos(a) * L + px * w * 0.5), (float)(cy + Math.Sin(a) * L + py * w * 0.5)),
                            new PointF((float)(cx + Math.Cos(a) * L - px * w * 0.5), (float)(cy + Math.Sin(a) * L - py * w * 0.5)),
                            new PointF((float)(cx - px * w * 0.25), (float)(cy - py * w * 0.25)) };
                        g.FillPolygon(b, pts);
                        g.FillEllipse(b, (float)(cx + Math.Cos(a) * L) - w / 2, (float)(cy + Math.Sin(a) * L) - w / 2, w, w);
                    }
            }
            else if (id == "codex")
            {
                // six interlocking links around a hexagon, like a knot
                using (var p = new Pen(col, Math.Max(1.2f, 0.09f * z)))
                    for (int i = 0; i < 6; i++)
                    {
                        var t = g.Save();
                        g.TranslateTransform(cx, cy); g.RotateTransform(i * 60);
                        using (var path = Draw.Round(new RectangleF(-0.13f * z, -0.47f * z, 0.26f * z, 0.52f * z), 0.13f * z)) g.DrawPath(p, path);
                        g.Restore(t);
                    }
            }
            else
            {
                // four-point sparkle with concave sides; blue -> violet in brand colours
                float R = 0.5f * z, k = 0.07f * z;
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(cx, cy - R, cx + k, cy - k, cx + k, cy - k, cx + R, cy);
                    path.AddBezier(cx + R, cy, cx + k, cy + k, cx + k, cy + k, cx, cy + R);
                    path.AddBezier(cx, cy + R, cx - k, cy + k, cx - k, cy + k, cx - R, cy);
                    path.AddBezier(cx - R, cy, cx - k, cy - k, cx - k, cy - k, cx, cy - R);
                    path.CloseFigure();
                    if (brand)
                        using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width + 1, r.Height + 1), T.C(0x4f8ff7), T.C(0xa77cf0), 45f)) g.FillPath(b, path);
                    else using (var b = new SolidBrush(col)) g.FillPath(b, path);
                }
            }
            g.Restore(st);
        }

        // ---- one group -> a measured, paintable chip
        Chip Make(Graphics g, Group grp)
        {
            bool panel = deco == "cards" || deco == "glass" || deco == "lcd";
            float pad = deco == "cards" ? S(C.CardPad * (tight ? 0.7f : 1f)) : deco == "glass" ? S(tight ? 8 : 12) : deco == "lcd" ? S(tight ? 6 : 8) : 0;
            float glyphW = grp.Glyph != null ? IconSz + S(6) : 0;
            float labW = grp.Rows.Max(r => r.Label.Length == 0 ? 0 : r.LabelIsGlyph ? IconSz : M(g, r.Label, fLab));
            float labGap = labW > 0 ? S(6) : 0;
            bool gauges = GaugeW() > 0 && grp.Rows.Any(r => r.Gauge);
            float gw = gauges ? GaugeW() + S(6) : 0;
            float bp = gauge == "badge" ? S(6) : 0;   // room inside a badge
            float valW = grp.Rows.Max(r => Math.Max(M(g, r.Value, fVal), r.Tmpl == null ? 0 : M(g, r.Tmpl, fVal)));
            float w = pad * 2 + glyphW + labW + labGap + gw + valW + bp * 2;
            return new Chip
            {
                W = w,
                Paint = (gg, rc) =>
                {
                    if (panel) PaintPanel(gg, rc);
                    float th = H(gg, fVal), lth = H(gg, fLab);
                    float lh = Math.Min((rc.Height - S(4)) / Math.Max(1, grp.Rows.Count), Math.Max(S(13), th * 0.98f) * C.LinePct / 100f);
                    float top = rc.Y + (rc.Height - lh * grp.Rows.Count) / 2f;
                    float x = rc.X + pad;
                    rowH = lh;
                    if (grp.Glyph != null)
                    {
                        DrawBrand(gg, grp.Glyph, new RectangleF(x, rc.Y + (rc.Height - IconSz) / 2f, IconSz, IconSz), themed ? Theme : grp.GlyphColor);
                        x += glyphW;
                    }
                    for (int i = 0; i < grp.Rows.Count; i++)
                    {
                        var r = grp.Rows[i];
                        float cy = top + lh * i + lh / 2f;
                        if (r.LabelIsGlyph) DrawBrand(gg, r.Label, new RectangleF(x, cy - IconSz / 2f, IconSz, IconSz), themed ? Theme : LblFor(r));
                        else if (r.Label.Length > 0) Txt2(gg, r.Label, fLab, LblFor(r), x, cy - lth / 2f);
                        float vx = x + labW + labGap;
                        if (gauges) { if (r.Gauge) DrawGauge(gg, vx, cy, r); vx += gw; }
                        Color vc = ValFor(r);
                        if (gauge == "badge")
                        {
                            // a chip behind the number, stronger as the level rises
                            float bh = Math.Min(th + S(2), lh - S(1.5f));
                            var br = new RectangleF(vx, cy - bh / 2f, valW + bp * 2, bh);
                            Color bc;
                            if (r.ValColor != Color.Empty) bc = T.Alpha(r.ValColor, T.BarDark ? 120 : 95);
                            else if (!double.IsNaN(r.Frac)) bc = T.Alpha(LevelCol(r), (int)(45 + 110 * Clamp01(r.Frac)));
                            else bc = Track;
                            Draw.FillRound(gg, br, S(4), bc);
                            vc = Val; vx += bp;
                        }
                        if (deco == "lcd")
                        {
                            // unlit segments: every digit shows a faint 8 behind it
                            string ghost = new string(r.Value.Select(ch => char.IsDigit(ch) ? '8' : ch).ToArray());
                            Txt2(gg, ghost, fVal, T.Alpha(Theme, 30), vx, cy - th / 2f);
                        }
                        Txt2(gg, r.Value, fVal, vc, vx, cy - th / 2f);
                        if (gauge == "underline" && !double.IsNaN(r.Frac))
                        {
                            float uh = Math.Max(1.5f, S(1.8f)), uy = cy + th * 0.40f;
                            Draw.FillRound(gg, new RectangleF(vx, uy, valW, uh), uh / 2, Track);
                            double ff = Clamp01(r.Frac);
                            if (ff > 0) Draw.FillRound(gg, new RectangleF(vx, uy, Math.Max(uh, (float)(valW * ff)), uh), uh / 2, LevelCol(r));
                        }
                    }
                }
            };
        }

        // ---- data
        Snap Take(bool demo)
        {
            if (demo) return new Snap { CpuTemp = 52, GpuTemp = 41, GpuFan = 30, BoardFan = 45, Cpu = 23, Ram = 61, Gpu = 8, Disk = 3, Down = 1.4e6, Up = 86e3, RateW = -6.2, Level = 72, RemainWh = 48, FullWh = 68, AvgRate = -5.4, MinRate = -9.8, MaxRate = -3.1, AllRate = -5.9, HasBattery = true, ResetAt = DateTime.Now.AddMinutes(-83),
                                        HCpu = Fake(1, 23, 12), HRam = Fake(2, 61, 2), HGpu = Fake(3, 8, 6), HDisk = Fake(4, 3, 3), HDown = Fake(5, 1.4e6, 9e5), HUp = Fake(6, 86e3, 50e3),
                                        HCpuT = Fake(7, 52, 6), HGpuT = Fake(8, 41, 3), HGpuF = Fake(9, 30, 4) };
            var s = Program.Sys;
            const int n = 60;   // about the last minute
            lock (s.Lock) return new Snap { CpuTemp = s.CpuTemp, GpuTemp = s.GpuTemp, GpuFan = s.GpuFan, BoardFan = s.BoardFan, Cpu = s.Cpu, Ram = s.Ram, Gpu = s.Gpu, Disk = s.Disk, Down = s.Down, Up = s.Up, RateW = s.RateW, Level = s.Level, RemainWh = s.RemainWh, FullWh = s.FullWh, AvgRate = s.sRate.Avg, MinRate = s.sRate.Min, MaxRate = s.sRate.Max, AllRate = s.sRate.AllAvg, HasBattery = s.HasBattery, OnAC = s.OnAC, ResetAt = s.ResetAt,
                                            HCpu = Last(s.hCpu, n), HRam = Last(s.hRam, n), HGpu = Last(s.hGpu, n), HDisk = Last(s.hDisk, n), HDown = Last(s.hDown, n), HUp = Last(s.hUp, n),
                                            HCpuT = Last(s.hCpuTemp, n), HGpuT = Last(s.hGpuTemp, n), HGpuF = Last(s.hGpuFan, n) };
        }
        static double[] Last(Ring r, int n) { var v = r.Values(); return v.Length <= n ? v : v.Skip(v.Length - n).ToArray(); }
        // wavy sample history for the previews in Settings
        static double[] Fake(int seed, double mid, double amp)
        {
            var v = new double[60];
            for (int i = 0; i < v.Length; i++) v[i] = Math.Max(0, mid + amp * (0.7 * Math.Sin(i * 0.31 + seed) + 0.4 * Math.Sin(i * 1.13 + seed * 2.1)));
            return v;
        }

        static Limit Lim(string prov, string key, bool demo)
        {
            if (demo)
            {
                double p = key == "five_hour" ? (prov == "claude" ? 42 : prov == "codex" ? 18 : 7) : (prov == "claude" ? 23 : prov == "codex" ? 9 : 31);
                return new Limit { Key = key, Pct = p, Resets = DateTime.Now.AddHours(key == "five_hour" ? 2.4 : 76) };
            }
            var c = Program.Claude;
            return prov == "claude" ? c.Get(key) : prov == "codex" ? c.GetCodex(key) : c.GetGemini(key);
        }

        static string Until(DateTime? t, string fmt)
        {
            if (!t.HasValue || fmt == "off") return "";
            var d = t.Value - DateTime.Now;
            if (fmt == "clock") return d.TotalHours < 24 ? t.Value.ToString("HH:mm") : t.Value.ToString("ddd", CultureInfo.InvariantCulture);
            if (d.TotalMinutes < 1) return "now";
            if (d.TotalHours < 1) return (int)Math.Ceiling(d.TotalMinutes) + "m";
            if (d.TotalHours < 24) return (int)Math.Round(d.TotalHours) + "h";
            return (int)Math.Round(d.TotalDays) + "d";
        }

        Row Usage(string label, bool glyphLabel, Color labelColor, Limit l, Color ac)
        {
            string reset = tight ? "off" : C.ResetFmt;
            var r = new Row { Label = label, LabelIsGlyph = glyphLabel, LabelColor = labelColor, Accent = ac, Gauge = true,
                              Tmpl = "100%" + (reset == "off" ? "" : reset == "clock" ? " · 88:88" : " · 23h") };
            if (l == null) { r.Value = "—"; return r; }
            double used = Math.Max(0, Math.Min(100, l.Pct));
            double shown = C.UsageDir == "left" ? 100 - used : used;
            r.Frac = shown / 100; r.Used = used / 100;
            string u = Until(l.Resets, reset);
            r.Value = F.Pct(shown) + (u.Length > 0 ? " · " + u : "");
            if (used >= 90) r.ValColor = T.Red; else if (used >= 75) r.ValColor = T.Amber;
            return r;
        }

        static readonly Dictionary<string, string> Glyphs = new Dictionary<string, string> { { "claude", "✳" }, { "codex", "⬡" }, { "gemini", "✦" } };

        List<Chip> Build(Graphics g, bool compact, bool demo = false)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            tight = compact;
            string d = C.Design; dz = d;
            switch (d)
            {
                case "minimal": gauge = "none"; deco = "space"; break;
                case "cards": gauge = "pills"; deco = "cards"; break;
                case "segments": case "pills": case "dots": gauge = d; deco = "divider"; break;
                case "terminal": gauge = "ascii"; deco = "divider"; break;
                case "spark": case "eq": case "spectrum": gauge = d; deco = "divider"; break;
                case "glass": gauge = "glass"; deco = "glass"; break;
                case "lcd": gauge = "lcd"; deco = "lcd"; break;
                case "badges": gauge = "badge"; deco = "space"; break;
                default: gauge = d; deco = "space"; break;   // rings, neon, dial, underline
            }
            themed = d == "terminal" || d == "lcd";
            Fonts();
            asciiW = M(g, "[" + new string('█', 8) + "]", fText);
            bool dk = T.BarDark, mono = C.ColorMode == "mono";
            var s = Take(demo);

            var groups = new List<Group>();
            Row pending = null;
            Action<Row> single = r => { if (pending == null) { pending = r; return; } var gr = new Group(); gr.Rows.Add(pending); gr.Rows.Add(r); groups.Add(gr); pending = null; };
            Action<Group> multi = gr => { if (pending != null) { var p = new Group(); p.Rows.Add(pending); groups.Add(p); pending = null; } groups.Add(gr); };

            foreach (var id in C.Enabled())
            {
                switch (id)
                {
                    case "cpu": case "ram": case "gpu": case "disk":
                        {
                            double v = id == "cpu" ? s.Cpu : id == "ram" ? s.Ram : id == "gpu" ? s.Gpu : s.Disk;
                            double hot = id == "ram" ? 92 : 85, warn = id == "ram" ? 80 : 60;
                            single(new Row { Label = id == "ram" ? "RAM" : id == "disk" ? "DSK" : id.ToUpperInvariant(), Value = F.Pct(v), Tmpl = "100%",
                                             Gauge = C.SysGauges, Frac = v / 100, Accent = T.M(id, dk),
                                             ValColor = v >= hot ? T.Red : v >= warn ? T.Amber : Color.Empty,
                                             Hist = id == "cpu" ? s.HCpu : id == "ram" ? s.HRam : id == "gpu" ? s.HGpu : s.HDisk, HistMax = 100 });
                            break;
                        }
                    case "cputemp": case "gputemp":
                        {
                            double v = id == "cputemp" ? s.CpuTemp : s.GpuTemp;
                            single(new Row { Label = id == "cputemp" ? "CPU" : "GPU", Value = double.IsNaN(v) ? "n/a" : F.Num(v, 0) + " °C", Tmpl = "100 °C",
                                             ValColor = v >= 85 ? T.Red : v >= 70 ? T.Amber : Color.Empty,
                                             Frac = v / 100, Hist = double.IsNaN(v) ? null : id == "cputemp" ? s.HCpuT : s.HGpuT, HistMax = 100 });
                            break;
                        }
                    case "gpufan":
                        single(new Row { Label = "GFAN", Value = F.Has(s.GpuFan) ? F.Pct(s.GpuFan) : "n/a", Tmpl = "100%",
                                         Frac = s.GpuFan / 100, Hist = F.Has(s.GpuFan) ? s.HGpuF : null, HistMax = 100 });
                        break;
                    case "boardfan":
                        single(new Row { Label = "FAN", Value = F.Has(s.BoardFan) ? F.Pct(s.BoardFan) : "n/a", Tmpl = "100%", Frac = s.BoardFan / 100 });
                        break;
                    case "net":
                        {
                            var gr = new Group();
                            gr.Rows.Add(new Row { Label = "↓", Value = F.Rate(s.Down), Tmpl = "888 KB/s", LabelColor = mono ? Color.Empty : T.M("down", dk), Accent = T.M("down", dk), Hist = s.HDown });
                            gr.Rows.Add(new Row { Label = "↑", Value = F.Rate(s.Up), Tmpl = "888 KB/s", LabelColor = mono ? Color.Empty : T.M("up", dk), Accent = T.M("up", dk), Hist = s.HUp });
                            multi(gr);
                            break;
                        }
                    case "power": case "pavg": case "pmin": case "pmax": case "pall":
                        {
                            if (!s.HasBattery) break;
                            // shown as draw: positive while on battery, "+" and green while charging.
                            // session min/max are of the draw, so MAX = hungriest moment, MIN = lightest.
                            double rate = id == "power" ? s.RateW : id == "pavg" ? s.AvgRate : id == "pall" ? s.AllRate : id == "pmin" ? s.MaxRate : s.MinRate;
                            string lab = id == "power" ? "PWR" : id == "pavg" ? "AVG" : id == "pall" ? "ALL" : id == "pmin" ? "MIN" : "MAX";
                            string val; Color vc = Color.Empty;
                            if (double.IsNaN(rate)) val = "—";
                            else if (rate > 0.05) { val = "+" + rate.ToString("F1", CultureInfo.InvariantCulture) + " W"; vc = T.Green; }
                            else { val = (-rate).ToString("F1", CultureInfo.InvariantCulture) + " W"; if (-rate >= 18) vc = T.Amber; }
                            single(new Row { Label = lab, Value = val, Tmpl = "88.8 W", ValColor = vc });
                            break;
                        }
                    case "mouse": case "kbd":
                        {
                            var dv = Program.Devices;
                            var row = new Row { Label = id == "mouse" ? "MSE" : "KBD", Value = "—", Tmpl = "100% · ~88h", Gauge = C.SysGauges };
                            int level = demo ? (id == "mouse" ? 84 : 62) : -1;
                            string left = demo ? (id == "mouse" ? "~74h" : "26h") : "";
                            bool charging = false;
                            if (!demo) lock (dv.Lock)
                            {
                                var p = id == "mouse" ? dv.Mouse : dv.Keyboard;
                                if (p.Level >= 0) { level = p.Level; charging = p.Charging; left = p.Left; }
                            }
                            if (level >= 0)
                            {
                                row.Value = F.Pct(level) + " · " + (charging ? "chg" : left);
                                row.Frac = level / 100.0; row.Used = 1 - level / 100.0;
                                row.ValColor = charging ? T.Green : level <= 15 ? T.Red : level <= 30 ? T.Amber : Color.Empty;
                            }
                            single(row);
                            break;
                        }
                    case "session":
                        {
                            var el = DateTime.Now - s.ResetAt;
                            single(new Row { Label = "TIME", Value = F.Clock(el), Tmpl = "88:88:88" });
                            break;
                        }
                    case "battery":
                        {
                            if (!s.HasBattery) break;
                            // projected life from the session average draw (falls back to the current draw early on)
                            double draw = s.AvgRate < -0.05 ? -s.AvgRate : (s.RateW < -0.05 ? -s.RateW : double.NaN);
                            string val;
                            if (s.RateW > 0.05) val = "charging";
                            else if (s.OnAC) val = "on AC";
                            else if (!double.IsNaN(draw) && s.RemainWh > 0) { var t = TimeSpan.FromHours(s.RemainWh / draw); val = string.Format("{0}h {1:D2}m", (int)t.TotalHours, t.Minutes); }
                            else val = "—";
                            single(new Row { Label = "LEFT", Value = val, Tmpl = "88h 88m" });
                            break;
                        }
                    case "claude": case "codex": case "gemini":
                        {
                            bool on = id == "claude" ? C.ClaudePlan : id == "codex" ? C.CodexPlan : C.GeminiPlan;
                            Color ac = T.M(id, dk), gc = mono ? Lbl : ac;
                            string glyph = id;   // drawn as the brand icon
                            if (!on)
                            {
                                if (id != "claude" || !C.ClaudeLocal) break;
                                long tot; var cm = Program.Claude; lock (cm.Lock) tot = cm.TIn + cm.TOut + cm.TCw + cm.TCr;
                                single(new Row { Label = glyph, LabelIsGlyph = true, LabelColor = gc, Value = F.Tok(demo ? 3.4e6 : tot) + " tok", Tmpl = "88.8M tok" });
                                break;
                            }
                            if (C.Windows == "both")
                            {
                                var gr = new Group { Glyph = glyph, GlyphColor = gc };
                                gr.Rows.Add(Usage("5h", false, Color.Empty, Lim(id, "five_hour", demo), ac));
                                gr.Rows.Add(Usage("7d", false, Color.Empty, Lim(id, "seven_day", demo), ac));
                                multi(gr);
                            }
                            else
                                single(Usage(glyph, true, gc, Lim(id, C.Windows == "5h" ? "five_hour" : "seven_day", demo), ac));
                            break;
                        }
                }
            }
            if (pending != null) { var p = new Group(); p.Rows.Add(pending); groups.Add(p); }
            // sparklines are the point of that design, so every row with a history gets one
            // (Spectrum and Underline show them too; Underline's AI rows keep just their line under the number)
            foreach (var gr in groups)
                foreach (var r in gr.Rows)
                {
                    if (gauge == "spark" || gauge == "spectrum") { if (r.Hist != null) r.Gauge = true; }
                    else if (gauge == "underline") r.Gauge = r.Hist != null;
                }
            return groups.Select(gr => Make(g, gr)).ToList();
        }

        float Gap { get { float b = deco == "divider" ? (tight ? 14 : 20) : (deco == "cards" || deco == "glass" || deco == "lcd") ? 5 : (tight ? 12 : 18); return S(b * C.GapPct / 100f); } }
        float Lead { get { return deco == "divider" ? S(12) : S(4); } }
        float Total(List<Chip> chips) { return chips.Count == 0 ? S(70) : Lead + chips.Sum(c => c.W) + Gap * (chips.Count - 1) + S(6); }

        Bitmap RenderBitmap(List<Chip> chips, int w, int h, bool snapshot)
        {
            var bmp = new Bitmap(Math.Max(1, w), h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                if (snapshot) g.Clear(T.BarDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(238, 240, 245));
                if (C.Pill) Draw.FillRound(g, new RectangleF(0, S(4), w - 1, h - S(8)), S(7), T.BarDark ? Color.FromArgb(205, 20, 20, 22) : Color.FromArgb(205, 250, 250, 252));
                else if (!snapshot) g.Clear(Color.FromArgb(1, 0, 0, 0)); // nearly invisible but still clickable
                if (hover && !snapshot) Draw.FillRound(g, new RectangleF(0, S(4), w - 1, h - S(8)), S(7), T.BarDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
                if (chips.Count == 0) { Fonts(); Txt2(g, "Usage Monitor", fText, Lbl, S(10), (h - H(g, fText)) / 2); return bmp; }
                Color div = themed ? T.Alpha(Theme, 80) : T.BarDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(50, 0, 0, 0);
                float x = Lead;
                using (var pen = new Pen(div, Math.Max(1f, S(1.1f))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    if (deco == "divider") g.DrawLine(pen, S(4), h * 0.3f, S(4), h * 0.7f);
                    for (int i = 0; i < chips.Count; i++)
                    {
                        chips[i].Paint(g, new RectangleF(x, 0, chips[i].W, h));
                        x += chips[i].W;
                        if (i < chips.Count - 1)
                        {
                            if (deco == "divider") { float dx = x + Gap / 2; g.DrawLine(pen, dx, h * 0.3f, dx, h * 0.7f); }
                            x += Gap;
                        }
                    }
                }
            }
            return bmp;
        }

        // Settings window: render the strip for any settings, with live or sample data.
        public Bitmap RenderPreview(Settings s, bool demo)
        {
            var old = Program.Cfg; Program.Cfg = s;
            try
            {
                List<Chip> chips;
                using (var mb = new Bitmap(1, 1)) using (var mg = Graphics.FromImage(mb)) chips = Build(mg, false, demo);
                return RenderBitmap(chips, (int)Math.Ceiling(Total(chips)), S(48), true);
            }
            finally { Program.Cfg = old; fText = null; }
        }

        void Render()
        {
            // while dragging, follow the mouse from one screen's taskbar to the other
            Native.RECT tb; IntPtr trayWnd = TaskbarProbe.On(down && moved ? Screen.FromPoint(Cursor.Position).DeviceName : C.ScreenName);
            TaskbarProbe.Watch(trayWnd);
            int h, x, y; List<Chip> chips;
            using (var mb = new Bitmap(1, 1)) using (var mg = Graphics.FromImage(mb))
            {
                chips = Build(mg, false);
                if (trayWnd != IntPtr.Zero && Native.GetWindowRect(trayWnd, out tb) && (tb.Right - tb.Left) > (tb.Bottom - tb.Top))
                {
                    h = tb.Bottom - tb.Top; y = tb.Top;
                    Native.RECT nr; IntPtr notify = Native.FindWindowEx(trayWnd, IntPtr.Zero, "TrayNotifyWnd", null);
                    // other screens have no tray window, only a clock that the probe finds
                    int clock = TaskbarProbe.TrayLeft, mid = tb.Left + (tb.Right - tb.Left) / 2;
                    int trayLeft = notify != IntPtr.Zero && Native.GetWindowRect(notify, out nr) && nr.Left > mid ? nr.Left
                                 : clock > mid && clock < tb.Right ? clock : tb.Right - S(notify != IntPtr.Zero ? 330 : 130);
                    int icons = TaskbarProbe.IconsRight;
                    bool dragging = down && moved;
                    // room available: from the icons (or where you dragged it) up to the tray
                    float avail = float.MaxValue;
                    if (!dragging)
                    {
                        if (C.OffsetX >= 0) avail = trayLeft - (tb.Left + C.OffsetX) - S(4);
                        else if (icons != TaskbarProbe.Unknown && trayLeft > icons) avail = trayLeft - icons - S(8);
                    }
                    if (Total(chips) > avail)
                    {
                        chips = Build(mg, true);
                        while (chips.Count > 1 && Total(chips) > avail) chips.RemoveAt(chips.Count - 1);
                    }
                    int w = (int)Math.Ceiling(Total(chips));
                    if (dragging) x = Left;
                    else if (C.OffsetX >= 0) x = tb.Left + C.OffsetX;
                    else x = trayLeft - w - S(6);
                    // never over the tray and clock, so it can always be grabbed again
                    x = Math.Max(tb.Left, Math.Min(Math.Min(tb.Right, trayLeft - S(4)) - w, x));
                }
                else
                {
                    var wa = Screen.PrimaryScreen.WorkingArea; h = S(48);
                    x = wa.Right - (int)Total(chips) - S(20); y = wa.Bottom - h - S(20);
                }
            }

            bool hide = C.HideFullscreen && ForegroundIsFullscreen(Screen.FromPoint(new Point(x, y + h / 2)).DeviceName);
            if (hide) { if (Visible) Visible = false; return; }
            if (!Visible) Visible = true;

            using (var bmp = RenderBitmap(chips, (int)Math.Ceiling(Total(chips)), h, false)) SetBitmap(bmp, x, y);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // only a full-screen app on the strip's own screen counts
        static bool ForegroundIsFullscreen(string stripScreen)
        {
            IntPtr fg = Native.GetForegroundWindow(); if (fg == IntPtr.Zero) return false;
            var sb = new StringBuilder(64); Native.GetClassName(fg, sb, 64);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            Native.RECT r; if (!Native.GetWindowRect(fg, out r)) return false;
            var on = Screen.FromHandle(fg); if (on.DeviceName != stripScreen) return false;
            var scr = on.Bounds;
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
                    Native.RECT tb; IntPtr t = TaskbarProbe.On(Screen.FromPoint(Cursor.Position).DeviceName);
                    if (t != IntPtr.Zero && Native.GetWindowRect(t, out tb)) SetScreen(Screen.FromHandle(t).DeviceName, Math.Max(0, Left - tb.Left));
                }
                else ToggleDetail(null);
            }
            else if (e.Button == MouseButtons.Right) { Native.SetForegroundWindow(Handle); menu.Show(Cursor.Position); }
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
            using (var f = new SettingsForm(this))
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
        public Color Back = Color.Empty, SelBack = Color.Empty, SelFore = Color.Empty;
        bool hov;
        public HdrButton(string text) { Text = text; Cursor = Cursors.Hand; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
        protected override void OnMouseEnter(EventArgs e) { hov = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hov = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Back == Color.Empty ? T.Bg : Back); g.SmoothingMode = SmoothingMode.AntiAlias;
            Color sb = SelBack == Color.Empty ? T.Card : SelBack;
            if (Selected || hov) Draw.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Program.S(5), Selected ? sb : T.Hover);
            if (Selected && !Toggle) using (var b = new SolidBrush(T.Accent)) g.FillRectangle(b, Width / 2 - Program.S(8), Height - Program.S(3), Program.S(16), Program.S(2));
            Color fc = Selected ? (SelFore == Color.Empty ? T.Text : SelFore) : (hov ? T.Text : T.Dim);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            base.OnPaint(e);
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
            header.Paint += (s, e) => { Draw.Text(e.Graphics, "Usage Monitor", new Font("Segoe UI Semibold", 10.5f), T.Text, Program.S(14), Program.S(13)); };
            header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { Native.ReleaseCapture(); Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
            tabOverview = new HdrButton("Overview") { Selected = true };
            tabProcs = new HdrButton("Processes");
            var btnReset = new HdrButton("Reset");
            var btnSet = new HdrButton("⚙");
            btnPin = new HdrButton("📌") { Toggle = true };
            var btnClose = new HdrButton("✕");
            int bx = Program.S(132), by = Program.S(9), bh = Program.S(28);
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
            if (MessageBox.Show(this, msg + "\nUnsaved work in it will be lost.", Program.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            {
                int fail = 0;
                foreach (var pid in p.Pids) { try { using (var pr = Process.GetProcessById(pid)) pr.Kill(); } catch { fail++; } }
                if (fail > 0) MessageBox.Show(this, fail + " process(es) couldn't be ended (they may need admin rights).", Program.AppName);
            }
            pinned = btnPin.Selected;
        }

        void OpenLocation()
        {
            var p = Sel(); if (p == null) return;
            try { using (var pr = Process.GetProcessById(p.Pids[0])) Process.Start("explorer.exe", "/select,\"" + pr.MainModule.FileName + "\""); }
            catch { MessageBox.Show(this, "Windows won't reveal that process's file (it's protected or needs admin).", Program.AppName); }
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
                y += th + gap;
                const string na = "Not available";
                bool hasTemp = !double.IsNaN(s.GpuTemp), hasFan = !double.IsNaN(s.GpuFan);
                bool hasCpuTemp = !double.IsNaN(s.CpuTemp);
                Tile(new Rectangle(p, y, tw, th), "CPU temp", hasCpuTemp ? F.Num(s.CpuTemp, 0) + " °C" : na, "", hasCpuTemp ? s.hCpuTemp.Values() : new double[0], 100, T.M("cpu", T.Dark));
                Tile(new Rectangle(p + tw + gap, y, tw, th), "GPU temp", hasTemp ? F.Num(s.GpuTemp, 0) + " °C" : na, "", hasTemp ? s.hGpuTemp.Values() : new double[0], 100, T.M("gpu", T.Dark));
                Tile(new Rectangle(p + 2 * (tw + gap), y, tw, th), "GPU fan", hasFan ? F.Pct(s.GpuFan) : na, hasFan && s.GpuFan == 0 ? "stopped" : "", hasFan ? s.hGpuFan.Values() : new double[0], 100, T.M("gpu", T.Dark));
                y += th + gap;
                Draw.Text(g, "CPU / case fans", fLbl, T.Dim, p + S(2), y);
                Draw.TextR(g, F.Has(s.BoardFan) ? F.Pct(s.BoardFan) : na, fVal, T.Text, W - p - S(2), y);
                y += S(17);

                // ---- battery + stats table
                var since = DateTime.Now - s.ResetAt;
                Sec("Power & stats", "session " + F.Clock(since) + "  ·  open " + F.Clock(DateTime.Now - s.StartAt));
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
                if (hasCpuTemp) rows.Add(Tuple.Create("CPU temp", s.sCpuTemp, (Func<double, string>)(v => F.Num(v, 0) + " °C")));
                if (hasTemp)
                {
                    rows.Add(Tuple.Create("GPU temp", s.sGpuTemp, (Func<double, string>)(v => F.Num(v, 0) + " °C")));
                    rows.Add(Tuple.Create("GPU fan", s.sGpuFan, (Func<double, string>)(v => F.Pct(v))));
                }
                rows.Add(Tuple.Create("Memory", s.sRam,(Func<double, string>)(v => F.Num(v, 1) + " %")));
                rows.Add(Tuple.Create("Download", s.sDown, (Func<double, string>)(v => F.Rate(v))));
                rows.Add(Tuple.Create("Upload", s.sUp, (Func<double, string>)(v => F.Rate(v))));

                int cardH = rowH * (rows.Count + 1) + S(12);
                Draw.FillRound(g, new Rectangle(p, y, W - 2 * p, cardH), S(8), T.Card);
                int lx = p + S(10), colW = (W - 2 * p - S(20) - S(84)) / 5, cx0 = lx + S(84);
                string[] heads = { "Current", "Min", "Max", "Session avg", "Since open" };
                y += S(6);
                for (int i = 0; i < 5; i++) Draw.TextR(g, heads[i], fSmall, T.Dim, cx0 + colW * (i + 1), y + S(3));
                y += rowH;
                foreach (var r in rows)
                {
                    using (var pen = new Pen(T.Line)) g.DrawLine(pen, lx, y, W - p - S(10), y);
                    Draw.Text(g, r.Item1, fLbl, T.Dim, lx, y + S(3));
                    var st = r.Item2;
                    double[] vals = { st.Cur, st.Min, st.Max, st.Avg, st.AllAvg };
                    for (int i = 0; i < 5; i++) Draw.TextR(g, r.Item3(vals[i]), i == 0 ? fVal : fLbl, i == 0 ? T.Text : T.Dim, cx0 + colW * (i + 1), y + S(3));
                    y += rowH;
                }
                y = top + cardH + S(8);

                // ---- battery facts
                if (s.HasBattery)
                {
                    var facts = new List<KeyValuePair<string, string>>();
                    string src = s.OnAC ? (s.Charging ? "Plugged in · charging" : "Plugged in") : "On battery";
                    facts.Add(new KeyValuePair<string, string>("Power source", src));
                    facts.Add(new KeyValuePair<string, string>("Energy used this session", F.Num(s.DrawnWh, 3) + " Wh" + (s.ChargedWh > 0.0005 ? "  ·  charged " + F.Num(s.ChargedWh, 3) + " Wh" : "")));
                    facts.Add(new KeyValuePair<string, string>("Energy used since open", F.Num(s.DrawnAll, 3) + " Wh" + (s.ChargedAll > 0.0005 ? "  ·  charged " + F.Num(s.ChargedAll, 3) + " Wh" : "")));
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

            // ---- mouse and keyboard
            var dev = Program.Devices;
            lock (dev.Lock)
            {
                Sec("Mouse & keyboard", "");
                foreach (var d in new[] { dev.Mouse, dev.Keyboard })
                {
                    Draw.Text(g, d.Name, fLbl, T.Text, p, y);
                    if (d.Level < 0) { Draw.TextR(g, "Not found", fLbl, T.Dim, W - p, y); y += S(22); continue; }
                    Draw.TextR(g, d.Level + "%" + (d.Charging ? " · charging" : " · " + d.Left + " of use left"), fVal, T.Text, W - p, y);
                    y += S(20);
                    var meter = new RectangleF(p, y, W - 2 * p, S(6));
                    Draw.FillRound(g, meter, S(3), T.Card);
                    Draw.FillRound(g, new RectangleF(meter.X, meter.Y, Math.Max(S(6), meter.Width * d.Level / 100f), meter.Height), S(3), d.Level <= 15 ? T.Red : d.Level <= 30 ? T.Amber : T.Green);
                    y += S(9);
                    string note = d.Measured ? "from your measured drain, " + F.Num(d.Drop / d.Hours, 1) + "% per hour" : "~ estimate from the rated " + d.RatedHours + " h until your drain is measured";
                    if (!d.Fresh) note = "asleep or off · last read " + d.Seen.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
                    Draw.Text(g, note, fSmall, T.Dim, p, y); y += S(22);
                }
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

    // ------------------------------------------------------------------ settings window
    class DesignTile : Control
    {
        public string Id, Title, Desc;
        public Bitmap Img;
        public bool Selected;
        bool hov;
        static readonly Font fTitle = new Font("Segoe UI Semibold", 9.5f), fDesc = new Font("Segoe UI", 8.25f), fTick = new Font("Segoe UI Symbol", 8f);
        public DesignTile() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; }
        protected override void OnMouseEnter(EventArgs e) { hov = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hov = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(T.Bg); g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            Func<float, int> S = Program.S;
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            Draw.FillRound(g, r, S(8), hov && !Selected ? T.Hover : T.Card);
            using (var path = Draw.Round(r, S(8))) using (var pen = new Pen(Selected ? T.Accent : T.Line, Selected ? S(2) : 1)) g.DrawPath(pen, path);
            var pr = new RectangleF(S(10), S(10), Width - S(21), S(46));
            Draw.FillRound(g, pr, S(5), T.BarDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(238, 240, 245));
            if (Img != null)
            {
                float sc = Math.Min(1f, Math.Min((pr.Width - S(10)) / Img.Width, pr.Height / (float)Img.Height));
                float iw = Img.Width * sc, ih = Img.Height * sc;
                g.DrawImage(Img, pr.X + (pr.Width - iw) / 2, pr.Y + (pr.Height - ih) / 2, iw, ih);
            }
            TextRenderer.DrawText(g, Title, fTitle, new Point(S(12), S(63)), T.Text, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Desc, fDesc, new Point(S(12), S(83)), T.Dim, TextFormatFlags.NoPadding);
            if (Selected)
            {
                var c = new RectangleF(Width - S(30), S(64), S(17), S(17));
                using (var b = new SolidBrush(T.Accent)) g.FillEllipse(b, c);
                TextRenderer.DrawText(g, "✓", fTick, Rectangle.Round(c), T.Dark ? Color.FromArgb(12, 12, 14) : Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    // Same operations as RAMMap's "Empty Working Sets", "Empty Modified Page List" and "Empty Standby List".
    static class MemoryTool
    {
        [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int infoClass, ref int info, int length);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPriv state, int len, IntPtr prev, IntPtr retLen);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TokenPriv { public int Count; public long Luid; public int Attr; }
        const int SystemMemoryListInformation = 80;
        const int EmptyWorkingSets = 2, FlushModifiedList = 3, PurgeStandbyList = 4;

        static void Enable(string name)
        {
            IntPtr tok;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x20 | 0x8, out tok)) return;
            try
            {
                long luid; if (!LookupPrivilegeValue(null, name, out luid)) return;
                var tp = new TokenPriv { Count = 1, Luid = luid, Attr = 2 /* enabled */ };
                AdjustTokenPrivileges(tok, false, ref tp, Marshal.SizeOf(typeof(TokenPriv)), IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(tok); }
        }

        // runs in the elevated copy; exit code has a bit set for each step Windows refused
        public static int Purge()
        {
            Enable("SeProfileSingleProcessPrivilege"); Enable("SeIncreaseQuotaPrivilege");
            int fails = 0;
            foreach (var step in new[] { EmptyWorkingSets, FlushModifiedList, PurgeStandbyList })
            {
                int cmd = step;
                if (NtSetSystemInformation(SystemMemoryListInformation, ref cmd, 4) != 0) fails |= 1 << step;
            }
            return fails;
        }

        static double FreeBytes()
        {
            try { using (var pc = new PerformanceCounter("Memory", "Free & Zero Page List Bytes")) return pc.NextValue(); } catch { return double.NaN; }
        }
        static int InUse() { var m = new Native.MEMORYSTATUSEX(); Native.GlobalMemoryStatusEx(m); return (int)m.dwMemoryLoad; }

        public static void Run(Control ui, Action<string, bool> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string msg; bool ok = false;
                double f0 = FreeBytes(); int u0 = InUse();
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, "--purge-memory") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                    using (var p = Process.Start(psi))
                    {
                        if (!p.WaitForExit(60000)) { msg = "Windows is taking a long time; try again in a moment."; }
                        else
                        {
                            int code = p.ExitCode;
                            Thread.Sleep(700);
                            double f1 = FreeBytes(); int u1 = InUse();
                            if (code == ((1 << EmptyWorkingSets) | (1 << FlushModifiedList) | (1 << PurgeStandbyList)))
                                msg = "Windows refused the request (it needs admin rights).";
                            else
                            {
                                ok = true;
                                msg = "Free memory " + F.Bytes(f0) + " → " + F.Bytes(f1) + "  ·  RAM in use " + u0 + "% → " + u1 + "%";
                                if (code != 0) msg += "  (one step was skipped)";
                            }
                        }
                    }
                }
                catch (System.ComponentModel.Win32Exception ex) { msg = ex.NativeErrorCode == 1223 ? "Cancelled. Windows needs your OK (admin) to clear memory." : "Couldn't run: " + ex.Message; }
                catch (Exception ex) { msg = "Couldn't run: " + ex.Message; }
                try { ui.BeginInvoke((Action)(() => done(msg, ok))); } catch { }
            });
        }
    }

    // ------------------------------------------------------------------ tweak profiles
    // A profile is a JSON file in %APPDATA%\UsageMonitor\profiles: registry values, service start
    // types, a power plan and memory compression. Switching runs an elevated copy of the app
    // (--apply-profile), which first saves the current value of everything it will change into
    // profiles\backups, so every switch can be undone.
    class ProfItem
    {
        public string Label, Hive, Key, Name, Kind;   // Kind: dword, qword, string, expand, delete
        public object Value;
        public bool IsService;
        public string Id { get { return (Hive + "\\" + Key + "\\" + Name).ToLowerInvariant(); } }
        public ProfItem Copy() { return (ProfItem)MemberwiseClone(); }
    }

    class TweakProfile
    {
        public string Name = "", Description = "", FilePath;
        public List<ProfItem> Items = new List<ProfItem>();
        public string PowerPlan;            // GUID, null = leave alone
        public bool? MemoryCompression;     // null = leave alone
    }

    static class Profiles
    {
        public static string Dir { get { return Path.Combine(Settings.Dir, "profiles"); } }
        public static string BackupDir { get { return Path.Combine(Dir, "backups"); } }
        static readonly string[] StartNames = { "boot", "system", "auto", "manual", "disabled" };
        const string SvcRoot = @"SYSTEM\CurrentControlSet\Services\";

        // ---- files
        public static List<TweakProfile> LoadAll()
        {
            var list = new List<TweakProfile>();
            try
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (var f in Directory.GetFiles(Dir, "*.json"))
                    try { list.Add(Load(f)); } catch (Exception ex) { Sampler.Log("profile " + f + ": " + ex.Message); }
            }
            catch { }
            list.Sort((a, b) => a.Name == "Stock" ? -1 : b.Name == "Stock" ? 1 : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static string NewestBackup()
        {
            try { return Directory.GetFiles(BackupDir, "*.json").OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault(); } catch { return null; }
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null; }

        public static TweakProfile Load(string file)
        {
            var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file));
            var p = new TweakProfile { FilePath = file, Name = Str(d, "name") ?? Path.GetFileNameWithoutExtension(file), Description = Str(d, "description") ?? "" };
            object o;
            if (d.TryGetValue("registry", out o) && o is object[])
                foreach (Dictionary<string, object> r in (object[])o)
                {
                    string full = Str(r, "key") ?? ""; int cut = full.IndexOf('\\');
                    var it = new ProfItem { Label = Str(r, "label"), Hive = cut < 0 ? full : full.Substring(0, cut), Key = cut < 0 ? "" : full.Substring(cut + 1), Name = Str(r, "name") ?? "" };
                    object del;
                    if (r.TryGetValue("delete", out del) && del is bool && (bool)del) it.Kind = "delete";
                    else { it.Kind = (Str(r, "type") ?? "string").ToLowerInvariant(); r.TryGetValue("value", out it.Value); }
                    if (it.Label == null) it.Label = it.Name;
                    p.Items.Add(it);
                }
            if (d.TryGetValue("services", out o) && o is Dictionary<string, object>)
                foreach (var kv in (Dictionary<string, object>)o)
                {
                    int start = Array.IndexOf(StartNames, Convert.ToString(kv.Value).ToLowerInvariant());
                    if (start < 0) throw new Exception("service " + kv.Key + ": use auto, manual or disabled");
                    p.Items.Add(new ProfItem { Label = "Service " + kv.Key, Hive = "HKLM", Key = SvcRoot + kv.Key, Name = "Start", Kind = "dword", Value = start, IsService = true });
                }
            p.PowerPlan = Str(d, "powerPlan");
            if (d.TryGetValue("memoryCompression", out o) && o is bool) p.MemoryCompression = (bool)o;
            return p;
        }

        static string J(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s ?? "")
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            return b.Append('"').ToString();
        }

        public static void Save(TweakProfile p, string file)
        {
            var b = new StringBuilder();
            b.Append("{\n  \"name\": ").Append(J(p.Name)).Append(",\n  \"description\": ").Append(J(p.Description)).Append(",\n  \"registry\": [\n");
            var reg = p.Items.Where(i => !i.IsService).ToList();
            for (int i = 0; i < reg.Count; i++)
            {
                var it = reg[i];
                b.Append("    { \"label\": ").Append(J(it.Label)).Append(", \"key\": ").Append(J(it.Hive + "\\" + it.Key)).Append(", \"name\": ").Append(J(it.Name)).Append(", ");
                if (it.Kind == "delete") b.Append("\"delete\": true }");
                else if (it.Kind == "dword" || it.Kind == "qword") b.Append("\"type\": ").Append(J(it.Kind)).Append(", \"value\": ").Append(Convert.ToInt64(it.Value).ToString(CultureInfo.InvariantCulture)).Append(" }");
                else b.Append("\"type\": ").Append(J(it.Kind)).Append(", \"value\": ").Append(J(Convert.ToString(it.Value))).Append(" }");
                b.Append(i < reg.Count - 1 ? ",\n" : "\n");
            }
            b.Append("  ]");
            var svc = p.Items.Where(i => i.IsService).ToList();
            if (svc.Count > 0)
            {
                b.Append(",\n  \"services\": {\n");
                for (int i = 0; i < svc.Count; i++)
                {
                    long v = svc[i].Kind == "delete" ? 3 : Convert.ToInt64(svc[i].Value);
                    b.Append("    ").Append(J(svc[i].Key.Substring(SvcRoot.Length))).Append(": ").Append(J(v >= 0 && v < StartNames.Length ? StartNames[v] : "manual"));
                    b.Append(i < svc.Count - 1 ? ",\n" : "\n");
                }
                b.Append("  }");
            }
            if (p.PowerPlan != null) b.Append(",\n  \"powerPlan\": ").Append(J(p.PowerPlan));
            if (p.MemoryCompression.HasValue) b.Append(",\n  \"memoryCompression\": ").Append(p.MemoryCompression.Value ? "true" : "false");
            b.Append("\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, b.ToString(), new UTF8Encoding(false));
        }

        // ---- reading and writing the system
        static RegistryKey Base(string hive)
        {
            RegistryHive h;
            switch (hive.ToUpperInvariant())
            {
                case "HKLM": case "HKEY_LOCAL_MACHINE": h = RegistryHive.LocalMachine; break;
                case "HKCU": case "HKEY_CURRENT_USER": h = RegistryHive.CurrentUser; break;
                case "HKU": case "HKEY_USERS": h = RegistryHive.Users; break;
                default: throw new Exception("unknown registry hive " + hive);
            }
            return RegistryKey.OpenBaseKey(h, RegistryView.Registry64);
        }

        // the item as it is on this PC right now (Kind "delete" when the value isn't there)
        public static ProfItem Current(ProfItem want)
        {
            var now = want.Copy(); now.Kind = "delete"; now.Value = null;
            try
            {
                using (var b = Base(want.Hive)) using (var k = b.OpenSubKey(want.Key))
                {
                    object v = k == null ? null : k.GetValue(want.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (v == null) return now;
                    switch (k.GetValueKind(want.Name))
                    {
                        case RegistryValueKind.DWord: now.Kind = "dword"; now.Value = (long)(uint)(int)v; break;
                        case RegistryValueKind.QWord: now.Kind = "qword"; now.Value = (long)v; break;
                        case RegistryValueKind.ExpandString: now.Kind = "expand"; now.Value = v; break;
                        case RegistryValueKind.String: now.Kind = "string"; now.Value = v; break;
                        default: now.Kind = "other"; now.Value = v; break;
                    }
                }
            }
            catch { now.Kind = "unreadable"; }
            return now;
        }

        public static bool Same(ProfItem want, ProfItem now)
        {
            if (want.Kind == "delete" || now.Kind == "delete") return want.Kind == now.Kind;
            if (want.Kind == "dword" || want.Kind == "qword")
                try { return (now.Kind == "dword" || now.Kind == "qword") && Convert.ToInt64(want.Value) == Convert.ToInt64(now.Value); } catch { return false; }
            return (now.Kind == "string" || now.Kind == "expand") && string.Equals(Convert.ToString(want.Value), Convert.ToString(now.Value), StringComparison.Ordinal);
        }

        public static string Show(ProfItem it)
        {
            if (it.Kind == "delete") return "not set";
            if (it.Kind == "unreadable") return "?";
            if (it.IsService) { long v = Convert.ToInt64(it.Value); return v >= 0 && v < StartNames.Length ? StartNames[v] : v.ToString(); }
            return Convert.ToString(it.Value, CultureInfo.InvariantCulture);
        }

        static void Write(ProfItem it)
        {
            using (var b = Base(it.Hive))
            {
                if (it.Kind == "delete")
                {
                    using (var k = b.OpenSubKey(it.Key, true)) if (k != null) k.DeleteValue(it.Name, false);
                    return;
                }
                using (var k = b.CreateSubKey(it.Key))
                {
                    if (k == null) throw new Exception("can't open " + it.Key);
                    switch (it.Kind)
                    {
                        case "dword": k.SetValue(it.Name, unchecked((int)(uint)Convert.ToInt64(it.Value)), RegistryValueKind.DWord); break;
                        case "qword": k.SetValue(it.Name, Convert.ToInt64(it.Value), RegistryValueKind.QWord); break;
                        case "expand": k.SetValue(it.Name, Convert.ToString(it.Value), RegistryValueKind.ExpandString); break;
                        case "string": k.SetValue(it.Name, Convert.ToString(it.Value), RegistryValueKind.String); break;
                        default: throw new Exception("unknown type " + it.Kind);
                    }
                }
            }
        }

        static string Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                if (p.ExitCode != 0) throw new Exception(o.Trim());
                return o;
            }
        }

        public static string ActivePlan()
        {
            try
            {
                var m = System.Text.RegularExpressions.Regex.Match(Run("powercfg.exe", "/getactivescheme"), @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                return m.Success ? m.Value.ToLowerInvariant() : null;
            }
            catch { return null; }
        }

        // the Memory Compression process only exists while compression is on; no admin needed to see it
        public static bool MemoryCompressionOn() { return Process.GetProcessesByName("Memory Compression").Length > 0; }

        // what would change; also used for the tick in the menu
        public class Diff { public string Label, Now, Want; public bool Restart; }
        public static List<Diff> Differences(TweakProfile p)
        {
            var list = new List<Diff>();
            foreach (var it in p.Items)
            {
                var now = Current(it);
                if (!Same(it, now)) list.Add(new Diff { Label = it.Label, Now = Show(now), Want = Show(it), Restart = it.IsService });
            }
            if (p.PowerPlan != null && !string.Equals(p.PowerPlan, ActivePlan(), StringComparison.OrdinalIgnoreCase))
                list.Add(new Diff { Label = "Power plan", Now = "other", Want = p.PowerPlan });
            if (p.MemoryCompression.HasValue && p.MemoryCompression.Value != MemoryCompressionOn())
                list.Add(new Diff { Label = "Memory compression", Now = MemoryCompressionOn() ? "on" : "off", Want = p.MemoryCompression.Value ? "on" : "off", Restart = true });
            return list;
        }

        // current values of everything the given profiles touch, as a new profile
        public static TweakProfile Capture(string name, string description, IEnumerable<TweakProfile> from)
        {
            var cap = new TweakProfile { Name = name, Description = description };
            var seen = new HashSet<string>();
            bool plan = false, mc = false;
            foreach (var p in from)
            {
                foreach (var it in p.Items) if (seen.Add(it.Id)) { var now = Current(it); if (now.Kind == "other" || now.Kind == "unreadable") continue; cap.Items.Add(now); }
                plan |= p.PowerPlan != null; mc |= p.MemoryCompression.HasValue;
            }
            if (plan) cap.PowerPlan = ActivePlan();
            if (mc) cap.MemoryCompression = MemoryCompressionOn();
            return cap;
        }

        // ---- runs in the elevated copy (--apply-profile <file> <result file>)
        public static int ApplyElevated(string file, string resultFile)
        {
            var log = new StringBuilder(); int fails = 0;
            try
            {
                var p = Load(file);
                // back up what's there now, so this switch can be undone
                var backup = Capture("Before " + p.Name + " (" + DateTime.Now.ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + ")", "Saved automatically before switching to " + p.Name + ".", new[] { p });
                string bfile = Path.Combine(Path.GetDirectoryName(file), "backups", DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture) + " before " + Safe(p.Name) + ".json");
                Save(backup, bfile);
                int changed = 0; bool restart = false;
                foreach (var it in p.Items)
                {
                    if (Same(it, Current(it))) continue;
                    try { Write(it); changed++; restart |= it.IsService; }
                    catch (Exception ex) { fails++; log.AppendLine("Couldn't set " + it.Label + ": " + ex.Message); }
                }
                if (p.PowerPlan != null && !string.Equals(p.PowerPlan, ActivePlan(), StringComparison.OrdinalIgnoreCase))
                    try { Run("powercfg.exe", "/setactive " + p.PowerPlan); changed++; }
                    catch (Exception ex) { fails++; log.AppendLine("Couldn't switch power plan (" + p.PowerPlan + "): " + ex.Message); }
                if (p.MemoryCompression.HasValue && p.MemoryCompression.Value != MemoryCompressionOn())
                    try { Run("powershell.exe", "-NoProfile -NonInteractive -Command \"" + (p.MemoryCompression.Value ? "Enable" : "Disable") + "-MMAgent -MemoryCompression\""); changed++; restart = true; }
                    catch (Exception ex) { fails++; log.AppendLine("Couldn't change memory compression: " + ex.Message); }
                log.Insert(0, "changed=" + changed + "\nrestart=" + (restart ? 1 : 0) + "\n");
            }
            catch (Exception ex) { fails++; log.AppendLine(ex.Message); }
            try { File.WriteAllText(resultFile, log.ToString()); } catch { }
            return fails;
        }

        public static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-'); return s; }

        // starts the elevated copy and reports back on the UI thread
        public static void Apply(Control ui, TweakProfile p, Action<string, bool> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string msg; bool ok = false;
                string result = Path.GetTempFileName();
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, "--apply-profile \"" + p.FilePath + "\" \"" + result + "\"") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                    using (var proc = Process.Start(psi))
                    {
                        if (!proc.WaitForExit(120000)) msg = "Windows is taking a long time; check again in a moment.";
                        else
                        {
                            var lines = File.Exists(result) ? File.ReadAllLines(result) : new string[0];
                            string changed = lines.Where(l => l.StartsWith("changed=")).Select(l => l.Substring(8)).FirstOrDefault() ?? "0";
                            bool restart = lines.Contains("restart=1");
                            var errors = lines.Where(l => !l.StartsWith("changed=") && !l.StartsWith("restart=") && l.Trim().Length > 0).ToList();
                            ok = proc.ExitCode == 0;
                            msg = (ok ? "Switched to " : "Partly switched to ") + p.Name + ": " + changed + (changed == "1" ? " setting" : " settings") + " changed.";
                            if (restart) msg += " Restart for service and memory changes to take effect.";
                            if (errors.Count > 0) msg += "\n" + string.Join("\n", errors.Take(3));
                        }
                    }
                }
                catch (System.ComponentModel.Win32Exception ex) { msg = ex.NativeErrorCode == 1223 ? "Cancelled. Switching profiles needs your OK (admin)." : "Couldn't switch: " + ex.Message; }
                catch (Exception ex) { msg = "Couldn't switch: " + ex.Message; }
                try { File.Delete(result); } catch { }
                try { ui.BeginInvoke((Action)(() => done(msg, ok))); } catch { }
            });
        }

        // --check-profiles <out file>: plain-text report of every profile against this PC (no admin, changes nothing)
        public static int Check(string outFile)
        {
            var b = new StringBuilder();
            foreach (var p in LoadAll())
            {
                var d = Differences(p);
                b.AppendLine(p.Name + ": " + (d.Count == 0 ? "matches this PC" : d.Count + " differences"));
                foreach (var x in d) b.AppendLine("  " + x.Label + ": " + x.Now + " -> " + x.Want);
            }
            File.WriteAllText(outFile, b.ToString());
            return 0;
        }
    }

    // ------------------------------------------------------------------ GPU overclock profiles (AMD)
    // JSON files in profiles\gpu, applied through AMD's ADLX library (amdadlx64.dll, installed with the
    // Radeon driver) - the same settings Adrenalin's Performance > Tuning page changes.
    class GpuProfile
    {
        public string Name = "", Description = "", FilePath;
        public bool Factory;
        public int? ClockOffset, VoltageOffset, VramMax, PowerLimit, MemTiming;   // MemTiming: 0 default, 1 fast
        public List<int[]> Fan;   // [temperature C, speed %]
    }

    class GpuState
    {
        public bool AtFactory;
        public int ClockOffset, VoltageOffset, VramMax, PowerLimit, MemTiming;
        public List<int[]> Fan = new List<int[]>();
        public string Gpu = "";
        public override string ToString()
        {
            return Gpu + ": " + (AtFactory ? "factory settings" : "clock " + (ClockOffset >= 0 ? "+" : "") + ClockOffset + " MHz, " + VoltageOffset + " mV, VRAM " + VramMax + " MHz" + (MemTiming == 1 ? " fast timing" : "") + ", power " + (PowerLimit >= 0 ? "+" : "") + PowerLimit + "%")
                + "; fan " + string.Join(" ", Fan.Select(f => f[0] + "C:" + f[1] + "%"));
        }
    }

    sealed class Adlx : IDisposable
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string n);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
        [StructLayout(LayoutKind.Sequential)] struct Range { public int Min, Max, Step; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int QueryFullVersion(out ulong v);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn(ulong v, out IntPtr sys);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int TermFn();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PtrOut(IntPtr s, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int IntOut(IntPtr s, out int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int IntIn(IntPtr s, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ByteOut(IntPtr s, out byte v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QI(IntPtr s, [MarshalAs(UnmanagedType.LPWStr)] string iid, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GpuByteOut(IntPtr s, IntPtr gpu, out byte v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GpuPtrOut(IntPtr s, IntPtr gpu, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GpuIn(IntPtr s, IntPtr gpu);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AtOut(IntPtr s, uint i, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint UintRet(IntPtr s);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int LongRet(IntPtr s);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ListErrOut(IntPtr s, IntPtr list, out int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ListIn(IntPtr s, IntPtr list);

        static T V<T>(IntPtr obj, int i) where T : class
        {
            IntPtr vt = Marshal.ReadIntPtr(obj);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, i * IntPtr.Size), typeof(T));
        }
        static void Rel(IntPtr o) { if (o != IntPtr.Zero) V<LongRet>(o, 1)(o); }
        static IntPtr Q(IntPtr o, string iid) { IntPtr p; return o != IntPtr.Zero && V<QI>(o, 2)(o, iid, out p) == 0 ? p : IntPtr.Zero; }
        static readonly string[] Results = { "OK", "already enabled", "already initialized", "failed", "invalid value", "bad version", "unknown interface", "terminated", "driver init error", "not found", "invalid object", "orphan objects", "not supported", "pending", "GPU inactive", "GPU in use", "timed out", "not active", "reset needed" };
        static void Ok(int r, string what) { if (r != 0) throw new Exception(what + ": " + (r >= 0 && r < Results.Length ? Results[r] : "error " + r)); }

        static readonly object gate = new object();
        IntPtr dll, sys, gpus, gpu, tun, gfx, vram, power, fan;
        TermFn term;
        string name = "";

        public Adlx()
        {
            Monitor.Enter(gate);
            try
            {
                dll = LoadLibrary("amdadlx64.dll");
                if (dll == IntPtr.Zero) throw new Exception("AMD's ADLX library isn't installed (it comes with the Radeon driver)");
                var qv = (QueryFullVersion)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXQueryFullVersion"), typeof(QueryFullVersion));
                var init = (InitFn)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXInitialize"), typeof(InitFn));
                term = (TermFn)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXTerminate"), typeof(TermFn));
                ulong ver; Ok(qv(out ver), "ADLX version");
                Ok(init(ver, out sys), "ADLX start");
                Ok(V<PtrOut>(sys, 1)(sys, out gpus), "GPU list");
                if (V<UintRet>(gpus, 3)(gpus) == 0) throw new Exception("no AMD GPU found");
                Ok(V<AtOut>(gpus, 11)(gpus, 0, out gpu), "GPU");
                IntPtr np; if (V<PtrOut>(gpu, 7)(gpu, out np) == 0) name = Marshal.PtrToStringAnsi(np);
                Ok(V<PtrOut>(sys, 8)(sys, out tun), "tuning services");
                IntPtr i;
                if (V<GpuPtrOut>(tun, 14)(tun, gpu, out i) == 0) { gfx = Q(i, "IADLXManualGraphicsTuning2"); Rel(i); }
                if (V<GpuPtrOut>(tun, 15)(tun, gpu, out i) == 0) { vram = Q(i, "IADLXManualVRAMTuning2"); Rel(i); }
                if (V<GpuPtrOut>(tun, 17)(tun, gpu, out i) == 0) { power = Q(i, "IADLXManualPowerTuning"); Rel(i); }
                if (V<GpuPtrOut>(tun, 16)(tun, gpu, out i) == 0) { fan = Q(i, "IADLXManualFanTuning"); Rel(i); }
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (var p in new[] { fan, power, vram, gfx, tun, gpu, gpus }) try { Rel(p); } catch { }
            fan = power = vram = gfx = tun = gpu = gpus = IntPtr.Zero;
            try { if (sys != IntPtr.Zero && term != null) term(); } catch { }
            sys = IntPtr.Zero;
            if (Monitor.IsEntered(gate)) Monitor.Exit(gate);
        }

        public GpuState Read()
        {
            var s = new GpuState { Gpu = name };
            byte b; if (V<GpuByteOut>(tun, 4)(tun, gpu, out b) == 0) s.AtFactory = b != 0;
            int v;
            if (gfx != IntPtr.Zero) { if (V<IntOut>(gfx, 7)(gfx, out v) == 0) s.ClockOffset = v; if (V<IntOut>(gfx, 10)(gfx, out v) == 0) s.VoltageOffset = v; }
            if (vram != IntPtr.Zero && V<IntOut>(vram, 8)(vram, out v) == 0) s.VramMax = v;
            if (vram != IntPtr.Zero && V<IntOut>(vram, 5)(vram, out v) == 0) s.MemTiming = v;
            if (power != IntPtr.Zero && V<IntOut>(power, 4)(power, out v) == 0) s.PowerLimit = v;
            if (fan != IntPtr.Zero)
            {
                IntPtr list;
                if (V<PtrOut>(fan, 4)(fan, out list) == 0)
                {
                    uint n = V<UintRet>(list, 3)(list);
                    for (uint k = 0; k < n; k++)
                    {
                        IntPtr st; if (V<AtOut>(list, 11)(list, k, out st) != 0) continue;
                        int sp, te; V<IntOut>(st, 3)(st, out sp); V<IntOut>(st, 5)(st, out te);
                        s.Fan.Add(new[] { te, sp }); Rel(st);
                    }
                    Rel(list);
                }
            }
            return s;
        }

        public void Apply(GpuProfile p)
        {
            if (p.Factory) { Ok(V<GpuIn>(tun, 5)(tun, gpu), "reset to factory"); return; }
            if (p.ClockOffset.HasValue) { if (gfx == IntPtr.Zero) throw new Exception("clock tuning isn't available"); Ok(V<IntIn>(gfx, 8)(gfx, p.ClockOffset.Value), "clock offset " + p.ClockOffset.Value); }
            if (p.VoltageOffset.HasValue) { if (gfx == IntPtr.Zero) throw new Exception("voltage tuning isn't available"); Ok(V<IntIn>(gfx, 11)(gfx, p.VoltageOffset.Value), "voltage offset " + p.VoltageOffset.Value); }
            if (p.MemTiming.HasValue) { if (vram == IntPtr.Zero) throw new Exception("VRAM tuning isn't available"); Ok(V<IntIn>(vram, 6)(vram, p.MemTiming.Value), "memory timing"); }
            if (p.VramMax.HasValue) { if (vram == IntPtr.Zero) throw new Exception("VRAM tuning isn't available"); Ok(V<IntIn>(vram, 9)(vram, p.VramMax.Value), "VRAM " + p.VramMax.Value); }
            if (p.PowerLimit.HasValue) { if (power == IntPtr.Zero) throw new Exception("power tuning isn't available"); Ok(V<IntIn>(power, 5)(power, p.PowerLimit.Value), "power limit " + p.PowerLimit.Value); }
            if (p.Fan != null && p.Fan.Count > 0)
            {
                if (fan == IntPtr.Zero) throw new Exception("fan tuning isn't available");
                IntPtr list; Ok(V<PtrOut>(fan, 5)(fan, out list), "fan curve");
                try
                {
                    uint n = V<UintRet>(list, 3)(list);
                    if (n != p.Fan.Count) throw new Exception("fan curve needs " + n + " points, the profile has " + p.Fan.Count);
                    for (uint k = 0; k < n; k++)
                    {
                        IntPtr st; Ok(V<AtOut>(list, 11)(list, k, out st), "fan point");
                        try { Ok(V<IntIn>(st, 6)(st, p.Fan[(int)k][0]), "fan temperature"); Ok(V<IntIn>(st, 4)(st, p.Fan[(int)k][1]), "fan speed"); }
                        finally { Rel(st); }
                    }
                    int bad; int r = V<ListErrOut>(fan, 6)(fan, list, out bad);
                    if (r != 0) throw new Exception("fan curve point " + (bad + 1) + " isn't allowed");
                    Ok(V<ListIn>(fan, 7)(fan, list), "fan curve");
                }
                finally { Rel(list); }
            }
        }
    }

    static class GpuProfiles
    {
        public static string Dir { get { return Path.Combine(Profiles.Dir, "gpu"); } }

        public static List<GpuProfile> LoadAll()
        {
            var list = new List<GpuProfile>();
            try
            {
                if (Directory.Exists(Dir))
                    foreach (var f in Directory.GetFiles(Dir, "*.json"))
                        try { list.Add(Load(f)); } catch (Exception ex) { Sampler.Log("gpu profile " + f + ": " + ex.Message); }
            }
            catch { }
            list.Sort((a, b) => a.Factory != b.Factory ? (a.Factory ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        static int? Int(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? (int?)Convert.ToInt32(v, CultureInfo.InvariantCulture) : null; }

        public static GpuProfile Load(string file)
        {
            var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file));
            object o;
            var p = new GpuProfile { FilePath = file, Name = d.TryGetValue("name", out o) ? Convert.ToString(o) : Path.GetFileNameWithoutExtension(file), Description = d.TryGetValue("description", out o) ? Convert.ToString(o) : "" };
            p.Factory = d.TryGetValue("factory", out o) && o is bool && (bool)o;
            p.ClockOffset = Int(d, "clockOffset"); p.VoltageOffset = Int(d, "voltageOffset"); p.VramMax = Int(d, "vramMaxMHz"); p.PowerLimit = Int(d, "powerLimit");
            if (d.TryGetValue("memoryTiming", out o) && o != null) { var t = Convert.ToString(o).ToLowerInvariant(); p.MemTiming = t.StartsWith("fast") ? 1 : t == "default" ? 0 : (int?)null; }
            if (d.TryGetValue("fanCurve", out o) && o is object[])
                p.Fan = ((object[])o).Select(pt => ((object[])pt).Select(x => Convert.ToInt32(x, CultureInfo.InvariantCulture)).ToArray()).ToList();
            return p;
        }

        public static bool Matches(GpuProfile p, GpuState s)
        {
            if (p.Factory) return s.AtFactory;
            if (s.AtFactory) return false;
            if (p.ClockOffset.HasValue && p.ClockOffset.Value != s.ClockOffset) return false;
            if (p.VoltageOffset.HasValue && p.VoltageOffset.Value != s.VoltageOffset) return false;
            if (p.VramMax.HasValue && p.VramMax.Value != s.VramMax) return false;
            if (p.PowerLimit.HasValue && p.PowerLimit.Value != s.PowerLimit) return false;
            if (p.MemTiming.HasValue && p.MemTiming.Value != s.MemTiming) return false;
            if (p.Fan != null && p.Fan.Count == s.Fan.Count)
                for (int i = 0; i < p.Fan.Count; i++) if (p.Fan[i][0] != s.Fan[i][0] || p.Fan[i][1] != s.Fan[i][1]) return false;
            return true;
        }

        public static string Describe(GpuProfile p)
        {
            if (p.Factory) return "AMD factory settings";
            var parts = new List<string>();
            if (p.ClockOffset.HasValue) parts.Add("clock " + (p.ClockOffset.Value >= 0 ? "+" : "") + p.ClockOffset.Value + " MHz");
            if (p.VoltageOffset.HasValue) parts.Add(p.VoltageOffset.Value + " mV");
            if (p.VramMax.HasValue) parts.Add("VRAM " + p.VramMax.Value + " MHz");
            if (p.MemTiming.HasValue) parts.Add(p.MemTiming.Value == 1 ? "fast VRAM timing" : "default VRAM timing");
            if (p.PowerLimit.HasValue) parts.Add("power " + (p.PowerLimit.Value >= 0 ? "+" : "") + p.PowerLimit.Value + "%");
            if (p.Fan != null) parts.Add("fan curve up to " + p.Fan.Last()[1] + "% at " + p.Fan.Last()[0] + "°C");
            return string.Join(", ", parts);
        }

        // AMD's library crashes if it is started a second time in one process, and a crash in it
        // must never take the strip down, so every GPU action runs in a short-lived child process.
        static string RunChild(string args, int timeoutMs)
        {
            string outFile = Path.Combine(Path.GetTempPath(), "um-gpu-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, args + " \"" + outFile + "\"") { UseShellExecute = false, CreateNoWindow = true };
                using (var pr = Process.Start(psi))
                {
                    if (!pr.WaitForExit(timeoutMs)) { try { pr.Kill(); } catch { } throw new Exception("the AMD driver didn't answer in time"); }
                    if (!File.Exists(outFile)) throw new Exception("AMD's driver library crashed (code 0x" + pr.ExitCode.ToString("X") + ")");
                }
                return File.ReadAllText(outFile);
            }
            finally { try { File.Delete(outFile); } catch { } }
        }

        static Dictionary<string, string> Lines(string text)
        {
            var d = new Dictionary<string, string>();
            foreach (var l in text.Split('\n')) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i).Trim()] = l.Substring(i + 1).TrimEnd('\r'); }
            return d;
        }

        static string StateText(GpuState s)
        {
            return "gpu=" + s.Gpu + "\nfactory=" + (s.AtFactory ? 1 : 0) + "\nclock=" + s.ClockOffset + "\nvolt=" + s.VoltageOffset + "\nvram=" + s.VramMax +
                "\npower=" + s.PowerLimit + "\ntiming=" + s.MemTiming + "\nfan=" + string.Join(";", s.Fan.Select(f => f[0] + "," + f[1])) + "\n";
        }

        static GpuState ParseState(Dictionary<string, string> d)
        {
            Func<string, int> n = k => { string v; int x; return d.TryGetValue(k, out v) && int.TryParse(v, out x) ? x : 0; };
            var s = new GpuState { Gpu = d.ContainsKey("gpu") ? d["gpu"] : "", AtFactory = n("factory") == 1, ClockOffset = n("clock"), VoltageOffset = n("volt"), VramMax = n("vram"), PowerLimit = n("power"), MemTiming = n("timing") };
            string fan; if (d.TryGetValue("fan", out fan) && fan.Length > 0)
                foreach (var pt in fan.Split(';')) { var a = pt.Split(','); int t, sp; if (a.Length == 2 && int.TryParse(a[0], out t) && int.TryParse(a[1], out sp)) s.Fan.Add(new[] { t, sp }); }
            return s;
        }

        public static GpuState Read()
        {
            var d = Lines(RunChild("--gpu-read", 15000));
            if (d.ContainsKey("error")) throw new Exception(d["error"]);
            return ParseState(d);
        }

        public static string Apply(GpuProfile p, out bool ok)
        {
            ok = false;
            var d = Lines(RunChild("--gpu-apply \"" + p.FilePath + "\"", 30000));
            if (d.ContainsKey("error")) return "GPU: couldn't apply " + p.Name + ": " + d["error"];
            var s = ParseState(d);
            ok = Matches(p, s);
            return ok ? "GPU: " + p.Name + " applied (" + Describe(p) + ")." : "GPU: " + p.Name + " sent, but the driver now reports " + s + ".";
        }

        // child side: --gpu-read <out>
        public static int ChildRead(string outFile)
        {
            string text;
            try { using (var a = new Adlx()) text = StateText(a.Read()); }
            catch (Exception ex) { text = "error=" + ex.Message.Replace('\n', ' ') + "\n"; }
            File.WriteAllText(outFile, text);
            return 0;
        }

        // child side: --gpu-apply <profile file> <out>
        public static int ChildApply(string file, string outFile)
        {
            string text;
            try
            {
                var p = Load(file);
                using (var a = new Adlx()) { a.Apply(p); Thread.Sleep(300); text = StateText(a.Read()); }
                Sampler.Log("gpu profile applied: " + p.Name);
            }
            catch (Exception ex) { text = "error=" + ex.Message.Replace('\n', ' ') + "\n"; }
            File.WriteAllText(outFile, text);
            return 0;
        }

        // --gpu-status <out file>: read-only human report (for testing)
        public static int Status(string outFile)
        {
            var b = new StringBuilder();
            try
            {
                GpuState s; using (var a = new Adlx()) s = a.Read();
                b.AppendLine(s.ToString());
                foreach (var p in LoadAll()) b.AppendLine((Matches(p, s) ? "[x] " : "[ ] ") + p.Name + ": " + Describe(p));
            }
            catch (Exception ex) { b.AppendLine("Error: " + ex.Message); }
            File.WriteAllText(outFile, b.ToString());
            return 0;
        }
    }

    // tiny "type a name" dialog
    static class Ask
    {
        public static string Text(IWin32Window owner, string title, string prompt, string value)
        {
            using (var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(Program.S(360), Program.S(120)), TopMost = true })
            {
                var l = new Label { Text = prompt, Left = Program.S(12), Top = Program.S(12), Width = Program.S(336) };
                var t = new TextBox { Text = value, Left = Program.S(12), Top = Program.S(36), Width = Program.S(336) };
                var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Left = Program.S(192), Top = Program.S(76), Width = Program.S(75) };
                var no = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = Program.S(273), Top = Program.S(76), Width = Program.S(75) };
                f.Controls.AddRange(new Control[] { l, t, ok, no }); f.AcceptButton = ok; f.CancelButton = no;
                return f.ShowDialog(owner) == DialogResult.OK && t.Text.Trim().Length > 0 ? t.Text.Trim() : null;
            }
        }
    }

    class Slider : Control
    {
        public int Min, Max = 100, Value;
        public event Action ValueChanged;
        bool drag, hov;
        public Slider() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; TabStop = true; }
        float Pad { get { return Program.S(9); } }
        float Frac { get { return Max == Min ? 0 : (Value - Min) / (float)(Max - Min); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(T.Bg); g.SmoothingMode = SmoothingMode.AntiAlias;
            float y = Height / 2f, w = Width - 2 * Pad, h = Program.S(4);
            Draw.FillRound(g, new RectangleF(Pad, y - h / 2, w, h), h / 2, T.Line);
            float tx = Pad + w * Frac;
            Draw.FillRound(g, new RectangleF(Pad, y - h / 2, Math.Max(h, tx - Pad), h), h / 2, T.Accent);
            float d = Program.S(hov || drag ? 17 : 15);
            using (var b = new SolidBrush(T.Accent)) g.FillEllipse(b, tx - d / 2, y - d / 2, d, d);
            using (var b = new SolidBrush(T.Bg)) g.FillEllipse(b, tx - d * 0.22f, y - d * 0.22f, d * 0.44f, d * 0.44f);
        }
        void SetFromX(int x)
        {
            float f = Math.Max(0, Math.Min(1, (x - Pad) / (Width - 2 * Pad)));
            int v = Min + (int)Math.Round(f * (Max - Min));
            if (v != Value) { Value = v; Invalidate(); if (ValueChanged != null) ValueChanged(); }
        }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { drag = true; Capture = true; SetFromX(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag) SetFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { drag = false; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseEnter(EventArgs e) { hov = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hov = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int v = Math.Max(Min, Math.Min(Max, Value + (e.Delta > 0 ? 1 : -1)));
            if (v != Value) { Value = v; Invalidate(); if (ValueChanged != null) ValueChanged(); }
        }
    }

    class SettingsForm : Form
    {
        class ModItem { public string Id, Name; public override string ToString() { return Name; } }

        readonly BarForm bar;
        readonly Settings w;   // working copy; applied on Save
        readonly PictureBox preview;
        readonly Panel content;
        readonly Dictionary<string, FlowLayoutPanel> pages = new Dictionary<string, FlowLayoutPanel>();
        readonly List<HdrButton> nav = new List<HdrButton>();
        readonly List<DesignTile> tiles = new List<DesignTile>();
        readonly System.Windows.Forms.Timer live;
        CheckedListBox modList; CheckBox startup;
        bool syncing;
        static int S(float v) { return Program.S(v); }

        static readonly string[][] Sections = {
            new[]{"design","Design"}, new[]{"layout","Layout"}, new[]{"usage","AI usage"}, new[]{"accounts","Accounts"}, new[]{"general","General"} };

        public SettingsForm(BarForm owner)
        {
            bar = owner; w = Program.Cfg.Clone();
            Text = Program.AppName + " — Settings";
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; TopMost = true; KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None; BackColor = T.Bg; ForeColor = T.Text; Font = new Font("Segoe UI", 9f);
            Icon = Draw.MakeIcon();
            ClientSize = new Size(S(800), Math.Min(Screen.PrimaryScreen.WorkingArea.Height - S(60), S(660)));

            // preview strip, always visible
            var top = new Panel { Dock = DockStyle.Top, Height = S(124), BackColor = T.Bg };
            var fH = new Font("Segoe UI Semibold", 13f); var fS = new Font("Segoe UI", 8.25f);
            top.Paint += (s, e) =>
            {
                Draw.Text(e.Graphics, "Settings", fH, T.Text, S(22), S(12));
                Draw.TextR(e.Graphics, "Preview with live data · applies when you save", fS, T.Dim, top.Width - S(22), S(20));
                using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, 0, top.Height - 1, top.Width, top.Height - 1);
            };
            preview = new PictureBox
            {
                Location = new Point(S(22), S(50)), Size = new Size(ClientSize.Width - S(44), S(58)),
                BackColor = T.BarDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(238, 240, 245), SizeMode = PictureBoxSizeMode.CenterImage
            };
            top.Controls.Add(preview);

            // section list
            var left = new Panel { Dock = DockStyle.Left, Width = S(176), BackColor = T.Bg };
            left.Paint += (s, e) => { using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, left.Width - 1, 0, left.Width - 1, left.Height); };
            int ny = S(16);
            foreach (var sec in Sections)
            {
                var b = new HdrButton(sec[1]) { Toggle = true, Font = new Font("Segoe UI", 9.75f), Tag = sec[0], SelBack = T.Card };
                b.SetBounds(S(14), ny, S(148), S(36)); ny += S(40);
                string id = sec[0]; b.Click += (s, e) => ShowPage(id);
                left.Controls.Add(b); nav.Add(b);
            }

            // save / cancel
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(62), BackColor = T.Bg };
            bottom.Paint += (s, e) => { using (var p = new Pen(T.Line)) e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0); };
            var save = new HdrButton("Save") { Toggle = true, Selected = true, SelBack = T.Accent, SelFore = T.Dark ? Color.FromArgb(10, 10, 12) : Color.White, Font = new Font("Segoe UI Semibold", 9.5f) };
            var cancel = new HdrButton("Close") { Font = new Font("Segoe UI", 9.5f), Back = T.Bg };
            save.SetBounds(ClientSize.Width - S(22) - S(104), S(15), S(104), S(32));
            cancel.SetBounds(save.Left - S(8) - S(96), S(15), S(96), S(32));
            var flash = new System.Windows.Forms.Timer { Interval = 1600 };
            flash.Tick += (s, e) => { flash.Stop(); save.Text = "Save"; save.Invalidate(); };
            save.Click += (s, e) => { Apply(); save.Text = "Saved  ✓"; save.Invalidate(); flash.Stop(); flash.Start(); };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            bottom.Controls.Add(save); bottom.Controls.Add(cancel);

            content = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = T.Bg };

            Controls.Add(content); Controls.Add(left); Controls.Add(bottom); Controls.Add(top);

            BuildDesign(); BuildLayout(); BuildUsage(); BuildAccounts(); BuildGeneral();
            ShowPage("design");
            Changed();

            live = new System.Windows.Forms.Timer { Interval = 1500 };
            live.Tick += (s, e) => UpdatePreview();
            live.Start();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (T.Dark)
            {
                try { int v = 1; Native.DwmSetWindowAttribute(Handle, 20, ref v, 4); } catch { }
                try { Native.SetWindowTheme(content.Handle, "DarkMode_Explorer", null); } catch { }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            live.Stop();
            if (preview.Image != null) preview.Image.Dispose();
            foreach (var t in tiles) if (t.Img != null) t.Img.Dispose();
            base.OnFormClosed(e);
        }

        public void ScrollToEnd() { content.AutoScrollPosition = new Point(0, 100000); content.Refresh(); }

        public void ShowPage(string id)
        {
            foreach (var kv in pages) kv.Value.Visible = kv.Key == id;
            foreach (var b in nav) { b.Selected = (string)b.Tag == id; b.Invalidate(); }
            content.AutoScrollPosition = new Point(0, 0);
        }

        // ---- building blocks
        FlowLayoutPanel Page(string id)
        {
            var p = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = T.Bg, Visible = false, Location = new Point(S(24), S(8)), Margin = Padding.Empty, Padding = new Padding(0, 0, 0, S(16))
            };
            content.Controls.Add(p); pages[id] = p; return p;
        }
        Label Head(string t) { return new Label { Text = t, UseMnemonic = false, AutoSize = true, Font = new Font("Segoe UI Semibold", 11f), ForeColor = T.Text, Margin = new Padding(0, S(12), 0, S(4)) }; }
        Label Sub(string t) { return new Label { Text = t, UseMnemonic = false, AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), ForeColor = T.Text, Margin = new Padding(0, S(14), 0, S(2)) }; }
        Label Note(string t) { return new Label { Text = t, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(S(560), 0), ForeColor = T.Dim, Margin = new Padding(0, S(2), 0, S(8)) }; }
        CheckBox Check(string t, bool v, Action<bool> set)
        {
            var c = new CheckBox { Text = t, Checked = v, AutoSize = true, ForeColor = T.Text, BackColor = T.Bg, Margin = new Padding(0, S(4), 0, S(2)) };
            c.CheckedChanged += (s, e) => { set(c.Checked); Changed(); };
            return c;
        }
        Control Seg(string label, string[][] opts, string cur, Action<string> set)
        {
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = T.Bg, Margin = new Padding(0, S(5), 0, S(3)) };
            row.Controls.Add(new Label { Text = label, AutoSize = false, Size = new Size(S(116), S(32)), TextAlign = ContentAlignment.MiddleLeft, ForeColor = T.Dim, Margin = Padding.Empty });
            var holder = new Panel { Height = S(32), BackColor = T.Card, Margin = Padding.Empty };
            var btns = new List<HdrButton>(); int x = S(3);
            foreach (var o in opts)
            {
                var b = new HdrButton(o[1]) { Toggle = true, Selected = o[0] == cur, Font = Font, Back = T.Card, SelBack = T.Accent, SelFore = T.Dark ? Color.FromArgb(10, 10, 12) : Color.White };
                int bw = TextRenderer.MeasureText(o[1], Font).Width + S(24);
                b.SetBounds(x, S(3), bw, S(26)); x += bw + S(2);
                string v = o[0];
                b.Click += (s, e) => { foreach (var bb in btns) { bb.Selected = bb == s; bb.Invalidate(); } set(v); Changed(); };
                holder.Controls.Add(b); btns.Add(b);
            }
            holder.Width = x + S(1);
            holder.Paint += (s, e) => { e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; };
            row.Controls.Add(holder);
            return row;
        }

        // ---- pages
        void BuildDesign()
        {
            var p = Page("design");
            p.Controls.Add(Head("Design"));
            p.Controls.Add(Note("How the strip looks on the taskbar. Colours and text size below apply to every design.\nTip: right-click the strip and pick Design to switch without opening Settings."));
            var grid = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, MaximumSize = new Size(S(560), 0), Width = S(560), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = T.Bg, Margin = new Padding(0, S(4), 0, S(4)) };
            foreach (var d in Settings.Designs)
            {
                var t = new DesignTile { Id = d[0], Title = d[1], Desc = d[2], Size = new Size(S(270), S(104)), Margin = new Padding(0, 0, S(10), S(10)), Selected = w.Design == d[0] };
                t.Click += (s, e) => { w.Design = t.Id; foreach (var o in tiles) { o.Selected = o == t; o.Invalidate(); } Changed(); };
                grid.Controls.Add(t); tiles.Add(t);
            }
            p.Controls.Add(grid);
            p.Controls.Add(Seg("Colours", new[] { new[] { "brand", "Brand" }, new[] { "mono", "Monochrome" }, new[] { "heat", "Traffic light" } }, w.ColorMode, v => w.ColorMode = v));
            p.Controls.Add(Note("Brand gives each AI its own colour. Traffic light goes green → amber → red as a limit fills up."));
            p.Controls.Add(Seg("Text size", new[] { new[] { "small", "Small" }, new[] { "normal", "Normal" }, new[] { "large", "Large" } }, w.TextSize, v => w.TextSize = v));
            p.Controls.Add(Check("Gauges on CPU, memory, GPU, disk and battery too", w.SysGauges, v => w.SysGauges = v));
            p.Controls.Add(Check("Dark backing behind the strip (helps on light or busy taskbars)", w.Pill, v => w.Pill = v));

            p.Controls.Add(Head("Size & spacing"));
            p.Controls.Add(Note("Drag to resize. The preview at the top follows along."));
            Func<int, string> pct = v => v + "%";
            Func<int, string> px = v => v + " px";
            AddSlider(p, "Gauge length", 40, 220, w.GaugePct, 100, pct, v => w.GaugePct = v);
            AddSlider(p, "Space between groups", 30, 250, w.GapPct, 100, pct, v => w.GapPct = v);
            AddSlider(p, "Row spacing", 80, 140, w.LinePct, 100, pct, v => w.LinePct = v);
            p.Controls.Add(Sub("Cards"));
            p.Controls.Add(Note("These shape the tiles in the Cards design."));
            AddSlider(p, "Card height", 50, 100, w.CardH, 76, pct, v => w.CardH = v);
            AddSlider(p, "Inner padding", 2, 24, w.CardPad, 10, px, v => w.CardPad = v);
            AddSlider(p, "Corner roundness", 0, 16, w.CardRadius, 6, px, v => w.CardRadius = v);
            AddSlider(p, "Tile strength", 2, 60, w.CardAlpha, 10, pct, v => w.CardAlpha = v);
            p.Controls.Add(Check("Outline around each card", w.CardBorder, v => w.CardBorder = v));
            var reset = new HdrButton("Reset sizes") { Back = T.Bg, Font = Font, Size = new Size(S(140), S(32)), Margin = new Padding(0, S(10), 0, 0) };
            reset.Paint += (s, e) => { using (var pen = new Pen(T.Line)) using (var path = Draw.Round(new RectangleF(0, 0, reset.Width - 1, reset.Height - 1), S(5))) { e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; e.Graphics.DrawPath(pen, path); } };
            reset.Click += (s, e) => { foreach (var r in resets) r(); Changed(); };
            p.Controls.Add(reset);
        }

        readonly List<Action> resets = new List<Action>();

        void AddSlider(FlowLayoutPanel p, string label, int min, int max, int cur, int def, Func<int, string> fmt, Action<int> set)
        {
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = T.Bg, Margin = new Padding(0, S(2), 0, S(2)) };
            row.Controls.Add(new Label { Text = label, AutoSize = false, Size = new Size(S(160), S(30)), TextAlign = ContentAlignment.MiddleLeft, ForeColor = T.Dim, Margin = Padding.Empty });
            var sl = new Slider { Min = min, Max = max, Value = cur, Size = new Size(S(280), S(30)), Margin = Padding.Empty };
            var val = new Label { Text = fmt(cur), AutoSize = false, Size = new Size(S(70), S(30)), TextAlign = ContentAlignment.MiddleRight, ForeColor = T.Text, Margin = Padding.Empty };
            sl.ValueChanged += () => { set(sl.Value); val.Text = fmt(sl.Value); Changed(); };
            resets.Add(() => { sl.Value = def; sl.Invalidate(); set(def); val.Text = fmt(def); });
            row.Controls.Add(sl); row.Controls.Add(val);
            p.Controls.Add(row);
        }

        void BuildLayout()
        {
            var p = Page("layout");
            p.Controls.Add(Head("Layout"));
            p.Controls.Add(Note("Tick what to show and set the order. Single-line items (CPU, memory, power, battery, and AI limits when only one limit is shown) stack two to a column."));
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, BackColor = T.Bg, Margin = new Padding(0, S(6), 0, S(6)) };
            modList = new CheckedListBox
            {
                Size = new Size(S(320), S(250)), BorderStyle = BorderStyle.None, BackColor = T.Card, ForeColor = T.Text, CheckOnClick = true,
                IntegralHeight = false, Font = new Font("Segoe UI", 10f), Margin = new Padding(0, 0, S(12), 0)
            };
            foreach (var id in w.FullOrder())
                modList.Items.Add(new ModItem { Id = id, Name = Settings.Catalog.First(c => c[0] == id)[1] }, w.Bar.Contains(id));
            modList.ItemCheck += (s, e) => { if (!syncing) BeginInvoke((MethodInvoker)SyncList); };
            var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = T.Bg, Margin = Padding.Empty };
            Action<int> move = dir =>
            {
                int i = modList.SelectedIndex, j = i + dir;
                if (i < 0 || j < 0 || j >= modList.Items.Count) return;
                syncing = true;
                object a = modList.Items[i], b = modList.Items[j];
                bool ca = modList.GetItemChecked(i), cb = modList.GetItemChecked(j);
                modList.Items[i] = b; modList.SetItemChecked(i, cb);
                modList.Items[j] = a; modList.SetItemChecked(j, ca);
                modList.SelectedIndex = j;
                syncing = false;
                SyncList();
            };
            foreach (var spec in new[] { new object[] { "▲  Move up", -1 }, new object[] { "▼  Move down", 1 } })
            {
                var b = new HdrButton((string)spec[0]) { Back = T.Bg, SelBack = T.Card, Font = Font, Size = new Size(S(124), S(32)), Margin = new Padding(0, 0, 0, S(6)) };
                int dir = (int)spec[1]; b.Click += (s, e) => move(dir);
                b.Paint += (s, e) => { using (var pen = new Pen(T.Line)) using (var path = Draw.Round(new RectangleF(0, 0, b.Width - 1, b.Height - 1), S(5))) { e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; e.Graphics.DrawPath(pen, path); } };
                col.Controls.Add(b);
            }
            row.Controls.Add(modList); row.Controls.Add(col);
            p.Controls.Add(row);
            p.Controls.Add(Note("If the taskbar runs out of room, reset times are hidden and gauges narrowed first, then items drop off from the bottom of this list."));
        }

        void SyncList()
        {
            var items = modList.Items.Cast<ModItem>().ToList();
            w.Order = items.Select(m => m.Id).ToList();
            w.Bar = items.Where((m, i) => modList.GetItemChecked(i)).Select(m => m.Id).ToList();
            Changed();
        }

        void EnsureShown(string id)
        {
            if (!w.Bar.Contains(id)) w.Bar.Add(id);
            if (modList == null) return;
            for (int i = 0; i < modList.Items.Count; i++)
                if (((ModItem)modList.Items[i]).Id == id && !modList.GetItemChecked(i)) { syncing = true; modList.SetItemChecked(i, true); syncing = false; }
        }

        void BuildUsage()
        {
            var p = Page("usage");
            p.Controls.Add(Head("How AI usage reads"));
            p.Controls.Add(Seg("Show", new[] { new[] { "used", "Used" }, new[] { "left", "Remaining" } }, w.UsageDir, v => w.UsageDir = v));
            p.Controls.Add(Note("Used: 30% means 30% of the limit is spent. Remaining: the same limit reads 70%, and the gauge empties as you go."));
            p.Controls.Add(Seg("Reset time", new[] { new[] { "countdown", "Countdown · 3h" }, new[] { "clock", "Clock · 21:10" }, new[] { "off", "Hidden" } }, w.ResetFmt, v => w.ResetFmt = v));
            p.Controls.Add(Seg("Limits", new[] { new[] { "both", "5-hour + weekly" }, new[] { "5h", "5-hour only" }, new[] { "7d", "Weekly only" } }, w.Windows, v => w.Windows = v));
            p.Controls.Add(Note("Showing one limit puts each AI on a single line with its icon, so two AIs share a column."));
            p.Controls.Add(Seg("Segments", new[] { new[] { "5", "5" }, new[] { "8", "8" }, new[] { "10", "10" }, new[] { "12", "12" } }, w.Segs.ToString(), v => w.Segs = int.Parse(v)));
            p.Controls.Add(Note("Number of blocks in the Segments design."));
        }

        void BuildAccounts()
        {
            var p = Page("accounts");
            p.Controls.Add(Head("Accounts"));
            p.Controls.Add(Note("Each one reads a login that's already on this PC and asks that company for your plan limits, every 3 minutes. Nothing is sent anywhere else."));
            p.Controls.Add(Sub("Claude"));
            p.Controls.Add(Check("Show my Claude plan limits", w.ClaudePlan, v => { w.ClaudePlan = v; if (v) EnsureShown("claude"); }));
            p.Controls.Add(Note("Uses Claude Code's login (.claude\\.credentials.json) and shows the same numbers as /usage. Covers claude.ai, the desktop app and Claude Code."));
            p.Controls.Add(Check("When limits are off, show Claude Code tokens used today", w.ClaudeLocal, v => w.ClaudeLocal = v));
            p.Controls.Add(Sub("ChatGPT / Codex"));
            p.Controls.Add(Check("Show my ChatGPT plan limits", w.CodexPlan, v => { w.CodexPlan = v; if (v) EnsureShown("codex"); }));
            p.Controls.Add(Note("Uses the Codex login (.codex\\auth.json), the same numbers Codex's /status shows."));
            p.Controls.Add(Sub("Gemini"));
            p.Controls.Add(Check("Show my Gemini limits", w.GeminiPlan, v => { w.GeminiPlan = v; if (v) EnsureShown("gemini"); }));
            p.Controls.Add(Note("Asks Antigravity's own command-line tool (agy usage), the same numbers the Antigravity app shows. If agy isn't installed, it falls back to the Antigravity login in Windows Credential Manager."));
        }

        void BuildGeneral()
        {
            var p = Page("general");
            p.Controls.Add(Head("Position"));
            p.Controls.Add(Note("Drag the strip along the taskbar to move it, including onto another screen's taskbar. If it ends up somewhere awkward, put it back next to the clock. This happens straight away, no need to save."));
            var back = new HdrButton("Reset position") { Toggle = true, Selected = true, SelBack = T.Accent, SelFore = T.Dark ? Color.FromArgb(10, 10, 12) : Color.White, Font = new Font("Segoe UI Semibold", 9.5f), Size = new Size(S(160), S(34)), Margin = new Padding(0, S(4), 0, S(6)) };
            var backFlash = new System.Windows.Forms.Timer { Interval = 1600 };
            backFlash.Tick += (s, e) => { backFlash.Stop(); back.Text = "Reset position"; back.Invalidate(); };
            back.Click += (s, e) =>
            {
                w.OffsetX = -1; Program.Cfg.OffsetX = -1; Program.Cfg.Save();
                bar.ApplySettings(); Changed();
                back.Text = "Moved back  ✓"; back.Invalidate(); backFlash.Stop(); backFlash.Start();
            };
            p.Controls.Add(back);
            var other = new HdrButton("Other screen") { Toggle = true, Selected = true, SelBack = T.Accent, SelFore = T.Dark ? Color.FromArgb(10, 10, 12) : Color.White, Font = new Font("Segoe UI Semibold", 9.5f), Size = new Size(S(160), S(34)), Margin = new Padding(0, 0, 0, S(4)) };
            var otherLbl = Note("");
            other.Click += (s, e) =>
            {
                bool ok = bar.MoveScreen();
                if (ok) { w.ScreenName = Program.Cfg.ScreenName; w.OffsetX = Program.Cfg.OffsetX; Changed(); }
                otherLbl.Text = ok ? "" : BarForm.NoOtherTaskbar;
            };
            p.Controls.Add(other); p.Controls.Add(otherLbl);

            p.Controls.Add(Head("Memory"));
            p.Controls.Add(Note("Clears Windows' standby cache and trims every app's memory, like RAMMap's \u201cEmpty Standby List\u201d and \u201cEmpty Working Sets\u201d. Windows asks for admin permission each time. Apps can feel a little slower for a moment while they reload what they need."));
            var mem = new HdrButton("Free up memory") { Toggle = true, Selected = true, SelBack = T.Accent, SelFore = T.Dark ? Color.FromArgb(10, 10, 12) : Color.White, Font = new Font("Segoe UI Semibold", 9.5f), Size = new Size(S(160), S(34)), Margin = new Padding(0, S(4), 0, S(4)) };
            var memLbl = Note("");
            bool memBusy = false;
            mem.Click += (s, e) =>
            {
                if (memBusy) return;
                memBusy = true; mem.Text = "Freeing…"; mem.Invalidate(); memLbl.Text = "";
                MemoryTool.Run(this, (msg, ok) => { memBusy = false; mem.Text = "Free up memory"; mem.Invalidate(); memLbl.Text = msg; memLbl.ForeColor = ok ? T.Text : T.Amber; });
            };
            p.Controls.Add(mem); p.Controls.Add(memLbl);

            p.Controls.Add(Head("General"));
            string cur = w.Interval <= 500 ? "500" : w.Interval <= 1000 ? "1000" : w.Interval <= 2000 ? "2000" : "5000";
            p.Controls.Add(Seg("Refresh", new[] { new[] { "500", "0.5 s" }, new[] { "1000", "1 s" }, new[] { "2000", "2 s" }, new[] { "5000", "5 s" } }, cur, v => w.Interval = int.Parse(v)));
            startup = Check("Start when I sign in to Windows", Settings.StartWithWindows, v => { });
            p.Controls.Add(startup);
            p.Controls.Add(Check("Group processes with the same name (like Task Manager)", w.Group, v => w.Group = v));
            p.Controls.Add(Check("Hide while a full-screen app is in front", w.HideFullscreen, v => w.HideFullscreen = v));

            p.Controls.Add(Note(" "));
            p.Controls.Add(Note(Program.AppName + " · settings are kept in " + Settings.Dir));
        }

        // ---- preview
        void Changed() { UpdatePreview(); UpdateTiles(); }

        void UpdatePreview()
        {
            if (bar == null) return;
            using (var bmp = bar.RenderPreview(w, false))
            {
                var img = Fit(bmp, preview.Width - S(12), preview.Height);
                var old = preview.Image; preview.Image = img; if (old != null) old.Dispose();
            }
        }

        void UpdateTiles()
        {
            foreach (var t in tiles)
            {
                var s2 = w.Clone();
                s2.Design = t.Id; s2.Pill = false;
                s2.Bar = new List<string> { "cpu", "ram", "claude" }; s2.Order = new List<string>(s2.Bar);
                s2.ClaudePlan = true;
                var old = t.Img; t.Img = bar.RenderPreview(s2, true); if (old != null) old.Dispose();
                t.Invalidate();
            }
        }

        static Bitmap Fit(Bitmap b, int mw, int mh)
        {
            float sc = Math.Min(1f, Math.Min(mw / (float)b.Width, mh / (float)b.Height));
            int w = Math.Max(1, (int)(b.Width * sc)), h = Math.Max(1, (int)(b.Height * sc));
            var r = new Bitmap(w, h);
            using (var g = Graphics.FromImage(r)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, w, h); }
            return r;
        }

        void Apply()
        {
            Program.Cfg = w.Clone();   // keep editing our own copy; the strip gets a snapshot
            Program.Cfg.Save();
            if (startup.Checked != Settings.StartWithWindows) Settings.StartWithWindows = startup.Checked;
            bar.ApplySettings();
            Program.Claude.Refresh();
        }
    }
}
