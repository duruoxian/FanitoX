using Avalonia.Controls;
using Fanito.Core;

namespace Fanito.UI.Panel;

/// <summary>One row of the "top CPU" list.</summary>
public partial class ProcRowView : UserControl
{
    public ProcRowView()
    {
        InitializeComponent();
    }

    /// <summary>Width the process name may take; the two-column layout gives the bar more room.</summary>
    public double NameWidth
    {
        set => NameText.Width = value;
    }

    public void Apply(ProcInfo process)
    {
        NameText.Text = process.Name;
        PercentText.Text = $"{process.Percent:0.0}%";

        // 两个星形列按百分比分宽度：填充段永远不会比轨道长，0% 也留得住一点点可见的线。
        double filled = Math.Clamp(process.Percent, 0.2, 100);
        FillHost.ColumnDefinitions[0].Width = new GridLength(filled, GridUnitType.Star);
        FillHost.ColumnDefinitions[1].Width = new GridLength(Math.Max(100 - filled, 0.2), GridUnitType.Star);
    }
}