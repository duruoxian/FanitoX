using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Fanito.Core;

namespace Fanito.Platform.Linux;

/// <summary>
/// 单实例，两件东西配合：
///   1. $XDG_RUNTIME_DIR/fanito.lock —— FileShare.None 打开，Unix 上就是 flock(LOCK_EX|LOCK_NB)，
///      持锁成功说明本进程是第一个；进程退出（包括被 kill）内核自动释放。
///   2. $XDG_RUNTIME_DIR/fanito.sock —— UnixDomainSocket，第二个实例把命令行发过来后立即退出，
///      第一个实例收到 show/exit 后驱动 UI。
///
/// XDG_RUNTIME_DIR 缺失时退回 ~/.cache/fanito（运行期文件不该塞进配置目录）。
/// 陈旧 socket 的处理顺序：先拿锁，再试连——连得上说明还有活着的监听者；
/// 连不上（ECONNREFUSED）就删掉重建。第一个实例 Dispose / 进程退出时清理 socket 与 lock。
/// </summary>
public sealed class LinuxSingleInstance : ISingleInstance
{
    public const string LockFileName = "fanito.lock";
    public const string SocketFileName = "fanito.sock";

    /// <summary>sun_path 是 108 字节（含结尾 0），留出余量按 100 判断。</summary>
    private const int SocketPathByteLimit = 100;

    /// <summary>一行命令最多读这么多字节，防止对端一直不发换行。</summary>
    private const int MaxCommandLength = 64;

    private readonly string _directory;
    private readonly string _lockPath;
    private readonly string _socketPath;
    private readonly object _gate = new();

    private FileStream? _lockStream;
    private Socket? _listener;
    private CancellationTokenSource? _lifetime;
    private Action<string>? _onCommand;
    private SynchronizationContext? _context;
    private EventHandler? _processExitHandler;
    private bool _primary;
    private bool _disposed;

    public LinuxSingleInstance(AppPaths paths)
        : this(ResolveRuntimeDirectory())
    {
    }

    /// <summary>指定运行期目录（测试或自定义部署用）；目录下放 lock 与 socket。</summary>
    public LinuxSingleInstance(string runtimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
            throw new ArgumentException("运行期目录不能为空。", nameof(runtimeDirectory));

        _directory = PrepareDirectory(runtimeDirectory);
        _lockPath = System.IO.Path.Combine(_directory, LockFileName);
        _socketPath = System.IO.Path.Combine(_directory, SocketFileName);
    }

    public string RuntimeDirectory => _directory;

    public string LockPath => _lockPath;

    public string SocketPath => _socketPath;

    /// <summary>本进程是否已经持锁并监听。</summary>
    public bool IsPrimary => _primary;

    /// <summary>
    /// $XDG_RUNTIME_DIR，缺失时 ~/.cache/fanito。
    /// 注意：AppPaths 的回退是 ~/.local/state/fanito，而运行期 socket 按移植约定放 ~/.cache，
    /// 因此这里自己解析；XDG_RUNTIME_DIR 存在时结果与 AppPaths.SocketFile 完全一致。
    /// </summary>
    public static string ResolveRuntimeDirectory()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtime))
            return runtime;

        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return System.IO.Path.Combine(home, ".cache", "fanito");
    }

    public bool TryBecomePrimary()
    {
        ThrowIfDisposed();
        if (_primary)
            return true;

        // 只收紧自己新建的目录；XDG_RUNTIME_DIR 由 systemd 管，权限本来就是 0700，别去动它。
        var created = !Directory.Exists(_directory);
        Directory.CreateDirectory(_directory);
        if (created)
            RestrictDirectory();

        FileStream lockStream;
        try
        {
            // FileShare.None 在 Unix 上映射到 flock(LOCK_EX | LOCK_NB)：第二个进程直接 IOException。
            lockStream = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return false;
        }

        try
        {
            // 把 pid 写进去，崩溃排查时能看出上一次是谁。
            lockStream.SetLength(0);
            var pid = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n");
            lockStream.Write(pid, 0, pid.Length);
            lockStream.Flush();
        }
        catch (IOException)
        {
            lockStream.Dispose();
            return false;
        }

        if (File.Exists(_socketPath))
        {
            // 锁已经拿到，说明没有别的 fanito 在跑；socket 还能连上则是别的监听者（旧版本），让位。
            if (SocketIsAlive())
            {
                lockStream.Dispose();
                return false;
            }

            TryDelete(_socketPath);
        }

        Socket listener;
        try
        {
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
            RestrictSocket();
            listener.Listen(4);
        }
        catch (Exception e) when (e is SocketException or IOException or ArgumentException or PlatformNotSupportedException)
        {
            // 不删这里：bind 失败可能是另一进程正好抢先 bind，删掉名字会打断它。
            // 陈旧 socket 已经在上面按“连不上”处理过了。
            lockStream.Dispose();
            return false;
        }

        _lockStream = lockStream;
        _listener = listener;
        _primary = true;

        // UI 层可能不调用 Dispose（Avalonia 关闭过程由 desktop.Shutdown 接管），
        // 这里挂 ProcessExit 兜底，保证正常退出和 SIGTERM 都清掉 socket。
        _processExitHandler = (_, _) => ReleaseResources();
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

        if (_onCommand is not null)
            StartAcceptLoop();

        return true;
    }

    public bool TrySend(string command)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(command))
            return false;
        if (!File.Exists(_socketPath))
            return false;

        var trimmed = command.Trim();
        if (trimmed.Length > MaxCommandLength)
            trimmed = trimmed[..MaxCommandLength];

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(_socketPath));
            var payload = Encoding.UTF8.GetBytes(trimmed + "\n");
            socket.Send(payload);
            socket.Shutdown(SocketShutdown.Send);

            // 有 ack 说明首个实例确实处理了；对端忙、没来得及 ack 也算命令已送达。
            socket.ReceiveTimeout = 1000;
            var ack = new byte[16];
            try
            {
                socket.Receive(ack);
            }
            catch (SocketException)
            {
            }

            return true;
        }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or ArgumentException)
        {
            return false;
        }
    }

    public void StartListening(Action<string> onCommand)
    {
        ArgumentNullException.ThrowIfNull(onCommand);
        ThrowIfDisposed();

        _onCommand = onCommand;

        // App 在 UI 线程调用这里；回调必须回到 UI 线程，否则 desktop.Shutdown/窗口 Show 会炸。
        _context = SynchronizationContext.Current;

        if (_primary && _lifetime is null)
            StartAcceptLoop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ReleaseResources();
    }

    private void StartAcceptLoop()
    {
        var listener = _listener;
        if (listener is null || _lifetime is not null)
            return;

        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        var token = lifetime.Token;

        _ = Task.Run(() => AcceptLoopAsync(listener, token), CancellationToken.None);
    }

    private async Task AcceptLoopAsync(Socket listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                    break;
                continue;
            }

            _ = HandleClientAsync(client, token);
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var stream = new NetworkStream(client, ownsSocket: false);
                var command = await ReadCommandAsync(stream, token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(command))
                    return;
                if (command.Length > MaxCommandLength)
                    command = command[..MaxCommandLength];

                try
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("ok\n"), token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
                {
                }

                Dispatch(command);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private static async Task<string?> ReadCommandAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MaxCommandLength + 1];
        var length = 0;

        while (length < buffer.Length)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException)
            {
                return null;
            }

            if (read == 0)
                break;

            length += read;
            var newline = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (newline >= 0)
            {
                length = newline;
                break;
            }
        }

        if (length == 0)
            return null;

        return Encoding.UTF8.GetString(buffer, 0, length).Trim('\r', ' ', '\t');
    }

    private void Dispatch(string command)
    {
        var handler = _onCommand;
        if (handler is null)
            return;

        if (_context is { } context)
            context.Post(static state =>
            {
                var (callback, payload) = ((Action<string>, string))state!;
                callback(payload);
            }, (handler, command));
        else
            handler(command);
    }

    private bool SocketIsAlive()
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            var connect = probe.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath));
            // 没人监听时 UDS 的 connect 立刻 ECONNREFUSED；backlog 满时才可能等，给 250ms 上限。
            if (!connect.Wait(TimeSpan.FromMilliseconds(250)))
                return true; // 超时说明有人在听但 backlog 满，别删
            return probe.Connected;
        }
        catch (Exception e) when (e is SocketException or IOException or AggregateException or ObjectDisposedException)
        {
            return false;
        }
    }

    private void ReleaseResources()
    {
        // Dispose 与 ProcessExit 可能同时进来；清理要幂等，第二次看到全是 null。
        lock (_gate)
        {
            if (_processExitHandler is not null)
            {
                try
                {
                    AppDomain.CurrentDomain.ProcessExit -= _processExitHandler;
                }
                catch
                {
                }

                _processExitHandler = null;
            }

            var lifetime = Interlocked.Exchange(ref _lifetime, null);
            if (lifetime is not null)
            {
                try
                {
                    lifetime.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                lifetime.Dispose();
            }

            var listener = Interlocked.Exchange(ref _listener, null);
            if (listener is not null)
            {
                try
                {
                    listener.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            var lockStream = Interlocked.Exchange(ref _lockStream, null);
            var wasPrimary = _primary;
            _primary = false;

            // 先关句柄再删文件：Windows 上打开中的文件删不掉（Linux 上 unlink 打开中的文件虽然可以，
            // 但顺序统一后两边行为一致，测试也能在 Windows 上跑）。
            lockStream?.Dispose();

            if (wasPrimary)
            {
                TryDelete(_socketPath);
                TryDelete(_lockPath);
            }
        }
    }

    /// <summary>
    /// 目录权限：$XDG_RUNTIME_DIR 正常情况下已是 0700；~/.cache/fanito 若已存在且属主不对会抛。
    /// 自建目录收紧到 0700，避免同机其他用户连 socket 或读 lock 里的 pid。
    /// </summary>
    private void RestrictDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private void RestrictSocket()
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(_socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    /// <summary>
    /// 路径太长时 AF_UNIX bind 会报 ENAMETOOLONG：把 socket+lock 挪到 /tmp/fanito-&lt;hash&gt;，
    /// hash 由原目录决定，所以同一用户每次落在同一个位置（锁仍然有效）。
    /// </summary>
    private static string PrepareDirectory(string runtimeDirectory)
    {
        var full = System.IO.Path.GetFullPath(runtimeDirectory);
        var socketPath = System.IO.Path.Combine(full, SocketFileName);
        if (Encoding.UTF8.GetByteCount(socketPath) <= SocketPathByteLimit)
            return full;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))
            .ToLowerInvariant()[..10];
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fanito-" + hash);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(LinuxSingleInstance));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}