using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.ViewModels;

public sealed class AppViewModel : ObservableObject
{
    private readonly TextCaptureService _captureService;
    private readonly IScreenshotCaptureService _screenshotCaptureService;
    private readonly OpenAIStreamingClient _streamingClient;
    private readonly SettingsManager _settingsManager;
    private readonly HistoryStore _historyStore;
    private readonly ISpeechService _speechService;

    private CancellationTokenSource? _requestCts;
    private Task _activeRequest = Task.CompletedTask;
    private ContextInfo? _currentContext;
    private ChatSession? _chatSession;

    private OverlayPhase _phase = OverlayPhase.Empty;
    private string _explanationText = string.Empty;
    private string _rawStreamText = string.Empty;
    private string _errorMessage = string.Empty;
    private string _chatInput = string.Empty;
    private bool _isBusy;
    private ReaderMode _currentMode;
    private string _sourceBadge = string.Empty;
    private string? _confidenceHint;
    private SpeechTarget _speakingTarget = SpeechTarget.None;

    private enum SpeechTarget { None, Selection, Explanation }

    public AppViewModel(
        TextCaptureService captureService,
        IScreenshotCaptureService screenshotCaptureService,
        OpenAIStreamingClient streamingClient,
        SettingsManager settingsManager,
        HistoryStore historyStore,
        ISpeechService? speechService = null)
    {
        _captureService = captureService;
        _screenshotCaptureService = screenshotCaptureService;
        _streamingClient = streamingClient;
        _settingsManager = settingsManager;
        _historyStore = historyStore;
        _speechService = speechService ?? new SpeechService(settingsManager);
        _currentMode = _settingsManager.ResolveDefaultMode();

        Messages = new ObservableCollection<ConversationMessage>();
    }

    public ObservableCollection<ConversationMessage> Messages { get; }

    public OverlayPhase Phase
    {
        get => _phase;
        private set
        {
            if (SetProperty(ref _phase, value))
                RaisePropertyChanged(nameof(IsOverlayVisible));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string ExplanationText
    {
        get => _explanationText;
        private set
        {
            if (SetProperty(ref _explanationText, value))
                RaisePropertyChanged(nameof(CanSpeakExplanation));
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string ChatInput
    {
        get => _chatInput;
        set => SetProperty(ref _chatInput, value);
    }

    private string? _quotedText;

    /// <summary>Passage the user selected and chose "Ask about this" on; it is attached to the next
    /// follow-up question, then cleared. Null when nothing is quoted.</summary>
    public string? QuotedText
    {
        get => _quotedText;
        set => SetProperty(ref _quotedText, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    /// <summary>The full captured selection, for the overlay's tooltip.</summary>
    public string SelectedFullText => _currentContext?.SelectedText ?? _currentContext?.PreviewText ?? string.Empty;

    public ReaderMode CurrentMode
    {
        get => _currentMode;
        private set => SetProperty(ref _currentMode, value);
    }

    /// <summary>Enabled modes in order — the overlay builds its tabs from this.</summary>
    public IReadOnlyList<ReaderMode> EnabledModes => _settingsManager.EnabledModes;

    public string SourceBadge
    {
        get => _sourceBadge;
        private set => SetProperty(ref _sourceBadge, value);
    }

    /// <summary>Why the answer may not fit the surrounding text (shown on hover); null when it can't
    /// matter. <see cref="ConfidenceHintLabel"/> is the short marker shown beside the quoted text.</summary>
    public string? ConfidenceHint
    {
        get => _confidenceHint;
        private set => SetProperty(ref _confidenceHint, value);
    }

    public string? ConfidenceHintLabel { get; private set; }

    private void SetConfidenceHint(ContextInfo? context)
    {
        var (label, detail) = ConfidenceHintFor(context);
        ConfidenceHintLabel = label; // set first: views refresh on the ConfidenceHint change
        ConfidenceHint = detail;
    }

    public string SelectedPreview => BuildSelectionPreview(_currentContext?.PreviewText);

    public string PreviewLabel => _currentContext?.PreviewLabel ?? "Selection";

    public bool SupportsReaderActionSwitching => _currentContext?.CaptureKind != CaptureKind.Screenshot;

    public double? OverlayAnchorX => _currentContext?.AnchorX;

    public double? OverlayAnchorY => _currentContext?.AnchorY;

    public bool CanSpeakSelection =>
        _speechService.IsAvailable &&
        _currentContext?.CaptureKind != CaptureKind.Screenshot &&
        !string.IsNullOrWhiteSpace(_currentContext?.SelectedText);

    public bool CanSpeakExplanation =>
        _speechService.IsAvailable &&
        !string.IsNullOrWhiteSpace(ExplanationText);

    public bool IsSpeakingSelection => _speakingTarget == SpeechTarget.Selection;

    public bool IsSpeakingExplanation => _speakingTarget == SpeechTarget.Explanation;

    private void SetSpeakingTarget(SpeechTarget target)
    {
        if (_speakingTarget == target)
            return;
        _speakingTarget = target;
        RaisePropertyChanged(nameof(IsSpeakingSelection));
        RaisePropertyChanged(nameof(IsSpeakingExplanation));
    }

    public bool IsOverlayVisible => Phase != OverlayPhase.Empty;

    public event EventHandler? OverlayShowRequested;

    /// <summary>Raised just before the selection is captured from the app in front: the overlay
    /// must not be that app (it gives focus back to the app the user came from).</summary>
    public event EventHandler? CaptureStarting;

    /// <summary>True while the selection is being read from the app in front. The overlay shows
    /// meanwhile but takes keyboard focus only afterwards: the copy keystroke and UI Automation go
    /// to whichever window is in front.</summary>
    public bool IsCapturing { get; private set; }

    private void SetCapturing(bool value)
    {
        if (IsCapturing == value) return;
        IsCapturing = value;
        RaisePropertyChanged(nameof(IsCapturing));
    }
    public event EventHandler? OverlayDismissRequested;
    public event EventHandler? ChatModeEntered;
    public event EventHandler? ChatModeExited;

    public async Task HandleHotkeyAsync()
    {
        if (IsBusy && Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
        {
            _requestCts?.Cancel();
            return;
        }

        await CancelAndDrainActiveRequestAsync();

        _requestCts = new CancellationTokenSource();
        _currentContext = null;
        IsQuickSearch = false;
        CurrentMode = _settingsManager.ResolveDefaultMode();
        StopSpeech();
        _speechService.ClearCache();
        WarmConnection();
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(SelectedPreview));

        SetCapturing(true);
        CaptureStarting?.Invoke(this, EventArgs.Empty);
        PrepareForRequest(OverlayPhase.LoadingPreToken);
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);
        Logger.Info("Hotkey pressed, capturing text");

        _activeRequest = CaptureAndRunAsync(_requestCts.Token);
        await _activeRequest;
    }

    public async Task HandleScreenshotHotkeyAsync()
    {
        if (IsBusy && Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
        {
            _requestCts?.Cancel();
            return;
        }

        await CancelAndDrainActiveRequestAsync();

        _requestCts = new CancellationTokenSource();
        _currentContext = null;
        IsQuickSearch = false;
        CurrentMode = _settingsManager.ResolveDefaultMode();
        StopSpeech();
        _speechService.ClearCache();
        WarmConnection();
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));

        Logger.Info("Screenshot hotkey pressed, capturing snip");
        _activeRequest = CaptureScreenshotAndRunAsync(_requestCts.Token);
        await _activeRequest;
    }

    public async Task SwitchModeAsync(ReaderMode mode)
    {
        if (_currentContext is null || IsBusy || CurrentMode.Id == mode.Id)
            return;

        // Screenshot captures use the dedicated vision prompt; mode switching is disabled there.
        if (_currentContext.CaptureKind == CaptureKind.Screenshot)
            return;

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();

        CurrentMode = mode;
        PrepareForRequest(OverlayPhase.LoadingStreaming, preserveText: false);
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);

        _activeRequest = RunPromptAsync(_currentContext, mode, _requestCts.Token);
        await _activeRequest;
    }

    /// <summary>True while the overlay was opened by quick search (not a selection), so it is
    /// placed by the quick-search setting rather than next to selected text.</summary>
    public bool IsQuickSearch { get; private set; }

    /// <summary>Recent lookups (words and short phrases, newest first) offered under the empty
    /// quick-search field. Loaded from History when quick search opens.</summary>
    public IReadOnlyList<string> RecentLookups { get; private set; } = [];

    public const int RecentLookupCount = 6;

    /// <summary>The lookup field can be typed in: anything but a screenshot.</summary>
    public bool CanTypeLookup => _currentContext?.CaptureKind != CaptureKind.Screenshot;

    /// <summary>The user typed in the lookup field and pressed Enter. With a captured selection
    /// on screen this is an edit of it (keeping the surrounding text when it still applies, see
    /// <see cref="WithEditedSelection"/>); otherwise a new lookup on its own.</summary>
    public Task LookUpTypedAsync(string text)
    {
        if (Phase != OverlayPhase.Search && _currentContext is { CaptureKind: not CaptureKind.Screenshot, HasUsableSelection: true })
            return ExplainEditedTextAsync(text);
        return SearchAsync(text);
    }

    private async Task LoadRecentLookupsAsync()
    {
        if (!_settingsManager.Settings.HistoryEnabled)
        {
            RecentLookups = [];
            return;
        }

        try
        {
            var entries = await _historyStore.LoadAsync();
            RecentLookups = entries
                .Where(e => e.CaptureKind == CaptureKind.TextSelection)
                .Select(e => Regex.Replace(e.SelectedText ?? string.Empty, @"\s+", " ").Trim())
                .Where(t => t.Length is > 0 and <= 60)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(RecentLookupCount)
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Couldn't load recent lookups: {ex.Message}");
            RecentLookups = [];
        }
    }

    /// <summary>Quick search: open the overlay with an empty box to type into. Any selection is
    /// ignored; nothing is captured from the app underneath.</summary>
    public async Task OpenQuickSearchAsync()
    {
        await CancelAndDrainActiveRequestAsync();
        _requestCts = null;
        _currentContext = null;
        IsQuickSearch = true;
        StopSpeech();
        _speechService.ClearCache();
        QuotedText = null;
        CurrentMode = _settingsManager.ResolveDefaultMode();
        UpdateContextMetadata(null);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));

        await LoadRecentLookupsAsync();
        IsBusy = false;
        ExplanationText = string.Empty;
        _rawStreamText = string.Empty;
        ErrorMessage = string.Empty;
        Messages.Clear();
        Phase = OverlayPhase.Search;
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);
        WarmConnection();
        Logger.Info("Quick search opened");
    }

    /// <summary>Reads the text on the clipboard; replaceable in tests.</summary>
    public Func<string?> ReadClipboardText { get; set; } = ClipboardCaptureProvider.ReadText;

    /// <summary>The clipboard shortcut: explain whatever text the user copied, as it is. Nothing is
    /// sent to the app underneath and the clipboard is left alone, so it works in any app that can
    /// copy, including those whose selection Clarify can't read.</summary>
    public async Task ExplainClipboardAsync()
    {
        if (IsBusy && Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
        {
            _requestCts?.Cancel();
            return;
        }

        await CancelAndDrainActiveRequestAsync();

        var request = CaptureRequestFactory.CreateForegroundRequest();
        var text = LimitCopiedText(ReadClipboardText()?.Trim());
        IsQuickSearch = false;
        CurrentMode = _settingsManager.ResolveDefaultMode();
        StopSpeech();
        _speechService.ClearCache();
        QuotedText = null;
        Logger.Info("Clipboard shortcut pressed");

        if (string.IsNullOrEmpty(text))
        {
            _requestCts = null;
            _currentContext = ContextInfo.EmptyError(request.AppName, request.WindowTitle, request.AnchorX, request.AnchorY,
                CaptureErrorKind.NoSelection, Strings.OverlayNothingCopied) with { CaptureMethod = CaptureMethod.Copied };
            RaiseContextChanged();
            IsBusy = false;
            ExplanationText = string.Empty;
            _rawStreamText = string.Empty;
            Messages.Clear();
            ErrorMessage = Strings.OverlayNothingCopied;
            Phase = OverlayPhase.Error;
            OverlayShowRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        _requestCts = new CancellationTokenSource();
        _currentContext = new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: text,
            AppName: request.AppName,
            WindowTitle: request.WindowTitle,
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Copied,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: request.AnchorX,
            AnchorY: request.AnchorY);
        RaiseContextChanged();
        WarmConnection();
        PrepareForRequest(OverlayPhase.LoadingPreToken);
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    /// <summary>The guide's "try it" step: the main shortcut pressed while the guide is in front
    /// explains the words selected in its sample sentence, read straight from the guide (capturing
    /// from Clarify's own window would go through the clipboard for nothing).</summary>
    public async Task ExplainGuideSampleAsync(string sentence, int start, int length)
    {
        if (IsBusy && Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
        {
            _requestCts?.Cancel();
            return;
        }

        var request = CaptureRequestFactory.CreateForegroundRequest();
        var context = WithPartSelected(new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: sentence,
            AppName: request.AppName,
            WindowTitle: null,
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.UiAutomation,
            ContextConfidence: ContextConfidence.Full,
            AnchorX: request.AnchorX,
            AnchorY: request.AnchorY), sentence, start, length);
        if (context is null)
            return;

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();
        IsQuickSearch = false;
        CurrentMode = _settingsManager.ResolveDefaultMode();
        StopSpeech();
        _speechService.ClearCache();
        QuotedText = null;
        Logger.Info("Hotkey pressed in the guide");

        _currentContext = context;
        RaiseContextChanged();
        WarmConnection();
        PrepareForRequest(OverlayPhase.LoadingPreToken);
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    /// <summary>The most copied text one lookup sends (a few pages). A whole log file left on the
    /// clipboard would otherwise go to the API in full, and be laid out in the overlay.</summary>
    public const int MaxCopiedChars = 6000;

    /// <summary>Copied text cut to <see cref="MaxCopiedChars"/>, at a word break when there is one.</summary>
    public static string? LimitCopiedText(string? text)
    {
        if (text is null || text.Length <= MaxCopiedChars)
            return text;
        var cut = text.LastIndexOfAny([' ', '\n', '\t'], MaxCopiedChars);
        return text[..(cut > MaxCopiedChars / 2 ? cut : MaxCopiedChars)].TrimEnd() + "…";
    }

    private void RaiseContextChanged()
    {
        UpdateContextMetadata(_currentContext);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));
    }

    /// <summary>"No selected text found", pointing at the ways out: select again, copy and use the
    /// clipboard shortcut, or type the text in the lookup field.</summary>
    public string NoSelectionMessage => _settingsManager.ClipboardHotkey.IsOff
        ? Strings.OverlayNoSelectionPlain
        : string.Format(Strings.OverlayNoSelection, _settingsManager.ClipboardHotkey.DisplayText);

    /// <summary>Looks up what the user typed in the quick-search box.</summary>
    public async Task SearchAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return;

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();
        _currentContext = TypedContext(text);
        UpdateContextMetadata(_currentContext);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));
        PrepareForRequest(OverlayPhase.LoadingPreToken);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    private static ContextInfo TypedContext(string text)
    {
        NativeMethods.GetCursorPos(out var cursor);
        return new ContextInfo(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: text,
            AppName: null,
            WindowTitle: null,
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Typed,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: cursor.X,
            AnchorY: cursor.Y);
    }

    /// <summary>The user edited the looked-up text in the overlay: explain the new text in the
    /// current mode, keeping the surrounding text when it still applies.</summary>
    public async Task ExplainEditedTextAsync(string text)
    {
        text = text.Trim();
        if (_currentContext is null || _currentContext.CaptureKind == CaptureKind.Screenshot || text.Length == 0)
            return;
        if (string.Equals(text, _currentContext.SelectedText?.Trim(), StringComparison.Ordinal))
            return;

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();
        _currentContext = WithEditedSelection(_currentContext, text);
        UpdateContextMetadata(_currentContext);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(CanSpeakSelection));
        PrepareForRequest(OverlayPhase.LoadingStreaming, preserveText: false);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    /// <summary>Explains part of the looked-up passage (words the user selected in it), in the
    /// context of the passage: what came before and after the part becomes its surrounding text.
    /// <paramref name="passage"/> is the passage as shown in the field.</summary>
    public async Task ExplainPartOfPassageAsync(string passage, int start, int length)
    {
        if (_currentContext is null || _currentContext.CaptureKind == CaptureKind.Screenshot)
            return;
        var context = WithPartSelected(_currentContext, passage, start, length);
        if (context is null)
            return;

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();
        _currentContext = context;
        UpdateContextMetadata(_currentContext);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(CanSpeakSelection));
        PrepareForRequest(OverlayPhase.LoadingStreaming, preserveText: false);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    /// <summary>The context for a part of the passage: the part is the selection, and the rest of
    /// the passage (with any text that already surrounded it) is its context. Null for an empty part.</summary>
    public static ContextInfo? WithPartSelected(ContextInfo context, string passage, int start, int length)
    {
        if (start < 0 || length <= 0 || start + length > passage.Length)
            return null;
        var part = passage.Substring(start, length).Trim();
        if (part.Length == 0)
            return null;

        static string? Join(string? a, string? b)
        {
            var joined = string.Join(" ", new[] { a?.Trim(), b?.Trim() }.Where(t => !string.IsNullOrEmpty(t)));
            return joined.Length == 0 ? null : joined;
        }

        return context with
        {
            SelectedText = part,
            SurroundingTextBefore = Join(context.SurroundingTextBefore, passage[..start]),
            SurroundingTextAfter = Join(passage[(start + length)..], context.SurroundingTextAfter),
            ContextConfidence = ContextConfidence.Full
        };
    }

    /// <summary>Applies an edit to the looked-up text. If the edit still appears in the captured
    /// passage (fixing or narrowing the selection, e.g. "insulated" → "insulate"), the passage is
    /// kept, split around that spot. Otherwise the edit is a new lookup and the passage, which is
    /// about something else, is dropped.</summary>
    public static ContextInfo WithEditedSelection(ContextInfo context, string text)
    {
        var before = context.SurroundingTextBefore?.Trim();
        var selected = context.SelectedText?.Trim();
        var after = context.SurroundingTextAfter?.Trim();
        if (string.IsNullOrEmpty(before) && string.IsNullOrEmpty(after))
            return context with { SelectedText = text }; // nothing to keep or drop

        var parts = new[] { before, selected, after }.Where(p => !string.IsNullOrEmpty(p)).ToArray();
        var passage = string.Join(" ", parts);
        var originalStart = string.IsNullOrEmpty(before) ? 0 : before.Length + 1;

        var originalEnd = originalStart + (selected?.Length ?? 0);

        // The occurrence nearest the original selection. It must be a whole word, or overlap the
        // originally selected word (a fix such as "insulated" → "insulate"); otherwise "cat" would
        // count as found inside "education".
        var best = -1;
        for (var i = passage.IndexOf(text, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = passage.IndexOf(text, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + text.Length;
            var wholeWord = (i == 0 || !WordSnap.IsWordChar(passage[i - 1]) || !WordSnap.IsWordChar(text[0])) &&
                            (end == passage.Length || !WordSnap.IsWordChar(passage[end]) || !WordSnap.IsWordChar(text[^1]));
            var overlapsSelection = i < originalEnd && end > originalStart;
            if (!wholeWord && !overlapsSelection)
                continue;
            if (best < 0 || Math.Abs(i - originalStart) < Math.Abs(best - originalStart))
                best = i;
        }

        if (best < 0)
        {
            return context with
            {
                SelectedText = text,
                SurroundingTextBefore = null,
                SurroundingTextAfter = null,
                ContextConfidence = ContextConfidence.SelectionOnly,
                CaptureMethod = CaptureMethod.Typed
            };
        }

        // Split at whole-word edges, so "insulate" found inside "insulated" replaces that word
        // instead of leaving a stray "d" behind.
        var (start, length) = WordSnap.Expand(passage, best, text.Length);
        var newBefore = passage[..start].Trim();
        var newAfter = passage[(start + length)..].Trim();
        return context with
        {
            SelectedText = text,
            SurroundingTextBefore = newBefore.Length == 0 ? null : newBefore,
            SurroundingTextAfter = newAfter.Length == 0 ? null : newAfter
        };
    }

    public async Task RetryCurrentActionAsync()
    {
        if (_currentContext is null || IsBusy)
            return;

        // Nothing was captured (no selection found): try capturing again rather than sending an
        // empty request.
        if (_currentContext.CaptureKind != CaptureKind.Screenshot && !_currentContext.HasUsableSelection)
        {
            // After the clipboard shortcut found nothing, look at the clipboard again; sending the
            // app a copy keystroke would explain its selection instead of what the user copied.
            if (_currentContext.CaptureMethod == CaptureMethod.Copied)
                await ExplainClipboardAsync();
            else
                await HandleHotkeyAsync();
            return;
        }

        await CancelAndDrainActiveRequestAsync();
        _requestCts = new CancellationTokenSource();
        PrepareForRequest(OverlayPhase.LoadingStreaming, preserveText: false);
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);

        _activeRequest = RunPromptAsync(_currentContext, CurrentMode, _requestCts.Token);
        await _activeRequest;
    }

    public void LoadHistoryEntry(HistoryEntry entry)
    {
        _currentContext = new ContextInfo(
            CaptureKind: entry.CaptureKind,
            SelectedText: entry.SelectedText,
            AppName: entry.AppName,
            WindowTitle: entry.WindowTitle,
            SurroundingTextBefore: entry.SurroundingTextBefore,
            SurroundingTextAfter: entry.SurroundingTextAfter,
            CaptureMethod: entry.CaptureMethod,
            ContextConfidence: entry.ContextConfidence,
            AnchorX: _currentContext?.AnchorX,
            AnchorY: _currentContext?.AnchorY,
            VisualTranscript: entry.VisualTranscript,
            VisualSummary: entry.VisualSummary);

        CurrentMode = _settingsManager.Modes.FirstOrDefault(m => m.Name == entry.ModeName)
            ?? _settingsManager.ResolveDefaultMode();
        ExplanationText = entry.ResponseText;
        ErrorMessage = string.Empty;
        SourceBadge = _currentContext.ContextBadge;
        SetConfidenceHint(_currentContext);
        RaisePropertyChanged(nameof(CanSpeakSelection));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));
        Messages.Clear();
        Phase = OverlayPhase.Result;
        RaisePropertyChanged(nameof(SelectedPreview));
        OverlayShowRequested?.Invoke(this, EventArgs.Empty);
    }

    public async Task SendChatMessageAsync()
    {
        var quote = QuotedText;
        if (_chatSession is null || (string.IsNullOrWhiteSpace(ChatInput) && quote is null)) return;

        // A quote on its own (Enter with an empty box) asks to explain that passage.
        var input = string.IsNullOrWhiteSpace(ChatInput) ? Strings.OverlayQuoteDefaultQuestion : ChatInput.Trim();
        ChatInput = string.Empty;
        QuotedText = null;
        IsBusy = true;

        var userMessage = new ConversationMessage { Role = ConversationRole.User, Content = input, Quote = quote };
        var assistantMessage = new ConversationMessage { Role = ConversationRole.Assistant, Content = string.Empty };

        _chatSession.Messages.Add(userMessage);
        _chatSession.Messages.Add(assistantMessage);
        Messages.Add(userMessage);
        Messages.Add(assistantMessage);

        try
        {
            _streamingClient.BaseUrl = _settingsManager.BaseUrl;
            await foreach (var item in _streamingClient.StreamChatAsync(
                               _settingsManager.ApiKey,
                               _settingsManager.ModelName,
                               _chatSession.Messages,
                               CancellationToken.None))
            {
                switch (item)
                {
                    case DeltaEvent delta:
                        assistantMessage.Content += delta.Text;
                        break;
                    case ErrorEvent error:
                        ErrorMessage = error.Message;
                        return;
                }
            }

            // Same opt-in voicing as the initial explanation: auto-read or prefetch the answer.
            TriggerVoiceOnResult(assistantMessage.Content);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void EnterChatMode()
    {
        if (_currentContext is null || Phase != OverlayPhase.Result) return;

        _chatSession = new ChatSession();
        _chatSession.Messages.Add(new ConversationMessage
        {
            Role = ConversationRole.System,
            Content = PromptBuilder.BuildChatSystemMessage(_currentContext, CurrentMode, _settingsManager.UseContext, _settingsManager.ResponseLanguage)
        });
        _chatSession.Messages.Add(new ConversationMessage
        {
            Role = ConversationRole.Assistant,
            Content = ExplanationText
        });

        Messages.Clear();
        // Shown like a normal chat: the looked-up text as the user's first message (only shown; the
        // model has it in the system message), then the answer.
        if (_currentContext.CaptureKind != CaptureKind.Screenshot && !string.IsNullOrWhiteSpace(SelectedFullText))
            Messages.Add(new ConversationMessage { Role = ConversationRole.User, Content = SelectedFullText.Trim() });
        Messages.Add(_chatSession.Messages[1]);
        Phase = OverlayPhase.Chat;
        ChatModeEntered?.Invoke(this, EventArgs.Empty);
    }

    public void ExitChatMode()
    {
        QuotedText = null;
        Phase = OverlayPhase.Result;
        ChatModeExited?.Invoke(this, EventArgs.Empty);
    }

    public void CopyToClipboard()
    {
        if (!string.IsNullOrWhiteSpace(ExplanationText))
        {
            try
            {
                ClipboardWatcher.SetText(ExplanationText);
            }
            catch
            {
                // Clipboard may be locked.
            }
        }
    }

    public void Dismiss()
    {
        _requestCts?.Cancel();
        StopSpeech();
        QuotedText = null;
        RaisePropertyChanged(nameof(CanSpeakSelection));
        Phase = OverlayPhase.Empty;
        OverlayDismissRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the selected word/phrase aloud (pronunciation), toggling on a second press.</summary>
    public Task ToggleSelectionSpeechAsync()
    {
        if (!CanSpeakSelection)
            return Task.CompletedTask;
        return ToggleSpeechAsync(SpeechTarget.Selection, _currentContext!.SelectedText!);
    }

    /// <summary>Reads the explanation (or latest chat answer) aloud, toggling on a second press.</summary>
    public Task ToggleExplanationSpeechAsync()
    {
        if (!CanSpeakExplanation)
            return Task.CompletedTask;
        return ToggleSpeechAsync(SpeechTarget.Explanation, ExplanationText);
    }

    private async Task ToggleSpeechAsync(SpeechTarget target, string text)
    {
        // A second press on the active control stops it; pressing the other switches.
        if (_speakingTarget == target)
        {
            StopSpeech();
            return;
        }

        SetSpeakingTarget(target);
        try
        {
            await _speechService.SpeakAsync(text);
        }
        catch (OperationCanceledException)
        {
            // Expected when user stops playback.
        }
        finally
        {
            // Only clear if this playback is still the active one (a newer press may have taken over).
            if (_speakingTarget == target)
                SetSpeakingTarget(SpeechTarget.None);
        }
    }

    private async Task CaptureAndRunAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Off the UI thread: UI Automation calls into the other app can take a second or more
            // (Zotero, for example), and on this thread they would freeze the overlay mid-fade-in,
            // leaving a faint shade on screen until the capture finished.
            try
            {
                _currentContext = await Task.Run(() => _captureService.CaptureAsync(cancellationToken), cancellationToken);
            }
            finally
            {
                SetCapturing(false);
            }
            UpdateContextMetadata(_currentContext);
            RaisePropertyChanged(nameof(SelectedPreview));
            RaisePropertyChanged(nameof(CanSpeakSelection));
            RaisePropertyChanged(nameof(PreviewLabel));
            RaisePropertyChanged(nameof(SupportsReaderActionSwitching));

            if (_currentContext.CaptureError is not null)
            {
                Phase = OverlayPhase.Error;
                ErrorMessage = _currentContext.CaptureErrorKind == CaptureErrorKind.NoSelection
                    ? NoSelectionMessage
                    : _currentContext.CaptureError;
                Logger.Warn($"Capture error: {_currentContext.CaptureError}");
                return;
            }

            if (!_currentContext.HasUsableSelection)
            {
                Phase = OverlayPhase.Error;
                ErrorMessage = NoSelectionMessage;
                return;
            }

            await RunPromptAsync(_currentContext, CurrentMode, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
                Dismiss();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CaptureScreenshotAndRunAsync(CancellationToken cancellationToken)
    {
        try
        {
            var context = await _screenshotCaptureService.CaptureAsync(cancellationToken);
            if (context is null)
            {
                Dismiss();
                return;
            }

            _currentContext = context;
            UpdateContextMetadata(_currentContext);
            RaisePropertyChanged(nameof(SelectedPreview));
            RaisePropertyChanged(nameof(CanSpeakSelection));
            RaisePropertyChanged(nameof(PreviewLabel));
            RaisePropertyChanged(nameof(SupportsReaderActionSwitching));

            PrepareForRequest(OverlayPhase.LoadingPreToken);
            OverlayShowRequested?.Invoke(this, EventArgs.Empty);

            await RunPromptAsync(_currentContext, CurrentMode, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Dismiss();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RunPromptAsync(ContextInfo context, ReaderMode mode, CancellationToken cancellationToken)
    {
        try
        {
            var apiKey = _settingsManager.ApiKey;
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Phase = OverlayPhase.Error;
                ErrorMessage = "API key is missing. Right-click the tray icon -> Settings to add it.";
                return;
            }

            _streamingClient.BaseUrl = _settingsManager.BaseUrl;

            Logger.Info($"Streaming {mode.Name} response from {context.AppName ?? "unknown"}");
            var prompt = PromptBuilder.Build(context, mode, _settingsManager.UseContext, _settingsManager.ResponseLanguage,
                _settingsManager.AnswerLength);
            CurrentMode = mode;
            Phase = OverlayPhase.LoadingStreaming;

            await StreamExplanationAsync(apiKey, prompt, context, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming)
                Dismiss();
        }
        catch (Exception ex)
        {
            Logger.Error($"Explanation failed: {ex.Message}");
            Phase = OverlayPhase.Error;
            ErrorMessage = FriendlyErrorMessage(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StreamExplanationAsync(string apiKey, PromptParts prompt, ContextInfo context, CancellationToken cancellationToken)
    {
        var stream = context.CaptureKind == CaptureKind.Screenshot
            ? _streamingClient.StreamVisionAsync(
                apiKey,
                _settingsManager.ModelName,
                prompt.Instructions,
                prompt.Input,
                context.ImageMimeType ?? "image/png",
                context.ImageBytes ?? [],
                prompt.MaxOutputTokens,
                cancellationToken)
            : _streamingClient.StreamAsync(
                apiKey,
                _settingsManager.ModelName,
                prompt.Instructions,
                prompt.Input,
                prompt.MaxOutputTokens,
                cancellationToken);

        var truncatedByLength = false;
        await foreach (var item in stream)
        {
            switch (item)
            {
                case DeltaEvent delta:
                    _rawStreamText += delta.Text;
                    ExplanationText = NormalizeDisplayText(_rawStreamText);
                    break;
                case DoneEvent done:
                    truncatedByLength = done.Reason == CompletionStopReason.Length;
                    break;
                case ErrorEvent error:
                    Phase = OverlayPhase.Error;
                    ErrorMessage = error.Message;
                    return;
            }
        }

        if (string.IsNullOrWhiteSpace(ExplanationText))
        {
            Phase = OverlayPhase.Error;
            ErrorMessage = "No explanation returned. Verify API key, model, and network access.";
            return;
        }

        if (context.CaptureKind != CaptureKind.Screenshot &&
            ShouldAttemptRepair(ExplanationText, truncatedByLength))
        {
            await AttemptRepairAsync(apiKey, prompt, cancellationToken);
        }

        if (context.CaptureKind == CaptureKind.Screenshot)
            FinalizeScreenshotResult();

        Phase = OverlayPhase.Result;
        await SaveHistoryEntryAsync();
        TriggerVoiceOnResult(ExplanationText);
    }

    /// <summary>On completion: auto-read aloud if enabled, otherwise prefetch the cloud audio so a
    /// later "Hear" press starts instantly. Both gated on opt-in settings.</summary>
    private void TriggerVoiceOnResult(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (_settingsManager.AutoReadExplanation)
            _ = AutoReadExplanationAsync(text);
        else if (_settingsManager.PrefetchVoice)
            _ = _speechService.PrewarmAsync(text);
    }

    /// <summary>Reads the explanation aloud without the toggle-off behavior of the Hear button.</summary>
    private async Task AutoReadExplanationAsync(string text)
    {
        SetSpeakingTarget(SpeechTarget.Explanation);
        try
        {
            await _speechService.SpeakAsync(text);
        }
        catch (OperationCanceledException) { /* superseded by a new request or a manual stop */ }
        finally
        {
            if (_speakingTarget == SpeechTarget.Explanation)
                SetSpeakingTarget(SpeechTarget.None);
        }
    }

    /// <summary>Repairs only genuinely truncated answers. "Missing terminal punctuation" alone is too
    /// weak — it false-positives on non-prose output (IPA, lists, single terms, code) and would make
    /// the model re-emit the answer (e.g. a doubled phonetic transcription). We repair only when the
    /// API reports a length cap, or the text ends in a structurally dangling way.</summary>
    private static bool ShouldAttemptRepair(string text, bool truncatedByLength)
    {
        if (truncatedByLength)
            return true;

        return CompletionQualityGate.Reasons(text).Any(reason => reason is
            CompletionFailureReason.DanglingSuffix or
            CompletionFailureReason.UnmatchedDelimiter or
            CompletionFailureReason.UnmatchedQuote);
    }

    private async Task AttemptRepairAsync(string apiKey, PromptParts prompt, CancellationToken cancellationToken)
    {
        using var repairCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        repairCts.CancelAfter(3000);

        try
        {
            var repairInput = prompt.Input + "\n\nContinue from: " + ExplanationText[^Math.Min(900, ExplanationText.Length)..];
            await foreach (var item in _streamingClient.StreamAsync(
                               apiKey,
                               _settingsManager.ModelName,
                               prompt.Instructions + "\n\nContinue the incomplete response. Complete the sentence.",
                               repairInput,
                               256,
                               repairCts.Token))
            {
                if (item is DeltaEvent delta)
                {
                    _rawStreamText += delta.Text;
                    ExplanationText = NormalizeDisplayText(_rawStreamText);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Best effort repair only.
        }
    }

    private void PrepareForRequest(OverlayPhase phase, bool preserveText = false)
    {
        IsBusy = true;
        Phase = phase;
        if (!preserveText)
        {
            ExplanationText = string.Empty;
            _rawStreamText = string.Empty;
        }
        ErrorMessage = string.Empty;
        Messages.Clear();
    }

    private void UpdateContextMetadata(ContextInfo? context)
    {
        SourceBadge = context?.ContextBadge ?? string.Empty;
        SetConfidenceHint(context);
    }

    /// <summary>A note that the surrounding text couldn't be read. Shown only when it can change
    /// the answer: for a word or short phrase, with "use context" on. A passage carries its own
    /// context, and with the setting off the user asked for the selection on its own.</summary>
    private (string? Label, string? Detail) ConfidenceHintFor(ContextInfo? context)
    {
        if (context is null || context.CaptureKind == CaptureKind.Screenshot || !_settingsManager.UseContext ||
            context.CaptureMethod is CaptureMethod.Typed or CaptureMethod.Copied)
            return (null, null);
        if (!PromptBuilder.IsShortSelection(context.SelectedText))
            return (null, null);

        return context.ContextConfidence switch
        {
            ContextConfidence.Full => (null, null),
            ContextConfidence.Partial => (Strings.OverlayHintPartialContextLabel, Strings.OverlayHintPartialContext),
            // The sentence wasn't read, but the document's title was: the answer fits the document
            // and names its field ("In investing: ..."), so there is nothing to warn about.
            _ when PromptBuilder.HasSourceTitle(context) => (null, null),
            _ => (Strings.OverlayHintNoContextLabel, Strings.OverlayHintNoContext)
        };
    }

    private void StopSpeech()
    {
        _speechService.Stop();
        SetSpeakingTarget(SpeechTarget.None);
    }

    /// <summary>Kicks off a throttled connection warm-up (overlaps capture) so the chat request that
    /// follows skips the TLS handshake. Fire-and-forget; errors are swallowed inside the client.</summary>
    private void WarmConnection()
    {
        _streamingClient.BaseUrl = _settingsManager.BaseUrl;
        _ = _streamingClient.WarmupAsync(_settingsManager.ApiKey);
    }

    private async Task CancelAndDrainActiveRequestAsync()
    {
        _requestCts?.Cancel();
        try
        {
            await _activeRequest;
        }
        catch
        {
            // Expected on cancellation.
        }
    }

    private async Task SaveHistoryEntryAsync()
    {
        if (_currentContext is null || !_settingsManager.Settings.HistoryEnabled || string.IsNullOrWhiteSpace(ExplanationText))
            return;

        await _historyStore.SaveEntryAsync(new HistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            ModeName = CurrentMode.Name,
            CaptureKind = _currentContext.CaptureKind,
            AppName = _currentContext.AppName,
            WindowTitle = _currentContext.WindowTitle,
            CaptureMethod = _currentContext.CaptureMethod,
            ContextConfidence = _currentContext.ContextConfidence,
            SelectedText = _currentContext.SelectedText ?? string.Empty,
            SurroundingTextBefore = _currentContext.SurroundingTextBefore,
            SurroundingTextAfter = _currentContext.SurroundingTextAfter,
            VisualTranscript = _currentContext.VisualTranscript,
            VisualSummary = _currentContext.VisualSummary,
            ResponseText = ExplanationText
        });
    }

    private static string FriendlyErrorMessage(Exception ex) => ex switch
    {
        HttpRequestException => "Connection failed. Check your network and try again.",
        TaskCanceledException => "Request timed out. Try again.",
        IOException => "Connection lost. Check your network and try again.",
        _ => ex.Message
    };

    private void FinalizeScreenshotResult()
    {
        var parsed = ParseScreenshotResponse(_rawStreamText);
        ExplanationText = parsed.Explanation;

        if (_currentContext is not null)
        {
            _currentContext = _currentContext with
            {
                VisualTranscript = parsed.ExtractedContent,
                VisualSummary = parsed.ExtractedContent
            };
        }

        UpdateContextMetadata(_currentContext);
        RaisePropertyChanged(nameof(SelectedPreview));
        RaisePropertyChanged(nameof(PreviewLabel));
        RaisePropertyChanged(nameof(SupportsReaderActionSwitching));
    }

    private static string NormalizeDisplayText(string text) => text.TrimStart();

    private static string BuildSelectionPreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var normalized = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (normalized.Length <= 120) return normalized;
        return normalized[..120].TrimEnd() + "...";
    }

    private static (string? ExtractedContent, string Explanation) ParseScreenshotResponse(string response)
    {
        var normalized = response.Trim();
        if (normalized.Length == 0)
            return (null, string.Empty);

        var match = Regex.Match(
            normalized,
            @"(?is)Extracted content\s*:\s*(?<extracted>.+?)\s*Explanation\s*:\s*(?<explanation>.+)$");

        if (match.Success)
        {
            return (
                CleanScreenshotField(match.Groups["extracted"].Value),
                CleanScreenshotField(match.Groups["explanation"].Value));
        }

        return (null, CleanScreenshotField(normalized));
    }

    private static string CleanScreenshotField(string value)
    {
        var normalized = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized;
    }
}
