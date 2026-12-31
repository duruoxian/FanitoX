using System.Text.Json;
using Avalonia;
using Fanito.Core;
using Fanito.UI.Chrome;
using Fanito.UI.Settings.Tray;

internal static class DisplayTests
{
    public static void Run()
    {
        static void Verify(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
        }
        var old = JsonSerializer.Deserialize<AppSettings>("{\"RefreshIntervalMs\":2000}", AppSettings.JsonOptions)!;
        Verify(old.PanelStyle == PanelStyle.Compact && old.PanelPlacement == PanelPlacement.Tray && !old.KeepPanelOpen,
            "Legacy settings need lightweight defaults.");
        var invalid = JsonSerializer.Deserialize<AppSettings>("{\"PanelStyle\":\"Future\",\"PanelPlacement\":999,\"RefreshIntervalMs\":2000}", AppSettings.JsonOptions)!;
        invalid.Normalize();
        Verify(invalid.PanelStyle == PanelStyle.Compact && invalid.PanelPlacement == PanelPlacement.Tray && invalid.RefreshIntervalMs == 2000,
            "Unknown display options should preserve unrelated settings.");
        foreach (var value in new[] { "null", "{}", "[1]", "true" })
        {
            var fallback = JsonSerializer.Deserialize<AppSettings>("{\"PanelStyle\":" + value + ",\"PanelPlacement\":" + value + ",\"RefreshIntervalMs\":2000}", AppSettings.JsonOptions)!;
            Verify(fallback.PanelStyle == PanelStyle.Compact && fallback.PanelPlacement == PanelPlacement.Tray && fallback.RefreshIntervalMs == 2000,
                "Display token fallback must preserve other settings: " + value);
        }
        invalid.PanelX = double.NaN; invalid.PanelY = -120;
        invalid.Normalize();
        Verify(invalid.PanelX is null && invalid.PanelY is null, "Nonfinite coordinates must reset together.");
        invalid.PanelX = -1700; invalid.PanelY = -100;
        invalid.Normalize();
        var roundtrip = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(invalid, AppSettings.JsonOptions), AppSettings.JsonOptions)!;
        Verify(roundtrip.PanelX == -1700 && roundtrip.PanelY == -100, "Negative monitor coordinates must survive serialization.");
        var area = new PixelRect(-1920, -200, 1920, 1080);
        Verify(WindowPlacement.ConstrainPoint(new PixelPoint(-9000, 9000), area, 420, 56) == new PixelPoint(-1912, 816),
            "Remembered position should remain inside a negative-origin work area.");
        Verify(WindowPlacement.ConstrainPoint(new PixelPoint(500, 500), new PixelRect(0, 0, 200, 100), 420, 250) == new PixelPoint(8, 8),
            "Oversized panels need a stable screen origin.");
        var limits = PanelSizeLimits.FromWorkArea(new PixelRect(-800, -200, 800, 600), 2);
        Verify(limits.FitWidth(420) == 376 && limits.FitHeight(900) == 276,
            "High-DPI small screens must constrain the window size, not just its origin.");
        Verify(limits.FitWidth(320) == 320,
            "A compact panel that fits must keep its natural width.");
        var tiny = PanelSizeLimits.FromWorkArea(new PixelRect(0, 0, 20, 20), 2);
        Verify(tiny.FitWidth(420) == 1 && tiny.FitHeight(100) == 1,
            "Extremely small work areas must produce positive bounded dimensions.");
        Console.WriteLine("Display settings migration and placement tests passed.");
    }
}
