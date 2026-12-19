using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// ~/.config/autostart/fanito.desktop。骨架阶段先能判断是否已启用，
/// 写入/删除由设置与托盘负责；自启无法提权，文案必须说明 udev 权限前提。
/// </summary>
public sealed class DesktopAutoStart : IAutoStart
{
    private readonly AppPaths _paths;

    public DesktopAutoStart(AppPaths paths) => _paths = paths;

    public string DesktopFile => _paths.AutoStartFile;

    public bool IsEnabled => File.Exists(DesktopFile);

    public void Enable()
        => throw new NotImplementedException("写 fanito.desktop 尚未实现。");

    public void Disable()
        => throw new NotImplementedException("删 fanito.desktop 尚未实现。");
}