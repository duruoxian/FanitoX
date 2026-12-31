using Fanito.Core;

internal static class SettingsTests
{
    public static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Fanito-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");
        try
        {
            File.WriteAllText(path, "{\"RefreshIntervalMs\":2000,\"Fahrenheit\":true}");
            var legacy = Settings.Load(path, out string? warning);
            Require(warning is null && legacy.PanelStyle == PanelStyle.Compact
                && legacy.PanelPlacement == PanelPlacement.Tray && !legacy.KeepPanelOpen
                && legacy.PanelX is null && legacy.PanelY is null && legacy.RefreshIntervalMs == 2000,
                "Legacy settings must select the compact tray panel without losing existing values.");

            legacy.PanelStyle = PanelStyle.Strip;
            legacy.PanelPlacement = PanelPlacement.Remember;
            legacy.KeepPanelOpen = true;
            legacy.PanelX = -1920.5;
            legacy.PanelY = 140.25;
            Require(legacy.Save(path), "Display settings must save successfully.");
            var restored = Settings.Load(path, out warning);
            Require(warning is null && restored.PanelStyle == PanelStyle.Strip
                && restored.PanelPlacement == PanelPlacement.Remember && restored.KeepPanelOpen
                && restored.PanelX == -1920.5 && restored.PanelY == 140.25 && restored.Fahrenheit,
                "Display settings must retain physical coordinates on a monitor left of the primary display.");

            foreach (string value in new[] { "99", "-1", "\"FutureStyle\"", "{}", "null" })
            {
                File.WriteAllText(path, "{\"PanelStyle\":" + value + ",\"PanelPlacement\":" + value
                    + ",\"Fahrenheit\":true,\"RefreshIntervalMs\":2000}");
                var unknown = Settings.Load(path, out warning);
                Require(warning is null && unknown.PanelStyle == PanelStyle.Compact
                    && unknown.PanelPlacement == PanelPlacement.Tray && unknown.Fahrenheit
                    && unknown.RefreshIntervalMs == 2000,
                    "Unknown display options must fall back without resetting unrelated settings: " + value);
            }

            foreach (var coordinates in new (double? X, double? Y)[]
            {
                (null, 2), (2, null), (double.NaN, 2), (2, double.PositiveInfinity), (double.NegativeInfinity, 2),
            })
            {
                var invalid = new Settings { PanelX = coordinates.X, PanelY = coordinates.Y,
                    PanelStyle = (PanelStyle)100, PanelPlacement = (PanelPlacement)(-1) };
                invalid.Normalize();
                Require(invalid.PanelX is null && invalid.PanelY is null
                    && invalid.PanelStyle == PanelStyle.Compact && invalid.PanelPlacement == PanelPlacement.Tray,
                    "Invalid coordinates and enum values must normalize to safe defaults.");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
