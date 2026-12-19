namespace Fanito.Core;

/// <summary>设置的读写边界；演示模式用内存实现，真实运行走 XDG 路径下的 JSON。</summary>
public interface ISettingsStore
{
    /// <summary>设置文件的落盘路径；内存实现返回一个占位串。</summary>
    string Path { get; }

    AppSettings Load();

    void Save(AppSettings settings);
}