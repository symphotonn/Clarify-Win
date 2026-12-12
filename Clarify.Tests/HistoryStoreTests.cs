using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "clarify-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SaveLoadAndClear_ManagesHistoryEntries()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "history.json");
        var store = new HistoryStore(path, maxEntries: 20);

        for (var i = 0; i < 25; i++)
        {
            await store.SaveEntryAsync(new HistoryEntry
            {
                Timestamp = DateTimeOffset.UtcNow.AddMinutes(i),
                ModeName = "Explain",
                AppName = "Edge",
                WindowTitle = $"Article {i}",
                SelectedText = $"Selected {i}",
                ResponseText = $"Response {i}"
            });
        }

        var entries = await store.LoadAsync();

        Assert.Equal(20, entries.Count);
        Assert.Equal("Article 24", entries[0].WindowTitle);

        await store.ClearAsync();
        var cleared = await store.LoadAsync();
        Assert.Empty(cleared);
    }

    [Fact]
    public async Task SaveEntryAsync_PersistsScreenshotTranscriptWithoutImage()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "history.json");
        var store = new HistoryStore(path, maxEntries: 20);

        await store.SaveEntryAsync(new HistoryEntry
        {
            CaptureKind = CaptureKind.Screenshot,
            AppName = "Acrobat",
            WindowTitle = "Worksheet",
            CaptureMethod = CaptureMethod.Screenshot,
            VisualTranscript = "x^2 + y^2 = 1",
            VisualSummary = "equation screenshot",
            ResponseText = "It is a circle equation."
        });

        var entries = await store.LoadAsync();

        Assert.Single(entries);
        Assert.Equal(CaptureKind.Screenshot, entries[0].CaptureKind);
        Assert.Equal("x^2 + y^2 = 1", entries[0].SelectedPreview);
    }

    [Fact]
    public async Task SaveEntryAsync_ConcurrentSaves_KeepEveryEntry()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "history.json");
        var store = new HistoryStore(path, maxEntries: 20);

        // Each save is read-modify-write; without serialization, overlapping saves drop entries.
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() => store.SaveEntryAsync(new HistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow.AddMinutes(i),
            ModeName = "Explain",
            SelectedText = $"Selected {i}",
            ResponseText = $"Response {i}"
        }))));

        var entries = await store.LoadAsync();

        Assert.Equal(10, entries.Count);
        Assert.False(File.Exists(path + ".tmp"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }
}
