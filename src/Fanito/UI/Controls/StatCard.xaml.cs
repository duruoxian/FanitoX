using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Fanito.Models;

namespace Fanito.UI.Controls;

/// <summary>One system block: title, small secondary value, big primary value and its sparkline.</summary>
public partial class StatCard : UserControl
{
    public StatCard() => InitializeComponent();

    public string Title { set => TitleText.Text = value; }

    public string Value { set => ValueText.Text = value; }

    public string Sub { set => SubText.Text = value; }

    /// <summary>Theme key of the line's colour, resolved like a DynamicResource so a theme switch recolours the card.</summary>
    public string SeriesKey { set => Spark.SetResourceReference(Sparkline.SeriesBrushProperty, value); }

    public void SetSeries(Func<Sample, float?> getter, IReadOnlyList<Sample> window)
        => Spark.Values = window.Select(x => getter(x) is float v && float.IsFinite(v) ? (double?)v : null).ToList();
}
