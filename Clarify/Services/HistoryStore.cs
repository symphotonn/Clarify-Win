using System.IO;
using System.Text.Json;
using Clarify.Windows.Models;
using Clarify.Windows.Utilities;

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

    // Every read and write goes through this lock: SaveEntryAsync is a read-modify-write, and a
    // reader holding the file open would make the atomic replace fail.
    private readonly SemaphoreSlim _lock = new(1, 1);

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
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await LoadUnlockedAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveEntryAsync(HistoryEntry entry, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var existing = (await LoadUnlockedAsync(cancellationToken)).ToList();
            existing.RemoveAll(candidate => candidate.Id == entry.Id);
            existing.Insert(0, entry);

            if (existing.Count > _maxEntries)
                existing = existing.Take(_maxEntries).ToList();

            await SaveEntriesUnlockedAsync(existing, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await SaveEntriesUnlockedAsync([], cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IReadOnlyList<HistoryEntry>> LoadUnlockedAsync(CancellationToken cancellationToken)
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Warn($"Failed to load history: {ex.Message}");
            return [];
        }
    }

    private async Task SaveEntriesUnlockedAsync(IReadOnlyList<HistoryEntry> entries, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entries, SerializerOptions);
            await AtomicFile.WriteAllBytesAsync(_historyPath, bytes, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Warn($"Failed to save history: {ex.Message}");
        }
    }
}
