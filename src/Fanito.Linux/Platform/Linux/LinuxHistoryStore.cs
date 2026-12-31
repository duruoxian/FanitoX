using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 历史镜像到 AppPaths.HistoryFile（$XDG_STATE_HOME/fanito/thermal-history.json）。
/// 内存按时间裁剪，容量覆盖最快刷新间隔，落盘走 AtomicFile：
/// 同目录临时文件（pid + Guid）→ Flush(flushToDisk) → rename 覆盖 → fsync 目录，权限 0600。
/// 中途被杀掉也不会留下半个 JSON，且两个进程同时落盘也不会争同一个 .tmp。
/// 读盘失败一律吞掉：历史是展示用数据，不能拖垮进程。
/// </summary>
public sealed class LinuxHistoryStore : IHistoryStore
{
    /// <summary>2 = FanValues 的单位随每项 FanValuesArePercent 标记（旧版是 0–100 占空比，没有标记）。</summary>
    private const int HistoryFormatVersion = 2;

    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FileStep = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RunGap = TimeSpan.FromSeconds(10);

    /// <summary>最快 300 ms 刷新时也覆盖完整 1 小时，另留 30 秒余量和端点。</summary>
    public const int DefaultCapacity = 3630 * 1000 / 300 + 1;

    private static readonly JsonSerializerOptions HistoryJson = new()
    {
        Converters = { new FiniteNumber<float>(), new FiniteNumber<double>() },
    };

    // 标量缺测用 null；float[] 的空槽在读回时恢复成 NaN，保留 ID 和下标。
    private sealed class FiniteNumber<T> : JsonConverter<T> where T : struct, IFloatingPointIeee754<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null ? T.NaN : T.CreateTruncating(reader.GetDouble());

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!T.IsFinite(value))
                writer.WriteNullValue();
            else if (value is float single)
                writer.WriteNumberValue(single);
            else
                writer.WriteNumberValue(double.CreateChecked(value));
        }
    }

    private readonly List<HistoryPoint> _points = new();
    // Advancing a head is O(1); removing from the front of a full one-hour List every
    // 300 ms used to shift thousands of references on every sample.
    private int _head;
    private readonly object _sync = new();
    private readonly int _capacity;
    private DateTime _lastSaveErrorUtc = DateTime.MinValue;
    private DateTime _lastSave = DateTime.MinValue;

    public LinuxHistoryStore()
        : this(DefaultPath, DefaultCapacity)
    {
    }

    public LinuxHistoryStore(AppPaths paths)
        : this(paths.HistoryFile, DefaultCapacity)
    {
    }

    /// <summary>path 传 null 表示只保留内存窗口、不落盘，与演示模式的 NullHistoryStore 语义一致。</summary>
    public LinuxHistoryStore(string? path, int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
            capacity = DefaultCapacity;
        _capacity = capacity;
        Path = string.IsNullOrWhiteSpace(path) ? null : path;
        Load();
    }

    /// <summary>与 AppPaths 保持同一个定义，避免出现两套历史路径。</summary>
    public static string DefaultPath => AppPaths.ForCurrentUser().HistoryFile;

    public string? Path { get; }

    public void Add(SensorSnapshot snapshot)
    {
        if (snapshot is null)
            return;

        lock (_sync)
        {
            _points.Add(new HistoryPoint(snapshot));
            Trim(snapshot.Time);
        }
    }

    public void Prefill(IEnumerable<SensorSnapshot> snapshots)
    {
        lock (_sync)
        {
            _points.Clear();
            _head = 0;
            foreach (var snapshot in snapshots.Where(x => x is not null).OrderBy(x => x.Time))
                _points.Add(new HistoryPoint(snapshot));

            if (_points.Count > 0)
                Trim(_points[^1].Time);
        }
    }

    public IReadOnlyList<HistoryPoint> GetWindow(TimeSpan window, DateTime now)
    {
        lock (_sync)
        {
            var since = now - window;
            var result = new List<HistoryPoint>();
            for (int i = _head; i < _points.Count; i++)
                if (_points[i].Time >= since)
                    result.Add(_points[i]);
            return result;
        }
    }

    public void MaybeSave(DateTime now, bool force)
    {
        if (Path is null)
            return;
        if (!force && (now - _lastSave) < SaveInterval)
            return;

        _lastSave = now;
        Save();
    }

    private void Load()
    {
        var path = Path;
        if (path is null)
            return;

        var source = path;
        bool migrated = false;

        try
        {
            if (!File.Exists(path))
            {
                // 0.2.1 之前历史写在 $XDG_DATA_HOME/fanito/history.json；升级后第一次读新路径时
                // 把旧文件读进来并写回新位置，避免用户原有的一小时历史静默消失。
                var legacy = LegacyHistoryPath();
                if (legacy is null || string.Equals(legacy, path, StringComparison.Ordinal) || !File.Exists(legacy))
                    return;

                source = legacy;
                migrated = true;
            }

            var json = File.ReadAllText(source);
            if (string.IsNullOrWhiteSpace(json))
                return;

            var loaded = ReadSamples(json, out bool legacyUnits);
            if (loaded is null || loaded.Count == 0)
                return;

            // 旧版把 pwm 占空比（0–100）写进 FanValues，没有单位/标记字段。无法逐点还原成 rpm，
            // 只能丢掉这些风扇值保留温度曲线；否则 55% 会在 rpm 轴上被画成 55 rpm。
            if (legacyUnits)
            {
                foreach (var sample in loaded)
                    sample.FanValues = Array.Empty<float>();
            }

            var cutoff = DateTime.Now - MaxAge;
            var fresh = new List<SensorSnapshot>(loaded.Count);
            foreach (var sample in loaded)
            {
                if (sample is not null && sample.Time >= cutoff)
                    fresh.Add(sample);
            }

            fresh = KeepLastRun(fresh);

            lock (_sync)
            {
                _points.Clear();
                _head = 0;
                foreach (var sample in fresh)
                    _points.Add(new HistoryPoint(sample));
                if (_points.Count > 0)
                    Trim(_points[^1].Time);
            }

            if ((migrated || legacyUnits) && _points.Count > 0)
                Save();
        }
        catch
        {
            // 旧文件损坏/无权限：当成空历史继续。
        }
    }

    /// <summary>
/// 读历史文件。旧版是裸数组（FanValues 为 pwm 百分比），新版是 { version, samples }；
/// 用 version 判断单位，旧数组没有版本字段时按 1 处理。
/// </summary>
    private static List<SensorSnapshot>? ReadSamples(string json, out bool legacyUnits)
    {
        legacyUnits = false;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            legacyUnits = true;
            return root.Deserialize<List<SensorSnapshot>>(HistoryJson);
        }

        if (root.ValueKind != JsonValueKind.Object || !TryProperty(root, "samples", out var samples))
            return null;

        int version = 1;
        if (TryProperty(root, "version", out var versionElement) && versionElement.TryGetInt32(out int value))
            version = value;

        legacyUnits = version < HistoryFormatVersion;
        return samples.Deserialize<List<SensorSnapshot>>(HistoryJson);
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>旧版本的历史位置（$XDG_DATA_HOME/fanito/history.json）。只用于一次性迁移。</summary>
    private static string? LegacyHistoryPath()
    {
        try
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                return null;

            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(data) || !System.IO.Path.IsPathRooted(data))
                data = System.IO.Path.Combine(home, ".local", "share");

            return System.IO.Path.Combine(data, "fanito", "history.json");
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 图表按序号等距画点，跨运行的旧点不能紧挨新点；只保留最后一个连续段（间隔 &gt; 10s 视为断档）。
    /// </summary>
    private static List<SensorSnapshot> KeepLastRun(List<SensorSnapshot> samples)
    {
        int cut = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i].Time - samples[i - 1].Time > RunGap)
                cut = i;
        }

        return samples.GetRange(cut, samples.Count - cut);
    }

    private void Save()
    {
        var path = Path;
        if (path is null)
            return;

        try
        {
            List<SensorSnapshot> copy;
            lock (_sync)
            {
                copy = Downsample();
            }

            var json = JsonSerializer.Serialize(new
            {
                version = HistoryFormatVersion,
                samples = copy,
            }, HistoryJson);
            // 历史是展示数据，仍然给 0600：同机其他用户没有理由读你的温度曲线。
            AtomicFile.Write(
                path,
                System.Text.Encoding.UTF8.GetBytes(json),
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or NotSupportedException
                                      or ArgumentException
                                      or JsonException
                                      or System.Security.SecurityException)
        {
            var now = DateTime.UtcNow;
            if (now - _lastSaveErrorUtc >= SaveInterval)
            {
                _lastSaveErrorUtc = now;
                Console.Error.WriteLine($"历史保存失败：{e.Message}");
            }
        }
    }

    /// <summary>每个 2 秒桶保留芯片温度最高的整帧，同温时取最新值。</summary>
    private List<SensorSnapshot> Downsample()
    {
        var list = new List<SensorSnapshot>();
        for (int i = _head; i < _points.Count; i++)
        {
            var sample = _points[i].Values;
            if (list.Count == 0 || sample.Time.Ticks / FileStep.Ticks != list[^1].Time.Ticks / FileStep.Ticks)
                list.Add(sample);
            else if (Peak(sample) >= Peak(list[^1]))
                list[^1] = sample;
        }
        return list;

        static float Peak(SensorSnapshot sample)
            => Math.Max(Temperature(sample.ChipTemp), Math.Max(Temperature(sample.CpuTemp), Temperature(sample.GpuTemp)));

        static float Temperature(float? value)
            => value is float temperature && float.IsFinite(temperature) ? temperature : float.NegativeInfinity;
    }

    private void Trim(DateTime now)
    {
        var cutoff = now - MaxAge;
        int next = _head;
        while (next < _points.Count && _points[next].Time < cutoff)
            next++;
        next = Math.Max(next, _points.Count - _capacity);
        while (_head < next)
            _points[_head++] = null!; // Release expired snapshots immediately.

        // Compact in batches, retaining the same time window and capacity bound.
        if (_head >= 512 || _head == _points.Count)
        {
            _points.RemoveRange(0, _head);
            _head = 0;
        }
    }
}
