using System.Text.Json;
using Fanito.Models;

namespace Fanito.Core;

/// <summary>Keeps the last hour of samples in memory and mirrors them to a local file.</summary>
public sealed class HistoryStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FileStep = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RunGap = TimeSpan.FromSeconds(10);

    private readonly List<Sample> _samples = new();
    private readonly object _sync = new();
    private readonly string? _path;
    private DateTime _lastSave = DateTime.MinValue;

    public HistoryStore(string? path)
    {
        _path = path;
        Load();
    }

    public void Add(Sample sample)
    {
        lock (_sync)
        {
            _samples.Add(sample);
            Trim(sample.Time);
        }
    }

    public void Prefill(IEnumerable<Sample> samples)
    {
        lock (_sync)
        {
            _samples.Clear();
            _samples.AddRange(samples.OrderBy(x => x.Time));
            if (_samples.Count > 0)
                Trim(_samples[^1].Time);
        }
    }

    public List<Sample> GetWindow(TimeSpan window, DateTime now)
    {
        lock (_sync)
        {
            var since = now - window;
            return _samples.Where(x => x.Time >= since).ToList();
        }
    }

    public void MaybeSave(DateTime now, bool force)
    {
        if (!force && (now - _lastSave) < SaveInterval)
            return;
        _lastSave = now;
        Save();
    }

    private void Load()
    {
        if (_path is null)
            return;
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(_path)) is { } loaded)
            {
                lock (_sync)
                {
                    _samples.AddRange(KeepLastRun(loaded.Where(x => x.Time > DateTime.Now - MaxAge).ToList()));
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// The chart spaces samples by index, so samples from an earlier run must not sit next to the new ones.
    /// Keeps only the tail after the last gap.
    /// </summary>
    private static List<Sample> KeepLastRun(List<Sample> samples)
    {
        int cut = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i].Time - samples[i - 1].Time > RunGap)
                cut = i;
        }

        return samples.GetRange(cut, samples.Count - cut);
    }

    private void Save()
    {
        if (_path is null)
            return;
        try
        {
            List<Sample> copy;
            lock (_sync)
            {
                copy = Downsample();
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(copy));
        }
        catch
        {
        }
    }

    private List<Sample> Downsample()
    {
        var list = new List<Sample>();
        var last = DateTime.MinValue;
        foreach (var sample in _samples)
        {
            if (list.Count == 0 || sample.Time - last >= FileStep)
            {
                list.Add(sample);
                last = sample.Time;
            }
        }

        return list;
    }

    private void Trim(DateTime now)
    {
        if (_samples.Count == 0)
            return;
        var cutoff = now - MaxAge;
        int i = 0;
        while (i < _samples.Count && _samples[i].Time < cutoff)
            i++;
        if (i > 0)
            _samples.RemoveRange(0, i);
    }
}
