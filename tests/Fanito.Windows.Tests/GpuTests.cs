using Fanito.Core;
using Fanito.Models;

internal static class GpuTests
{
    public static void Run()
    {
        foreach (float temperature in new[] { 68f, 98f, 96f })
        {
            var frame = new LhmReader.GpuFrame();
            var sample = new Sample { CpuTemp = 60 };
            frame.Add(sample, 3, "discrete", temperature, 0, 42, 1200);
            frame.Finish(sample);
            MonitorService.FillSample(sample, []);
            if (sample.GpuTemp != temperature || sample.ChipTemp != temperature
                || sample.GpuLoad != 0 || sample.GpuPowerW != 42 || sample.GpuClockMhz != 1200)
                throw new InvalidOperationException($"Missing or stale GPU reading at {temperature}°C");
        }

        foreach (bool discreteFirst in new[] { true, false })
        foreach (bool asleep in new[] { true, false })
        {
            var frame = new LhmReader.GpuFrame();
            var sample = new Sample { CpuTemp = 60 };
            void Integrated() => frame.Add(sample, 1, "integrated", 97, 45, 25, 1500);
            void Discrete() => frame.Add(sample, 3, "discrete", asleep ? null : 72, null, null, null);
            if (discreteFirst) Discrete();
            Integrated();
            if (!discreteFirst) Discrete();
            frame.Finish(sample);
            MonitorService.FillSample(sample, []);
            if (sample.ChipTemp != 97 || sample.GpuTemp != (asleep ? 97 : 72)
                || frame.Name != (asleep ? "integrated" : "discrete") || sample.GpuLoad != 45)
                throw new InvalidOperationException($"Hybrid GPU mismatch, discreteFirst={discreteFirst}, asleep={asleep}");
        }
    }
}
