using System.Text.Json;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 历史镜像到 AppPaths.HistoryFile（$XDG_STATE_HOME/fanito/thermal-history.json）。
/// 内存里只保留最近 N 个采样点（默认 1800 = 1 小时 @ 2 秒），落盘走 AtomicFile：
/// 同目录临时文件（pid + Guid）→ Flush(flushToDisk) → rename 覆盖 → fsync 目录，权限 0600。
/// 中途被杀掉也不会留下半个 JSON，且两个进程同时落盘也不会争同一个 .tmp。
/// 读盘失败一律吞掉：历史是展示用数据，不能拖垮进程。
/// </summary>
public sealed class LinuxHistoryStore : IHistoryStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FileStep = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RunGap = TimeSpan.FromSeconds(10);

    /// <summary>1 小时 @ 2 秒采样。</summary>
    public const int DefaultCapacity = 1800;

    private readonly List<HistoryPoint> _points = new();
    private readonly object _sync = new();
    private readonly int _capacity;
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
            return _points.Where(x => x.Time >= since).ToList();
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

        try
        {
            if (!File.Exists(path))
                return;

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return;

            var loaded = JsonSerializer.Deserialize<List<SensorSnapshot>>(json);
            if (loaded is null || loaded.Count == 0)
                return;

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
                foreach (var sample in fresh)
                    _points.Add(new HistoryPoint(sample));
                if (_points.Count > 0)
                    Trim(_points[^1].Time);
            }
        }
        catch
        {
            // 旧文件损坏/无权限：当成空历史继续。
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

            var json = JsonSerializer.Serialize(copy);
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
                                      or System.Security.SecurityException)
        {
            // 历史落盘失败不影响采集与控制。
        }
    }

    /// <summary>落盘前按 2s 抽稀，和 Windows 版的 FileStep 一致。</summary>
    private List<SensorSnapshot> Downsample()
    {
        var list = new List<SensorSnapshot>(_points.Count);
        var last = DateTime.MinValue;
        foreach (var point in _points)
        {
            if (list.Count == 0 || point.Time - last >= FileStep)
            {
                list.Add(point.Values);
                last = point.Time;
            }
        }

        return list;
    }

    private void Trim(DateTime now)
    {
        var cutoff = now - MaxAge;
        int drop = 0;
        while (drop < _points.Count && _points[drop].Time < cutoff)
            drop++;
        if (drop > 0)
            _points.RemoveRange(0, drop);

        if (_points.Count > _capacity)
            _points.RemoveRange(0, _points.Count - _capacity);
    }
}