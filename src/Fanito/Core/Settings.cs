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

public enum PanelStyle
{
    Compact,
    Detailed,
    Strip,
}

/// <summary>Display options can safely fall back when a newer version wrote an unknown enum name.</summary>
public sealed class DisplayEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var named)
            && Enum.IsDefined(named))
            return named;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int numeric))
        {
            var value = (T)Enum.ToObject(typeof(T), numeric);
            if (Enum.IsDefined(value))
                return value;
        }

        reader.Skip();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

public enum PanelPlacement
{
    Tray,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Remember,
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
    [JsonConverter(typeof(DisplayEnumConverter<PanelStyle>))]
    public PanelStyle PanelStyle { get; set; } = PanelStyle.Compact;
    [JsonConverter(typeof(DisplayEnumConverter<PanelPlacement>))]
    public PanelPlacement PanelPlacement { get; set; } = PanelPlacement.Tray;
    public bool KeepPanelOpen { get; set; }
    /// <summary>Remembered window origin in physical screen pixels, including negative monitor coordinates.</summary>
    public double? PanelX { get; set; }
    public double? PanelY { get; set; }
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

    // The settings window and the exit path can both save; they must not write the same .tmp file.
    private static readonly object SaveSync = new();

    public static Settings Load(string path) => Load(path, out _);

    /// <summary>
    /// Reads the settings. A damaged file is never silently replaced by the defaults: the previous, atomic
    /// save left a .bak next to it, and when even that is unusable the damaged file is kept for inspection.
    /// <paramref name="warning"/> is null when the file was read cleanly (or did not exist yet).
    /// </summary>
    public static Settings Load(string path, out string? warning)
    {
        warning = null;
        string backup = path + ".bak";
        if (File.Exists(path))
        {
            if (TryRead(path, out var loaded))
                return loaded;
            if (File.Exists(backup) && TryRead(backup, out loaded))
            {
                warning = "设置文件损坏，已从备份 settings.json.bak 恢复。";
                return loaded;
            }

            warning = "设置文件损坏，已改用默认设置（原文件另存为 settings.json.corrupt）。";
            try
            {
                File.Copy(path, path + ".corrupt", overwrite: true);
            }
            catch (Exception ex)
            {
                App.Log("settings: could not keep the damaged file: " + ex.Message);
            }
        }
        else if (File.Exists(backup) && TryRead(backup, out var recovered))
        {
            // The last save was interrupted between the rename steps: the backup is the newest intact copy.
            warning = "设置文件缺失，已从备份 settings.json.bak 恢复。";
            return recovered;
        }

        var fresh = new Settings();
        fresh.Normalize();
        return fresh;
    }

    private static bool TryRead(string path, out Settings settings)
    {
        try
        {
            if (JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions) is { } loaded)
            {
                loaded.Normalize();
                settings = loaded;
                return true;
            }
            App.Log("settings: " + path + " has no content");
        }
        catch (Exception ex)
        {
            App.Log("settings: cannot read " + path + ": " + ex.Message);
        }

        settings = null!;
        return false;
    }

    /// <summary>
    /// Writes to a temporary file first and then swaps it in, keeping the previous version as .bak: a crash
    /// or a full disk in the middle of the write can then never leave a truncated settings.json behind.
    /// Returns false when nothing was written; the caller is responsible for telling the user.
    /// </summary>
    public bool Save(string path)
    {
        lock (SaveSync)
        {
            string temp = path + ".tmp";
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
                if (File.Exists(path))
                    File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
                else
                    File.Move(temp, path);
                return true;
            }
            catch (Exception ex)
            {
                App.Log("settings: save failed: " + ex.Message);
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch
                {
                }

                return false;
            }
        }
    }

    public void Normalize()
    {
        Curves ??= new();
        ManualSpeeds ??= new();
        HiddenBlocks ??= new();
        if (!Enum.IsDefined(PanelStyle))
            PanelStyle = PanelStyle.Compact;
        if (!Enum.IsDefined(PanelPlacement))
            PanelPlacement = PanelPlacement.Tray;
        if (PanelX is not double x || PanelY is not double y || !double.IsFinite(x) || !double.IsFinite(y))
            PanelX = PanelY = null;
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
