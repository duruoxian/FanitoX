using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 兼容外壳：单实例逻辑在 <see cref="LinuxSingleInstance"/>（lock + UnixDomainSocket + 目录/socket 权限校验）。
/// 保留这个类名只是为了不打断旧调用点；组合根已经直接使用 LinuxSingleInstance。
/// </summary>
public sealed class UnixSocketSingleInstance : ISingleInstance
{
    private readonly LinuxSingleInstance _inner;

    public UnixSocketSingleInstance(AppPaths paths) => _inner = new LinuxSingleInstance(paths);

    public UnixSocketSingleInstance(string runtimeDirectory) => _inner = new LinuxSingleInstance(runtimeDirectory);

    public string SocketPath => _inner.SocketPath;

    public bool TryBecomePrimary() => _inner.TryBecomePrimary();

    public bool TrySend(string command) => _inner.TrySend(command);

    public void StartListening(Action<string> onCommand) => _inner.StartListening(onCommand);

    public void Dispose() => _inner.Dispose();
}