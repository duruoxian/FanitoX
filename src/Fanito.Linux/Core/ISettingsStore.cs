namespace Fanito.Core;

/// <summary>设置的读写边界；演示模式用内存实现，真实运行走 XDG 路径下的 JSON。</summary>
public interface ISettingsStore
{
    /// <summary>设置文件的落盘路径；内存实现返回一个占位串。</summary>
    string Path { get; }

    /// <summary>最近一次 Load/Save 的失败原因；成功时为 null。UI 据此显示「设置被重置/没写进去」。</summary>
    string? LastError { get; }

    AppSettings Load();

    /// <summary>接口兼容用的保存入口；真实实现应等价于 <see cref="TrySave"/> 且失败时抛出。</summary>
    void Save(AppSettings settings);

    /// <summary>保存并回报失败原因，成功为 true。原子写，失败不会破坏已有文件。</summary>
    bool TrySave(AppSettings settings, out string? error);
}