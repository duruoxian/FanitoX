using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 兼容外壳：自启的实际写法在 <see cref="LinuxAutoStart"/>（$XDG_CONFIG_HOME/autostart/fanito.desktop，
/// 原子写、Exec 指向当前可执行文件）。这里只做委托，避免再出现「调用方拿到 NotImplementedException」。
/// </summary>
public sealed class DesktopAutoStart : IAutoStart
{
    private readonly LinuxAutoStart _inner;

    public DesktopAutoStart(AppPaths paths)
        : this(new LinuxAutoStart(paths))
    {
    }

    public DesktopAutoStart(LinuxAutoStart inner) => _inner = inner;

    public string DesktopFile => _inner.DesktopFile;

    public bool IsEnabled => _inner.IsEnabled;

    public void Enable() => _inner.Enable();

    public void Disable() => _inner.Disable();

    /// <summary>最近一次失败原因；成功时为 null。</summary>
    public string? LastError => _inner.LastError;
}