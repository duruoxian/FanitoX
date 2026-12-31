using Fanito.Core;
using Fanito.Platform.Linux;

internal static class HistoryTests
{
    public static void Run()
    {
        foreach (int interval in new[] { 300, 1000, 2000, 0 })
            CheckSpan(interval);

        var root = Directory.CreateTempSubdirectory("fanito-history-");
        try
        {
            CheckFans(root.FullName);
            CheckPersistence(Path.Combine(root.FullName, "history.json"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckSpan(int interval)
    {
        var history = new LinuxHistoryStore(path: null);
        var start = DateTime.Now.AddMinutes(-65);
        var end = start.AddMinutes(65);
        for (var time = start; time <= end;)
        {
            history.Add(new SensorSnapshot { Time = time });
            int step = interval != 0 ? interval : time < start.AddMinutes(32) ? 300 : 1000;
            time = time.AddMilliseconds(step);
        }
        var points = history.GetWindow(TimeSpan.FromHours(1), end);
        if (points[^1].Time - points[0].Time < TimeSpan.FromMinutes(60) - TimeSpan.FromMilliseconds(interval == 0 ? 1000 : interval))
            throw new Exception($"Short history at {interval} ms");
    }

    private static void CheckFans(string root)
    {
        var first = Directory.CreateDirectory(Path.Combine(root, "hwmon1")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "hwmon2")).FullName;
        var devices = new[] { (first, "i915"), (second, "amdgpu") };
        File.WriteAllText(Path.Combine(first, "temp1_input"), "41000");
        File.WriteAllText(Path.Combine(second, "temp1_input"), "98000");
        if (LinuxSensorSource.ReadGpu(devices).Temp != 98)
            throw new Exception("Hot GPU missed");

        File.WriteAllText(Path.Combine(second, "pwm1"), "255");
        File.WriteAllText(Path.Combine(second, "pwm2"), "51");
        File.WriteAllText(Path.Combine(second, "pwm2_enable"), "1");
        var pwm = LinuxSensorSource.ReadFanValues(devices);
        if (!pwm.Values.SequenceEqual(new float[] { 100, 20 }) || !pwm.ArePercent.All(x => x))
            throw new Exception("PWM-only channels missing");

        File.WriteAllText(Path.Combine(first, "fan4_input"), "900");
        var rpm = Path.Combine(second, "fan2_input");
        foreach (string reading in new[] { "3200", "", "3200" })
        {
            File.WriteAllText(rpm, reading);
            var values = LinuxSensorSource.ReadFanValues(devices);
            var sample = new SensorSnapshot
            {
                FanIds = values.Ids, FanValues = values.Values, FanValuesArePercent = values.ArePercent,
            };
            if (sample.FanValue("hwmon1:fan4", 3, false) != 900 ||
                sample.FanValue("hwmon2:fan1", 0, true) != 100 ||
                sample.FanValue("hwmon2:fan2", 1, false) != (reading == "" ? (float?)null : 3200) ||
                sample.FanValue("hwmon2:fan2", 1, true) != (reading == "" ? 20 : (float?)null))
                throw new Exception("Fan ID or unit mismatch");
        }
    }

    private static void CheckPersistence(string path)
    {
        File.WriteAllText(path, "[]"); // Avoid importing local legacy history.
        var history = new LinuxHistoryStore(path);
        var now = DateTime.Now;
        var start = new DateTime(now.Ticks / TimeSpan.TicksPerSecond / 2 * 2 * TimeSpan.TicksPerSecond, DateTimeKind.Local).AddSeconds(-12);
        history.Add(new SensorSnapshot { Time = start, CpuTemp = 98 });
        history.Add(new SensorSnapshot { Time = start.AddMilliseconds(300), CpuTemp = 55 });
        history.MaybeSave(now, true);
        history.Add(new SensorSnapshot
        {
            Time = start.AddSeconds(3), CpuTemp = 70, CpuLoad = float.NaN, NetUpBps = double.PositiveInfinity,
            FanValues = new[] { float.NaN, 2400f }, FanIds = new[] { "hwmon1:fan1", "hwmon1:fan2" },
        });
        history.Add(new SensorSnapshot { Time = start.AddSeconds(10), CpuTemp = 60 });
        history.MaybeSave(now, true);

        var saved = new LinuxHistoryStore(path).GetWindow(TimeSpan.FromMinutes(1), now);
        if (saved.Count != 3 || saved[0].Values.CpuTemp != 98 || saved[2].Values.CpuTemp != 60 ||
            saved[1].Values.CpuLoad != null || saved[1].Values.NetUpBps != null ||
            !float.IsNaN(saved[1].Values.FanValues[0]) || saved[1].Values.FanValue("hwmon1:fan2", 0, false) != 2400)
            throw new Exception("History round-trip lost peak, telemetry or channel alignment");
    }
}
