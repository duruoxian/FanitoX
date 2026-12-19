namespace Fanito.Core;

/// <summary>单实例命令行，与 Windows 版的命名事件语义对齐。</summary>
public static class SingleInstanceCommands
{
    public const string Show = "show";
    public const string Exit = "exit";
}

/// <summary>
/// 单实例通道。Linux 实现是 $XDG_RUNTIME_DIR/fanito.sock 的 UnixDomainSocket：
/// bind 失败说明已有实例，连上去转发命令即可；陈旧 socket 先尝试连接再删除。
/// </summary>
public interface ISingleInstance : IDisposable
{
    /// <summary>true 表示本进程是唯一实例，可继续启动 UI。</summary>
    bool TryBecomePrimary();

    /// <summary>向已存在的实例转发命令（<see cref="SingleInstanceCommands"/>）。</summary>
    bool TrySend(string command);

    /// <summary>由首个实例监听转发来的命令。</summary>
    void StartListening(Action<string> onCommand);
}