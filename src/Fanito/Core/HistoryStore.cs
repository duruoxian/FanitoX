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
    // Serialises the two writers (poll thread and exit path) without holding _sync during file I/O:
    // the UI reads a window from _sync on every refresh.
    private readonly object _saveSync = new();
    private readonly string? _path;
    private DateTime _lastSave = DateTime.MinValue;
    private long _saveVersion;
    private long _writtenVersion;
    private bool _freshRun = true;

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
                    _samples.AddRange(KeepCurrentRun(recent));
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
            // continuous line. Put an empty sample in between so the series break there. The first sample
            // of a new session is also separated from the previous run's tail, but that one has to be
            // remembered in the file: on the next start only the current run is kept.
            if (_samples.Count > 0 && sample.Time - _samples[^1].Time > RunGap)
            {
                _samples.Add(new Sample
                {
                    Time = sample.Time - TimeSpan.FromTicks(1),
                    IsGap = true,
                    GapBreaksRun = _freshRun,
                });
            }

            _samples.Add(sample);
            _freshRun = false;
            Trim(sample.Time);
        }
    }

    public void Prefill(IEnumerable<Sample> samples)
    {
        lock (_sync)
        {
            _samples.Clear();
            _samples.AddRange(samples.OrderBy(x => x.Time));
            _freshRun = false;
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
        // Same throttle for the poll timer and the exit path. The copy is taken under _sync; the file
        // write happens outside it so a UI GetWindow never waits for the disk.
        List<Sample>? copy = null;
        long version = 0;
        lock (_sync)
        {
            if (!force && (now - _lastSave) < SaveInterval)
                return;
            _lastSave = now;
            if (_path is not null)
            {
                copy = Downsample();
                version = ++_saveVersion;
            }
        }

        if (copy is not null)
            Save(copy, version);
    }

    /// <summary>
    /// Writes the downsampled history through a temporary file; two writers are serialised here. The version
    /// keeps an older snapshot (taken before a newer one) from overwriting the newer file when the threads
    /// reach this lock in the other order.
    /// </summary>
    private void Save(List<Sample> copy, long version)
    {
        if (_path is null)
            return;
        lock (_saveSync)
        {
            if (version < _writtenVersion)
                return;
            _writtenVersion = version;
            string temp = _path + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(copy));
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
    }

    /// <summary>
    /// Drops the previous run's samples. A gap marker flagged as a run boundary is the exact start of the
    /// current run; a gap inside one run (suspend/resume) is kept so both sides of it survive a restart.
    /// </summary>
    private static List<Sample> KeepCurrentRun(List<Sample> samples)
    {
        for (int i = samples.Count - 1; i >= 0; i--)
        {
            if (samples[i].IsGap && samples[i].GapBreaksRun)
                return samples.GetRange(i + 1, samples.Count - i - 1);
        }

        // Markers but no run boundary: everything here belongs to one run, so keep the suspend breaks.
        if (samples.Any(x => x.IsGap))
            return samples;

        // Files written before gap markers existed can only be trimmed by a raw time gap.
        return KeepLastRun(samples);
    }

    /// <summary>
    /// The chart spaces samples by index, so samples from an earlier run must not sit next to the new ones.
    /// Legacy fallback for files written before gap markers were stored: keeps only the tail after the last gap.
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
            // Gap markers are stored too: without them the next Load cannot tell a suspend break inside one
            // run (keep both sides) from the boundary of the previous run (trim to the current run).
            if (sample.IsGap)
            {
                list.Add(sample);
                // Do not advance `last`: the sample right after the marker is only one tick later and has
                // to pass the FileStep check against the last real sample.
                continue;
            }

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
