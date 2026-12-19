using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Fanito.Core;
using Fanito.UI.Charts;

namespace Fanito.UI.Panel;

/// <summary>A system block: title, big value, one line of context and its sparkline.</summary>
public partial class StatCard : UserControl
{
    public StatCard()
    {
        InitializeComponent();
    }

    public string Title
    {
        set => TitleText.Text = value;
    }

    /// <summary>The big number ("50%", "8.2 GiB", "132 W").</summary>
    public string Headline
    {
        set => HeadlineText.Text = value;
    }

    /// <summary>The quiet line under it ("3.48 GHz", "52% · 15.7 GiB").</summary>
    public string Caption
    {
        set => CaptionText.Text = value;
    }

    /// <summary>Palette slot, so the sparkline matches the temperature line of the same metric.</summary>
    public int Slot
    {
        set => Spark.Slot = value;
    }

    /// <summary>Uses the fan series colour instead of the temperature one (the network card reads blue).</summary>
    public void UseFanSeriesPalette()
        => Spark.Bind(Sparkline.BaseBrushProperty, new DynamicResourceExtension("SeriesFan"));

    public void SetSeries(Func<SensorSnapshot, float?> getter, IReadOnlyList<HistoryPoint> window)
        => Spark.Values = window
            .Select(point => getter(point.Values) is float value && float.IsFinite(value) ? (double?)value : null)
            .ToList();
}