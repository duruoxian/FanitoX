using Avalonia.Controls;
using Avalonia.Input;
using Fanito.Core;

namespace Fanito.UI.Panel;

/// <summary>One fan: measured speed, where the reading comes from, the bar and (in manual mode) the slider.</summary>
public partial class FanCardView : UserControl
{
    private bool _editing;
    private bool _syncing;

    public FanCardView()
    {
        InitializeComponent();
        SpeedSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _syncing)
                return;
            ManualLabel.Text = $"{SpeedSlider.Value:0}%";
            SpeedChanged?.Invoke(this, (float)SpeedSlider.Value);
        };

        // While the thumb is held, an incoming refresh must not yank the value back under the pointer.
        SpeedSlider.PointerPressed += (_, _) => _editing = true;
        SpeedSlider.PointerReleased += (_, _) => _editing = false;
        SpeedSlider.PointerCaptureLost += (_, _) => _editing = false;
    }

    /// <summary>Raised while the user drags the manual slider, with the new percent.</summary>
    public event EventHandler<float>? SpeedChanged;

    /// <summary>Applies one snapshot of this fan; <paramref name="target"/> is the mode's target percent.</summary>
    public void Apply(FanState fan, FanMode mode, float manualSpeed, float? target)
    {
        NameText.Text = fan.Name;
        ValueText.Text = fan.Rpm is float rpm
            ? $"{rpm:0} rpm"
            : fan.Percent is float percent ? $"{percent:0}%" : "—";

        // Linux 的 FanState 只有当前读数，没有出厂的最小/最大转速，所以这里说来源和当前占空比。
        StatsText.Text = fan.Rpm.HasValue
            ? $"{(fan.Controllable ? "可调速" : "固件控制")} · {fan.Percent ?? 0:0}%"
            : fan.Controllable ? "可调速" : "固件控制";

        Bar.Percent = fan.Percent;
        Bar.TargetPercent = target;

        bool showManual = mode == FanMode.Manual && fan.Controllable;
        ManualPanel.IsVisible = showManual;
        if (showManual && !_editing)
        {
            _syncing = true;
            SpeedSlider.Value = Math.Round(Math.Clamp(manualSpeed, 0f, 100f));
            ManualLabel.Text = $"{SpeedSlider.Value:0}%";
            _syncing = false;
        }
    }
}