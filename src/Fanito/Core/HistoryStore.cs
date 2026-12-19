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
    private const int MaxSamples = 4000;

    private readonly List<Sample> _samples = new();
    private readonly object _sync = new();
    private readonly string? _path;
    private DateTime _lastSave = DateTime.MinValue;

    public HistoryStore(string? path, bool load = true)
    {
        _path = path;
        if (load)
            Load();
    }

    public void Load()
    {
        if (_path is null)
            return;
        try
        {
            if (!File.Exists(_path))
                return;
            if (JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(_path)) is { } loaded)
            {
                var recent = loaded.Where(x => x.Time > DateTime.Now - MaxAge).ToList();
                // A hand-edited or half-written file must not make every later save huge.
                if (recent.Count > MaxSamples)
                    recent = recent.GetRange(recent.Count - MaxSamples, MaxSamples);
                lock (_sync)
                {
                    _samples.AddRange(KeepLastRun(recent));
                }
            }
        }
        catch (Exception ex)
        {
            App.Log("history: cannot read " + _path + ": " + ex.Message);
            try
            {
                // Keep the damaged file next to the real one instead of overwriting it on the next save.
                File.Copy(_path, _path + ".corrupt", overwrite: true);
            }
            catch
            {
            }
        }
    }

    public void Add(Sample sample)
    {
        lock (_sync)
        {
            // Sleep/suspend leaves a gap that the chart (which spaces samples by index) would draw as a
            // continuous line. Put an empty sample in between so the series break there.
            if (_samples.Count > 0 && sample.Time - _samples[^1].Time > RunGap)
                _samples.Add(new Sample { Time = sample.Time - TimeSpan.FromTicks(1), IsGap = true });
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
            // Before the first sample arrives `now` can be default; subtracting the window would overflow.
            if (now <= DateTime.MinValue + window)
                return new List<Sample>();
            var since = now - window;
            return _samples.Where(x => x.Time >= since).ToList();
        }
    }

    public void MaybeSave(DateTime now, bool force)
    {
        // The poll timer and the exit path both save; the lock is held over the check so they cannot
        // interleave their writes on the same file.
        lock (_sync)
        {
            if (!force && (now - _lastSave) < SaveInterval)
                return;
            _lastSave = now;
            SaveLocked();
        }
    }

    /// <summary>
    /// Writes the downsampled history through a temporary file. Callers hold <c>_sync</c>.
    /// </summary>
    private void SaveLocked()
    {
        if (_path is null)
            return;
        string temp = _path + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(Downsample()));
            if (File.Exists(_path))
                File.Replace(temp, _path, _path + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(temp, _path);
        }
        catch (Exception ex)
        {
            App.Log("history: save failed: " + ex.Message);
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
            }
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

    private List<Sample> Downsample()
    {
        var list = new List<Sample>();
        var last = DateTime.MinValue;
        foreach (var sample in _samples)
        {
            // Gap markers only exist so the chart breaks the line; the stored gap itself does that on load.
            if (sample.IsGap)
                continue;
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
