using Fanito.Core;

internal static class DemoSessionTests
{
    public static void Run()
    {
        string id = Guid.NewGuid().ToString("N");
        var hidden = DemoSessionOptions.Parse(["--demo", "--demo-session=" + id])!;
        Require(!hidden.ShowPanel && hidden.Style == PanelStyle.Compact, "An isolated session must start hidden by default.");
        Require(hidden.EventPrefix != "Fanito.Demo." && hidden.DirectoryPath.Contains(id), "Session events and data must be isolated.");
        foreach (string view in new[] { "Compact", "Strip", "Detailed" })
        {
            var visible = DemoSessionOptions.Parse(["--demo", "--demo-session=" + id, "--demo-view=" + view])!;
            Require(visible.ShowPanel && visible.Style.ToString() == view, "The requested visible style must be applied.");
        }
        Require(DemoSessionOptions.Parse(["--demo"]) is null, "Ordinary demo startup must remain compatible.");
        foreach (var args in new string[][]
        {
            ["--demo-session=" + id],
            ["--demo-session"],
            ["--demo", "--demo-session=../settings"],
            ["--demo", "--demo-view=Compact"],
            ["--demo", "--demo-session=" + id, "--exit"],
            ["--demo", "--demo-session=" + id, "--demo-view=99"],
            ["--demo", "--demo-session=" + id, "--demo-view=1"],
            ["--demo", "--demo-session=" + id, "--demo-placement=-1"],
            ["--demo", "--demo-session=" + id, "--demo-view=Hidden", "--demo-view=Compact"],
        })
        {
            bool rejected = false;
            try { DemoSessionOptions.Parse(args); }
            catch (ArgumentException) { rejected = true; }
            Require(rejected, "Unsafe or ambiguous isolated demo arguments must be rejected.");
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
