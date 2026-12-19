using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// $XDG_RUNTIME_DIR/fanito.sock 的 UnixDomainSocket 单实例。
/// 骨架阶段只声明边界：bind 失败则 connect 转发；陈旧 socket 先试连再删。
/// </summary>
public sealed class UnixSocketSingleInstance : ISingleInstance
{
    private readonly string _socketPath;

    public UnixSocketSingleInstance(AppPaths paths) => _socketPath = paths.SocketFile;

    public string SocketPath => _socketPath;

    public bool TryBecomePrimary()
        => throw new NotImplementedException("UnixDomainSocket 单实例尚未实现。");

    public bool TrySend(string command)
        => throw new NotImplementedException("UnixDomainSocket 单实例尚未实现。");

    public void StartListening(Action<string> onCommand)
        => throw new NotImplementedException("UnixDomainSocket 单实例尚未实现。");

    public void Dispose()
    {
    }
}