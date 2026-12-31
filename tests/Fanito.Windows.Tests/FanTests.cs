using Fanito.Core;
using Fanito.Models;

internal static class FanTests
{
    public static void Run()
    {
        Protection();
        Renewal();
        Limits();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTime Now { get; private set; } = new(2026, 1, 1);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
        public void Tick(int seconds = 2) => Now = Now.AddSeconds(seconds);
    }

    private sealed class Mailbox(int maximum = 58) : IHpMailbox
    {
        public string? LastError => null;
        public bool ReadSoftwareFanControl() => true;
        public FanTable ReadFanTable() => new(2, 0, maximum);
        public byte[] ReadFanSpeeds() => [Speed, Speed];
        public byte Speed = 29;
        public byte Cpu;
        public int Entries, Renewals, Writes;
        public bool RejectRenewal;
        public bool WriteLevels(byte cpu, byte gpu)
        {
            Entries++;
            return WriteFanLevels(cpu, gpu);
        }
        public bool WriteFanLevels(byte cpu, byte gpu)
        {
            Writes++;
            Cpu = cpu;
            return true;
        }
        public bool MaintainLevels(byte cpu, byte gpu)
        {
            if (RejectRenewal)
                return false;
            Renewals++;
            return WriteFanLevels(cpu, gpu);
        }
        public void Dispose() { }
    }

    private static Snapshot Frame(FakeClock clock, float? cpu, float? gpu = null, string? error = null)
    {
        var sample = new Sample { Time = clock.Now, CpuTemp = cpu, GpuTemp = gpu };
        MonitorService.FillSample(sample, []);
        return new Snapshot
        {
            Sample = sample,
            Fans = [new FanInfo("hp:cpu", "test", 2900, 0, 5800, null, true)],
            SensorError = error,
        };
    }

    private static void Protection()
    {
        var clock = new FakeClock();
        var bios = new Mailbox();
        using var hub = new HpFanHub(bios, clock, _ => { });
        Check(hub.Initialize(), "mock initialization");
        var controls = new Dictionary<string, IFanControl> { [hub.Cpu.Id] = hub.Cpu };
        var snapshot = Frame(clock, 94);
        using var controller = new FanController(new Settings(), () => snapshot, () => controls, () => clock.Now);
        controller.SetMode(FanMode.Manual);
        void Expect(byte level)
        {
            controller.Apply(false);
            Check(bios.Cpu == level, $"Expected level {level}, got {bios.Cpu}");
            Check(controller.Targets()[hub.Cpu.Id] == (level == 58 ? 100 : 50), "UI target mismatch");
        }
        Expect(29);
        clock.Tick();
        snapshot = Frame(clock, 95);
        Expect(58);
        Check(controller.ProtectionActive, "protection status must be visible without changing it");
        Check(controller.ProtectionActive, "duplicate status reads must not consume recovery frames");
        clock.Tick();
        snapshot = Frame(clock, null);
        Expect(58);
        clock.Tick();
        snapshot = Frame(clock, 60);
        Expect(58);
        Expect(58); // duplicate frame
        clock.Tick();
        snapshot = Frame(clock, 70);
        Expect(29);
        Check(!controller.ProtectionActive, "protection status must clear after distinct recovery frames");
        clock.Tick();
        snapshot = Frame(clock, 60, 98);
        Expect(58);
        for (int i = 0; i < 3; i++)
        {
            clock.Tick();
            snapshot = Frame(clock, 55, error: "poll failure");
            Expect(58);
        }
        clock.Tick();
        snapshot = Frame(clock, 60);
        Expect(58);
        clock.Tick();
        snapshot = Frame(clock, 60);
        Expect(29);
        clock.Tick(11);
        Expect(58); // a stalled reader cannot keep its last target indefinitely
        int entries = bios.Entries;
        clock.Tick(150);
        Expect(58);
        Check(bios.Entries == entries + 1, "expired lease on resume");
        controller.SetMode(FanMode.Auto);
        controller.Apply(false);
        Check(bios.Cpu == 0, "automatic handback");
    }

    private static void Renewal()
    {
        var clock = new FakeClock();
        var bios = new Mailbox();
        using var hub = new HpFanHub(bios, clock, _ => { });
        hub.Initialize();
        var snapshot = Frame(clock, 60);
        var controls = new Dictionary<string, IFanControl> { [hub.Cpu.Id] = hub.Cpu };
        using var controller = new FanController(new Settings(), () => snapshot, () => controls, () => clock.Now);
        controller.SetMode(FanMode.Manual);
        for (int i = 0; i <= 184; i++)
        {
            snapshot = Frame(clock, 60);
            controller.Apply(false);
            clock.Tick();
        }
        Check(bios.Entries == 1 && bios.Renewals == 8 && bios.Writes == 9, "constant lease");
        for (int i = 0; i < 23; i++)
        {
            hub.Cpu.Set(i % 2 == 0 ? 60 : 50);
            clock.Tick();
        }
        Check(bios.Renewals == 9, "changing targets must renew too");
        clock.Tick(45);
        bios.RejectRenewal = true;
        hub.Cpu.Set(60);
        Check(hub.Error != null && bios.Renewals == 9, "rejected lease");
        clock.Tick();
        bios.RejectRenewal = false;
        hub.Cpu.Set(60);
        Check(hub.Error == null && bios.Renewals == 10, "retry failed lease");

        clock.Tick(15);
        hub.ReadFans([], true);
        bios.Speed = 10;
        for (int i = 0; i < 3; i++)
            hub.ReadFans([], true);
        hub.Cpu.Set(60);
        Check(bios.Entries == 2, "re-enter lost control at constant target");
    }

    private static void Limits()
    {
        foreach (int maximum in new[] { 17, 18, 58 })
        {
            var bios = new Mailbox(maximum);
            using var hub = new HpFanHub(bios, new FakeClock(), _ => { });
            hub.Initialize();
            var fans = new List<FanInfo>();
            hub.ReadFans(fans, true);
            Check(fans.All(f => f.Controllable == (maximum >= 18)), $"permissions at {maximum}");
            hub.Cpu.Set(100);
            Check(maximum == 17 ? bios.Writes == 0 : bios.Cpu == maximum, $"limit at {maximum}");
        }
    }
}
