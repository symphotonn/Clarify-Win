namespace Clarify.Windows.Services;

/// <summary>Remembers, per app, capture steps that never work there, so they can be skipped.
/// In Zotero, for example, both UI Automation steps always come back empty yet cost ~0.8 s per
/// lookup. A step is skipped once it has failed <see cref="MissesBeforeSkipping"/> times in a row
/// in an app where it has never worked this session; every <see cref="RecheckEvery"/>th lookup it is
/// tried again, in case a different part of the app supports it. A step that has worked in an app
/// even once is never skipped there, and nothing is skipped in a web browser.</summary>
public sealed class CaptureStepMemory
{
    public const int MissesBeforeSkipping = 2;
    public const int RecheckEvery = 10;

    // Browsers: whether UI Automation works depends on the page (a PDF viewer, a canvas editor),
    // not the app, so a few misses there say little about the next page.
    private static readonly HashSet<string> NeverSkipApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc"
    };

    private readonly Dictionary<(string App, string Step), StepRecord> _records = [];
    private readonly object _lock = new();

    private sealed class StepRecord
    {
        public bool EverWorked;
        public int Misses;
        public int Skipped;
    }

    public bool ShouldTry(string? app, string step)
    {
        if (string.IsNullOrWhiteSpace(app) || NeverSkipApps.Contains(app))
            return true;

        lock (_lock)
        {
            if (!_records.TryGetValue((app.ToLowerInvariant(), step), out var record) ||
                record.EverWorked || record.Misses < MissesBeforeSkipping)
                return true;

            record.Skipped++;
            if (record.Skipped < RecheckEvery)
                return false;

            record.Skipped = 0;
            return true; // periodic re-check
        }
    }

    public void Record(string? app, string step, bool worked)
    {
        if (string.IsNullOrWhiteSpace(app))
            return;

        lock (_lock)
        {
            var key = (app.ToLowerInvariant(), step);
            if (!_records.TryGetValue(key, out var record))
                _records[key] = record = new StepRecord();

            if (worked)
            {
                record.EverWorked = true;
                record.Misses = 0;
            }
            else
            {
                record.Misses++;
            }
        }
    }
}
