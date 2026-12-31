using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Fanito.Core;
using Fanito.Models;
using Fanito.UI.Controls;
using WinForms = System.Windows.Forms;

namespace Fanito.UI;

/// <summary>The popover that opens under the tray icon: fan modes, temperature history, system blocks, top apps.</summary>
public partial class PanelWindow : Window
{
    private sealed class FanRow
    {
        public TextBlock Value = null!;
        public TextBlock Stats = null!;
        public TextBlock ManualLabel = null!;
        public FanBar Bar = new();
        public Slider Slider = null!;
        public Grid ManualPanel = null!;
        public FrameworkElement Root = null!;
    }

    private sealed record LegendItem(string Key, FrameworkElement Root);

    /// <summary>
    /// One way to fit the panel on a screen: chart heights in DIPs, how many rows the app list shows, and whether
    /// the sections are split into two columns. The panel takes the roomiest one whose content fits the work area.
    /// The two-column layout is always about 600 DIP tall (the fans and system cards side by side are what is left),
    /// so it is the last step before the panel has to scroll.
    /// </summary>
    private sealed record PanelLayout(bool TwoColumns, double TempChart, double FanChart, int TopApps);

    private static readonly PanelLayout[] Layouts =
    {
        new(false, 146, 44, 3),
        new(false, 118, 40, 3),
        new(false, 100, 34, 2),
        new(true, 146, 44, 3),
    };

    private const double NarrowWidth = 396;
    private const double WideWidth = 620;
    private const double ColumnGapWidth = 12;

    /// <summary>Number of layouts the panel can be shown in; see <see cref="RenderToPng"/>.</summary>
    public static int LayoutCount => Layouts.Length;

    private readonly App _app;
    private readonly List<FanRow> _rows = new();
    private readonly List<LegendItem> _legend = new();
    private readonly List<(FrameworkElement Section, double Gap)> _mainOrder = new();
    private readonly List<(FrameworkElement Section, double Gap)> _sideOrder = new();
    private IReadOnlyList<Sample> _window = Array.Empty<Sample>();
    private FanInfo[] _rowFans = Array.Empty<FanInfo>();
    private StatCard[] _cards = Array.Empty<StatCard>();
    private int _cardColumns = 3;
    private TimeSpan _range = TimeSpan.FromMinutes(30);
    private DateTime _hiddenAt = DateTime.MinValue;
    private System.Drawing.Point? _anchor;
    private PanelLayout _layout = Layouts[0];
    private PanelLayout? _loggedLayout;
    private double _fitContent;
    private bool _syncing;
    private bool _initialized;
    private bool _topExpanded;
    private bool _detailedCreated;

    // Names inside a deferred dictionary entry are not generated as window fields by WPF.
    private Grid LayoutRoot = null!;
    private ScrollViewer Scroll = null!;
    private Grid ContentRoot = null!;
    private FanGlyph HeaderGlyph = null!;
    private StackPanel ModeBar = null!;
    private RadioButton ModeAuto = null!;
    private RadioButton ModeQuiet = null!;
    private RadioButton ModeBalanced = null!;
    private RadioButton ModeStrong = null!;
    private RadioButton ModeManual = null!;
    private TextBlock HeaderNote = null!;
    private Border ErrorNote = null!;
    private TextBlock ErrorNoteText = null!;
    private TextBlock ChipTitle = null!;
    private TextBlock TempValue = null!;
    private TextBlock TempMax = null!;
    private RadioButton Range10 = null!;
    private RadioButton Range30 = null!;
    private RadioButton Range60 = null!;
    private ColumnDefinition ColumnGap = null!;
    private ColumnDefinition SideColumn = null!;
    private StackPanel MainColumn = null!;
    private Border TempChartCard = null!;
    private HistoryChart Chart = null!;
    private StackPanel Legend = null!;
    private Border FanChartSection = null!;
    private HistoryChart FanChart = null!;
    private StackPanel FansSection = null!;
    private UniformGrid FansHost = null!;
    private Grid Cards = null!;
    private StatCard CardCpu = null!;
    private StatCard CardMem = null!;
    private StatCard CardGpu = null!;
    private StatCard CardNet = null!;
    private StatCard CardDisk = null!;
    private StatCard CardPower = null!;
    private StackPanel TopAppsSection = null!;
    private Button TopAppsToggle = null!;
    private StackPanel TopAppsHost = null!;
    private StackPanel SideStack = null!;
    private Grid Footer = null!;
    private TextBlock HoverInfo = null!;


    internal bool IsDetailedViewCreated => _detailedCreated;

    public PanelWindow()
    {
        InitializeComponent();
        _app = App.Current;
        IsVisibleChanged += (_, _) => UpdateDetailDemand();
        _app.Monitor.SetDetailDemand(false);
        ApplyDisplayStyle();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { HidePanel(); e.Handled = true; }
        };
        _initialized = true;

        _app.Fans.ModeChanged += mode => Dispatcher.InvokeAsync(() => SyncMode(mode));
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void EnsureDetailedView()
    {
        if (_detailedCreated)
            return;
        // Initial IsChecked values in the deferred XAML must not change the active fan mode or range.
        bool initialized = _initialized;
        _initialized = false;
        try
        {
            var detailed = (Grid)Resources["DetailedPanel"];
            LayoutRoot = detailed;
            Scroll = (ScrollViewer)LogicalTreeHelper.FindLogicalNode(detailed, "Scroll")!;
            ContentRoot = (Grid)LogicalTreeHelper.FindLogicalNode(detailed, "ContentRoot")!;
            HeaderGlyph = (FanGlyph)LogicalTreeHelper.FindLogicalNode(detailed, "HeaderGlyph")!;
            ModeBar = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "ModeBar")!;
            ModeAuto = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "ModeAuto")!;
            ModeQuiet = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "ModeQuiet")!;
            ModeBalanced = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "ModeBalanced")!;
            ModeStrong = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "ModeStrong")!;
            ModeManual = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "ModeManual")!;
            HeaderNote = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "HeaderNote")!;
            ErrorNote = (Border)LogicalTreeHelper.FindLogicalNode(detailed, "ErrorNote")!;
            ErrorNoteText = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "ErrorNoteText")!;
            ChipTitle = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "ChipTitle")!;
            TempValue = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "TempValue")!;
            TempMax = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "TempMax")!;
            Range10 = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "Range10")!;
            Range30 = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "Range30")!;
            Range60 = (RadioButton)LogicalTreeHelper.FindLogicalNode(detailed, "Range60")!;
            MainColumn = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "MainColumn")!;
            TempChartCard = (Border)LogicalTreeHelper.FindLogicalNode(detailed, "TempChartCard")!;
            Chart = (HistoryChart)LogicalTreeHelper.FindLogicalNode(detailed, "Chart")!;
            Legend = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "Legend")!;
            FanChartSection = (Border)LogicalTreeHelper.FindLogicalNode(detailed, "FanChartSection")!;
            FanChart = (HistoryChart)LogicalTreeHelper.FindLogicalNode(detailed, "FanChart")!;
            FansSection = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "FansSection")!;
            FansHost = (UniformGrid)LogicalTreeHelper.FindLogicalNode(detailed, "FansHost")!;
            Cards = (Grid)LogicalTreeHelper.FindLogicalNode(detailed, "Cards")!;
            CardCpu = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardCpu")!;
            CardMem = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardMem")!;
            CardGpu = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardGpu")!;
            CardNet = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardNet")!;
            CardDisk = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardDisk")!;
            CardPower = (StatCard)LogicalTreeHelper.FindLogicalNode(detailed, "CardPower")!;
            TopAppsSection = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "TopAppsSection")!;
            TopAppsToggle = (Button)LogicalTreeHelper.FindLogicalNode(detailed, "TopAppsToggle")!;
            TopAppsHost = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "TopAppsHost")!;
            SideStack = (StackPanel)LogicalTreeHelper.FindLogicalNode(detailed, "SideStack")!;
            Footer = (Grid)LogicalTreeHelper.FindLogicalNode(detailed, "Footer")!;
            HoverInfo = (TextBlock)LogicalTreeHelper.FindLogicalNode(detailed, "HoverInfo")!;
            ColumnGap = ((Grid)MainColumn.Parent).ColumnDefinitions[1];
            SideColumn = ((Grid)MainColumn.Parent).ColumnDefinitions[2];
            SurfaceRoot.Children.Insert(0, detailed);
            _detailedCreated = true;
            HeaderGlyph.Fill = Res<Brush>("TextPrimary");

            CardCpu.Title = "CPU";
            CardCpu.SeriesKey = "SeriesCpu";
            CardMem.Title = "内存";
            CardMem.SeriesKey = "SeriesBattery";
            CardGpu.Title = "GPU";
            CardGpu.SeriesKey = "SeriesGpu";
            CardNet.Title = "网络";
            CardNet.SeriesKey = "SeriesFan";
            CardDisk.Title = "存储";
            CardDisk.SeriesKey = "SeriesSsd";
            CardPower.Title = "电源";
            CardPower.SeriesKey = "SeriesGpu";
            _cards = new[] { CardCpu, CardMem, CardGpu, CardNet, CardDisk, CardPower };

            BuildLegend();
            HoverInfo.Text = "悬停曲线查看当时的读数";
            ApplyLayout(Layouts[0]);
        }
        finally
        {
            _initialized = initialized;
        }
        SyncMode(_app.Fans.Mode);
    }

    private static T Res<T>(string key) => ThemeManager.Get<T>(key);

    private void OnThemeChanged()
    {
        if (_detailedCreated)
        {
            HeaderGlyph.Fill = Res<Brush>("TextPrimary");
            BuildLegend();
        }
        if (IsVisible)
            Update(_app.Monitor.Latest);
    }

    private void BuildLegend()
    {
        Legend.Children.Clear();
        _legend.Clear();
        AddLegendItem("cpu", "CPU", "SeriesCpu");
        AddLegendItem("gpu", "GPU", "SeriesGpu");
        AddLegendItem("ssd", "SSD", "SeriesSsd");
        AddLegendItem("battery", "电池", "SeriesBattery");
    }

    private void AddLegendItem(string key, string label, string brushKey)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Res<Brush>(brushKey), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        var text = new TextBlock { Text = label, Foreground = Res<Brush>("TextSecondary"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
        item.Children.Add(dot);
        item.Children.Add(text);
        Legend.Children.Add(item);
        _legend.Add(new LegendItem(key, item));
    }

    // ---- showing and hiding -------------------------------------------------------------------------------

    public void Toggle()
    {
        // The click that dismisses an open panel also arrives here a moment later; don't reopen it.
        if (DateTime.Now - _hiddenAt < TimeSpan.FromMilliseconds(400))
            return;
        if (IsVisible)
            HidePanel();
        else
            ShowNearTray();
    }

    public void ShowNearTray()
    {
        Update(_app.Monitor.Latest);
        _anchor = WinForms.Cursor.Position;
        PositionNearCursor();
        if (!IsVisible)
            Show();
        Activate();
    }

    public void HidePanel()
    {
        if (!IsVisible)
            return;
        Hide();
        _hiddenAt = DateTime.Now;
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        if (!_app.Settings.KeepPanelOpen && !_displayMenuOpen && !_dragging)
            HidePanel();
    }

    // The app keeps running in the tray, so the panel is only ever hidden: once closed, a Window cannot be
    // shown again. A shutdown close is not cancellable and goes through regardless.
    private void OnClosing(object sender, CancelEventArgs e)
    {
        e.Cancel = true;
        HidePanel();
    }

    private void OnSourceInitialized(object sender, EventArgs e)
    {
        // Without a frame Windows 11 leaves the corners square unless the window asks for rounding.
        Native.RoundCorners(new WindowInteropHelper(this).Handle);
        PositionNearCursor();
    }

    /// <summary>
    /// Pick the roomiest layout that fits the work area, size the panel to its content and sit it against the
    /// taskbar next to the point it was opened at.
    /// </summary>
    private void PositionNearCursor()
    {
        if (_dragging)
            return;
        // A refit while the panel is open (the content grew or shrank, or the layout changed) keeps that point:
        // the cursor is somewhere on the panel by then, and following it would slide the panel sideways.
        var cursor = PlacementAnchor();
        var work = WinForms.Screen.FromPoint(cursor).WorkingArea;
        double scale = Native.DpiScaleAt(cursor.X, cursor.Y);
        double workLeft = work.Left / scale, workTop = work.Top / scale;
        double workRight = work.Right / scale, workBottom = work.Bottom / scale;

        var area = PanelWorkArea.FromPixels(work, scale);
        double maxHeight = area.MaximumHeight;
        if (_app.Settings.PanelStyle == PanelStyle.Detailed)
        {
            _layout = ChooseLayout(maxHeight, area.MaximumWidth);
            Width = _layout.TwoColumns ? WideWidth : NarrowWidth;
        }
        else
            Width = _app.Settings.PanelStyle == PanelStyle.Strip ? 440 : 320;
        Width = area.FitWidth(Width);
        _fitContent = ActiveNaturalHeight(Width);
        Height = area.FitHeight(Math.Ceiling(_fitContent));
        PlaceWithinWorkArea(cursor, scale, workLeft, workTop, workRight, workBottom);
    }

    // ---- fitting the screen --------------------------------------------------------------------------------

    /// <summary>Height the content needs at this width when nothing scrolls, margins and the fixed footer included.</summary>
    private double NaturalHeight(double width)
    {
        return DesiredHeight(LayoutRoot, width);
    }

    /// <summary>The first layout whose content fits <paramref name="height"/>; the most compact one if none does.</summary>
    private PanelLayout ChooseLayout(double height, double availableWidth = double.PositiveInfinity)
    {
        PanelLayout chosen = Layouts[0];
        foreach (PanelLayout layout in Layouts)
        {
            if (layout.TwoColumns && availableWidth < WideWidth)
                continue;
            chosen = layout;
            ApplyLayout(layout);
            if (NaturalHeight(Math.Min(layout.TwoColumns ? WideWidth : NarrowWidth, availableWidth)) <= height - 0.5)
                break;
        }

        if (chosen != _loggedLayout)
        {
            _loggedLayout = chosen;
            App.Log($"panel layout: {Describe(chosen)}, for {height:0} DIP of screen");
        }

        return chosen;
    }

    private static string Describe(PanelLayout layout)
        => $"{(layout.TwoColumns ? "two columns" : "one column")}, charts {layout.TempChart}/{layout.FanChart} DIP, {layout.TopApps} app rows";

    /// <summary>Test hook: logs each section's y/height so the Linux panel can be compared section by section.</summary>
    public void ProbeMetrics()
    {
        EnsureDetailedView();
        foreach (var (name, element) in new (string, FrameworkElement)[]
                 {
                     ("temp", TempChartCard),
                     ("fanchart", FanChartSection),
                     ("fans", FansSection),
                     ("cards", Cards),
                     ("topapps", TopAppsSection),
                     ("footer", Footer),
                 })
        {
            Point? point = element.TranslatePoint(new Point(0, 0), LayoutRoot);
            App.Log($"  metric {name}: y={point?.Y ?? -1:0.0} h={element.ActualHeight:0.0}");
        }

        for (int i = 0; i < _cards.Length; i++)
        {
            Point? point = _cards[i].TranslatePoint(new Point(0, 0), LayoutRoot);
            App.Log($"  metric card {i}: x={point?.X ?? -1:0.0} y={point?.Y ?? -1:0.0} w={_cards[i].ActualWidth:0.0} h={_cards[i].ActualHeight:0.0}");
        }
    }

    /// <summary>Test hook: logs which layout a few typical screen heights get, with the demo note showing.</summary>
    public void ProbeLayouts()
    {
        EnsureDetailedView();
        HeaderNote.Visibility = Visibility.Visible;
        foreach (double height in new[] { 1000.0, 896.0, 880.0, 860.0, 820.0, 700.0, 656.0, 600.0, 540.0 })
            App.Log($"layout for {height:0} DIP of screen: {Describe(ChooseLayout(height))}, content {NaturalHeight(_layout.TwoColumns ? WideWidth : NarrowWidth):0} DIP");
    }

    private void ApplyLayout(PanelLayout layout)
    {
        ContentRoot.MaxWidth = (layout.TwoColumns ? WideWidth : NarrowWidth) - 32;
        bool rebuildRows = layout.TopApps != _layout.TopApps || layout.TwoColumns != _layout.TwoColumns;
        _layout = layout;
        Chart.Height = layout.TempChart;
        FanChart.Height = layout.FanChart;
        // The app list has to be rebuilt before the columns are measured against each other.
        if (rebuildRows)
            UpdateTopApps(_app.Monitor.Latest);
        ArrangeColumns(layout.TwoColumns);
    }

    /// <summary>Stacks the sections in one column, or splits them in two so the panel fits a short screen.</summary>
    private void ArrangeColumns(bool twoColumns)
    {
        // Both columns first: a section can only move to the other column once it has been let go of.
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

        // The side column has to be visible before it is measured: a collapsed element reports no height.
        ColumnGap.Width = new GridLength(twoColumns ? ColumnGapWidth : 0);
        SideColumn.Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SideStack.Visibility = twoColumns ? Visibility.Visible : Visibility.Collapsed;
        _cardColumns = twoColumns ? 2 : 3;
        LayoutCardMargins();
        ApplyGaps();

        if (twoColumns)
        {
            // The temperature chart takes up the height difference between the two columns.
            double column = (WideWidth - 32 - ColumnGapWidth) / 2;
            double side = DesiredHeight(SideStack, column), main = DesiredHeight(MainColumn, column);
            if (side > main)
                Chart.Height += side - main;
        }
    }

    /// <summary>Moves the sections, in this order, into one column and remembers the gaps that go above them.</summary>
    private static void Stack(Panel column, List<(FrameworkElement Section, double Gap)> order, params (FrameworkElement Section, double Gap)[] sections)
    {
        order.Clear();
        order.AddRange(sections);
        column.Children.Clear();
        foreach (var (section, _) in sections)
            column.Children.Add(section);
    }

    /// <summary>Puts each gap above its section, skipping collapsed ones so a missing fan strip or block row leaves no hole.</summary>
    private void ApplyGaps()
    {
        foreach (var order in new[] { _mainOrder, _sideOrder })
        {
            bool first = true;
            foreach (var (section, gap) in order)
            {
                section.Margin = new Thickness(0, first ? 0 : gap, 0, 0);
                if (section.Visibility != Visibility.Collapsed)
                    first = false;
            }
        }
    }

    /// <summary>
    /// Height an element that is part of the tree needs at this width. The layout manager runs first so that
    /// whatever ApplyLayout changed is propagated: measuring the element by hand alone would skip children that
    /// are not dirty themselves, and with an unchanged constraint it would return the previous height.
    /// </summary>
    private static double DesiredHeight(FrameworkElement element, double width)
    {
        element.UpdateLayout();
        element.Measure(new Size(width, double.PositiveInfinity));
        return element.DesiredSize.Height;
    }

    /// <summary>
    /// Places the visible cards in equal-width columns. The 8 DIP gutters are their own fixed columns instead
    /// of a margin on the cards: with a margin the last column's card ended up 8 DIP wider than the others.
    /// </summary>
    private void LayoutCardMargins()
    {
        var visible = _cards.Where(card => card.Visibility == Visibility.Visible).ToList();
        int columns = Math.Max(1, _cardColumns);
        int rows = (visible.Count + columns - 1) / columns;

        // The definitions only have to be rebuilt when the shape changes; Update runs every second.
        int expectedRows = Math.Max(1, rows);
        int expectedColumns = columns * 2 - 1;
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

        // With every block hidden the grid itself has to go, or its gap stays behind as an empty band.
        Cards.Visibility = visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- event handlers -----------------------------------------------------------------------------------

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _syncing || sender is not RadioButton { Tag: string tag })
            return;
        if (Enum.TryParse<FanMode>(tag, out var mode) && mode != _app.Fans.Mode)
            _app.Fans.SetMode(mode);
    }

    private void SyncMode(FanMode mode)
    {
        if (!_detailedCreated)
            return;
        _syncing = true;
        ModeAuto.IsChecked = mode == FanMode.Auto;
        ModeQuiet.IsChecked = mode == FanMode.Quiet;
        ModeBalanced.IsChecked = mode == FanMode.Balanced;
        ModeStrong.IsChecked = mode == FanMode.Strong;
        ModeManual.IsChecked = mode == FanMode.Manual;
        _syncing = false;
    }

    private void OnRangeChecked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || sender is not RadioButton { Tag: string tag })
            return;
        _range = TimeSpan.FromMinutes(double.Parse(tag, CultureInfo.InvariantCulture));
        Chart.HoverIndex = -1;
        Update(_app.Monitor.Latest);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => _app.ShowSettings();

    private void OnQuitClick(object sender, RoutedEventArgs e) => _app.ExitApp();

    private void OnChartMouseMove(object sender, MouseEventArgs e)
    {
        int index = Chart.IndexAt(e.GetPosition(Chart).X);
        if (index < 0 || index >= _window.Count)
        {
            Chart.HoverIndex = -1;
            return;
        }

        Chart.HoverIndex = index;
        var sample = _window[index];
        bool f = _app.Settings.Fahrenheit;
        var parts = new List<string> { sample.Time.ToString("HH:mm:ss") };
        if (sample.CpuTemp is float cpu)
            parts.Add("CPU " + Format.Temp(cpu, f));
        if (sample.GpuTemp is float gpu)
            parts.Add("GPU " + Format.Temp(gpu, f));
        if (sample.SsdTemp is float ssd)
            parts.Add("SSD " + Format.Temp(ssd, f));
        if (sample.BatteryTemp is float battery)
            parts.Add("电池 " + Format.Temp(battery, f));
        var speeds = new List<string>();
        for (int i = 0; i < sample.FanValues.Length; i++)
        {
            float value = sample.FanValues[i];
            if (float.IsNaN(value))
                continue;
            bool percent = i < sample.FanValuesArePercent.Length && sample.FanValuesArePercent[i];
            speeds.Add(percent
                ? value.ToString("0", CultureInfo.InvariantCulture) + "%"
                : value.ToString("0", CultureInfo.InvariantCulture) + " rpm");
        }

        if (speeds.Count > 0)
            parts.Add("风扇 " + string.Join(" / ", speeds));
        HoverInfo.Text = string.Join("   ", parts);
    }

    private void OnChartMouseLeave(object sender, MouseEventArgs e)
    {
        Chart.HoverIndex = -1;
        HoverInfo.Text = "悬停曲线查看当时的读数";
    }

    // ---- offscreen capture -------------------------------------------------------------------------------

    /// <summary>Lays the panel out with the given layout, without the demo note, and renders it to a PNG.</summary>
    public void RenderToPng(string path, int layout = 0)
    {
        _app.Settings.PanelStyle = PanelStyle.Detailed;
        ApplyDisplayStyle();
        Update(_app.Monitor.Latest);
        // The demo banner is true but noisy in a screenshot; the README caption says the data is demo data.
        HeaderNote.Visibility = Visibility.Collapsed;
        ErrorNote.Visibility = Visibility.Collapsed;
        ApplyLayout(Layouts[Math.Clamp(layout, 0, Layouts.Length - 1)]);
        Width = _layout.TwoColumns ? WideWidth : NarrowWidth;
        // UpdateLayout runs whatever the never-shown window still has pending and puts the content back into its
        // parent's slot, so the final arrangement has to come after it.
        LayoutRoot.UpdateLayout();
        LayoutRoot.Measure(new Size(Width, double.PositiveInfinity));
        LayoutRoot.Arrange(new Rect(0, 0, Width, Math.Ceiling(LayoutRoot.DesiredSize.Height)));
        UiCapture.Save(LayoutRoot, path, cornerRadius: 12);
        App.Log($"render {System.IO.Path.GetFileName(path)}: {LayoutRoot.ActualWidth:0.###}×{LayoutRoot.ActualHeight:0.###} DIP");
        if (layout == 0)
            ProbeMetrics();
    }

    /// <summary>Renders the panel squeezed to <paramref name="height"/> with its scrollbar, to check the fallback for very short screens.</summary>
    public void RenderOverflowToPng(string path, double height)
    {
        _app.Settings.PanelStyle = PanelStyle.Detailed;
        ApplyDisplayStyle();
        Update(_app.Monitor.Latest);
        HeaderNote.Visibility = Visibility.Collapsed;
        ErrorNote.Visibility = Visibility.Collapsed;
        ApplyLayout(Layouts[^1]);
        Width = _layout.TwoColumns ? WideWidth : NarrowWidth;
        // The layout pass has to come last here: the scroll viewer only learns its viewport when the layout
        // manager finishes a pass, and without that the thumb is never shown. The footer stays outside the
        // ScrollViewer, so it remains visible at the bottom of the short panel.
        LayoutRoot.Measure(new Size(Width, height));
        LayoutRoot.Arrange(new Rect(0, 0, Width, height));
        LayoutRoot.UpdateLayout();
        UiCapture.Save(LayoutRoot, path, cornerRadius: 12);
    }

    // ---- refreshing ---------------------------------------------------------------------------------------

    public void Update(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        var settings = _app.Settings;
        bool f = settings.Fahrenheit;

        ApplyDisplayStyle();
        if (settings.PanelStyle != PanelStyle.Detailed)
        {
            UpdateMinimal(snapshot);
            if (IsVisible && Math.Abs(ActiveNaturalHeight(Width) - _fitContent) > 2)
                PositionNearCursor();
            return;
        }

        bool controllable = snapshot.HasControllableFan;
        ModeBar.IsEnabled = controllable;
        ModeBar.Opacity = controllable ? 1.0 : 0.45;
        string note = snapshot.Initializing
            ? "正在初始化传感器…"
            : _app.IsDemo
                ? "演示数据，不是这台电脑的真实读数"
                : _app.NoElevate
                    ? "普通权限运行：没有 CPU 温度和功耗"
                    : snapshot.FanNote ?? (controllable ? "" : "风扇由固件管理，只能监控");
        if (_app.Fans.ProtectionActive)
            note = string.IsNullOrEmpty(note) ? "保护模式：已请求全速散热" : note + " · 保护模式：已请求全速散热";
        // The first sentence has to fit on one line; whatever follows goes into the tooltip.
        int sentenceEnd = note.IndexOf('。');
        HeaderNote.Text = sentenceEnd >= 0 ? note[..sentenceEnd] : note;
        HeaderNote.ToolTip = sentenceEnd >= 0 && sentenceEnd + 1 < note.Length ? note : null;
        HeaderNote.Visibility = HeaderNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // At normal rights the header note already says why; the red box is for real failures. A failed HP
        // mailbox write belongs here too: the fan rows still show a target, so the user has to be told.
        string? error = snapshot.SensorError ?? snapshot.FanError;
        bool showError = error is not null && !_app.NoElevate;
        ErrorNote.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        if (showError)
            ErrorNoteText.Text = error!;
        SyncMode(_app.Fans.Mode);

        bool cpuOk = s.CpuTemp.HasValue, gpuOk = s.GpuTemp.HasValue;
        ChipTitle.Text = cpuOk && gpuOk ? "CPU · GPU" : cpuOk ? "CPU" : gpuOk ? "GPU" : "芯片";
        TempValue.Text = Format.Temp(s.ChipTemp, f);

        _window = s.Time == default
            ? Array.Empty<Sample>()
            : _app.Monitor.History.GetWindow(_range, s.Time);
        float peak = float.MinValue;
        foreach (var x in _window)
        {
            if (x.ChipTemp is float c && c > peak)
                peak = c;
        }

        TempMax.Text = peak > float.MinValue ? $"最高 {Format.Temp(peak, f)}" : "最高 —";

        var series = new List<ChartSeries>(4);
        AddSeries(series, "cpu", "CPU", cpuOk, x => x.CpuTemp, "SeriesCpu", f);
        AddSeries(series, "gpu", "GPU", gpuOk, x => x.GpuTemp, "SeriesGpu", f);
        AddSeries(series, "ssd", "SSD", s.SsdTemp.HasValue, x => x.SsdTemp, "SeriesSsd", f);
        AddSeries(series, "battery", "电池", s.BatteryTemp.HasValue, x => x.BatteryTemp, "SeriesBattery", f);
        Chart.MinY = f ? 86 : 30;
        Chart.MaxY = f ? 212 : 100;
        Chart.Series = series;

        UpdateFans(snapshot);
        UpdateCards(snapshot);
        UpdateTopApps(snapshot);

        ApplyGaps();

        // Grow or shrink with the content (e.g. when fans appear) without moving on every tick. The height is
        // measured here rather than read off DesiredSize, which only changes at the next layout pass: otherwise
        // the panel would lag one refresh behind and briefly show its scrollbar.
        if (IsVisible && Math.Abs(NaturalHeight(Width) - _fitContent) > 8)
            PositionNearCursor();
    }

    private void AddSeries(List<ChartSeries> series, string key, string label, bool has, Func<Sample, float?> getter, string brushKey, bool fahrenheit)
    {
        var item = _legend.FirstOrDefault(l => l.Key == key);
        if (item is not null)
            item.Root.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has)
            return;
        series.Add(new ChartSeries(label, Res<Brush>(brushKey), _window.Select(x => getter(x) is float v ? (double?)Format.ToDisplayTemp(v, fahrenheit) : null).ToList()));
    }

    private void UpdateFans(Snapshot snapshot)
    {
        var rpmFans = snapshot.Fans.Select((fan, index) => (Fan: fan, Index: index)).Where(x => x.Fan.Rpm.HasValue).ToList();
        FanChartSection.Visibility = rpmFans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rpmFans.Count > 0)
        {
            float maxRpm = 1500f;
            foreach (var x in rpmFans)
                maxRpm = Math.Max(maxRpm, x.Fan.Rpm!.Value);
            FanChart.MaxY = Math.Ceiling(maxRpm / 500f) * 500f;
            FanChart.Series = rpmFans.Select((x, k) => new ChartSeries(
                x.Fan.Name,
                Res<Brush>(k == 0 ? "SeriesFan" : k == 1 ? "SeriesBattery" : "SeriesCpu"),
                _window.Select(sample => x.Index < sample.FanValues.Length && !float.IsNaN(sample.FanValues[x.Index]) ? (double?)sample.FanValues[x.Index] : null).ToList())).ToList();
        }

        EnsureFanRows(snapshot.Fans);
        var targets = _app.Fans.Targets();
        bool manual = _app.Fans.Mode == FanMode.Manual;
        for (int i = 0; i < _rows.Count; i++)
        {
            var fan = snapshot.Fans[i];
            var row = _rows[i];
            row.Value.Text = fan.Rpm is float rpm
                ? rpm.ToString("0", CultureInfo.InvariantCulture) + " rpm"
                : fan.Percent is float percent ? percent.ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
            // The sensor library does not always provide a range; formatting null with "0" produced " –  rpm".
            row.Stats.Text = fan.MinRpm.HasValue && fan.MaxRpm.HasValue
                ? $"{fan.MinRpm.Value.ToString("0", CultureInfo.InvariantCulture)} – {fan.MaxRpm.Value.ToString("0", CultureInfo.InvariantCulture)} rpm"
                : fan.Rpm.HasValue
                    ? (fan.Controllable ? "可调速 · 范围 —" : "范围 —")
                    : fan.Controllable ? "可调速" : "固件控制";
            row.Bar.ScaleMax = fan.MaxRpm is float max && max > 2500 ? max : 2500f;
            row.Bar.Rpm = fan.Rpm;
            row.Bar.Percent = fan.Percent;
            row.Bar.TargetPercent = fan.Controllable && targets.TryGetValue(fan.Id, out float target) ? target : null;

            bool showManual = manual && fan.Controllable;
            row.ManualPanel.Visibility = showManual ? Visibility.Visible : Visibility.Collapsed;
            if (showManual && !row.Slider.IsMouseCaptureWithin)
            {
                _syncing = true;
                var range = _app.Fans.ManualRange(fan.Id);
                row.Slider.Maximum = range.Maximum;
                row.Slider.Minimum = range.Minimum;
                row.Slider.Value = Math.Round(_app.Fans.ManualSpeed(fan.Id));
                row.ManualLabel.Text = row.Slider.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
                _syncing = false;
            }
        }
    }

    private void EnsureFanRows(IReadOnlyList<FanInfo> fans)
    {
        bool same = fans.Count == _rowFans.Length && fans.Select(f => f.Id).SequenceEqual(_rowFans.Select(f => f.Id));
        if (!same)
        {
            FansHost.Children.Clear();
            _rows.Clear();
            _rowFans = fans.ToArray();
            foreach (var fan in fans)
            {
                var row = BuildFanRow(fan);
                _rows.Add(row);
                FansHost.Children.Add(row.Root);
            }

            // Two cards per row; the gap goes between the columns and between the rows, not around the outside.
            int rows = (fans.Count + 1) / 2;
            for (int i = 0; i < _rows.Count; i++)
                _rows[i].Root.Margin = new Thickness(0, 0, i % 2 == 0 && i + 1 < fans.Count ? 8 : 0, i / 2 + 1 < rows ? 8 : 0);
        }

        FansSection.Visibility = fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FanRow BuildFanRow(FanInfo fan)
    {
        // Same vertical rhythm as the system cards, so the two rows line up.
        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(10, 9, 10, 9) };
        var grid = new Grid();
        card.Child = grid;
        // Same fixed row heights as the Linux FanCardView: 16 + 21 + 16 + 17 keeps both platforms at 90 DIP.
        foreach (double height in new[] { 16.0, 21.0, 16.0, 17.0 })
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The rows outlive a theme switch, so their colours are resource references rather than fixed brushes.
        var name = new TextBlock { Text = fan.Name, FontSize = 12 };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        var value = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(value, 1);
        var stats = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        stats.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        Grid.SetRow(stats, 2);
        var bar = new FanBar { Height = 8, Margin = new Thickness(0, 6, 0, 3) };
        Grid.SetRow(bar, 3);

        var manual = new Grid { Margin = new Thickness(0, 4, 0, -3) };
        manual.ColumnDefinitions.Add(new ColumnDefinition());
        manual.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        manual.Children.Add(slider);
        manual.Children.Add(label);
        Grid.SetRow(manual, 4);

        grid.Children.Add(name);
        grid.Children.Add(value);
        grid.Children.Add(stats);
        grid.Children.Add(bar);
        grid.Children.Add(manual);

        slider.ValueChanged += (_, _) =>
        {
            if (_syncing)
                return;
            label.Text = slider.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
            _app.Fans.SetManual(fan.Id, (float)slider.Value);
        };

        return new FanRow { Value = value, Stats = stats, ManualLabel = label, Bar = bar, Slider = slider, ManualPanel = manual, Root = card };
    }

    private Visibility BlockVisibility(string key) => _app.Settings.HiddenBlocks.Contains(key) ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateCards(Snapshot snapshot)
    {
        var s = snapshot.Sample;
        bool f = _app.Settings.Fahrenheit;

        CardCpu.Visibility = BlockVisibility("cpu");
        CardMem.Visibility = BlockVisibility("memory");
        CardGpu.Visibility = BlockVisibility("gpu");
        CardNet.Visibility = BlockVisibility("network");
        CardDisk.Visibility = BlockVisibility("storage");
        CardPower.Visibility = BlockVisibility("power");
        LayoutCardMargins();

        CardCpu.Sub = Format.Pct(s.CpuLoad);
        CardCpu.Value = s.CpuClockMhz is float clock ? (clock / 1000).ToString("0.0#", CultureInfo.InvariantCulture) + " GHz" : "—";
        CardCpu.SetSeries(x => x.CpuLoad, _window);

        // Memory and disk are divided by 2^30, so the unit is GiB, not the decimal GB the network rate uses.
        CardMem.Sub = s.MemUsedGb is double used ? Format.Gb(used) + " GiB" : "—";
        CardMem.Value = $"{Format.Pct(s.MemLoad)} · {Format.Gb(snapshot.MemTotalGb)} GiB";
        CardMem.SetSeries(x => x.MemLoad, _window);

        // Hybrid-graphics laptops park the discrete GPU when idle; it then vanishes from the sensor list.
        bool gpuMissing = !s.GpuLoad.HasValue && !s.GpuTemp.HasValue;
        CardGpu.Sub = gpuMissing ? "休眠" : Format.Temp(s.GpuTemp, f);
        CardGpu.Value = gpuMissing ? "独显休眠中，无读数" : $"{Format.Pct(s.GpuLoad)} · {Format.Watts(s.GpuPowerW)}";
        CardGpu.SetSeries(x => x.GpuLoad, _window);

        CardNet.Sub = $"↓ {Format.RateCompact(s.NetDownBps)}";
        CardNet.Value = $"↑ {Format.RateCompact(s.NetUpBps)}";
        CardNet.SetSeries(x => x.NetDownBps is double down ? (float)down : null, _window);

        double diskUsed = snapshot.DiskTotalGb - snapshot.DiskFreeGb;
        // 主值只留数字+单位；「已用」放在次行，Linux 面板按同一条主次结构渲染。
        // 总容量放标题行：116 DIP 卡片放不下「已用 41% · 477 GiB」，标题行「存储 · 477 GiB」能完整显示。
        CardDisk.Title = snapshot.DiskTotalGb > 0 ? $"存储 · {Format.Gb(snapshot.DiskTotalGb)} GiB" : "存储";
        CardDisk.Sub = snapshot.DiskTotalGb > 0 ? Format.Gb(diskUsed) + " GiB" : "—";
        CardDisk.Value = snapshot.DiskTotalGb > 0 ? $"已用 {Format.Pct(s.DiskUsedPercent)}" : "";
        CardDisk.SetSeries(x => x.DiskWriteBps is double write ? (float)write : x.DiskUsedPercent, _window);

        // 主值：整机功耗（交流供电时用 TotalPowerW，电池供电时用放电功率），只留数字+单位。
        // 次行：充电/放电状态与电池百分比，和 Linux 面板一致。
        float? power = s.OnAc ? s.TotalPowerW ?? s.BatteryPowerW : s.BatteryPowerW;
        CardPower.Sub = power is float watts ? watts.ToString("0", CultureInfo.InvariantCulture) + " W" : "—";
        CardPower.Value = s.BatteryLevel is not int level ? (s.BatteryCharging ? "充电" : "")
            : s.OnAc ? (s.BatteryCharging ? $"充电 {level}%" : $"电池 {level}%")
            : $"放电 · 电池供电 {level}%";
        // Older samples and the demo prefill may lack TotalPowerW; the CPU + GPU sum is the same value.
        CardPower.SetSeries(x => x.OnAc ? x.TotalPowerW ?? SumPower(x) : x.BatteryPowerW, _window);
    }

    /// <summary>CPU + GPU package power, for samples that were stored before TotalPowerW was filled in.</summary>
    private static float? SumPower(Sample sample)
        => sample.CpuPowerW is float cpu
            ? sample.GpuPowerW is float gpu ? cpu + gpu : cpu
            : sample.GpuPowerW;

    private void UpdateTopApps(Snapshot snapshot)
    {
        bool any = snapshot.TopProcesses.Count > 0;
        TopAppsSection.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any)
            return;
        int collapsedRows = _layout.TopApps;
        int shown = _topExpanded ? snapshot.TopProcesses.Count : Math.Min(collapsedRows, snapshot.TopProcesses.Count);
        TopAppsToggle.Content = _topExpanded ? "收起" : $"展开 {snapshot.TopProcesses.Count - collapsedRows}";
        TopAppsToggle.Visibility = snapshot.TopProcesses.Count > collapsedRows ? Visibility.Visible : Visibility.Collapsed;
        TopAppsHost.Children.Clear();
        double nameWidth = _layout.TwoColumns ? 92 : 130;
        for (int i = 0; i < shown; i++)
            TopAppsHost.Children.Add(BuildProcRow(snapshot.TopProcesses[i], nameWidth));
    }

    private void OnTopAppsToggle(object sender, RoutedEventArgs e)
    {
        _topExpanded = !_topExpanded;
        UpdateTopApps(_app.Monitor.Latest);
        if (IsVisible)
            PositionNearCursor();
    }

    private static FrameworkElement BuildProcRow(ProcInfo process, double nameWidth)
    {
        var grid = new Grid { Height = 18, Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

        var name = new TextBlock { Text = process.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        // Two star columns sized by the percentage: the fill Border in the first one becomes the bar.
        var track = new Border { Height = 8, Background = Res<Brush>("TrackBg"), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var fillHost = new Grid();
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(process.Percent, 0.2), GridUnitType.Star) });
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - process.Percent, 0.2), GridUnitType.Star) });
        fillHost.Children.Add(new Border { Background = Res<Brush>("Accent"), CornerRadius = new CornerRadius(4) });
        track.Child = fillHost;

        var percent = new TextBlock { Text = process.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%", Foreground = Res<Brush>("TextSecondary"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        Grid.SetColumn(track, 1);
        Grid.SetColumn(percent, 2);
        grid.Children.Add(name);
        grid.Children.Add(track);
        grid.Children.Add(percent);
        return grid;
    }
}
