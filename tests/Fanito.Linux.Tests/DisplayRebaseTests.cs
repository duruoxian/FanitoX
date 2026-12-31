using Fanito.Core;
using Fanito.UI.Settings;

internal static class DisplayRebaseTests
{
    public static void Run()
    {
        static void Verify(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var baseline = new DisplaySettingsRebase();
        var draft = new AppSettings { RefreshIntervalMs = 2000 };
        baseline.Capture(draft);
        var latest = new AppSettings
        {
            PanelStyle = PanelStyle.Strip,
            PanelPlacement = PanelPlacement.Remember,
            KeepPanelOpen = true,
            PanelX = -1600,
            PanelY = 200,
        };
        baseline.Apply(draft, latest);
        Verify(draft.PanelStyle == PanelStyle.Strip && draft.PanelPlacement == PanelPlacement.Remember
            && draft.KeepPanelOpen && draft.PanelX == -1600 && draft.PanelY == 200,
            "Unedited display options and the latest dragged position should survive an unrelated settings save.");
        Verify(draft.RefreshIntervalMs == 2000, "Display rebasing must preserve unrelated local edits.");

        // Simulate a failed disk write. The page keeps its draft, while the panel changes again.
        latest.PanelStyle = PanelStyle.Detailed;
        latest.PanelPlacement = PanelPlacement.TopRight;
        latest.KeepPanelOpen = false;
        latest.PanelX = null;
        latest.PanelY = null;
        baseline.Apply(draft, latest);
        Verify(draft.PanelStyle == PanelStyle.Detailed && draft.PanelPlacement == PanelPlacement.TopRight
            && !draft.KeepPanelOpen && draft.PanelX is null && draft.PanelY is null,
            "A failed save must not turn adopted shortcuts into local edits that overwrite later shortcuts.");

        baseline.Capture(draft);
        draft.PanelStyle = PanelStyle.Compact;
        latest.PanelStyle = PanelStyle.Strip;
        latest.PanelPlacement = PanelPlacement.BottomLeft;
        latest.KeepPanelOpen = true;
        latest.PanelX = -1900;
        latest.PanelY = -50;
        baseline.Apply(draft, latest);
        Verify(draft.PanelStyle == PanelStyle.Compact && draft.PanelPlacement == PanelPlacement.BottomLeft
            && draft.KeepPanelOpen && draft.PanelX == -1900 && draft.PanelY == -50,
            "An explicit local style should win while independently edited shortcut options are preserved.");

        // Another failed write must retain the user's style choice and keep adopting independent changes.
        latest.PanelStyle = PanelStyle.Detailed;
        latest.PanelPlacement = PanelPlacement.TopLeft;
        latest.KeepPanelOpen = false;
        baseline.Apply(draft, latest);
        Verify(draft.PanelStyle == PanelStyle.Compact && draft.PanelPlacement == PanelPlacement.TopLeft
            && !draft.KeepPanelOpen,
            "Retries must retain explicit local edits without freezing independently adopted options.");
        Console.WriteLine("Display settings rebase and failed-save retry tests passed.");
    }
}
