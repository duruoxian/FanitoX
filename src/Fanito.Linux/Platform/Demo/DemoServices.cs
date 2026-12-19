using Fanito.Core;

namespace Fanito.Platform.Demo;

/// <summary>演示模式不碰磁盘的设置存储。</summary>
public sealed class InMemorySettingsStore : ISettingsStore
{
    private AppSettings _settings = CreateDefault();

    public string Path => "<memory>";

    public string? LastError => null;

    public AppSettings Load() => _settings;

    public void Save(AppSettings settings) => _settings = settings;

    public bool TrySave(AppSettings settings, out string? error)
    {
        _settings = settings;
        error = null;
        return true;
    }

    private static AppSettings CreateDefault()
    {
        var settings = new AppSettings();
        settings.Normalize();
        return settings;
    }
}

/// <summary>演示模式不落盘的历史存储：保留内存窗口供图表画，但从不写文件。</summary>
public sealed class NullHistoryStore : IHistoryStore
{
    private readonly List<HistoryPoint> _points = new();

    public string? Path => null;

    public void Add(SensorSnapshot snapshot)
    {
        _points.Add(new HistoryPoint(snapshot));
        var cutoff = snapshot.Time - TimeSpan.FromHours(1) - TimeSpan.FromSeconds(30);
        int cut = 0;
        while (cut < _points.Count && _points[cut].Time < cutoff)
            cut++;
        if (cut > 0)
            _points.RemoveRange(0, cut);
    }

    public void Prefill(IEnumerable<SensorSnapshot> snapshots)
    {
        _points.Clear();
        foreach (var snapshot in snapshots.OrderBy(x => x.Time))
            Add(snapshot);
    }

    public IReadOnlyList<HistoryPoint> GetWindow(TimeSpan window, DateTime now)
    {
        var since = now - window;
        return _points.Where(p => p.Time >= since).ToList();
    }

    public void MaybeSave(DateTime now, bool force)
    {
    }
}

public sealed class NullAutoStart : IAutoStart
{
    public bool IsEnabled => false;

    public void Enable()
    {
    }

    public void Disable()
    {
    }
}

public sealed class NullSingleInstance : ISingleInstance
{
    public bool TryBecomePrimary() => true;

    public bool TrySend(string command) => false;

    public void StartListening(Action<string> onCommand)
    {
    }

    public void Dispose()
    {
    }
}