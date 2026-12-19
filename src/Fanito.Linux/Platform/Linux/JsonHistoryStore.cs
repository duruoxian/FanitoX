using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 历史镜像到 $XDG_STATE_HOME/fanito/thermal-history.json。
/// 骨架阶段只声明边界；1h 窗口、60s 落盘、2s 抽稀、10s 断档裁剪由硬件后端照搬。
/// </summary>
public sealed class JsonHistoryStore : IHistoryStore
{
    public JsonHistoryStore(AppPaths paths) => Path = paths.HistoryFile;

    public string? Path { get; }

    public void Add(SensorSnapshot snapshot)
        => throw new NotImplementedException("历史存储尚未实现。");

    public void Prefill(IEnumerable<SensorSnapshot> snapshots)
        => throw new NotImplementedException("历史存储尚未实现。");

    public IReadOnlyList<HistoryPoint> GetWindow(TimeSpan window, DateTime now)
        => throw new NotImplementedException("历史存储尚未实现。");

    public void MaybeSave(DateTime now, bool force)
        => throw new NotImplementedException("历史存储尚未实现。");
}