using Avalonia;
using Avalonia.Styling;

namespace Fanito.UI.Chrome;

/// <summary>
/// 主题切换入口。
/// App.axaml 已把 Light.axaml / Dark.axaml 按 ThemeVariant 分桶注册在 ThemeDictionaries 里，
/// 所以 Apply 只改 Application.RequestedThemeVariant：Avalonia 原地替换命中的主题字典，
/// Application.Resources.MergedDictionaries 一个条目都不动，窗口和控件树也不需要重建。
/// </summary>
public static class ThemeManager
{
    /// <summary>当前实际生效的是不是深色。跟随系统时也读得对。</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>当前实际生效的主题变体。</summary>
    public static ThemeVariant Current => IsDark ? ThemeVariant.Dark : ThemeVariant.Light;

    /// <summary>切换到指定明暗。true = 深色，false = 浅色。</summary>
    public static void Apply(bool dark)
    {
        if (Application.Current is not { } app)
            return;

        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <summary>在明暗之间翻转。</summary>
    public static void Toggle() => Apply(!IsDark);
}