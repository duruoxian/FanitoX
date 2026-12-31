namespace Fanito.Core;

/// <summary>Explicit, isolated demo sessions for repeatable UI and resource checks.</summary>
public sealed record DemoSessionOptions(string Id, PanelStyle Style, bool ShowPanel, PanelPlacement Placement)
{
    public string EventPrefix => $"Fanito.Demo.Session{Id}.";
    public string DirectoryPath => Path.Combine(Settings.DefaultDir, "demo-sessions", Id);

    public static DemoSessionOptions? Parse(string[] args)
    {
        if (args.Any(a => new[] { "--demo-session", "--demo-view", "--demo-placement" }
            .Contains(a, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("Isolated demo options require an =value.");
        string? session = Value(args, "--demo-session=");
        string? view = Value(args, "--demo-view=");
        string? placementText = Value(args, "--demo-placement=");
        if (session is null && view is null && placementText is null)
            return null;
        if (!args.Contains("--demo") || args.Contains("--exit") || args.Contains("--settings")
            || args.Any(a => a.StartsWith("--render-dir=", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Isolated sessions require --demo and cannot combine with --exit, --settings or --render-dir.");
        if (!Guid.TryParseExact(session, "N", out var id))
            throw new ArgumentException("--demo-session must be a GUID in N format.");

        bool show = !string.Equals(view ?? "Hidden", "Hidden", StringComparison.OrdinalIgnoreCase);
        PanelStyle style = PanelStyle.Compact;
        if (show && (!Enum.TryParse(view, true, out style) || !Enum.IsDefined(style)
            || !Enum.GetNames<PanelStyle>().Contains(view, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("--demo-view must be Hidden, Compact, Strip or Detailed.");
        PanelPlacement placement = PanelPlacement.BottomRight;
        if (placementText is not null && (!Enum.TryParse(placementText, true, out placement)
            || !Enum.IsDefined(placement)
            || !Enum.GetNames<PanelPlacement>().Contains(placementText, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("--demo-placement must name a panel placement.");
        return new(id.ToString("N"), style, show, placement);
    }

    private static string? Value(string[] args, string prefix)
    {
        var matches = args.Where(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1)
            throw new ArgumentException("Duplicate option: " + prefix);
        return matches.Length == 0 ? null : matches[0][prefix.Length..];
    }
}
