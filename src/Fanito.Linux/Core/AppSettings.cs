using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fanito.Core;

public enum TrayReading
{
    None,
    Temperature,
    Fan,
    Power,
    Cpu,
    Memory,
    Network,
}

public enum FanMode
{
    Auto,
    Quiet,
    Balanced,
    Strong,
    Manual,
}

public enum HandBack
{
    Minutes15,
    Minutes30,
    Minutes60,
    Never,
}

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public enum PanelStyle { Compact, Detailed, Strip }
public enum PanelPlacement { Tray, TopLeft, TopRight, BottomLeft, BottomRight, Remember }

public sealed class DisplayEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse<T>(reader.GetString(), true, out var named) && Enum.IsDefined(named)) return named;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
        {
            var value = (T)Enum.ToObject(typeof(T), number);
            if (Enum.IsDefined(value)) return value;
        }
        reader.Skip();
        return default;
    }
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

public sealed class FanCurvePoint
{
    public float Temp { get; set; }
    public float Percent { get; set; }

    public FanCurvePoint()
    {
    }

    public FanCurvePoint(float temp, float percent)
    {
        Temp = temp;
        Percent = percent;
    }
}

/// <summary>分段线性的温度 → 风扇百分比曲线。</summary>
public sealed class FanCurve
{
    public List<FanCurvePoint> Points { get; set; } = new();

    public float Evaluate(float temp)
    {
        var pts = Points;
        if (pts.Count == 0)
            return 100f;
        if (temp <= pts[0].Temp)
            return pts[0].Percent;
        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            if (temp <= b.Temp)
            {
                float span = b.Temp - a.Temp;
                if (span <= 0.001f)
                    return b.Percent;
                float t = (temp - a.Temp) / span;
                return a.Percent + t * (b.Percent - a.Percent);
            }
        }

        return pts[^1].Percent;
    }

    public static FanCurve Default(string name) => name switch
    {
        "Quiet" => From(35, 20, 50, 25, 65, 40, 75, 60, 85, 85, 95, 100),
        "Strong" => From(35, 40, 50, 55, 65, 75, 75, 90, 85, 100),
        _ => From(35, 25, 50, 35, 65, 55, 75, 75, 85, 95, 90, 100),
    };

    private static FanCurve From(params float[] values)
    {
        var curve = new FanCurve();
        for (int i = 0; i + 1 < values.Length; i += 2)
            curve.Points.Add(new FanCurvePoint(values[i], values[i + 1]));
        return curve;
    }
}

public sealed class AlertRule
{
    public bool Enabled { get; set; }
    public float Limit { get; set; }
}

/// <summary>
/// 设置模型。属性名与 Windows 版 Core/Settings.cs 的 Settings 保持一致，JSON 键可互读；
/// 唯一的差别是路径来源：这里统一由 <see cref="AppPaths"/> 决定。
/// </summary>
public sealed class AppSettings
{
    [JsonConverter(typeof(DisplayEnumConverter<PanelStyle>))]
    public PanelStyle PanelStyle { get; set; } = PanelStyle.Compact;
    [JsonConverter(typeof(DisplayEnumConverter<PanelPlacement>))]
    public PanelPlacement PanelPlacement { get; set; } = PanelPlacement.Tray;
    public bool KeepPanelOpen { get; set; }
    public double? PanelX { get; set; }
    public double? PanelY { get; set; }
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public int RefreshIntervalMs { get; set; } = 1000;
    public bool LaunchAtLogin { get; set; }
    public TrayReading Tray { get; set; } = TrayReading.Temperature;
    public bool Fahrenheit { get; set; }
    public HandBack HandBack { get; set; } = HandBack.Minutes30;
    public bool LinkFans { get; set; } = true;
    public bool PauseWhenOmenHubRuns { get; set; }
    public Dictionary<string, FanCurve> Curves { get; set; } = new();
    public Dictionary<string, float> ManualSpeeds { get; set; } = new();
    public List<string> HiddenBlocks { get; set; } = new();
    public AlertRule CpuTemperature { get; set; } = new() { Enabled = true, Limit = 95 };
    public AlertRule CpuUsage { get; set; } = new() { Enabled = false, Limit = 90 };
    public AlertRule MemoryUsage { get; set; } = new() { Enabled = false, Limit = 90 };
    public AlertRule DiskUsage { get; set; } = new() { Enabled = true, Limit = 95 };
    public bool AlertSound { get; set; } = true;
    public bool AlertRepeat { get; set; } = true;

    /// <summary>
    /// 指定 hwmon 目录（可写 pwm 的 /sys/class/hwmon/hwmonN）。为空表示自动探测 HP hwmon。
    /// 写成属性才会被序列化；LinuxFanController 从这里读取，优先级低于 --hwmon 与环境变量。
    /// </summary>
    public string? HwmonPath { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>最近一次 Load 的失败原因；正常时为 null。UI / 日志据此提示「设置被重置」。</summary>
    public static string? LastLoadError { get; private set; }

    public static AppSettings Load(string path)
    {
        LastLoadError = null;

        if (!File.Exists(path))
            return CreateDefault();

        try
        {
            var json = File.ReadAllBytes(path);
            if (json.Length == 0)
            {
                LastLoadError = "设置文件为空，已使用默认值。";
                return CreateDefault();
            }

            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
            {
                LastLoadError = "设置文件内容是 null，已使用默认值。";
                BackupCorrupt(path);
                return CreateDefault();
            }

            loaded.Normalize();
            return loaded;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or JsonException
                                      or NotSupportedException
                                      or ArgumentException
                                      or System.Security.SecurityException)
        {
            LastLoadError = $"设置文件读取失败（{e.Message}），已使用默认值。";
            BackupCorrupt(path);
            return CreateDefault();
        }
    }

    /// <summary>原子保存并抛出失败原因；需要自行处理的调用方用 <see cref="TrySave"/>。</summary>
    public void Save(string path)
    {
        if (!TrySave(path, out string? error))
            throw new IOException(error ?? "保存设置失败。");
    }

    /// <summary>原子保存并回报失败原因（磁盘满、目录只读等），不再静默吞掉异常。</summary>
    public bool TrySave(string path, out string? error)
    {
        error = null;

        try
        {
            Normalize();
            var payload = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
            AtomicFile.Write(
                path,
                payload,
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                trailingNewline: true);
            return true;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or JsonException
                                      or NotSupportedException
                                      or ArgumentException
                                      or System.Security.SecurityException)
        {
            error = e.Message;
            return false;
        }
    }

    private static AppSettings CreateDefault()
    {
        var fresh = new AppSettings();
        fresh.Normalize();
        return fresh;
    }

    /// <summary>损坏的文件改名留档，避免下一次保存把用户原来的内容彻底覆盖掉。</summary>
    private static void BackupCorrupt(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Move(path, path + ".corrupt-" + stamp, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(PanelStyle)) PanelStyle = PanelStyle.Compact;
        if (!Enum.IsDefined(PanelPlacement)) PanelPlacement = PanelPlacement.Tray;
        if (PanelX is not double x || PanelY is not double y || !double.IsFinite(x) || !double.IsFinite(y)
            || x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
            PanelX = PanelY = null;
        Curves ??= new();
        ManualSpeeds ??= new();
        HiddenBlocks ??= new();
        HwmonPath = string.IsNullOrWhiteSpace(HwmonPath) ? null : HwmonPath.Trim();
        RefreshIntervalMs = Math.Clamp(RefreshIntervalMs, 300, 5000);
        EnsureCurve("Quiet");
        EnsureCurve("Balanced");
        EnsureCurve("Strong");
    }

    private void EnsureCurve(string name)
    {
        if (!Curves.TryGetValue(name, out var curve) || curve.Points is null || curve.Points.Count < 2)
            Curves[name] = FanCurve.Default(name);
    }
}
