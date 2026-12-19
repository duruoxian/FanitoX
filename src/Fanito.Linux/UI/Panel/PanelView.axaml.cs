using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Fanito.Core;
using Fanito.UI.Charts;

namespace Fanito.UI.Panel;

/// <summary>
/// 托盘弹出的面板。行为照 Windows 版 PanelWindow：
///
/// 一栏 396 DIP、两栏 620 DIP、列间距 12 DIP；四档布局按"内容装得下"从大到小挑，
/// 高度不够时先把温度图压矮（146 → 118 → 100），再并成两栏；面板高度不超过工作区，
/// 够高时内容正好等于面板高度、ScrollViewer 不出滚动条。
///
/// 这里只管内容：窗口的显示/隐藏/定位由宿主（Chrome）负责，宿主拿到
/// <see cref="NaturalHeight"/> 就能按工作区选档并定高。
/// </summary>
public partial class PanelView : UserControl
{
    public const double NarrowWidth = 396;
    public const double WideWidth = 620;
    public const double ColumnGapWidth = 12;

    /// <summary>内容左右外边距合计（16 + 16）。两栏时每栏宽度由此算。</summary>
    private const double ContentMargin = 32;

    /// <summary>一档布局：是否两栏、两块图表的高度、折叠时显示几行进程。</summary>
    public readonly record struct PanelLayout(bool TwoColumns, double TempChart, double FanChart, int TopApps)
    {
        public double Width => TwoColumns ? WideWidth : NarrowWidth;

        public string Describe()
            => $"{(TwoColumns ? "two columns" : "one column")}, charts {TempChart:0}/{FanChart:0} DIP, {TopApps} app rows";
    }

    /// <summary>
    /// 从最宽松到最紧凑。两栏一档总在最后：它是"再矮就只能滚动"之前的最后一步。
    /// </summary>
    public static readonly PanelLayout[] Layouts =
    {
        // 进程行数与 Windows 版 PanelWindow.Layouts 一致：内容高度按同一份行距/卡片高/边距对齐。
        new(false, 146, 44, 3),
        new(false, 118, 40, 3),
        new(false, 100, 34, 2),
        new(true, 146, 44, 3),
    };

    private int _cardColumns = 3;
    private readonly List<FanCardView> _rows = new();
    private readonly List<StatCard> _cards = new();
    private readonly List<(Control Section, double Gap)> _mainOrder = new();
    private readonly List<(Control Section, double Gap)> _sideOrder = new();

    private IReadOnlyList<HistoryPoint> _window = Array.Empty<HistoryPoint>();
    private IReadOnlyList<FanState> _rowFans = Array.Empty<FanState>();
    private Snapshot _snapshot = new();
    private PanelLayout _layout;
    private int _layoutIndex;
    private TimeSpan _range = TimeSpan.FromMinutes(30);
    private bool _syncing;
    private bool _initialized;
    private bool _topExpanded;

    public PanelView()
    {
        InitializeComponent();

        _cards.AddRange(new[] { CardCpu, CardMem, CardGpu, CardNet, CardDisk, CardPower });
        CardCpu.Title = "CPU";
        CardCpu.Slot = 0;
        CardMem.Title = "内存";
        CardMem.Slot = 3;
        CardGpu.Title = "GPU";
        CardGpu.Slot = 1;
        CardNet.Title = "网络";
        CardNet.UseFanSeriesPalette();
        CardDisk.Title = "存储";
        CardDisk.Slot = 2;
        CardPower.Title = "电源";
        CardPower.Slot = 1;

        HoverInfo.Text = DefaultHoverHint;

        Chart.PointerMoved += OnChartPointerMoved;
        Chart.PointerExited += (_, _) => ResetHover();

        SettingsButton.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        QuitButton.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        TopAppsToggle.Click += OnTopAppsToggle;

        WireMode(ModeAuto, FanMode.Auto);
        WireMode(ModeQuiet, FanMode.Quiet);
        WireMode(ModeBalanced, FanMode.Balanced);
        WireMode(ModeStrong, FanMode.Strong);
        WireMode(ModeManual, FanMode.Manual);

        WireRange(Range10, 10);
        WireRange(Range30, 30);
        WireRange(Range60, 60);

        ApplyLayout(0);
        _initialized = true;
    }

    public const string DefaultHoverHint = "悬停曲线查看当时的读数";

    // ---- 宿主注入的状态 ------------------------------------------------------------------------------------

    /// <summary>演示数据：标题下的状态行会说明这不是本机读数。</summary>
    public bool IsDemo { get; set; }

    public bool Fahrenheit { get; set; }

    /// <summary>采集后端报告的错误；非空时显示错误条。</summary>
    public string? SensorError { get; set; }

    /// <summary>风扇相关的备注（如"风扇由固件管理，只能监控"）。</summary>
    public string? FanNote { get; set; }

    public FanMode Mode { get; set; } = FanMode.Auto;

    /// <summary>设置里被隐藏的统计块：cpu / memory / gpu / network / storage / power。</summary>
    public IReadOnlyList<string> HiddenBlocks { get; set; } = Array.Empty<string>();

    public IReadOnlyDictionary<string, float> ManualSpeeds { get; set; } = new Dictionary<string, float>();

    /// <summary>当前模式下每路风扇的目标百分比（画在转速条上的竖线）。</summary>
    public IReadOnlyDictionary<string, float> FanTargets { get; set; } = new Dictionary<string, float>();

    /// <summary>用户点了某个档位。</summary>
    public event Action<FanMode>? ModeRequested;

    /// <summary>手动档滑块被拖动。</summary>
    public event Action<string, float>? ManualSpeedRequested;

    /// <summary>时间范围换了，宿主应当重新取一次窗口并调用 <see cref="Update(Snapshot, IReadOnlyList{HistoryPoint})"/>。</summary>
    public event Action<int>? RangeChanged;

    public event EventHandler? SettingsRequested;

    public event EventHandler? QuitRequested;

    /// <summary>内容自然高度变了（风扇出现、进程行数变化……），宿主可以据此重新贴合工作区。</summary>
    public event EventHandler? ContentHeightChanged;

    public int RangeMinutes => (int)_range.TotalMinutes;

    public PanelLayout CurrentLayout => _layout;

    public int CurrentLayoutIndex => _layoutIndex;

    public IReadOnlyList<HistoryPoint> Window => _window;


    // ---- 布局 ----------------------------------------------------------------------------------------------

    /// <summary>
    /// 内容在 <paramref name="width"/> 宽下、不滚动时需要的总高度（含 12+12 上下外边距）。
    /// </summary>
    public double NaturalHeight(double width)
    {
        // 量整块面板（内容 + 固定页脚），与 Windows 版量 LayoutRoot 的口径一致。
        return MeasureHeight(PanelRoot, width);
    }

    /// <summary>第一个装得下 <paramref name="height"/> 的档位；都装不下就用最紧凑的一档。</summary>
    public int ChooseLayout(double maxHeight)
    {
        int chosen = 0;
        for (int i = 0; i < Layouts.Length; i++)
        {
            chosen = i;
            ApplyLayout(i);
            if (NaturalHeight(Layouts[i].Width) <= maxHeight - 0.5)
                break;
        }

        return chosen;
    }

    public void ApplyLayout(int index)
    {
        _layoutIndex = Math.Clamp(index, 0, Layouts.Length - 1);
        ApplyLayout(Layouts[_layoutIndex]);
    }

    public void ApplyLayout(PanelLayout layout)
    {
        bool rebuildRows = layout.TopApps != _layout.TopApps || layout.TwoColumns != _layout.TwoColumns;
        _layout = layout;
        Chart.Height = layout.TempChart;
        FanChart.Height = layout.FanChart;

        // 进程行数要在两栏互相测量之前就定下来，否则量出来的高度是旧行数的。
        if (rebuildRows)
            UpdateTopApps(_snapshot);

        ArrangeColumns(layout.TwoColumns);
    }

    private void ArrangeColumns(bool twoColumns)
    {
        // 两栏都先清空：卡片只有先脱离原来的父级，才能挪到另一栏。
        MainColumn.Children.Clear();
        SideStack.Children.Clear();

        if (twoColumns)
        {
            Stack(SideStack, _sideOrder, (FansSection, 0), (Cards, 10));
            Stack(MainColumn, _mainOrder, (TempChartCard, 0), (FanChartSection, 8), (TopAppsSection, 8));
        }
        else
        {
            Stack(MainColumn, _mainOrder, (TempChartCard, 0), (FanChartSection, 8), (FansSection, 10), (Cards, 4), (TopAppsSection, 8));
            Stack(SideStack, _sideOrder);
        }

        // 侧栏要先可见再测量：隐藏的元素量出来是 0。
        ColumnsGrid.ColumnDefinitions[1].Width = new GridLength(twoColumns ? ColumnGapWidth : 0);
        ColumnsGrid.ColumnDefinitions[2].Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SideStack.IsVisible = twoColumns;
        _cardColumns = twoColumns ? 2 : 3;

        LayoutCardMargins();
        ApplyGaps();

        if (twoColumns)
        {
            // 两栏高度差由温度图吸收，左右两条底边才对得齐。
            double column = (WideWidth - ContentMargin - ColumnGapWidth) / 2;
            double side = MeasureHeight(SideStack, column), main = MeasureHeight(MainColumn, column);
            if (side > main)
                Chart.Height += side - main;
        }
    }

    private static void Stack(StackPanel column, List<(Control Section, double Gap)> order, params (Control Section, double Gap)[] sections)
    {
        order.Clear();
        order.AddRange(sections);
        column.Children.Clear();
        foreach (var (section, _) in sections)
            column.Children.Add(section);
    }

    /// <summary>间距挂在每个区块的上边距上；隐藏的区块不参与，免得留下空洞。</summary>
    private void ApplyGaps()
    {
        foreach (var order in new[] { _mainOrder, _sideOrder })
        {
            bool first = true;
            foreach (var (section, gap) in order)
            {
                section.Margin = new Thickness(0, first ? 0 : gap, 0, 0);
                if (section.IsVisible)
                    first = false;
            }
        }
    }

    /// <summary>
    /// 把可见的统计卡放进严格等宽的列。8 DIP 间隔是独立的固定列，不挂在卡片右边距上：
    /// 用右边距时最后一列的卡片会比前面几列宽 8 DIP（396 下量到 112/112/120）。
    /// </summary>
    private void LayoutCardMargins()
    {
        var visible = _cards.Where(card => card.IsVisible).ToList();
        int columns = Math.Max(1, _cardColumns);
        int rows = (visible.Count + columns - 1) / columns;

        // 形状没变就不重建：Update 每秒都会调用这里。
        int expectedColumns = columns * 2 - 1;
        int expectedRows = Math.Max(1, rows);
        if (Cards.ColumnDefinitions.Count != expectedColumns || Cards.RowDefinitions.Count != expectedRows)
        {
            Cards.ColumnDefinitions.Clear();
            Cards.RowDefinitions.Clear();
            for (int row = 0; row < expectedRows; row++)
                Cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int column = 0; column < columns; column++)
            {
                if (column > 0)
                    Cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                Cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
        }

        for (int i = 0; i < visible.Count; i++)
        {
            int row = i / columns, column = i % columns;
            Grid.SetRow(visible[i], row);
            Grid.SetColumn(visible[i], column * 2);
            visible[i].Margin = new Thickness(0, row == 0 ? 0 : 8, 0, 0);
        }

        // 所有块都被隐藏时网格本身要收起来，否则它的间距会留成一条空白带。
        Cards.IsVisible = visible.Count > 0;
    }

    /// <summary>
    /// 元素在该宽度下需要的高度。先作废测量再量：布局管理器可能刚按旧约束量过，
    /// 同一个约束直接返回缓存值。
    /// </summary>
    private static double MeasureHeight(Control element, double width)
    {
        element.InvalidateMeasure();
        // 同一个约束连续量两次，第二次会被 Avalonia 当缓存直接返回旧值：
        // 先用相邻宽度破掉缓存，再按真实宽度量。
        element.Measure(new Size(width + 0.5, double.PositiveInfinity));
        element.Measure(new Size(width, double.PositiveInfinity));
        return Math.Ceiling(element.DesiredSize.Height);
    }

    // ---- 交互 ----------------------------------------------------------------------------------------------

    private void WireMode(RadioButton radio, FanMode mode)
    {
        radio.IsCheckedChanged += (_, _) =>
        {
            if (!_initialized || _syncing || radio.IsChecked != true)
                return;
            Mode = mode;
            ModeRequested?.Invoke(mode);
        };
    }

    private void WireRange(RadioButton radio, int minutes)
    {
        radio.IsCheckedChanged += (_, _) =>
        {
            if (!_initialized || radio.IsChecked != true)
                return;
            _range = TimeSpan.FromMinutes(minutes);
            Chart.HoverIndex = -1;
            RangeChanged?.Invoke(minutes);
        };
    }

    private void OnChartPointerMoved(object? sender, PointerEventArgs e)
    {
        var position = e.GetPosition(Chart);
        int index = Chart.IndexAt(position.X);
        if (index < 0 || index >= _window.Count)
        {
            Chart.HoverIndex = -1;
            return;
        }

        Chart.HoverIndex = index;
        HoverInfo.Text = DescribeHover(_window[index]);
    }

    private void ResetHover()
    {
        Chart.HoverIndex = -1;
        HoverInfo.Text = DefaultHoverHint;
    }

    private string DescribeHover(HistoryPoint point)
    {
        var sample = point.Values;
        var parts = new List<string> { point.Time.ToString("HH:mm:ss", CultureInfo.CurrentCulture) };
        if (sample.CpuTemp is float cpu)
            parts.Add("CPU " + PanelFormat.Temp(cpu, Fahrenheit));
        if (sample.GpuTemp is float gpu)
            parts.Add("GPU " + PanelFormat.Temp(gpu, Fahrenheit));
        if (sample.SsdTemp is float ssd)
            parts.Add("SSD " + PanelFormat.Temp(ssd, Fahrenheit));
        if (sample.BatteryTemp is float battery)
            parts.Add("电池 " + PanelFormat.Temp(battery, Fahrenheit));

        // 有转速的通道写 rpm，只有 pwm 的通道按标记写 %。
        var speeds = new List<string>();
        for (int i = 0; i < sample.FanValues.Length; i++)
        {
            float value = sample.FanValues[i];
            if (float.IsNaN(value))
                continue;

            bool percent = i < sample.FanValuesArePercent.Length && sample.FanValuesArePercent[i];
            speeds.Add(value.ToString("0") + (percent ? "%" : " rpm"));
        }

        if (speeds.Count > 0)
            parts.Add("风扇 " + string.Join(" / ", speeds));

        return string.Join("   ", parts);
    }

    private void OnTopAppsToggle(object? sender, EventArgs e)
    {
        _topExpanded = !_topExpanded;
        UpdateTopApps(_snapshot);
        ApplyGaps();
        ContentHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncMode()
    {
        _syncing = true;
        ModeAuto.IsChecked = Mode == FanMode.Auto;
        ModeQuiet.IsChecked = Mode == FanMode.Quiet;
        ModeBalanced.IsChecked = Mode == FanMode.Balanced;
        ModeStrong.IsChecked = Mode == FanMode.Strong;
        ModeManual.IsChecked = Mode == FanMode.Manual;
        _syncing = false;
    }

    // ---- 刷新 ----------------------------------------------------------------------------------------------

    public void Update(Snapshot snapshot) => Update(snapshot, _window);

    public void Update(Snapshot snapshot, IReadOnlyList<HistoryPoint> window)
    {
        _snapshot = snapshot;
        _window = window;

        var sample = snapshot.Sample;
        bool controllable = snapshot.HasControllableFan;
        ModeBar.IsEnabled = controllable;
        ModeBar.Opacity = controllable ? 1.0 : 0.45;

        string note = IsDemo
            ? "演示数据，不是这台电脑的真实读数"
            : FanNote ?? (controllable ? "" : "风扇由固件管理，只能监控");

        // 状态只占一行：第一句之后的内容进 tooltip。
        int sentenceEnd = note.IndexOf('。');
        HeaderNote.Text = sentenceEnd >= 0 ? note[..sentenceEnd] : note;
        ToolTip.SetTip(HeaderNote, sentenceEnd >= 0 && sentenceEnd + 1 < note.Length ? note : null);
        HeaderNote.IsVisible = HeaderNote.Text.Length > 0;

        bool showError = SensorError is not null;
        ErrorNote.IsVisible = showError;
        if (showError)
            ErrorNoteText.Text = SensorError!;

        SyncMode();

        bool cpuOk = sample.CpuTemp.HasValue, gpuOk = sample.GpuTemp.HasValue;
        ChipTitle.Text = cpuOk && gpuOk ? "CPU·GPU" : cpuOk ? "CPU" : gpuOk ? "GPU" : "芯片";
        TempValue.Text = PanelFormat.Temp(sample.ChipTemp, Fahrenheit);

        float peak = float.MinValue;
        foreach (var point in _window)
        {
            if (point.Values.ChipTemp is float c && c > peak)
                peak = c;
        }

        TempMax.Text = peak > float.MinValue ? $"最高 {PanelFormat.Temp(peak, Fahrenheit)}" : "最高 —";

        var series = new List<ChartSeries>(4);
        AddSeries(series, 0, LegendCpu, "CPU", cpuOk, x => x.CpuTemp);
        AddSeries(series, 1, LegendGpu, "GPU", gpuOk, x => x.GpuTemp);
        AddSeries(series, 2, LegendSsd, "SSD", sample.SsdTemp.HasValue, x => x.SsdTemp);
        AddSeries(series, 3, LegendBattery, "电池", sample.BatteryTemp.HasValue, x => x.BatteryTemp);
        Chart.MinY = Fahrenheit ? 86 : 30;
        Chart.MaxY = Fahrenheit ? 212 : 100;
        Chart.Series = series;

        UpdateFans(snapshot);
        UpdateCards(snapshot);
        UpdateTopApps(snapshot);

        // 内容变了高度也就变了（风扇出现、卡片多一行小字），两栏的高度差要重算一遍：
        // ApplyLayout 会把图表高度复位再按新的两栏高度重新拉平。
        ApplyLayout(_layout);
        ContentHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddSeries(List<ChartSeries> series, int slot, Control legend, string label, bool has, Func<SensorSnapshot, float?> getter)
    {
        legend.IsVisible = has;
        if (!has)
            return;

        series.Add(new ChartSeries(
            label,
            _window
                .Select(point => getter(point.Values) is float value ? (double?)PanelFormat.ToDisplayTemp(value, Fahrenheit) : null)
                .ToList(),
            slot));
    }

    /// <summary>该路风扇在当前窗口里有没有可画的点。</summary>
    private bool HasHistoryValue(int index)
        => _window.Any(point => index < point.Values.FanValues.Length && float.IsFinite(point.Values.FanValues[index]));

    /// <summary>窗口里某一路的读数；没有或 NaN 给 0，只用于求轴上限。</summary>
    private static double ValueAt(HistoryPoint point, int index)
        => index < point.Values.FanValues.Length && float.IsFinite(point.Values.FanValues[index])
            ? point.Values.FanValues[index]
            : 0;

    private void UpdateFans(Snapshot snapshot)
    {
        var allFans = snapshot.Fans.Select((fan, index) => (Fan: fan, Index: index)).ToList();
        bool hasRpm = allFans.Any(x => x.Fan.Rpm.HasValue);

        // 有转速就按 rpm 画；整机没有任何 fanN_input（只有 pwm）时退回旧的 0–100 百分比图，
        // 免得这类机型在升级后整块风扇历史消失。
        var chartFans = hasRpm
            ? allFans.Where(x => x.Fan.Rpm.HasValue).ToList()
            : allFans.Where(x => x.Fan.Percent.HasValue || HasHistoryValue(x.Index)).ToList();
        FanChartSection.IsVisible = chartFans.Count > 0;
        if (chartFans.Count > 0)
        {
            FanChartTitle.Text = hasRpm ? "风扇转速 · rpm" : "风扇转速 · %";
            FanChart.MinY = 0;
            if (hasRpm)
            {
                // 上限取窗口内最大转速的 1.1 倍：留出 10% 顶部余量，再把刻度向上取整到 500 rpm，
                // 得到 2500/3000 这类读数（下限 1500，风扇还没转起来时不至于把曲线压扁）。
                double peakRpm = 0;
                foreach (var point in _window)
                {
                    foreach (var x in chartFans)
                        peakRpm = Math.Max(peakRpm, ValueAt(point, x.Index));
                }

                // 历史窗口里可能还留着升级前的占空比旧点；当前读数也要算进上限，正在转的风扇不会被截顶。
                foreach (var x in chartFans)
                {
                    if (x.Fan.Rpm is float rpm && rpm > peakRpm)
                        peakRpm = rpm;
                }

                FanChart.MaxY = Math.Max(1500, Math.Ceiling(peakRpm * 1.1 / 500) * 500);
            }
            else
            {
                FanChart.MaxY = 100;
            }

            FanChart.YFormat = "0";
            FanChart.Series = chartFans
                .Select((x, k) => new ChartSeries(
                    x.Fan.Name,
                    _window
                        .Select(point => x.Index < point.Values.FanValues.Length && !float.IsNaN(point.Values.FanValues[x.Index])
                            ? (double?)point.Values.FanValues[x.Index]
                            : null)
                        .ToList(),
                    k))
                .ToList();
        }

        EnsureFanRows(snapshot.Fans);

        for (int i = 0; i < _rows.Count && i < snapshot.Fans.Count; i++)
        {
            var fan = snapshot.Fans[i];
            float manualSpeed = ManualSpeeds.TryGetValue(fan.Id, out float speed) ? speed : 50f;
            float? target = fan.Controllable && FanTargets.TryGetValue(fan.Id, out float value) ? value : null;
            _rows[i].Apply(fan, Mode, manualSpeed, target);
        }
    }

    private void EnsureFanRows(IReadOnlyList<FanState> fans)
    {
        bool same = fans.Count == _rowFans.Count && fans.Select(f => f.Id).SequenceEqual(_rowFans.Select(f => f.Id));
        if (!same)
        {
            FansHost.Children.Clear();
            _rows.Clear();
            _rowFans = fans.ToArray();
            foreach (var fan in fans)
            {
                var row = new FanCardView();
                var id = fan.Id;
                row.SpeedChanged += (_, percent) => ManualSpeedRequested?.Invoke(id, percent);
                _rows.Add(row);
                FansHost.Children.Add(row);
            }

            LayoutFanMargins(fans.Count);
        }

        FansSection.IsVisible = fans.Count > 0;
    }

    /// <summary>两列卡片：右边距只加在左列，下边距只加在非末行。</summary>
    private void LayoutFanMargins(int count)
    {
        int rows = (count + 1) / 2;
        for (int i = 0; i < _rows.Count; i++)
        {
            bool rightNeighbor = i % 2 == 0 && i + 1 < count;
            bool below = i / 2 + 1 < rows;
            _rows[i].Margin = new Thickness(0, 0, rightNeighbor ? 8 : 0, below ? 8 : 0);
        }
    }

    private bool BlockVisible(string key) => !HiddenBlocks.Contains(key);

    private void UpdateCards(Snapshot snapshot)
    {
        var sample = snapshot.Sample;

        CardCpu.IsVisible = BlockVisible("cpu");
        CardMem.IsVisible = BlockVisible("memory");
        CardGpu.IsVisible = BlockVisible("gpu");
        CardNet.IsVisible = BlockVisible("network");
        CardDisk.IsVisible = BlockVisible("storage");
        CardPower.IsVisible = BlockVisible("power");
        LayoutCardMargins();

        CardCpu.Headline = PanelFormat.Pct(sample.CpuLoad);
        CardCpu.Caption = sample.CpuClockMhz is float clock ? $"{clock / 1000:0.0#} GHz" : "—";
        CardCpu.SetSeries(x => x.CpuLoad, _window);

        // LinuxSensorSource 用 2^30 折算，单位必须写 GiB，不能标 GB。
        CardMem.Headline = sample.MemUsedGb is double used ? $"{PanelFormat.Gb(used)} GiB" : "—";
        CardMem.Caption = $"{PanelFormat.Pct(sample.MemLoad)} · {PanelFormat.Gb(snapshot.MemTotalGb)} GiB";
        CardMem.SetSeries(x => x.MemLoad, _window);

        // 混合显卡的机器空闲时会把独显挂起，传感器列表里就整个消失了。
        bool gpuMissing = !sample.GpuLoad.HasValue && !sample.GpuTemp.HasValue;
        CardGpu.Headline = gpuMissing ? "休眠" : PanelFormat.Temp(sample.GpuTemp, Fahrenheit);
        CardGpu.Caption = gpuMissing ? "独显休眠中，无读数" : $"{PanelFormat.Pct(sample.GpuLoad)} · {PanelFormat.Watts(sample.GpuPowerW)}";
        CardGpu.SetSeries(x => x.GpuLoad, _window);

        CardNet.Headline = $"↓ {PanelFormat.RateCompact(sample.NetDownBps)}";
        CardNet.Caption = $"↑ {PanelFormat.RateCompact(sample.NetUpBps)}";
        CardNet.SetSeries(x => x.NetDownBps is double down ? (float)down : null, _window);

        double diskUsed = snapshot.DiskTotalGb - snapshot.DiskFreeGb;
        // 主值只留数字+单位；「已用」放回次行。总容量放进标题行：116 DIP 的卡片放不下
        // 「已用 62% · 1024 GiB」（会截成 10…），标题行「存储 · 1024 GiB」宽度只有 87 DIP，能完整显示。
        CardDisk.Title = snapshot.DiskTotalGb > 0 ? $"存储 · {PanelFormat.Gb(snapshot.DiskTotalGb)} GiB" : "存储";
        CardDisk.Headline = snapshot.DiskTotalGb > 0 ? $"{PanelFormat.Gb(diskUsed)} GiB" : "—";
        CardDisk.Caption = snapshot.DiskTotalGb > 0 ? $"已用 {PanelFormat.Pct(sample.DiskUsedPercent)}" : "";
        CardDisk.SetSeries(x => x.DiskWriteBps is double write ? (float)write : x.DiskUsedPercent, _window);

        // 主值：整机功耗（交流供电时用 TotalPowerW，电池供电时用放电功率），只留数字+单位。
        // 次行：充电/放电状态与电池百分比；Linux 之前把「充电 7 W」当主值，和 Windows 的「83 W」对不上。
        float? power = sample.OnAc ? sample.TotalPowerW ?? sample.BatteryPowerW : sample.BatteryPowerW;
        CardPower.Headline = PanelFormat.Watts(power);
        CardPower.Caption = sample.BatteryLevel is not int level
            ? (sample.BatteryCharging ? "充电" : "")
            : sample.OnAc
                ? (sample.BatteryCharging ? $"充电 {level}%" : $"电池 {level}%")
                : $"放电 · 电池供电 {level}%";
        CardPower.SetSeries(x => x.OnAc ? x.TotalPowerW ?? x.BatteryPowerW : x.BatteryPowerW, _window);
    }

    private void UpdateTopApps(Snapshot snapshot)
    {
        bool any = snapshot.TopProcesses.Count > 0;
        TopAppsSection.IsVisible = any;
        if (!any)
        {
            TopAppsHost.Children.Clear();
            return;
        }

        int collapsedRows = _layout.TopApps;
        int shown = _topExpanded ? snapshot.TopProcesses.Count : Math.Min(collapsedRows, snapshot.TopProcesses.Count);
        int hidden = snapshot.TopProcesses.Count - collapsedRows;

        TopAppsToggle.Content = _topExpanded ? "收起" : $"展开 {hidden}";
        TopAppsToggle.IsVisible = hidden > 0;

        TopAppsHost.Children.Clear();
        double nameWidth = _layout.TwoColumns ? 92 : 130;
        for (int i = 0; i < shown; i++)
        {
            var row = new ProcRowView { NameWidth = nameWidth };
            row.Apply(snapshot.TopProcesses[i]);
            TopAppsHost.Children.Add(row);
        }
    }

    /// <summary>测试/截图用：把悬停十字线固定在某个采样上。</summary>
    public void SetHoverIndex(int index)
    {
        Chart.HoverIndex = index;
        if (index >= 0 && index < _window.Count)
            HoverInfo.Text = DescribeHover(_window[index]);
    }

    /// <summary>
    /// 测试用：打印各区块的 y/高，和 Windows 版 PanelWindow.ProbeMetrics 对齐时逐段核对。
    /// </summary>
    public void ProbeMetrics()
    {
        var sections = new (string Name, Control Control)[]
        {
            ("temp", TempChartCard),
            ("fanchart", FanChartSection),
            ("fans", FansSection),
            ("cards", Cards),
            ("topapps", TopAppsSection),
            ("footer", Footer),
        };

        foreach (var (name, control) in sections)
        {
            var point = control.TranslatePoint(new Point(0, 0), PanelRoot);
            Console.WriteLine($"  metric {name}: y={point?.Y ?? -1:0.0} h={control.Bounds.Height:0.0}");
        }

        for (int i = 0; i < _cards.Count; i++)
        {
            var point = _cards[i].TranslatePoint(new Point(0, 0), PanelRoot);
            Console.WriteLine($"  metric card {i}: x={point?.X ?? -1:0.0} y={point?.Y ?? -1:0.0} w={_cards[i].Bounds.Width:0.0} h={_cards[i].Bounds.Height:0.0}");
        }
    }

    /// <summary>测试用：风扇转速图的纵轴上限，HeadlessRender 会核对它是否按 rpm 取。</summary>
    public double FanAxisMax => FanChart.MaxY;

    /// <summary>测试用：只有 pwm 的机型是否仍显示风扇历史图。</summary>
    public bool FanChartVisible => FanChartSection.IsVisible;

    /// <summary>测试用：风扇图标题（rpm 或 %）。</summary>
    public string FanChartHeader => FanChartTitle.Text ?? "";

    /// <summary>测试用：当前页脚里那行悬停读数。</summary>
    public string HoverText => HoverInfo.Text ?? "";
}