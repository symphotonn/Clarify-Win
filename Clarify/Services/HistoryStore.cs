using System.IO;
using System.Text.Json;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _historyPath;
    private readonly int _maxEntries;

    public HistoryStore(string? historyPath = null, int maxEntries = 20)
    {
        _maxEntries = maxEntries;
        _historyPath = historyPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Clarify",
            "history.json");
    }

    public async Task<IReadOnlyList<HistoryEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_historyPath))
            return [];

        try
        {
            await using var stream = File.OpenRead(_historyPath);
            var entries = await JsonSerializer.DeserializeAsync<List<HistoryEntry>>(stream, SerializerOptions, cancellationToken);
            return entries?
                .OrderByDescending(entry => entry.Timestamp)
                .ToList() ?? [];
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to load history: {ex.Message}");
            return [];
        }
    }

    public async Task SaveEntryAsync(HistoryEntry entry, CancellationToken cancellationToken = default)
    {
        var existing = (await LoadAsync(cancellationToken)).ToList();
        existing.RemoveAll(candidate => candidate.Id == entry.Id);
        existing.Insert(0, entry);

        if (existing.Count > _maxEntries)
            existing = existing.Take(_maxEntries).ToList();

        await SaveEntriesAsync(existing, cancellationToken);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await SaveEntriesAsync([], cancellationToken);
    }

    private async Task SaveEntriesAsync(IReadOnlyList<HistoryEntry> entries, CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            await using var stream = File.Create(_historyPath);
            await JsonSerializer.SerializeAsync(stream, entries, SerializerOptions, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to save history: {ex.Message}");
        }
    }
}
