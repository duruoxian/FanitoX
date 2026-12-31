using Fanito.Core;

namespace Fanito.UI.Settings;

/// <summary>Keeps panel shortcuts from being overwritten by an already open settings page.</summary>
internal sealed class DisplaySettingsRebase
{
    private PanelStyle _style;
    private PanelPlacement _placement;
    private bool _keepOpen;

    public void Capture(AppSettings settings)
    {
        _style = settings.PanelStyle;
        _placement = settings.PanelPlacement;
        _keepOpen = settings.KeepPanelOpen;
    }

    public void Apply(AppSettings draft, AppSettings latest)
    {
        if (draft.PanelStyle == _style) draft.PanelStyle = latest.PanelStyle;
        if (draft.PanelPlacement == _placement) draft.PanelPlacement = latest.PanelPlacement;
        if (draft.KeepPanelOpen == _keepOpen) draft.KeepPanelOpen = latest.KeepPanelOpen;
        // A position drag belongs to the panel, never to the settings page.
        draft.PanelX = latest.PanelX;
        draft.PanelY = latest.PanelY;

        // Adopted external values are the new baseline even when the disk write fails.
        // Otherwise a retry would mistake them for user edits and overwrite newer shortcuts.
        Capture(latest);
    }
}
