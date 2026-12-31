using System.Globalization;
using System.Text.Json;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// Linux 风扇控制。优先使用 HP hwmon（name 为 hp / hp-wmi / hp-omen）暴露的
/// pwm1_enable + pwmN，按 Windows 版的 Auto/Quiet/Balanced/Strong/Manual 档位写占空比；
/// 没有可写 pwm 时退回 /sys/firmware/acpi/platform_profile 的 quiet/balanced/performance。
///
/// 只交还本实例接管的 enable / 固件策略。写入后读回确认，失败保留交还责任。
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
    private readonly List<IPwmChannel> _channels = new();
    private readonly List<string> _notes = new();

    private IProfileChannel? _profile;
    private string _backend = "none";
    private string? _configuredPath;
    private string? _hwmonReadOnlyReason;
    private string? _profileReadOnlyReason;
    private bool _profileUsedForWrite;
    private bool _profileApplied;
    // 多路 pwm 可能共享同一个 enable，读到手动不等于本进程持有它。
    private readonly Dictionary<string, IPwmChannel> _owned = new();
    private readonly TimeProvider _clock = TimeProvider.System;
    private bool _releasePending;
    private bool _unsafe;
    private int _coolFrames;
    private DateTimeOffset? _lastSample;
    private int? _appliedPercent;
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

    internal LinuxFanController(AppPaths paths, IEnumerable<IPwmChannel> channels,
                                IProfileChannel? profile, TimeProvider clock)
    {
        Paths = _paths = paths;
        _clock = clock;
        _channels.AddRange(channels);
        _profile = profile;
        SelectBackend();
    }

    public AppPaths Paths { get; }
    public int? Percent { get { lock (_sync) return _appliedPercent; } }
    public bool IsProtected { get { lock (_sync) return _unsafe && _owned.Count > 0; } }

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

                foreach (var channel in _channels)
                {
                    var reading = channel.Read();

                    fans.Add(new FanState(
                        channel.Id,
                        channel.DisplayName,
                        reading.Rpm,
                        reading.Percent,
                        HasWritableHwmon() && !_profileApplied,
                        reading.Enable == PwmChannel.EnableManual));
                }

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
                        null,
                        writable && _profile.CanWrite,
                        false));
                }

                return fans;
            }
        }, cancellationToken);
    }

    public Task<FanControlResult> ApplyModeAsync(FanMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
            return Task.FromResult(ApplyLocked(mode, _manualPercent));
    }

    public Task<FanControlResult> SetPercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
            return Task.FromResult(ApplyLocked(FanMode.Manual, Math.Clamp(percent, QuietPercent, 100)));
    }

    public Task<FanControlResult> ReleaseAsync(CancellationToken cancellationToken = default)
        => ApplyModeAsync(FanMode.Auto, cancellationToken);

    private FanControlResult ApplyLocked(FanMode mode, int manualPercent)
    {
        if (_disposed || !Enum.IsDefined(mode))
            return new(mode, _mode, _appliedPercent, [], "控制器已关闭或档位无效");
        if (mode == FanMode.Auto)
            return ReleaseCore();
        if (_releasePending)
            return new(mode, _mode, null, [], "上次交还未确认，请先重试自动档");

        ReProbeWritable();
        if (_profileApplied || (_owned.Count == 0 && !HasWritableHwmon() && _profile is { CanWrite: true }))
            return ApplyProfile(mode);

        if (_channels.Count == 0)
            return new(mode, _mode, null, [], CurrentReadOnlyReasonLocked() ?? "找不到可写风扇");

        if (Expired())
            Protect();
        int percent = _unsafe ? 100 : mode == FanMode.Manual ? manualPercent : ModePercent(mode);
        var results = new List<FanChannelResult>();
        int raw = PwmChannel.ScalePercent(percent);
        // 共用 enable 的设备必须全部可写，否则不能只接管一半。
        if (_channels.Any(c => !c.CanControl))
        {
            foreach (var c in _channels)
                results.Add(new(c.Id, false, c.CanControl ? "已取消联动" : "通道不可写"));
            return RollBack(mode, results, "PWM 通道不可写，请检查 udev 权限");
        }

        foreach (var channel in _channels)
        {
            string? error = null;
            if (!_owned.ContainsKey(channel.EnablePath) || channel.ReadEnable() != PwmChannel.EnableManual)
            {
                if (!channel.TryWriteEnable(PwmChannel.EnableManual, out error))
                    error ??= "接管失败";
                else
                    _owned[channel.EnablePath] = channel;
            }
            if (error is null)
            {
                if (!channel.TryWritePwm(raw, out error))
                    error ??= "写入失败";
                else if (channel.Read() is not { Enable: PwmChannel.EnableManual, Raw: int value } || value != raw)
                    error = "写入后读回不一致";
            }
            results.Add(new(channel.Id, error is null, error));
            if (error is not null)
            {
                foreach (var skipped in _channels.Skip(results.Count))
                    results.Add(new(skipped.Id, false, "已取消联动"));
                return RollBack(mode, results, $"{channel.Id}：{error}");
            }
        }

        _backend = "hwmon";
        _profileUsedForWrite = false;
        _mode = mode;
        _manualPercent = manualPercent;
        _appliedPercent = percent;
        return new(mode, mode, percent, results);
    }

    private FanControlResult RollBack(FanMode mode, List<FanChannelResult> results, string error)
    {
        var release = ReleaseCore();
        if (!release.Success)
            error += "；" + release.Error;
        SetHwmonReadOnly(error);
        return new(mode, _mode, null, results, error);
    }

    private bool Expired()
        => _lastSample is not { } time || (_clock.GetUtcNow() - time).TotalSeconds is < 0 or >= 10;

    private void Protect()
    {
        _unsafe = true;
        _coolFrames = 0;
    }

    public void ObserveTemperature(float? chipTemp, DateTimeOffset sampledAt)
    {
        lock (_sync)
        {
            if (_disposed) return;
            bool gap = _lastSample.HasValue && Expired();
            bool newer = !_lastSample.HasValue || sampledAt > _lastSample;
            _lastSample = sampledAt;
            if (gap) Protect();
            if (!newer || Expired() || chipTemp is not (> 0 and < 95))
                Protect();
            else if (_unsafe)
            {
                _coolFrames = chipTemp <= 90 ? _coolFrames + 1 : 0;
                if (_coolFrames >= 2) _unsafe = false;
            }
            EnforceLocked();
        }
    }

    public void CheckFreshness()
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (Expired()) Protect();
            EnforceLocked();
        }
    }

    private void EnforceLocked()
    {
        if (_releasePending)
        {
            ReleaseCore();
            return;
        }
        // Auto 和 platform_profile 保留固件调速权。
        if (_owned.Count == 0) return;
        int target = _unsafe ? 100 : _mode == FanMode.Manual ? _manualPercent : ModePercent(_mode);
        int raw = PwmChannel.ScalePercent(target);
        if (_appliedPercent != target || _channels.Any(c =>
                c.Read() is not { Enable: PwmChannel.EnableManual, Raw: int value } || value != raw))
            ApplyLocked(_mode, _manualPercent);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            try
            {
                ReleaseCore();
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
        SelectBackend();
    }

    private void SelectBackend()
    {
        if (_channels.Count > 0)
        {
            int writable = _channels.Count(c => c.CanControl);
            _notes.Add($"{_channels.Count} 路风扇，{writable} 路可写");

            if (writable < _channels.Count && _profile is { CanWrite: true })
            {
                _backend = "platform_profile";
                _profileUsedForWrite = true;
                _notes.Add("pwm 不可写，改用 platform_profile 兜底");
            }
            else if (writable < _channels.Count)
            {
                SetHwmonReadOnly(
                    $"只读：{_channels[0].Directory} 存在不可写的 PWM 或 enable，需要 udev 规则或 root");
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
        => _hwmonReadOnlyReason is null && _channels.Count > 0 && _channels.All(c => c.CanControl);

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
        return _channels.Any(c => c.ReadEnable() == PwmChannel.EnableManual);
    }

    private FanControlResult ReleaseCore()
    {
        var results = new List<FanChannelResult>();
        foreach (var (path, channel) in _owned.ToArray())
        {
            bool ok = channel.TryWriteEnable(PwmChannel.EnableAutomatic, out string? error)
                && channel.ReadEnable() == PwmChannel.EnableAutomatic;
            if (ok) _owned.Remove(path);
            foreach (var c in _channels.Where(c => c.EnablePath == path))
                results.Add(new(c.Id, ok, ok ? null : error ?? "交还后读回不一致"));
        }

        if (_profileApplied && _profile is not null)
        {
            string? original = _profile.PreferredReleaseProfile();
            bool ok = _profile.TryWrite(original, out string? error) && _profile.CurrentProfile == original;
            if (ok) _profileApplied = false;
            results.Add(new(ProfilePath, ok, ok ? null : error ?? "恢复固件策略后读回不一致"));
        }

        _appliedPercent = null;
        _releasePending = _owned.Count > 0 || _profileApplied;
        if (_releasePending)
        {
            string reason = "交还失败：" + string.Join("；", results.Where(r => !r.Success).Select(r => r.Id + " " + r.Error));
            if (_profileApplied) SetProfileReadOnly(reason);
            else
            {
                // 交还被拒且温度异常时，仍尝试拉高尚在手动的各路；保持交还待重试状态。
                if (_unsafe)
                {
                    foreach (var channel in _channels.Where(c => _owned.ContainsKey(c.EnablePath)))
                    {
                        if (channel.ReadEnable() == PwmChannel.EnableManual &&
                            channel.Read().Raw != PwmChannel.Maximum &&
                            !channel.TryWritePwm(PwmChannel.Maximum, out var error))
                            reason += $"；{channel.Id} 满速请求失败：{error}";
                    }
                }
                SetHwmonReadOnly(reason);
            }
            return new(FanMode.Auto, _mode, null, results, reason);
        }
        if (results.Count != 0)
            ReProbeWritable();
        _mode = FanMode.Auto;
        return new(FanMode.Auto, _mode, null, results);
    }

    private FanControlResult ApplyProfile(FanMode mode)
    {
        var profile = _profile!;
        string? target = mode switch
        {
            FanMode.Quiet => profile.Pick("quiet", "low-power"),
            FanMode.Balanced => "balanced",
            FanMode.Strong => "performance",
            _ => null
        };
        if (target is null || (mode == FanMode.Quiet && target is not ("quiet" or "low-power"))
            || profile.Pick(target) != target)
            return new(mode, _mode, null, [], "固件策略不支持此档位或手动百分比");

        if (!profile.TryWrite(target, out string? error))
        {
            string reason = error ?? "固件策略写入失败";
            SetProfileReadOnly(reason);
            return new(mode, _mode, null, [new(ProfilePath, false, reason)], reason);
        }
        _profileApplied = true;
        _profileUsedForWrite = true;
        _backend = "platform_profile";
        if (profile.CurrentProfile != target)
        {
            var release = ReleaseCore();
            string reason = "固件策略读回不一致" + release.Error;
            return new(mode, _mode, null, [new(ProfilePath, false, reason)], reason);
        }
        _mode = mode;
        return new(mode, mode, null, [new(ProfilePath, true)]);
    }

    private static int ModePercent(FanMode mode) => mode switch
    {
        FanMode.Quiet => QuietPercent,
        FanMode.Balanced => BalancedPercent,
        FanMode.Strong => StrongPercent,
        FanMode.Manual => DefaultManualPercent,
        _ => BalancedPercent,
    };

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