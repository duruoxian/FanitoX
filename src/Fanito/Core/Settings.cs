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

/// <summary>Piecewise-linear temperature → fan percent curve.</summary>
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

public sealed class Settings
{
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

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fanito");

    public static string DefaultPath => Path.Combine(DefaultDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static Settings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions) is { } loaded)
            {
                loaded.Normalize();
                return loaded;
            }
        }
        catch
        {
        }

        var fresh = new Settings();
        fresh.Normalize();
        return fresh;
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
        }
    }

    public void Normalize()
    {
        Curves ??= new();
        ManualSpeeds ??= new();
        HiddenBlocks ??= new();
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
