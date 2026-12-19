using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 兼容外壳：历史实现是 <see cref="LinuxHistoryStore"/>（1h 窗口、60s 落盘、2s 抽稀、
/// 10s 断档裁剪、AtomicFile 原子写）。组合根直接使用 LinuxHistoryStore。
/// </summary>
public sealed class JsonHistoryStore : IHistoryStore
{
    private readonly LinuxHistoryStore _inner;

    public JsonHistoryStore(AppPaths paths) => _inner = new LinuxHistoryStore(paths);

    public JsonHistoryStore(string? path) => _inner = new LinuxHistoryStore(path);

    public string? Path => _inner.Path;

    public void Add(SensorSnapshot snapshot) => _inner.Add(snapshot);

    public void Prefill(IEnumerable<SensorSnapshot> snapshots) => _inner.Prefill(snapshots);

    public IReadOnlyList<HistoryPoint> GetWindow(TimeSpan window, DateTime now)
        => _inner.GetWindow(window, now);

    public void MaybeSave(DateTime now, bool force) => _inner.MaybeSave(now, force);
}