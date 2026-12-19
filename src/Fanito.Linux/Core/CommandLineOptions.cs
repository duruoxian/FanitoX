namespace Fanito.Core;

/// <summary>
/// 命令行解析。消费 --version / --exit / --probe / --render-dir / --demo / --tray；
/// --tab / --mode 用于把「再次启动时打开设置」的意图带进单实例通道。
/// --no-elevate 仍然接受但无效果（GUI 本就普通用户）。
/// 两种写法都收：--render-dir=DIR 与 --render-dir DIR。
/// </summary>
public sealed class CommandLineOptions
{
    public bool Version { get; init; }
    public bool Exit { get; init; }
    public bool Probe { get; init; }
    public bool Demo { get; init; }
    public bool Tray { get; init; }
    public string? RenderDir { get; init; }
    public string? Tab { get; init; }
    public string? Mode { get; init; }

    public static CommandLineOptions Parse(IEnumerable<string> args)
    {
        var list = args.ToList();
        bool version = false, exit = false, probe = false, demo = false, tray = false;
        string? renderDir = null, tab = null, mode = null;

        for (int i = 0; i < list.Count; i++)
        {
            var arg = list[i].Trim();
            if (arg.Length == 0)
                continue;

            switch (arg)
            {
                case "--version":
                case "-v":
                    version = true;
                    break;
                case "--exit":
                    exit = true;
                    break;
                case "--probe":
                    probe = true;
                    break;
                case "--demo":
                    demo = true;
                    break;
                case "--tray":
                    tray = true;
                    break;
                case "--no-elevate":
                    break;
                default:
                    if (TakeValue(list, ref i, "--render-dir", out var dir))
                        renderDir = dir;
                    else if (TakeValue(list, ref i, "--tab", out var tabValue))
                        tab = tabValue;
                    else if (TakeValue(list, ref i, "--mode", out var modeValue))
                        mode = modeValue;
                    break;
            }
        }

        return new CommandLineOptions
        {
            Version = version,
            Exit = exit,
            Probe = probe,
            Demo = demo,
            Tray = tray,
            RenderDir = string.IsNullOrWhiteSpace(renderDir) ? null : renderDir,
            Tab = tab,
            Mode = mode,
        };
    }

    private static bool TakeValue(List<string> args, ref int index, string name, out string value)
    {
        value = "";
        var arg = args[index];
        if (arg.Equals(name, StringComparison.Ordinal))
        {
            if (index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[++index];
                return true;
            }
            return false;
        }

        if (arg.StartsWith(name + "=", StringComparison.Ordinal))
        {
            value = arg[(name.Length + 1)..];
            return true;
        }

        return false;
    }
}