namespace Fanito.Core;

/// <summary>
/// 历史曲线上的一个点：时间戳 + 该时刻的整条快照。
/// 图表按序号等距画点，所以 Time 必须与快照自身的 Time 一致，跨运行的旧点由历史存储裁掉。
/// </summary>
public sealed record HistoryPoint(DateTime Time, SensorSnapshot Values)
{
    public HistoryPoint(SensorSnapshot values)
        : this(values.Time, values)
    {
    }
}