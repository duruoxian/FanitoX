namespace Fanito.UI.Charts;

/// <summary>
/// 一条曲线：名字、按时间顺序的读数（null 表示这一刻没有读数、线要断开），以及配色槽位。
///
/// 颜色不放在这里：主题只提供 SeriesTemp / SeriesFan 两个系列色，槽位由
/// <see cref="SeriesPalette"/> 在绘制时从这两个资源色派生，换主题时不用重建曲线数据。
/// </summary>
public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, int Slot = 0);