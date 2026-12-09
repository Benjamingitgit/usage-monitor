// Reads CPU temperature and how hard the motherboard fans are driven (percent), which need administrator rights, so that
// Usage Monitor itself doesn't have to run elevated. Writes sensors.txt next to this exe, in a
// folder only administrators can write to; the app only reads it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;

static class SensorHelper
{
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;

    static void Main()
    {
        bool created;
        using (new Mutex(true, "Global\\UsageMonitorSensor", out created))
        {
            if (!created) return;
            // The NuGet dependencies disagree on minor versions; load whichever copy is beside the exe.
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var path = Path.Combine(Dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            try { Run(); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(Dir, "error.txt"), DateTime.Now + " " + ex); }
        }
    }

    static void Run()
    {
        var pc = new Computer { IsCpuEnabled = true, IsMotherboardEnabled = true };
        pc.Open();
        string file = Path.Combine(Dir, "sensors.txt");
        for (int tick = 0; ; tick++)
        {
            var all = new List<ISensor>();
            foreach (var h in pc.Hardware) Collect(h, all);
            if (tick == 2) Dump(all);

            float? package = null, hottest = null;
            float fanSum = 0; int fanCount = 0;
            var text = new StringBuilder();
            foreach (var s in all)
            {
                if (!s.Value.HasValue) continue;
                float v = s.Value.Value;
                if (s.SensorType == SensorType.Temperature && s.Hardware.HardwareType == HardwareType.Cpu)
                {
                    if (s.Name.Contains("Distance") || v <= 0 || v >= 150) continue;
                    if (s.Name == "CPU Package") package = v;
                    if (!hottest.HasValue || v > hottest.Value) hottest = v;
                }
                // empty headers read 0 RPM, so only spinning fans count towards the average
                else if (s.SensorType == SensorType.Fan && v > 0)
                {
                    var control = all.Find(c => c.SensorType == SensorType.Control && c.Hardware == s.Hardware && c.Name == s.Name);
                    if (control != null && control.Value.HasValue) { fanSum += control.Value.Value; fanCount++; }
                }
            }
            float? cpu = package ?? hottest;
            if (cpu.HasValue) text.Append("cpuTemp=").Append(cpu.Value.ToString("F1", CultureInfo.InvariantCulture)).Append('\n');
            if (fanCount > 0) text.Append("fanPct=").Append((fanSum / fanCount).ToString("F0", CultureInfo.InvariantCulture)).Append('\n');
            try { File.WriteAllText(file, text.ToString()); } catch (IOException) { }
            Thread.Sleep(2000);
        }
    }

    static void Collect(IHardware h, List<ISensor> into)
    {
        h.Update();
        into.AddRange(h.Sensors);
        foreach (var sub in h.SubHardware) Collect(sub, into);
    }

    // one listing of everything found, for troubleshooting
    static void Dump(List<ISensor> all)
    {
        var text = new StringBuilder();
        foreach (var s in all)
            if (s.SensorType == SensorType.Temperature || s.SensorType == SensorType.Fan || s.SensorType == SensorType.Control)
                text.AppendLine(s.Hardware.Name + " | " + s.SensorType + " | " + s.Name + " | " + s.Value);
        File.WriteAllText(Path.Combine(Dir, "found.txt"), text.ToString());
    }
}
