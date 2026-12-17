using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Clarify.Windows.ViewModels;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class AppViewModelTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "clarify-viewmodel-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SwitchReaderAction_ReusesCapturedContext()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "entropy",
            AppName: "Edge",
            WindowTitle: "Physics article",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.ModelName = "gpt-test";
            s.HistoryEnabled = true;
        });
        var history = new HistoryStore(Path.Combine(_tempDirectory, "history.json"));
        var speech = new FakeSpeechService();
        var screenshotCapture = new FakeScreenshotCaptureService(null);

        var viewModel = new AppViewModel(captureService, screenshotCapture, streamingClient, settings, history, speech);

        var simplify = settings.Modes.First(m => m.Id == ReaderModeDefaults.SimplifyId);

        await viewModel.HandleHotkeyAsync();
        await viewModel.SwitchModeAsync(simplify);

        Assert.Equal(1, captureService.CallCount);
        Assert.Equal(2, streamingClient.Requests.Count);
        Assert.Contains("entropy", streamingClient.Requests[0].Input);
        Assert.Contains("entropy", streamingClient.Requests[1].Input);
        Assert.Equal(ReaderModeDefaults.SimplifyId, viewModel.CurrentMode.Id);
    }

    [Theory]
    [InlineData("The committee postponed the vote until every member had read the full report.", true, null)]
    [InlineData("entropy", false, null)]
    [InlineData("entropy", true, "no-context")]
    [InlineData("entropy", true, "title-only")] // no note: the answer fits the document named
    public async Task ConfidenceHint_ShowsOnlyForShortSelections_WithContextOn(string selected, bool useContext, string? expected)
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: selected,
            AppName: "Edge",
            // A document's title says what kind of text it is; the app's name alone doesn't.
            WindowTitle: expected == "title-only" ? "Article" : "Edge",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.UseContext = useContext;
        });

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), new FakeStreamingClient(),
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.HandleHotkeyAsync();

        var (label, detail) = expected switch
        {
            null or "title-only" => ((string?)null, (string?)null),
            _ => (Strings.OverlayHintNoContextLabel, Strings.OverlayHintNoContext)
        };
        Assert.Equal(detail, viewModel.ConfidenceHint);
        Assert.Equal(label, viewModel.ConfidenceHintLabel);
    }

    private static ContextInfo Captured(string selected, string? before, string? after) => new(
        CaptureKind: CaptureKind.TextSelection,
        SelectedText: selected,
        AppName: "Edge",
        WindowTitle: "Article",
        SurroundingTextBefore: before,
        SurroundingTextAfter: after,
        CaptureMethod: CaptureMethod.UiAutomation,
        ContextConfidence: ContextConfidence.Full,
        AnchorX: 10,
        AnchorY: 20);

    [Fact]
    public void EditedSelection_FixingTheWord_KeepsTheSentence()
    {
        var edited = AppViewModel.WithEditedSelection(
            Captured("insulated", "The house was", "to keep it warm in winter."), "insulate");

        Assert.Equal("insulate", edited.SelectedText);
        Assert.Equal("The house was", edited.SurroundingTextBefore);
        Assert.Equal("to keep it warm in winter.", edited.SurroundingTextAfter); // no stray "d"
        Assert.Equal(CaptureMethod.UiAutomation, edited.CaptureMethod);
    }

    [Fact]
    public void EditedSelection_NarrowingToAnotherWordInThePassage_SplitsThere()
    {
        var edited = AppViewModel.WithEditedSelection(
            Captured("keep it warm", "The house was insulated to", "in winter."), "warm");

        Assert.Equal("The house was insulated to keep it", edited.SurroundingTextBefore);
        Assert.Equal("in winter.", edited.SurroundingTextAfter);
    }

    [Theory]
    [InlineData("photosynthesis")]
    [InlineData("cat")] // inside "education", but not a word of the passage: still unrelated
    public void EditedSelection_UnrelatedText_DropsTheSentence(string typed)
    {
        var edited = AppViewModel.WithEditedSelection(
            Captured("insulated", "Their education was", "to keep it warm."), typed);

        Assert.Equal(typed, edited.SelectedText);
        Assert.Null(edited.SurroundingTextBefore);
        Assert.Null(edited.SurroundingTextAfter);
        Assert.Equal(CaptureMethod.Typed, edited.CaptureMethod);
        Assert.Equal(ContextConfidence.SelectionOnly, edited.ContextConfidence);
    }

    [Fact]
    public async Task ExplainEditedTextAsync_ExplainsTheNewText_WithoutTheGeneralMeaningMarker()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(Captured("insulated", "The house was", "to keep it warm."));
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var client = new FakeStreamingClient();
        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), client,
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.HandleHotkeyAsync();
        Assert.True(viewModel.CanTypeLookup);

        await viewModel.ExplainEditedTextAsync("photosynthesis");

        Assert.Equal(2, client.Requests.Count);
        Assert.Contains("photosynthesis", client.Requests[1].Input);
        Assert.DoesNotContain("house", client.Requests[1].Input);
        Assert.Equal("photosynthesis", viewModel.SelectedFullText);
        Assert.Null(viewModel.ConfidenceHintLabel); // typed on purpose: no "general meaning" note
        Assert.Equal(OverlayPhase.Result, viewModel.Phase);
    }

    [Fact]
    public async Task QuickSearch_OpensAnEmptyBox_WithoutCapturing_ThenLooksUpTheTypedText()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(Captured("ignored", "some", "page text"));
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var client = new FakeStreamingClient();
        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), client,
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());
        var shown = 0;
        viewModel.OverlayShowRequested += (_, _) => shown++;

        await viewModel.OpenQuickSearchAsync();

        Assert.Equal(OverlayPhase.Search, viewModel.Phase);
        Assert.True(viewModel.IsQuickSearch);
        Assert.Equal(1, shown);
        Assert.Empty(client.Requests); // nothing captured or sent yet

        await viewModel.SearchAsync("  serendipity ");

        Assert.Single(client.Requests);
        Assert.Contains("serendipity", client.Requests[0].Input);
        Assert.DoesNotContain("page text", client.Requests[0].Input);
        Assert.Equal("serendipity", viewModel.SelectedFullText);
        Assert.Null(viewModel.ConfidenceHintLabel);
        Assert.Equal(OverlayPhase.Result, viewModel.Phase);
        Assert.True(viewModel.CanTypeLookup);
    }

    private async Task<(AppViewModel ViewModel, FakeStreamingClient Client, FakeTextCaptureService Capture, SettingsManager Settings)> CreateAsync(ContextInfo captured)
    {
        Directory.CreateDirectory(_tempDirectory);
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var client = new FakeStreamingClient();
        var capture = new FakeTextCaptureService(captured);
        var viewModel = new AppViewModel(capture, new FakeScreenshotCaptureService(null), client,
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());
        return (viewModel, client, capture, settings);
    }

    [Fact]
    public async Task ClipboardShortcut_ExplainsTheCopiedText_WithoutCapturing()
    {
        var (viewModel, client, capture, _) = await CreateAsync(Captured("selected", "some", "page text"));
        viewModel.ReadClipboardText = () => "  ephemeral \r\n";
        var shown = 0;
        viewModel.OverlayShowRequested += (_, _) => shown++;

        await viewModel.ExplainClipboardAsync();

        Assert.Equal(0, capture.CallCount); // no keystrokes sent to the app underneath
        Assert.Equal(1, shown);
        Assert.Single(client.Requests);
        Assert.Contains("ephemeral", client.Requests[0].Input);
        Assert.DoesNotContain("page text", client.Requests[0].Input);
        Assert.Equal("ephemeral", viewModel.SelectedFullText);
        Assert.Null(viewModel.ConfidenceHintLabel);
        Assert.Equal(OverlayPhase.Result, viewModel.Phase);
    }

    [Fact]
    public async Task GuideSample_ExplainsTheSelectedWord_InItsSentence_WithoutCapturing()
    {
        var (viewModel, client, capture, _) = await CreateAsync(Captured("selected", "some", "page text"));
        const string sentence = "Smartphones have become ubiquitous, even in the most remote villages.";

        await viewModel.ExplainGuideSampleAsync(sentence, sentence.IndexOf("ubiquitous"), "ubiquitous".Length);

        Assert.Equal(0, capture.CallCount);
        Assert.Single(client.Requests);
        Assert.Equal("ubiquitous", viewModel.SelectedFullText);
        Assert.Contains("Smartphones have become", client.Requests[0].Input);
        Assert.Contains("remote villages", client.Requests[0].Input);
        Assert.Equal(OverlayPhase.Result, viewModel.Phase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task ClipboardShortcut_WithNothingCopied_SaysSo_AndTypingStillWorks(string? clipboard)
    {
        var (viewModel, client, _, _) = await CreateAsync(Captured("selected", "some", "page text"));
        viewModel.ReadClipboardText = () => clipboard;

        await viewModel.ExplainClipboardAsync();

        Assert.Equal(OverlayPhase.Error, viewModel.Phase);
        Assert.Equal(Strings.OverlayNothingCopied, viewModel.ErrorMessage);
        Assert.Empty(client.Requests);

        await viewModel.LookUpTypedAsync("serendipity");

        Assert.Single(client.Requests);
        Assert.Contains("serendipity", client.Requests[0].Input);
    }

    [Fact]
    public async Task Hotkey_SignalsTheCapture_AndEndsIt()
    {
        var (viewModel, _, _, _) = await CreateAsync(Captured("serendipity", "a", "b"));
        var startedWhileCapturing = false;
        viewModel.CaptureStarting += (_, _) => startedWhileCapturing = viewModel.IsCapturing;

        await viewModel.HandleHotkeyAsync();

        Assert.True(startedWhileCapturing);
        Assert.False(viewModel.IsCapturing);
    }

    [Fact]
    public void PartOfAPassage_IsExplainedWithTheRestAsContext()
    {
        var passage = "Most growth stocks seldom trade at a low P/E ratio before they advance.";
        var context = new ContextInfo(CaptureKind.TextSelection, passage, "chrome", "Article", "Chapter 3.", "Next paragraph.",
            CaptureMethod.UiAutomation, ContextConfidence.SelectionOnly, 0, 0);
        var start = passage.IndexOf("P/E ratio", StringComparison.Ordinal);

        var part = AppViewModel.WithPartSelected(context, passage, start, "P/E ratio".Length)!;

        Assert.Equal("P/E ratio", part.SelectedText);
        Assert.Equal("Chapter 3. Most growth stocks seldom trade at a low", part.SurroundingTextBefore);
        Assert.Equal("before they advance. Next paragraph.", part.SurroundingTextAfter);
        Assert.Equal(ContextConfidence.Full, part.ContextConfidence);
        Assert.Null(AppViewModel.WithPartSelected(context, passage, 3, 0));
        Assert.Null(AppViewModel.WithPartSelected(context, passage, passage.Length - 1, 5));
    }

    [Fact]
    public async Task ExplainPartOfPassage_SendsThePartWithItsContext()
    {
        var passage = "Most growth stocks seldom trade at a low P/E ratio before they advance in price.";
        var (viewModel, client, _, _) = await CreateAsync(Captured(passage, "", ""));
        await viewModel.HandleHotkeyAsync();

        await viewModel.ExplainPartOfPassageAsync(passage, passage.IndexOf("P/E", StringComparison.Ordinal), 3);

        Assert.Equal(2, client.Requests.Count);
        Assert.Equal("P/E", viewModel.SelectedFullText);
        Assert.Contains("before they advance", client.Requests[1].Input);
    }

    [Fact]
    public async Task Retry_AfterNothingCopied_ReadsTheClipboardAgain_WithoutCapturing()
    {
        var (viewModel, client, capture, _) = await CreateAsync(Captured("selected", "some", "page text"));
        viewModel.ReadClipboardText = () => null;
        await viewModel.ExplainClipboardAsync();

        viewModel.ReadClipboardText = () => "copied later";
        await viewModel.RetryCurrentActionAsync();

        Assert.Equal(0, capture.CallCount);
        Assert.Contains("copied later", Assert.Single(client.Requests).Input);
    }

    [Fact]
    public async Task ClipboardShortcut_CutsAHugeCopy()
    {
        var (viewModel, client, _, _) = await CreateAsync(Captured("selected", "some", "page text"));
        viewModel.ReadClipboardText = () => string.Join(" ", Enumerable.Repeat("logline", 100_000));

        await viewModel.ExplainClipboardAsync();

        Assert.True(viewModel.SelectedFullText!.Length <= AppViewModel.MaxCopiedChars + 1);
        Assert.EndsWith("logline…", viewModel.SelectedFullText);
        Assert.True(client.Requests[0].Input.Length < 50_000); // not the 800,000 characters copied
    }

    [Fact]
    public async Task NoSelection_PointsToTheClipboardShortcut()
    {
        var (viewModel, client, _, settings) = await CreateAsync(ContextInfo.EmptyError(
            "WindowsTerminal", null, 10, 10, CaptureErrorKind.NoSelection, "No selected text found."));

        await viewModel.HandleHotkeyAsync();

        Assert.Equal(OverlayPhase.Error, viewModel.Phase);
        Assert.Contains(settings.ClipboardHotkey.DisplayText, viewModel.ErrorMessage);
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task LookUpTyped_EditsTheCapturedSelection_OrSearchesWhenThereIsNone()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var client = new FakeStreamingClient();
        var viewModel = new AppViewModel(new FakeTextCaptureService(Captured("insulated", "The house was", "to keep it warm.")),
            new FakeScreenshotCaptureService(null), client,
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.HandleHotkeyAsync();
        await viewModel.LookUpTypedAsync("insulate");
        Assert.Contains("The house was", client.Requests[^1].Input); // an edit keeps its sentence

        await viewModel.OpenQuickSearchAsync();
        await viewModel.LookUpTypedAsync("insulate");
        Assert.DoesNotContain("The house was", client.Requests[^1].Input); // quick search: on its own
    }

    [Fact]
    public async Task QuickSearch_OffersRecentWordsAndPhrases_NewestFirst()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var history = new HistoryStore(Path.Combine(_tempDirectory, "history.json"));
        foreach (var text in new[] { "older", "A whole passage that is much too long to offer as a recent lookup here.", "Newer", "newer" })
            await history.SaveEntryAsync(new HistoryEntry { SelectedText = text });
        var viewModel = new AppViewModel(new FakeTextCaptureService(Captured("x", null, null)), new FakeScreenshotCaptureService(null),
            new FakeStreamingClient(), settings, history, new FakeSpeechService());

        await viewModel.OpenQuickSearchAsync();

        Assert.Equal(new[] { "newer", "older" }, viewModel.RecentLookups);
    }

    [Fact]
    public async Task QuickSearch_IgnoresAnEmptyQuery()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var client = new FakeStreamingClient();
        var viewModel = new AppViewModel(new FakeTextCaptureService(Captured("x", null, null)), new FakeScreenshotCaptureService(null), client,
            settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.OpenQuickSearchAsync();
        await viewModel.SearchAsync("   ");

        Assert.Empty(client.Requests);
        Assert.Equal(OverlayPhase.Search, viewModel.Phase);
    }

    [Fact]
    public async Task HandleHotkeyAsync_SetsLowConfidenceHint_ForSelectionOnlyContext()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "entropy",
            AppName: "Edge",
            WindowTitle: "Physics article",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var speech = new FakeSpeechService();
        var screenshotCapture = new FakeScreenshotCaptureService(null);

        var viewModel = new AppViewModel(captureService, screenshotCapture, streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();

        Assert.Null(viewModel.ConfidenceHint); // a document title is known: no note
        Assert.Contains("Edge", viewModel.SourceBadge);
        Assert.True(viewModel.CanSpeakSelection);
    }

    [Fact]
    public async Task ToggleSelectionSpeechAsync_SpeaksSelectedText()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var speech = new FakeSpeechService();
        var screenshotCapture = new FakeScreenshotCaptureService(null);

        var viewModel = new AppViewModel(captureService, screenshotCapture, streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();
        await viewModel.ToggleSelectionSpeechAsync();

        Assert.Equal("branch", speech.SpokenText);
        Assert.False(viewModel.IsSpeakingSelection);
    }

    [Fact]
    public async Task ToggleExplanationSpeechAsync_SpeaksExplanationText()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var speech = new FakeSpeechService();
        var screenshotCapture = new FakeScreenshotCaptureService(null);

        var viewModel = new AppViewModel(captureService, screenshotCapture, streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();

        Assert.True(viewModel.CanSpeakExplanation);

        await viewModel.ToggleExplanationSpeechAsync();

        // "Hear" reads the answer, not the original selection.
        Assert.Equal(viewModel.ExplanationText, speech.SpokenText);
        Assert.NotEqual("branch", speech.SpokenText);
        Assert.False(viewModel.IsSpeakingExplanation);
    }

    [Fact]
    public async Task HandleHotkeyAsync_AutoReadEnabled_SpeaksExplanationOnCompletion()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.AutoReadExplanation = true;
        });
        var speech = new FakeSpeechService();

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();

        Assert.Equal(viewModel.ExplanationText, speech.SpokenText);
        Assert.Null(speech.PrewarmedText);
        Assert.True(speech.ClearCacheCount >= 1);
    }

    [Fact]
    public async Task HandleHotkeyAsync_PrefetchEnabled_PrewarmsButDoesNotSpeak()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.PrefetchVoice = true;
        });
        var speech = new FakeSpeechService();

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();

        Assert.Equal(viewModel.ExplanationText, speech.PrewarmedText);
        Assert.Null(speech.SpokenText);
    }

    [Fact]
    public async Task SendChatMessageAsync_AutoReadEnabled_SpeaksChatAnswerOnCompletion()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.AutoReadExplanation = true;
        });
        var speech = new FakeSpeechService();

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();
        viewModel.EnterChatMode();
        viewModel.ChatInput = "tell me more";
        await viewModel.SendChatMessageAsync();

        // The follow-up answer is read aloud just like the initial explanation.
        Assert.Equal("Chat answer.", speech.SpokenText);
    }

    private async Task<(AppViewModel ViewModel, FakeStreamingClient Client)> StartChatAsync()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "tribulations",
            AppName: "Chrome",
            WindowTitle: "Reading",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");
        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());
        await viewModel.HandleHotkeyAsync();
        viewModel.EnterChatMode();
        return (viewModel, streamingClient);
    }

    [Fact]
    public async Task SendChatMessageAsync_WithQuote_SendsPassageWithQuestion_AndClearsQuote()
    {
        var (viewModel, client) = await StartChatAsync();

        viewModel.QuotedText = "  challenging situations  ";
        viewModel.ChatInput = "what kind?";
        await viewModel.SendChatMessageAsync();

        var user = viewModel.Messages.Single(m => m.Role == ConversationRole.User && m.Quote is not null);
        Assert.Equal("challenging situations", user.Quote);
        Assert.Equal("what kind?", user.Content);
        var sent = client.LastChatRequest[^2];
        Assert.Contains("challenging situations", sent);
        Assert.EndsWith("what kind?", sent);
        Assert.Null(viewModel.QuotedText);
    }

    [Fact]
    public async Task SendChatMessageAsync_QuoteOnly_AsksToExplainThePassage()
    {
        var (viewModel, client) = await StartChatAsync();

        viewModel.QuotedText = "hardship";
        await viewModel.SendChatMessageAsync();

        var user = viewModel.Messages.Single(m => m.Role == ConversationRole.User && m.Quote is not null);
        Assert.Equal("hardship", user.Quote);
        Assert.False(string.IsNullOrWhiteSpace(user.Content));
        Assert.Contains("hardship", client.LastChatRequest[^2]);
    }

    [Fact]
    public async Task SendChatMessageAsync_NoQuoteNoText_SendsNothing()
    {
        var (viewModel, client) = await StartChatAsync();

        await viewModel.SendChatMessageAsync();

        Assert.Empty(client.LastChatRequest);
        Assert.Single(viewModel.Messages, m => m.Role == ConversationRole.User); // just the looked-up text
    }

    [Fact]
    public async Task EnterChatMode_ShowsTheLookedUpTextAsTheFirstMessage()
    {
        var (viewModel, _) = await StartChatAsync();

        Assert.Equal(ConversationRole.User, viewModel.Messages[0].Role);
        Assert.Equal(viewModel.SelectedFullText.Trim(), viewModel.Messages[0].Content);
        Assert.Equal(ConversationRole.Assistant, viewModel.Messages[1].Role);
    }

    [Fact]
    public async Task ExitChatMode_DropsPendingQuote()
    {
        var (viewModel, _) = await StartChatAsync();

        viewModel.QuotedText = "hardship";
        viewModel.ExitChatMode();

        Assert.Null(viewModel.QuotedText);
    }

    [Fact]
    public void ConversationMessage_RequestContent_IsPlainContentWithoutQuote()
    {
        var message = new ConversationMessage { Role = ConversationRole.User, Content = "why?" };
        Assert.Equal("why?", message.RequestContent);
    }

    [Fact]
    public async Task SendChatMessageAsync_PrefetchEnabled_PrewarmsChatAnswer()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "branch",
            AppName: "Chrome",
            WindowTitle: "Glossary",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.PrefetchVoice = true;
        });
        var speech = new FakeSpeechService();

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), speech);

        await viewModel.HandleHotkeyAsync();
        viewModel.EnterChatMode();
        viewModel.ChatInput = "tell me more";
        await viewModel.SendChatMessageAsync();

        // The follow-up answer is prefetched (not spoken) so a later "Hear" plays instantly.
        Assert.Equal("Chat answer.", speech.PrewarmedText);
        Assert.Null(speech.SpokenText);
    }

    [Fact]
    public async Task HandleHotkeyAsync_NonProseAnswer_DoesNotTriggerRepairRerequest()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "declaration",
            AppName: "Chrome",
            WindowTitle: "Trading docs",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        // A phonetic transcription ends without terminal punctuation — must NOT be treated as truncated.
        var streamingClient = new ScriptedStreamingClient("/ˌdɛkləˈreɪʃən/");
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.HandleHotkeyAsync();

        Assert.Equal("/ˌdɛkləˈreɪʃən/", viewModel.ExplanationText);
        Assert.Equal(1, streamingClient.CallCount); // no second (repair) request that would double the text
    }

    [Fact]
    public async Task HandleScreenshotHotkeyAsync_UsesVisionPath_AndLocksReaderActions()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "ignored",
            AppName: "Edge",
            WindowTitle: "Article",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var screenshotCapture = new FakeScreenshotCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.Screenshot,
            SelectedText: null,
            AppName: "Edge",
            WindowTitle: "Formula page",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Screenshot,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 100,
            AnchorY: 120,
            ImageBytes: [1, 2, 3],
            ImageMimeType: "image/png"));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s => s.ApiKey = "test-key");

        var viewModel = new AppViewModel(
            captureService,
            screenshotCapture,
            streamingClient,
            settings,
            new HistoryStore(Path.Combine(_tempDirectory, "history.json")),
            new FakeSpeechService());

        await viewModel.HandleScreenshotHotkeyAsync();

        Assert.Single(streamingClient.VisionRequests);
        Assert.False(viewModel.SupportsReaderActionSwitching);
        Assert.Equal("Extracted content", viewModel.PreviewLabel);
        Assert.Equal("x^2 + y^2 = 1", viewModel.SelectedPreview);
        Assert.Equal("It means the points that form a circle with radius 1.", viewModel.ExplanationText);
    }

    [Fact]
    public async Task HandleHotkeyAsync_OpensInConfiguredDefaultMode()
    {
        Directory.CreateDirectory(_tempDirectory);
        var captureService = new FakeTextCaptureService(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: "entropy",
            AppName: "Edge",
            WindowTitle: "Physics article",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 10,
            AnchorY: 20));
        var streamingClient = new FakeStreamingClient();
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        await settings.UpdateAsync(s =>
        {
            s.ApiKey = "test-key";
            s.DefaultModeId = ReaderModeDefaults.SimplifyId;
        });

        var viewModel = new AppViewModel(captureService, new FakeScreenshotCaptureService(null), streamingClient, settings, new HistoryStore(Path.Combine(_tempDirectory, "history.json")), new FakeSpeechService());

        await viewModel.HandleHotkeyAsync();

        Assert.Equal(ReaderModeDefaults.SimplifyId, viewModel.CurrentMode.Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }

    private sealed class FakeTextCaptureService : TextCaptureService
    {
        private readonly ContextInfo _context;

        public FakeTextCaptureService(ContextInfo context)
            : base(new NoOpProvider(), new NoOpProvider(), new NoOpProvider(), () => new CaptureRequest(new IntPtr(1), "Edge", "Article", 10, 10))
        {
            _context = context;
        }

        public int CallCount { get; private set; }

        public override Task<ContextInfo> CaptureAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_context);
        }
    }

    private sealed class FakeStreamingClient : OpenAIStreamingClient
    {
        public List<(string Instructions, string Input)> Requests { get; } = [];
        public List<(string Instructions, string Input, string MimeType, byte[] ImageBytes)> VisionRequests { get; } = [];

        // Keep tests hermetic — no real network warm-up.
        public override Task WarmupAsync(string apiKey) => Task.CompletedTask;

        public override async IAsyncEnumerable<StreamEvent> StreamAsync(string apiKey, string model, string instructions, string input, int maxOutputTokens, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Add((instructions, input));
            yield return new DeltaEvent("Test response.");
            await Task.CompletedTask;
        }

        public override async IAsyncEnumerable<StreamEvent> StreamVisionAsync(string apiKey, string model, string instructions, string input, string imageMimeType, byte[] imageBytes, int maxOutputTokens, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            VisionRequests.Add((instructions, input, imageMimeType, imageBytes));
            yield return new DeltaEvent("Extracted content: x^2 + y^2 = 1\nExplanation: It means the points that form a circle with radius 1.");
            await Task.CompletedTask;
        }

        public List<string> LastChatRequest { get; } = new();

        public override async IAsyncEnumerable<StreamEvent> StreamChatAsync(string apiKey, string model, IReadOnlyList<ConversationMessage> messages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastChatRequest.Clear();
            LastChatRequest.AddRange(messages.Select(m => m.RequestContent));
            yield return new DeltaEvent("Chat answer.");
            await Task.CompletedTask;
        }
    }

    private sealed class ScriptedStreamingClient : OpenAIStreamingClient
    {
        private readonly string _response;
        public int CallCount { get; private set; }

        public ScriptedStreamingClient(string response) => _response = response;

        public override Task WarmupAsync(string apiKey) => Task.CompletedTask;

        public override async IAsyncEnumerable<StreamEvent> StreamAsync(string apiKey, string model, string instructions, string input, int maxOutputTokens, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            CallCount++;
            yield return new DeltaEvent(_response);
            yield return new DoneEvent(CompletionStopReason.Stop);
            await Task.CompletedTask;
        }
    }

    private sealed class NoOpProvider : ITextCaptureProvider
    {
        public string Name => "noop";

        public Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<CapturePayload?>(null);
    }

    private sealed class FakeSpeechService : ISpeechService
    {
        public bool IsAvailable => true;
        public string? SpokenText { get; private set; }
        public string? PrewarmedText { get; private set; }
        public int ClearCacheCount { get; private set; }

        public IReadOnlyList<string> GetLocalVoices() => Array.Empty<string>();

        public Task SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            SpokenText = text;
            return Task.CompletedTask;
        }

        public Task PrewarmAsync(string text, CancellationToken cancellationToken = default)
        {
            PrewarmedText = text;
            return Task.CompletedTask;
        }

        public void ClearCache() => ClearCacheCount++;

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeScreenshotCaptureService : IScreenshotCaptureService
    {
        private readonly ContextInfo? _context;

        public FakeScreenshotCaptureService(ContextInfo? context)
        {
            _context = context;
        }

        public Task<ContextInfo?> CaptureAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_context);
    }
}
