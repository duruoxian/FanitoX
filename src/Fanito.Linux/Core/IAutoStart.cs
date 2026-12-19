namespace Fanito.Core;

/// <summary>
/// 开机自启。Windows 版用 schtasks /RL HIGHEST；Linux 版用 ~/.config/autostart/fanito.desktop，
/// 自启本身不能提权，写 pwm 依赖事先配好的 udev 权限。
/// </summary>
public interface IAutoStart
{
    bool IsEnabled { get; }

    void Enable();

    void Disable();
}