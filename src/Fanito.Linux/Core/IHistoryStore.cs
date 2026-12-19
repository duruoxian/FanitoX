namespace Fanito.Core;

/// <summary>
/// 最近一小时的历史：内存环形窗口 + 定期镜像到磁盘。
/// 演示模式传 null 路径，全部方法退化为内存内行为、不落盘。
/// </summary>
public interface IHistoryStore
{
    /// <summary>镜像文件路径；null 表示不落盘。</summary>
    string? Path { get; }

    void Add(SensorSnapshot snapshot);

    void Prefill(IEnumerable<SensorSnapshot> snapshots);

    IReadOnlyList<HistoryPoint> GetWindow(TimeSpan window, DateTime now);

    void MaybeSave(DateTime now, bool force);
}