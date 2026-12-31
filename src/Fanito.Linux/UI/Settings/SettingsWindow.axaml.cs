using Avalonia.Controls;

namespace Fanito.UI.Settings;

/// <summary>
/// 设置窗口的外壳：托盘菜单「设置…」与单实例的 settings 命令都用它。
/// 内容就是 <see cref="SettingsView"/>，卡片样式不会和面板内嵌版本分叉。
/// </summary>
public partial class SettingsWindow : Window
{
    public event Action? SettingsSaved;
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(SettingsContext context)
        : this()
    {
        Context = context;
        View.Attach(context);
        View.SettingsSaved += () => SettingsSaved?.Invoke();
        Activated += (_, _) => View.RefreshDisplayOptions();
    }

    /// <summary>设置页依赖的接口集合；XAML 设计器构造时可能为 null。</summary>
    public SettingsContext? Context { get; }
}
