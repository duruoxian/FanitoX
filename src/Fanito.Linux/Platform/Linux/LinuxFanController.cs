using System.Globalization;
using System.Text.Json;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// Linux 风扇控制。优先使用 HP hwmon（name 为 hp / hp-wmi / hp-omen）暴露的
/// pwm1_enable + pwmN，按 Windows 版的 Auto/Quiet/Balanced/Strong/Manual 档位写占空比；
/// 没有可写 pwm 时退回 /sys/firmware/acpi/platform_profile 的 quiet/balanced/performance。
///
/// 权限只在启动时探测一次：不可写就进入只读，State.Reason 给出原因，之后不再反复写、不再刷日志。
/// 实现 <see cref="IDisposable"/> 并挂 ProcessExit，退出时把 pwm1_enable 写回 2，交还固件自动。
/// </summary>
public sealed class LinuxFanController : IFanController, IDisposable
{
    private const string HwmonRoot = "/sys/class/hwmon";
    private const string ProfilePath = PlatformProfileChannel.ProfilePath;
    private const int QuietPercent = 30;
    private const int BalancedPercent = 45;
    private const int StrongPercent = 70;
    private const int DefaultManualPercent = 50;

    private readonly AppPaths _paths;
    private readonly object _sync = new();
    private readonly List<PwmChannel> _channels = new();
    private readonly List<string> _notes = new();

    private PlatformProfileChannel? _profile;
    private string _backend = "none";
    private string? _configuredPath;
    private string? _hwmonReadOnlyReason;
    private string? _profileReadOnlyReason;
    private bool _profileUsedForWrite;
    private bool _profileApplied;
    private string? _appliedProfile;
    private bool _manual;
    private int _appliedPercent = -1;
    private int _manualPercent = DefaultManualPercent;
    private FanMode _mode = FanMode.Auto;
    private bool _disposed;
    private bool _exitHooked;

    public LinuxFanController(AppPaths paths) : this(paths, null)
    {
    }

    /// <summary>
    /// hwmonPath 优先级最高；其次环境变量 FANITO_HWMON_PATH / FANITO_HWMON；
    /// 再次是 settings.json 里的 FanHwmonPath 或 HwmonPath；都没有就自动探测。
    /// </summary>
    public LinuxFanController(AppPaths paths, string? hwmonPath)
    {
        _paths = paths;
        Paths = paths;
        _configuredPath = FirstNonEmpty(
            hwmonPath,
            Environment.GetEnvironmentVariable("FANITO_HWMON_PATH"),
            Environment.GetEnvironmentVariable("FANITO_HWMON"),
            ReadSettingsHwmonPath(paths));

        Discover();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        _exitHooked = true;
    }

    public AppPaths Paths { get; }

    public string SysfsRoot => HwmonRoot;

    /// <summary>pwm1_enable 当前是否为 1。没有 hwmon 通道时为 false（platform_profile 不属于手动接管）。</summary>
    public bool IsManual
    {
        get
        {
            lock (_sync)
                return ReadManualLocked();
        }
    }

    /// <summary>Auto/Quiet/Balanced/Strong/Manual，最近一次成功应用的档位。</summary>
    public FanMode Mode
    {
        get
        {
            lock (_sync)
                return _mode;
        }
    }

    public string Backend => _backend;

    public string? HwmonDirectory
        => _channels.Count > 0 ? _channels[0].Directory : null;

    public string? ReadOnlyReason
    {
        get
        {
            lock (_sync)
                return CurrentReadOnlyReasonLocked();
        }
    }

    public bool ReadOnly
    {
        get
        {
            lock (_sync)
                return !IsWritableLocked();
        }
    }

    /// <summary>
    /// UI / 诊断用的完整状态。只读时 Reason 会明确写出「需要 udev 规则或 root」
    /// 或「未找到设备」；Enable 是 pwm1_enable 的原始值（0 全速 / 1 手动 / 2 自动）。
    /// </summary>
    public FanControllerState State
    {
        get
        {
            lock (_sync)
            {
                int? enable = _channels.Count > 0 ? _channels[0].ReadEnable() : null;
                bool writable = IsWritableLocked();
                string reason = CurrentReadOnlyReasonLocked()
                    ?? (writable ? "可写" : "只读：没有可写的 pwm1 或 platform_profile");

                return new FanControllerState(
                    _backend,
                    HwmonDirectory,
                    !writable,
                    reason,
                    string.Join("；", _notes),
                    enable == PwmChannel.EnableManual,
                    enable,
                    _profile?.CurrentProfile);
            }
        }
    }

    public Task<IReadOnlyList<FanState>> GetFansAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // sysfs 读在慢速传感器（I2C/USB hwmon）上可能几十毫秒；放到线程池，别卡 UI 线程。
        return Task.Run<IReadOnlyList<FanState>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_sync)
            {
                var fans = new List<FanState>();
                bool writable = IsWritableLocked();
                int? enable = null;

                foreach (var channel in _channels)
                {
                    var reading = channel.Read();
                    enable ??= reading.Enable;

                    fans.Add(new FanState(
                        channel.Id,
                        channel.DisplayName,
                        reading.Rpm,
                        reading.Percent,
                        writable && channel.CanControl,
                        reading.Enable == PwmChannel.EnableManual));
                }

                if (enable is int rawEnable)
                    _manual = rawEnable == PwmChannel.EnableManual;

                // 只有 hwmon 完全不可写、或压根没有 pwm 时，才把固件策略作为一路“风扇”展示。
                if (_profile is not null && (_profileUsedForWrite || _channels.Count == 0))
                {
                    string? current = _profile.CurrentProfile;
                    string name = string.IsNullOrWhiteSpace(current)
                        ? "固件风扇策略"
                        : $"固件风扇策略（{current}）";
                    fans.Add(new FanState(
                        "acpi:platform_profile",
                        name,
                        null,
                        ProfilePercent(current),
                        writable && _profile.CanWrite,
                        false));
                }

                return fans;
            }
        }, cancellationToken);
    }

    public Task ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            if (_disposed)
                return Task.CompletedTask;

            if (mode == FanMode.Auto)
            {
                ReleaseCore(force: false);
                return Task.CompletedTask;
            }

            // 上次的只读可能来自挂起恢复/属性短暂消失；每次真正要写之前重新探测。
            ReProbeWritable();

            if (HasWritableHwmon())
            {
                int percent = mode == FanMode.Manual ? _manualPercent : ModePercent(mode);
                if (TryWriteManual(percent))
                    _mode = mode;

                return Task.CompletedTask;
            }

            if (_profile is { CanWrite: true } && _profileReadOnlyReason is null)
            {
                _profileUsedForWrite = true;
                if (TryWriteProfile(ProfileForMode(mode)))
                    _mode = mode;

                return Task.CompletedTask;
            }

            SetBackendReadOnly("只读：没有可写的 pwm1 或 platform_profile，需要 udev 规则或 root");
        }

        return Task.CompletedTask;
    }

    public Task SetPercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int clamped = Math.Clamp(percent, 0, 100);

        lock (_sync)
        {
            if (_disposed)
                return Task.CompletedTask;

            _manualPercent = clamped;

            ReProbeWritable();

            if (HasWritableHwmon())
            {
                if (TryWriteManual(clamped))
                    _mode = FanMode.Manual;

                return Task.CompletedTask;
            }

            if (_profile is { CanWrite: true } && _profileReadOnlyReason is null)
            {
                _profileUsedForWrite = true;
                if (TryWriteProfile(ProfileForPercent(clamped)))
                    _mode = FanMode.Manual;

                return Task.CompletedTask;
            }

            SetBackendReadOnly("只读：没有可写的 pwm1 或 platform_profile，需要 udev 规则或 root");
        }

        return Task.CompletedTask;
    }

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
            ReleaseCore(force: false);

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            try
            {
                // 退出时无条件把 pwm1_enable 写回 2，即使当前看起来已经是自动。
                ReleaseCore(force: true);
            }
            catch (Exception ex)
            {
                Log("dispose release failed: " + ex.Message);
            }

            _disposed = true;
        }

        if (_exitHooked)
        {
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            _exitHooked = false;
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => Dispose();

    private void Discover()
    {
        string? chosen = null;

        if (!string.IsNullOrWhiteSpace(_configuredPath))
        {
            chosen = ResolveExplicit(_configuredPath!);
            if (chosen is null)
                _notes.Add($"指定的 hwmon 路径不可用或不在 /sys 下：{_configuredPath}，已回退自动探测");
        }

        chosen ??= AutoDetectHp(HwmonRoot);

        if (chosen is not null)
        {
            BuildChannels(chosen);
            _backend = "hwmon";
        }

        _profile = PlatformProfileChannel.Exists ? new PlatformProfileChannel() : null;

        if (_channels.Count > 0)
        {
            int writable = _channels.Count(c => c.CanControl);
            _notes.Add($"{_channels.Count} 路风扇，{writable} 路可写");

            if (writable == 0 && _profile is { CanWrite: true })
            {
                _backend = "platform_profile";
                _profileUsedForWrite = true;
                _notes.Add("pwm 不可写，改用 platform_profile 兜底");
            }
            else if (writable == 0)
            {
                SetHwmonReadOnly(
                    $"只读：{_channels[0].Directory}/pwm1 或 pwm1_enable 不可写，需要 udev 规则或 root");
            }
        }

        if (_channels.Count == 0 && _profile is not null)
        {
            _backend = "platform_profile";
            _profileUsedForWrite = true;
            if (!_profile.CanWrite)
                SetProfileReadOnly($"只读：{ProfilePath} 不可写，需要 udev 规则或 root");
        }

        if (_channels.Count == 0 && _profile is null)
        {
            _backend = "none";
            SetBackendReadOnly(
                "只读：未找到 HP hwmon 的 pwm1/pwm1_enable，也没有 /sys/firmware/acpi/platform_profile");
        }

        _manual = _channels.Count > 0 && _channels[0].ReadEnable() == PwmChannel.EnableManual;

        Log($"backend={_backend}, dir={HwmonDirectory ?? "-"}, channels={_channels.Count}, " +
            $"writable={IsWritableLocked()}, reason={CurrentReadOnlyReasonLocked() ?? "none"}");
    }

    private void BuildChannels(string directory)
    {
        string name = PwmChannel.ReadHwmonName(directory) ?? "hwmon";

        for (int index = 1; index <= 16; index++)
        {
            string pwm = Path.Combine(directory, $"pwm{index}");
            // 跳号驱动（只有 pwm1 / pwm3）不能在第 2 路就收工，否则第 3 路永远丢失。
            if (!File.Exists(pwm))
                continue;

            var channel = new PwmChannel(directory, name, index);
            channel.ProbeWritable();
            _channels.Add(channel);
        }
    }

    private bool HasWritableHwmon()
        => _hwmonReadOnlyReason is null && _channels.Any(c => c.CanControl);

    private bool IsWritableLocked()
    {
        if (HasWritableHwmon())
            return true;

        return _profileReadOnlyReason is null && _profile is { CanWrite: true } && _profileUsedForWrite;
    }

    /// <summary>两套后端各自记住只读原因，platform_profile 失败不会连带锁死本来可写的 hwmon。</summary>
    private string? CurrentReadOnlyReasonLocked()
        => _hwmonReadOnlyReason ?? _profileReadOnlyReason;

    private bool ReadManualLocked()
    {
        if (_channels.Count == 0)
            return false;

        int? enable = _channels[0].ReadEnable();
        return enable == PwmChannel.EnableManual;
    }

    /// <summary>
    /// 每一路先切 pwm1_enable=1，再立刻写 pwmN；任一步失败就把已经切过去的通道交还自动。
    /// 不能先把所有 enable 都写成 1 再统一写 pwm：中途失败会让风扇停在「手动 + 上一手 pwm」，
    /// 可能正好是 0 或很小的值。
    /// </summary>
    private bool TryWriteManual(int percent)
    {
        if (_hwmonReadOnlyReason is not null)
            return false;

        if (_manual && _appliedPercent == percent && ReadManualLocked())
            return true;

        var targets = _channels.Where(c => c.CanControl).ToList();
        if (targets.Count == 0)
        {
            SetHwmonReadOnly($"只读：{_channels[0].Directory} 没有可写的 pwm，需要 udev 规则或 root");
            return false;
        }

        int raw = PwmChannel.ScalePercent(percent);
        var seenEnable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in targets)
        {
            if (seenEnable.Add(channel.EnablePath)
                && !channel.TryWriteEnable(PwmChannel.EnableManual, out string? enableError))
            {
                SetHwmonReadOnly(
                    $"只读：写入 {channel.EnablePath} 失败：{enableError}，需要 udev 规则或 root");
                TryReleaseEnable(targets);
                return false;
            }

            if (!channel.TryWritePwm(raw, out string? pwmError))
            {
                SetHwmonReadOnly(
                    $"只读：写入 {channel.PwmPath} 失败：{pwmError}，需要 udev 规则或 root");
                TryReleaseEnable(targets);
                return false;
            }
        }

        _manual = true;
        _appliedPercent = percent;
        return true;
    }

    private void TryReleaseEnable(IEnumerable<PwmChannel> channels)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in channels)
        {
            if (!seen.Add(channel.EnablePath) || !channel.EnableWritable)
                continue;

            channel.TryWriteEnable(PwmChannel.EnableAutomatic, out _);
        }

        _manual = false;
        _appliedPercent = -1;
    }

    private void ReleaseCore(bool force)
    {
        bool need = force || _manual || _profileApplied;

        if (need)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var channel in _channels)
            {
                if (!seen.Add(channel.EnablePath) || !channel.EnableWritable)
                    continue;

                if (!channel.TryWriteEnable(PwmChannel.EnableAutomatic, out string? error))
                {
                    SetHwmonReadOnly(
                        $"只读：交还 {channel.EnablePath}=2 失败：{error}，需要 udev 规则或 root");
                }
            }

            if (_profileApplied && _profile is { CanWrite: true })
            {
                // 恢复启动时读到的档位，而不是一律写成 balanced；
                // 用户原本是 performance / quiet 的机器退出后不该被改档。
                string? profile = _profile.PreferredReleaseProfile();
                if (!_profile.TryWrite(profile, out string? error))
                {
                    SetProfileReadOnly(
                        $"只读：交还 {ProfilePath} 失败：{error}，需要 udev 规则或 root");
                }
            }
        }

        _mode = FanMode.Auto;
        _manual = false;
        _appliedPercent = -1;
        _profileApplied = false;
        _appliedProfile = null;
    }

    private bool TryWriteProfile(string? profile)
    {
        if (_profileReadOnlyReason is not null || _profile is null || !_profile.CanWrite)
            return false;

        if (_profileApplied && string.Equals(_appliedProfile, profile, StringComparison.Ordinal))
            return true;

        if (!_profile.TryWrite(profile, out string? error))
        {
            SetProfileReadOnly(
                $"只读：写入 {ProfilePath} 失败：{error}，需要 udev 规则或 root");
            return false;
        }

        _profileApplied = true;
        _appliedProfile = profile;
        return true;
    }

    private string? ProfileForMode(FanMode mode) => mode switch
    {
        FanMode.Quiet => _profile?.Pick("quiet", "low-power", "balanced"),
        FanMode.Balanced => _profile?.Pick("balanced", "quiet"),
        FanMode.Strong => _profile?.Pick("performance", "balanced"),
        FanMode.Manual => ProfileForPercent(_manualPercent),
        _ => _profile?.Pick("balanced", "quiet"),
    };

    private string? ProfileForPercent(int percent)
    {
        if (_profile is null)
            return null;
        if (percent <= 34)
            return _profile.Pick("quiet", "low-power", "balanced");
        if (percent <= 69)
            return _profile.Pick("balanced", "quiet");
        return _profile.Pick("performance", "balanced");
    }

    private static int ModePercent(FanMode mode) => mode switch
    {
        FanMode.Quiet => QuietPercent,
        FanMode.Balanced => BalancedPercent,
        FanMode.Strong => StrongPercent,
        FanMode.Manual => DefaultManualPercent,
        _ => BalancedPercent,
    };

    private static float? ProfilePercent(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            return null;

        return profile.Trim().ToLowerInvariant() switch
        {
            "quiet" or "low-power" => QuietPercent,
            "balanced" => BalancedPercent,
            "performance" => StrongPercent,
            _ => null,
        };
    }

    private void SetHwmonReadOnly(string reason)
    {
        if (_hwmonReadOnlyReason is not null)
            return;

        _hwmonReadOnlyReason = reason;
        Log("read-only(hwmon): " + reason);
    }

    private void SetProfileReadOnly(string reason)
    {
        if (_profileReadOnlyReason is not null)
            return;

        _profileReadOnlyReason = reason;
        Log("read-only(platform_profile): " + reason);
    }

    /// <summary>两边都不可写时才同时记两条；任何一边恢复可写都不会再被另一边的失败拖住。</summary>
    private void SetBackendReadOnly(string reason)
    {
        SetHwmonReadOnly(reason);
        SetProfileReadOnly(reason);
    }

    /// <summary>
    /// 写之前重新探测一次权限（挂起恢复、驱动重载后属性可能短暂消失）。
    /// 之前判定只读的通道一旦重新可写就解除对应原因，不必重启进程。
    /// </summary>
    private void ReProbeWritable()
    {
        bool recovered = false;

        foreach (var channel in _channels)
        {
            bool before = channel.CanControl;
            channel.ProbeWritable();
            if (!before && channel.CanControl)
                recovered = true;
        }

        if (_profile is not null)
        {
            bool before = _profile.CanWrite;
            _profile.ProbeWritable();
            if (!before && _profile.CanWrite)
                recovered = true;
        }

        if (_channels.Any(c => c.CanControl))
            _hwmonReadOnlyReason = null;

        if (_profile is { CanWrite: true })
            _profileReadOnlyReason = null;

        if (recovered)
            Log("writable 重新探测成功，已解除只读");
    }

    /// <summary>
    /// 显式路径可以是 hwmon 目录、pwm1 文件，也可以是 /sys/class/hwmon 这类父目录。
    /// 显式路径不强制要求 name 是 HP，方便用户接自己的 hwmon 驱动。
    /// /sys/class/hwmon/hwmonN 本身就是目录符号链接，所以这里先解析到真实路径，
    /// 再要求真实路径落在 /sys 下（防止把 FANITO_HWMON_PATH 指向自制的 FIFO/设备目录），
    /// 而不是直接拒绝所有符号链接——那会把最常用的写法判成非法。
    /// </summary>
    private static string? ResolveExplicit(string raw)
    {
        string path = ExpandHome(raw.Trim());
        if (File.Exists(path))
            path = Path.GetDirectoryName(path) ?? path;

        if (!Directory.Exists(path))
            return null;

        if (OperatingSystem.IsLinux())
        {
            var real = ResolveRealDirectory(path);
            if (real is null || !UnixIdentity.IsSysfsPath(real))
                return null;
            path = real;
        }

        if (HasPwm(path))
            return path;

        string? hp = AutoDetectHp(path);
        if (hp is not null)
            return hp;

        foreach (var directory in EnumerateHwmon(path))
        {
            if (HasPwm(directory))
                return directory;
        }

        return null;
    }

    /// <summary>解析目录符号链接的最终目标；不是链接就返回原路径，解析失败返回 null。</summary>
    private static string? ResolveRealDirectory(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (info.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target)
                return target.FullName;

            return info.FullName;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or ArgumentException
                                      or NotSupportedException)
        {
            return null;
        }
    }

    private static string? AutoDetectHp(string root)
    {
        foreach (var directory in EnumerateHwmon(root))
        {
            if (HasPwm(directory) && IsHpName(PwmChannel.ReadHwmonName(directory)))
                return directory;
        }

        return null;
    }

    private static bool HasPwm(string directory)
        => File.Exists(Path.Combine(directory, "pwm1"))
           && File.Exists(Path.Combine(directory, "pwm1_enable"));

    private static bool IsHpName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        string normalized = name.Trim().ToLowerInvariant().Replace('_', '-');
        return normalized is "hp" or "hp-wmi" or "hp-omen" or "hp-omen-wmi" or "omen";
    }

    private static IEnumerable<string> EnumerateHwmon(string root)
    {
        try
        {
            return Directory
                .EnumerateDirectories(root, "hwmon*")
                .OrderBy(HwmonOrder)
                .ThenBy(d => d, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private static int HwmonOrder(string directory)
    {
        string name = Path.GetFileName(directory);
        return name.Length > 5 && int.TryParse(name.AsSpan(5), out int index)
            ? index
            : int.MaxValue;
    }

    private static string? ReadSettingsHwmonPath(AppPaths paths)
    {
        try
        {
            if (!File.Exists(paths.SettingsFile))
                return null;

            // 正式键是 AppSettings.HwmonPath（设置页保存时写出）；FanHwmonPath 是早期手写键。
            // 这里只解析、不调用 AppSettings.Load：后者会把损坏文件改名留档，
            // 那是设置存储的职责，控制器在它之前构造时不能把用户的错误提示抢掉。
            using var document = JsonDocument.Parse(File.ReadAllBytes(paths.SettingsFile));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals("HwmonPath", StringComparison.OrdinalIgnoreCase)
                    && !property.Name.Equals("FanHwmonPath", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (property.Value.ValueKind != JsonValueKind.String)
                    continue;

                string? value = property.Value.GetString()?.Trim();
                if (!string.IsNullOrEmpty(value))
                    return value;
            }
        }
        catch (Exception)
        {
            // 设置文件损坏时按“没指定”处理，继续自动探测。
        }

        return null;
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string ExpandHome(string path)
    {
        if (path != "~" && !path.StartsWith("~/", StringComparison.Ordinal))
            return path;

        string? home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            return path;

        return path.Length <= 1 ? home : Path.Combine(home, path[2..]);
    }

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_paths.StateDir);
            File.AppendAllText(
                _paths.LogFile,
                $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} fan: {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 日志写不进去不影响风扇控制，也不再重试。
        }
    }
}

/// <summary>风扇控制器的对外状态，给 UI / --probe 用。</summary>
public sealed record FanControllerState(
    string Backend,
    string? HwmonDirectory,
    bool ReadOnly,
    string Reason,
    string Note,
    bool Manual,
    int? Enable,
    string? Profile);