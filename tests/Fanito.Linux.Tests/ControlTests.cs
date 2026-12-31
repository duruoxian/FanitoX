using Fanito.Core;
using Fanito.Platform.Demo;
using Fanito.UI.Chrome;
using Fanito.UI.Settings;
using Fanito.Platform.Linux;

internal static class ControlTests
{
    private sealed class SlowSource : ISensorSource
    {
        public string Name => "slow";
        public int Reads;
        public TaskCompletionSource<SensorSnapshot> Frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SensorSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Frame.Task;
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fan(string id) : IPwmChannel
    {
        public string Directory => "fake";
        public string Id => id;
        public string DisplayName => id;
        public string EnablePath => id + "_enable";
        public bool CanControl { get; set; } = true;
        public bool RejectPwm, RejectRelease;
        public int Enable = 2, Raw, Writes;
        public void ProbeWritable() { }
        public PwmReading Read() => new(Raw, null, Enable, null);
        public int? ReadEnable() => Enable;
        public bool TryWriteEnable(int value, out string? error)
        {
            Writes++;
            error = value == 2 && RejectRelease ? "denied" : null;
            if (error is null) Enable = value;
            return error is null;
        }
        public bool TryWritePwm(int value, out string? error)
        {
            Writes++;
            error = RejectPwm ? "denied" : null;
            if (error is null) Raw = value;
            return error is null;
        }
    }

    private sealed class Profile : IProfileChannel
    {
        public bool CanWrite => true;
        public string CurrentProfile { get; private set; } = "quiet";
        public void ProbeWritable() { }
        public string? Pick(params string[] candidates) => candidates.FirstOrDefault();
        public string PreferredReleaseProfile() => "quiet";
        public bool TryWrite(string? profile, out string? error)
        {
            CurrentProfile = profile!;
            error = null;
            return true;
        }
    }

    public static void Run()
    {
        static void Verify(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
        }
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(dir.FullName, dir.FullName, dir.FullName);
            var clock = new Clock();
            var a = new Fan("a");
            var b = new Fan("b");
            using var fans = new LinuxFanController(paths, [a,b], null, clock);
            void Frame(float? temp) => fans.ObserveTemperature(temp, clock.Now = clock.Now.AddSeconds(1));
            Frame(94);
            Verify(fans.SetPercentAsync(0).Result.Percent == 30 && a.Raw == 77 && b.Raw == 77, "minimum");
            Frame(95);
            Frame(null);
            Frame(null);
            Frame(80);
            Verify(a.Raw == 255 && b.Raw == 255 && fans.IsProtected, "protection latch");
            Frame(80);
            Verify(a.Raw == 77 && !fans.IsProtected, "cooldown");
            clock.Now = clock.Now.AddSeconds(20);
            fans.CheckFreshness();
            Verify(a.Raw == 255 && b.Raw == 255, "stale");
            Frame(80);
            Frame(80);
            Verify(fans.SetPercentAsync(85).Result.Success && a.Raw == 217, "manual");
            int writes = a.Writes;
            using (var other = new LinuxFanController(paths, [a,b], null, clock))
                other.GetFansAsync().GetAwaiter().GetResult();
            Verify(a.Writes == writes && a.Enable == 1, "other instance");
            b.RejectRelease = true;
            Verify(!fans.ReleaseAsync().Result.Success && fans.Mode == FanMode.Manual, "release denied");
            Frame(96);
            Verify(b.Raw == 255 && b.Enable == 1, "protection while release pending");
            writes = a.Writes;
            b.RejectRelease = false;
            Verify(fans.ReleaseAsync().Result.Success && a.Writes == writes && b.Enable == 2, "retry unreturned only");
            b.RejectPwm = true;
            var result = fans.ApplyModeAsync(FanMode.Strong).Result;
            Verify(!result.Success && result.Channels.Count == 2 && !result.Channels[1].Success
                && a.Enable == 2 && b.Enable == 2, "rollback");
            a.CanControl = b.CanControl = false;
            Verify(!fans.ApplyModeAsync(FanMode.Strong).Result.Success, "read-only");
            writes = a.Writes;
            Frame(99);
            Verify(a.Writes == writes, "firmware owns auto");

            var source = new SlowSource();
            var context = new SettingsContext
            {
                Paths = paths, Fans = fans, Sensors = source, AutoStart = new NullAutoStart(),
                History = new NullHistoryStore(), Settings = new InMemorySettingsStore(),
                SingleInstance = new NullSingleInstance()
            };
            var router = new SingleInstanceRouter(context);
            Verify(router.ApplyModeAsync("Strong").Result == null && router.LastModeError != null, "router denied");
            a.CanControl = b.CanControl = true;
            b.RejectPwm = false;
            Verify(router.ApplyModeAsync("performance").Result == FanMode.Strong && router.LastModeError == null, "router confirmed");
            clock.Now = DateTimeOffset.UtcNow;
            var pending = PanelWindow.ReadProtectedAsync(source, fans, CancellationToken.None);
            Verify(!pending.IsCompleted && source.Reads == 1, "slow sample");
            source.Frame.SetResult(new SensorSnapshot { CpuTemp = 55, GpuTemp = 98, ChipTemp = 98 });
            Verify(pending.Result.GpuTemp == 98 && fans.IsProtected && a.Raw == 255, "GPU protection");

            var profile = new Profile();
            using var firmware = new LinuxFanController(paths, [], profile, clock);
            Verify(firmware.ApplyModeAsync(FanMode.Strong).Result.Success && profile.CurrentProfile == "performance", "profile");
            Verify(!firmware.SetPercentAsync(50).Result.Success, "profile cannot set PWM");
            Verify(firmware.ReleaseAsync().Result.Success && profile.CurrentProfile == "quiet", "profile restore");
        }
        finally { dir.Delete(recursive: true); }
    }
}
