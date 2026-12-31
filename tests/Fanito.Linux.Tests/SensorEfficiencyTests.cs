using System.Globalization;
using System.Text.Json;
using Fanito.Core;
using Fanito.Platform.Linux;

internal static class SensorEfficiencyTests
{
    public static void Run()
    {
        CheckProcCounters();
        CheckHistoryCompaction();
        var root = Directory.CreateTempSubdirectory("fanito-sensor-");
        try
        {
            CheckSysfsNumbers(root.FullName);
            CheckCompactedHistoryPersistence(Path.Combine(root.FullName, "history.json"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckProcCounters()
    {
        // guest columns are part of user/nice already and must not inflate CPU time.
        const string cpu = "cpu  100 20 30 400 50 6 7 8 90 10";
        if (!LinuxSensorSource.TryParseCpuTimes(cpu, out long idle, out long total) || idle != 450 || total != 621)
            throw new Exception("Aggregate CPU counters were parsed incorrectly");
        if (LinuxSensorSource.TryParseCpuTimes("cpu0 1 2 3 4", out _, out _)
            || LinuxSensorSource.TryParseCpuTimes("cpu 1 2", out _, out _)
            || LinuxSensorSource.TryParseCpuTimes("cpu 1 2 broken 4", out _, out _))
            throw new Exception("Malformed/per-core CPU counters were accepted");
        if (!LinuxSensorSource.TryParseCpuTimes("cpu 1\t2  3 4", out idle, out total) || idle != 4 || total != 10)
            throw new Exception("Older four-column CPU counters were lost");

        const string network = "  eth0: 123456 10 0 0 0 0 0 0\t654321 20 0 0 0 0 0 0";
        if (!LinuxSensorSource.TryParseNetCounters(network, out long rx, out long tx) || rx != 123456 || tx != 654321)
            throw new Exception("Network byte columns were parsed incorrectly");
        if (LinuxSensorSource.TryParseNetCounters("lo: 10 0 0 0 0 0 0 0 20", out _, out _)
            || LinuxSensorSource.TryParseNetCounters("eth0: 10 0", out _, out _))
            throw new Exception("Loopback/truncated network counters were accepted");

        var whole = new HashSet<string>(StringComparer.Ordinal) { "nvme0n1", "sda" };
        const string disk = " 259 0 nvme0n1 1 2 333 4 5 6 777 8 9 10 11";
        if (!LinuxSensorSource.TryParseDiskSectors(disk, whole, out long read, out long written) || read != 333 || written != 777)
            throw new Exception("Disk sector columns were parsed incorrectly");
        if (LinuxSensorSource.TryParseDiskSectors(disk.Replace("nvme0n1", "nvme0n1p1"), whole, out _, out _)
            || LinuxSensorSource.TryParseDiskSectors(disk.Replace("nvme0n1", "loop0"), whole, out _, out _))
            throw new Exception("Partitions/loop devices were counted as whole disks");

        // These hot parsers must stay allocation free after JIT warmup; running with
        // long procfs counters used to allocate an array and every numeric field.
        for (int i = 0; i < 100; i++)
            ReadAll();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            ReadAll();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (allocated != 0)
            throw new Exception($"procfs parsers allocated {allocated} bytes");
        Console.WriteLine("Linux procfs parsers: 0 B allocated across 3,000 counter records.");

        void ReadAll()
        {
            LinuxSensorSource.TryParseCpuTimes(cpu, out _, out _);
            LinuxSensorSource.TryParseNetCounters(network, out _, out _);
            LinuxSensorSource.TryParseDiskSectors(disk, whole, out _, out _);
        }
    }

    private static void CheckSysfsNumbers(string root)
    {
        var file = Path.Combine(root, "attribute");
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            File.WriteAllText(file, " 1234567890123\n");
            if (Sysfs.Integer(file) != 1234567890123L)
                throw new Exception("sysfs integer whitespace/precision changed");
            File.WriteAllText(file, " 1.25e2\n");
            if (Sysfs.Number(file) != 125 || Sysfs.Text(file) != "1.25e2")
                throw new Exception("sysfs invariant numeric/text reading changed");
            File.WriteAllText(file, "not a number");
            if (Sysfs.Number(file) is not null || Sysfs.Integer(file) is not null)
                throw new Exception("Invalid sysfs numbers were accepted");
            File.WriteAllText(file, "");
            if (Sysfs.Text(file) is not null || Sysfs.Number(file) is not null || Sysfs.Integer(file) is not null)
                throw new Exception("Empty sysfs attribute did not stay missing");
            File.Delete(file);
            if (Sysfs.Text(file) is not null || Sysfs.Number(file) is not null || Sysfs.Integer(file) is not null)
                throw new Exception("Missing sysfs attribute did not stay missing");
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
        }
    }

    private static void CheckHistoryCompaction()
    {
        var history = new LinuxHistoryStore(null, capacity: 17);
        var start = DateTime.Now.AddMinutes(-20);
        for (int i = 0; i < 2500; i++)
        {
            history.Add(new SensorSnapshot { Time = start.AddMilliseconds(300 * i), CpuTemp = i });
            if (i >= 17 && i % 100 == 0)
            {
                var window = history.GetWindow(TimeSpan.FromHours(1), start.AddMilliseconds(300 * i));
                if (window.Count != 17 || window[0].Values.CpuTemp != i - 16 || window[^1].Values.CpuTemp != i)
                    throw new Exception("History capacity/order changed after repeated compaction");
            }
        }

        history.Add(new SensorSnapshot { Time = start.AddHours(2), CpuTemp = 42 });
        var latest = history.GetWindow(TimeSpan.FromHours(1), start.AddHours(2));
        if (latest.Count != 1 || latest[0].Values.CpuTemp != 42)
            throw new Exception("A long sleep did not expire the old history segment");

        history.Prefill(new[] { new SensorSnapshot { Time = start, CpuTemp = 19 } });
        var prefilled = history.GetWindow(TimeSpan.FromHours(1), start);
        if (prefilled.Count != 1 || prefilled[0].Values.CpuTemp != 19)
            throw new Exception("Prefill retained a stale history head");
        history.Prefill(Array.Empty<SensorSnapshot>());
        if (history.GetWindow(TimeSpan.FromHours(1), start).Count != 0)
            throw new Exception("Empty prefill did not reset history");
    }

    private static void CheckCompactedHistoryPersistence(string path)
    {
        File.WriteAllText(path, "[]");
        var history = new LinuxHistoryStore(path, capacity: 17);
        var end = DateTime.Now;
        for (int i = 0; i < 1100; i++)
            history.Add(new SensorSnapshot { Time = end.AddSeconds((i - 1099) * 3), CpuTemp = 30 + i % 50 });
        history.MaybeSave(end, force: true);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.GetProperty("samples").GetArrayLength() != 17)
            throw new Exception("Expired/placeholder history slots were persisted");
    }
}
