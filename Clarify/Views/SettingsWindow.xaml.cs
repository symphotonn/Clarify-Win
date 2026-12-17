using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Clarify.Windows.Theme;

namespace Clarify.Windows.Views;

/// <summary>What Settings can ask the app to do (all optional: a test can leave them out).</summary>
public sealed record SettingsActions(
    Func<HotkeySet, IReadOnlyList<HotkeyBinding>>? TryRegisterHotkeys = null,
    Action? RestartApp = null,
    Action? OpenHistory = null,
    Func<Task>? ClearHistory = null,
    Func<Task>? ResetWindow = null,
    Action<double>? ApplyTextScale = null,
    Func<Task<UpdateCheckResult>>? CheckForUpdates = null,
    Action? ShowTutorial = null,
    string? Version = null);

/// <summary>Settings. Changes apply as they are made, with no Save button: switches, lists, sliders
/// and the theme at once; text boxes when they lose focus; a shortcut once it has been pressed (and
/// checked: one that is taken keeps its previous keys, with a note under it).</summary>
public partial class SettingsWindow : Window
{
    private enum HotkeyCaptureTarget
    {
        None,
        Text,
        Screenshot,
        QuickSearch,
        Clipboard
    }

    private const string ProjectUrl = "https://github.com/symphotonn/Clarify-Win";

    private readonly SettingsManager _settingsManager;
    private readonly SettingsActions _actions;
    private HotkeyCaptureTarget _captureTarget;
    private HotkeyBinding _pendingHotkey;
    private HotkeyBinding _pendingScreenshotHotkey;
    private HotkeyBinding _pendingQuickSearchHotkey;
    private HotkeyBinding _pendingClipboardHotkey;

    /// <summary>True while controls are being filled in, so their change events don't save.</summary>
    private bool _loading = true;
    private DispatcherTimer? _saveTimer;
    private bool _textScaleTouched;
    private string? _declinedLanguage;
    private string? _updateUrl;

    private sealed record AnswerLengthOption(AnswerLength Value, string Name);

    // The provider shown, and the keys typed for the others (so switching back doesn't lose one).
    private sealed record ProviderOption(ApiProvider Provider, string Name);
    private readonly Dictionary<string, string> _providerKeys = new(StringComparer.OrdinalIgnoreCase);
    private ApiProvider _shownProvider = ApiProviders.OpenAI;
    private bool _settingProvider;

    // Built lazily for the "Preview voice" button; reads a throwaway settings object so previews
    // reflect the control values without mutating the live settings.
    private SettingsManager? _previewSettings;
    private SpeechService? _previewSpeech;

    private static readonly string[] OpenAiVoices =
        { "alloy", "echo", "fable", "onyx", "nova", "shimmer" };
    private static readonly string[] OpenAiModels =
        { "tts-1", "tts-1-hd", "gpt-4o-mini-tts" };

    public SettingsWindow(SettingsManager settingsManager, SettingsActions? actions = null)
    {
        _settingsManager = settingsManager;
        _actions = actions ?? new SettingsActions();
        _pendingHotkey = settingsManager.Hotkey.Clone();
        _pendingScreenshotHotkey = settingsManager.ScreenshotHotkey.Clone();
        _pendingQuickSearchHotkey = settingsManager.QuickSearchHotkey.Clone();
        _pendingClipboardHotkey = settingsManager.ClipboardHotkey.Clone();

        InitializeComponent();
        LoadSettings();
        WireAutoSave();
        _loading = false;
    }

    private void LoadSettings()
    {
        var settings = _settingsManager.Settings;

        _providerKeys.Clear();
        foreach (var (id, key) in settings.OtherProviderKeys)
            _providerKeys[id] = key;
        ProviderCombo.ItemsSource = ApiProviders.All
            .Select(p => new ProviderOption(p, p.IsCustom ? Strings.SettingsProviderCustom : p.DisplayName))
            .ToList();
        ShowProvider(settings.EffectiveProvider);

        ApiKeyBox.Password = settings.ApiKey;
        ModelBox.Text = settings.ModelName;
        BaseUrlBox.Text = settings.BaseUrl;
        if (_settingsManager.Settings.BaseUrlFromEnvironment)
            BaseUrlHint.Text = Strings.SettingsBaseUrlEnvVar;

        if (_settingsManager.ApiKeyFromEnvironment)
            ApiKeyHint.Text = Strings.SettingsApiKeyEnvVar;
        else if (string.IsNullOrWhiteSpace(settings.ApiKey))
            ApiKeyHint.Text = Strings.SettingsApiKeyHint;
        else
            ApiKeyHint.Text = string.Empty;

        switch (settings.ThemeName)
        {
            case "Light":
                ThemeLight.IsChecked = true;
                break;
            case "Dark Violet":
                ThemeDarkViolet.IsChecked = true;
                break;
            case "Warm Cream":
                ThemeWarmCream.IsChecked = true;
                break;
            default:
                ThemeSystem.IsChecked = true;
                break;
        }

        ShowHotkeys();
        (settings.QuickSearchAtTopCenter ? QuickSearchTopCenter : QuickSearchNearMouse).IsChecked = true;

        AnswerLengthCombo.ItemsSource = new[]
        {
            new AnswerLengthOption(AnswerLength.Short, Strings.SettingsAnswerShort),
            new AnswerLengthOption(AnswerLength.Normal, Strings.SettingsAnswerNormal),
            new AnswerLengthOption(AnswerLength.Detailed, Strings.SettingsAnswerDetailed)
        };
        AnswerLengthCombo.SelectedItem = ((AnswerLengthOption[])AnswerLengthCombo.ItemsSource).First(o => o.Value == settings.AnswerLength);

        TextSizeSlider.Value = Math.Round(Math.Clamp(settings.OverlayTextScale is > 0 ? settings.OverlayTextScale : 1.0, 0.8, 1.6) * 100 / 10) * 10;
        ShowTextSize();

        VersionText.Text = string.Format(Strings.SettingsVersion, _actions.Version ?? "?");
        AutoStartCheck.IsChecked = AutoStartHelper.IsEnabled;
        HistoryEnabledCheck.IsChecked = settings.HistoryEnabled;
        UseContextCheck.IsChecked = settings.UseContext;
        CheckForUpdatesCheck.IsChecked = settings.CheckForUpdates;

        ResponseLanguageCombo.ItemsSource = ResponseLanguages.All;
        ResponseLanguageCombo.SelectedItem = ResponseLanguages.Resolve(settings.ResponseLanguage);

        DisplayLanguageCombo.ItemsSource = BuildDisplayLanguageOptions();
        DisplayLanguageCombo.SelectedItem = ((IReadOnlyList<DisplayLanguageOption>)DisplayLanguageCombo.ItemsSource)
            .FirstOrDefault(o => o.Code == LocalizationManager.Resolve(settings.DisplayLanguage).Code);

        LoadVoiceSettings(settings);
    }

    private void LoadVoiceSettings(AppSettings settings)
    {
        using (var enumService = new SpeechService(_settingsManager))
            LocalVoiceCombo.ItemsSource = enumService.GetLocalVoices();
        LocalVoiceCombo.SelectedItem = settings.LocalVoiceName;
        if (LocalVoiceCombo.SelectedItem is null && LocalVoiceCombo.Items.Count > 0)
            LocalVoiceCombo.SelectedIndex = 0;

        VoiceRateSlider.Value = _settingsManager.VoiceRate;
        VoiceVolumeSlider.Value = _settingsManager.VoiceVolume;

        VoiceEndpointBox.Text = settings.VoiceBaseUrl;
        VoiceKeyBox.Password = settings.VoiceApiKey;

        OpenAiVoiceCombo.ItemsSource = OpenAiVoices;
        OpenAiVoiceCombo.SelectedItem = OpenAiVoices.Contains(settings.OpenAiVoiceName)
            ? settings.OpenAiVoiceName
            : OpenAiVoices[0];

        OpenAiModelCombo.ItemsSource = OpenAiModels;
        OpenAiModelCombo.SelectedItem = OpenAiModels.Contains(settings.OpenAiVoiceModel)
            ? settings.OpenAiVoiceModel
            : OpenAiModels[0];

        AutoReadCheck.IsChecked = settings.AutoReadExplanation;
        PrefetchVoiceCheck.IsChecked = settings.PrefetchVoice;

        // Setting IsChecked fires OnVoiceProviderChanged, which toggles the sub-panels.
        if (settings.VoiceProvider == VoiceProvider.OpenAI)
            VoiceOpenAiRadio.IsChecked = true;
        else
            VoiceLocalRadio.IsChecked = true;
    }

    /// <summary>The supported UI languages, with the "Auto" entry's label localized to the current UI language.</summary>
    private static IReadOnlyList<DisplayLanguageOption> BuildDisplayLanguageOptions() =>
        LocalizationManager.Supported
            .Select(o => o.Code == LocalizationManager.Auto ? o with { DisplayName = Strings.LanguageAuto } : o)
            .ToList();

    private void OnVoiceProviderChanged(object sender, RoutedEventArgs e)
    {
        // Guard: Checked can fire during InitializeComponent before the panels exist.
        if (LocalVoicePanel is null || OpenAiVoicePanel is null)
            return;

        var openAi = VoiceOpenAiRadio.IsChecked == true;
        LocalVoicePanel.Visibility = openAi ? Visibility.Collapsed : Visibility.Visible;
        OpenAiVoicePanel.Visibility = openAi ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Copies the current (possibly unsaved) voice controls into a settings object.</summary>
    private void ApplyVoiceControlsTo(AppSettings s)
    {
        s.VoiceProvider = VoiceOpenAiRadio.IsChecked == true ? VoiceProvider.OpenAI : VoiceProvider.Local;
        s.LocalVoiceName = LocalVoiceCombo.SelectedItem as string ?? string.Empty;
        s.VoiceRate = (int)VoiceRateSlider.Value;
        s.VoiceVolume = (int)VoiceVolumeSlider.Value;
        s.OpenAiVoiceName = OpenAiVoiceCombo.SelectedItem as string ?? OpenAiVoices[0];
        s.OpenAiVoiceModel = OpenAiModelCombo.SelectedItem as string ?? OpenAiModels[0];
        s.VoiceBaseUrl = VoiceEndpointBox.Text.Trim();
        s.VoiceApiKey = VoiceKeyBox.Password.Trim();
        s.AutoReadExplanation = AutoReadCheck.IsChecked == true;
        s.PrefetchVoice = PrefetchVoiceCheck.IsChecked == true;
    }

    private async void OnPreviewVoiceClick(object sender, RoutedEventArgs e)
    {
        _previewSettings ??= new SettingsManager(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clarify-voice-preview", "voice.json"));

        ApplyVoiceControlsTo(_previewSettings.Settings);
        // Preview cloud voices with the key/model typed into this dialog, even if unsaved.
        _previewSettings.Settings.ApiKey = ApiKeyBox.Password;

        _previewSpeech ??= new SpeechService(_previewSettings);
        _previewSpeech.Stop();

        PreviewVoiceButton.IsEnabled = false;
        try
        {
            await _previewSpeech.SpeakAsync(Strings.SettingsPreviewSpeech);
        }
        catch (Exception ex)
        {
            Logger.Error($"Voice preview failed: {ex.Message}");
            MessageBox.Show(
                string.Format(Strings.SettingsPreviewError, ex.Message),
                "Clarify", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            PreviewVoiceButton.IsEnabled = true;
        }
    }


    private string SelectedThemeName
    {
        get
        {
            if (ThemeLight.IsChecked == true) return "Light";
            if (ThemeDarkViolet.IsChecked == true) return "Dark Violet";
            if (ThemeWarmCream.IsChecked == true) return "Warm Cream";
            return "System";
        }
    }

    // ---- Applying changes as they are made ----

    private void WireAutoSave()
    {
        foreach (var check in new[] { CheckForUpdatesCheck, UseContextCheck, HistoryEnabledCheck, AutoReadCheck, PrefetchVoiceCheck })
        {
            check.Checked += (_, _) => ScheduleSave();
            check.Unchecked += (_, _) => ScheduleSave();
        }
        foreach (var combo in new[] { ResponseLanguageCombo, AnswerLengthCombo, LocalVoiceCombo, OpenAiVoiceCombo, OpenAiModelCombo })
            combo.SelectionChanged += (_, _) => ScheduleSave();
        foreach (var radio in new[] { QuickSearchNearMouse, QuickSearchTopCenter, VoiceLocalRadio, VoiceOpenAiRadio })
            radio.Checked += (_, _) => ScheduleSave();
        foreach (var radio in new[] { ThemeSystem, ThemeLight, ThemeDarkViolet, ThemeWarmCream })
            radio.Checked += OnThemeChecked;
        VoiceRateSlider.ValueChanged += (_, _) => ScheduleSave();
        VoiceVolumeSlider.ValueChanged += (_, _) => ScheduleSave();
        TextSizeSlider.ValueChanged += OnTextSizeChanged;
        DisplayLanguageCombo.SelectionChanged += OnDisplayLanguageChanged;
        foreach (var box in new Control[] { ModelBox, BaseUrlBox, VoiceEndpointBox, ApiKeyBox, VoiceKeyBox })
            box.LostFocus += (_, _) => ScheduleSave();
    }

    /// <summary>Saves shortly after the last change (a slider being dragged saves once).</summary>
    private void ScheduleSave()
    {
        if (_loading) return;
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                _ = SaveAsync();
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Saves every setting shown, except the shortcuts (saved as they are set).</summary>
    private async Task SaveAsync()
    {
        _saveTimer?.Stop();
        var apiKey = ApiKeyBox.Password.Trim();
        var textScale = TextSizeSlider.Value / 100;
        await _settingsManager.UpdateAsync(s =>
        {
            s.Provider = _shownProvider.Id;
            s.ApiKey = apiKey;
            s.OtherProviderKeys = _providerKeys
                .Where(k => k.Key != _shownProvider.Id && !string.IsNullOrWhiteSpace(k.Value))
                .ToDictionary(k => k.Key, k => k.Value);
            s.ModelName = ModelBox.Text.Trim();
            s.BaseUrl = BaseUrlBox.Text.Trim();
            s.ThemeName = SelectedThemeName;
            s.HistoryEnabled = HistoryEnabledCheck.IsChecked != false;
            s.UseContext = UseContextCheck.IsChecked != false;
            s.CheckForUpdates = CheckForUpdatesCheck.IsChecked != false;
            s.ResponseLanguage = (ResponseLanguageCombo.SelectedItem as LanguageOption)?.Id ?? ResponseLanguages.Auto;
            s.AnswerLength = (AnswerLengthCombo.SelectedItem as AnswerLengthOption)?.Value ?? AnswerLength.Normal;
            s.DisplayLanguage = (DisplayLanguageCombo.SelectedItem as DisplayLanguageOption)?.Code ?? LocalizationManager.Auto;
            s.QuickSearchAtTopCenter = QuickSearchTopCenter.IsChecked == true;
            // Only when changed here: the window's Ctrl + wheel saves it too.
            if (_textScaleTouched)
                s.OverlayTextScale = textScale;
            ApplyVoiceControlsTo(s);
        });

        if (!_settingsManager.ApiKeyFromEnvironment)
            ApiKeyHint.Text = string.IsNullOrWhiteSpace(apiKey) ? Strings.SettingsApiKeyHint : string.Empty;
    }

    private void OnThemeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ThemeManager.Apply(SelectedThemeName); // shows at once, here and in the overlay
        ScheduleSave();
    }

    private void OnTextSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ShowTextSize();
        if (_loading) return;
        _textScaleTouched = true;
        _actions.ApplyTextScale?.Invoke(TextSizeSlider.Value / 100);
        ScheduleSave();
    }

    /// <summary>The percentage beside the slider, and the sample at the answer's size.</summary>
    private void ShowTextSize()
    {
        var scale = TextSizeSlider.Value / 100;
        TextSizeValue.Text = $"{TextSizeSlider.Value:0}%";
        TextSizePreview.FontSize = Math.Round(14 * scale, 1);
        TextSizePreview.LineHeight = Math.Round(14 * scale * 1.5);
    }

    /// <summary>A new display language takes effect on the next launch: offer to restart now (once
    /// per choice, so saying "no" isn't asked again with every other change).</summary>
    private async void OnDisplayLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        await SaveAsync();

        // Against the language the running UI actually uses, not the saved one.
        var appliedLanguage = LocalizationManager.Current is { } applied
            ? LocalizationManager.Resolve(applied.Name).Code
            : LocalizationManager.Auto;
        var newLanguage = LocalizationManager.Resolve(_settingsManager.DisplayLanguage).Code;
        if (newLanguage == appliedLanguage || newLanguage == _declinedLanguage || _actions.RestartApp is null)
            return;

        var restart = MessageBox.Show(this, Strings.SettingsRestartPrompt, Strings.SettingsRestartTitle,
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (restart == MessageBoxResult.Yes)
            _actions.RestartApp();
        else
            _declinedLanguage = newLanguage;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // A text box still being edited, or a save still waiting.
        if (!_loading)
            _ = SaveAsync();
        base.OnClosing(e);
    }

    // ---- Shortcuts ----

    private void ShowHotkeys()
    {
        HotkeyDisplay.Text = _pendingHotkey.DisplayText;
        ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        QuickSearchHotkeyDisplay.Text = _pendingQuickSearchHotkey.DisplayText;
        ClipboardHotkeyDisplay.Text = _pendingClipboardHotkey.DisplayText;
        ClearScreenshotHotkeyButton.IsEnabled = !_pendingScreenshotHotkey.IsOff;
        ClearQuickSearchHotkeyButton.IsEnabled = !_pendingQuickSearchHotkey.IsOff;
        ClearClipboardHotkeyButton.IsEnabled = !_pendingClipboardHotkey.IsOff;
        foreach (var (display, binding) in new[]
                 {
                     (HotkeyDisplay, _pendingHotkey), (ScreenshotHotkeyDisplay, _pendingScreenshotHotkey),
                     (QuickSearchHotkeyDisplay, _pendingQuickSearchHotkey), (ClipboardHotkeyDisplay, _pendingClipboardHotkey)
                 })
            display.SetResourceReference(TextBlock.ForegroundProperty, binding.IsOff ? "ClarifyTertiary" : "ClarifyBody");
    }

    private void OnSetHotkeyClick(object sender, RoutedEventArgs e) => ToggleCapture(HotkeyCaptureTarget.Text);
    private void OnSetScreenshotHotkeyClick(object sender, RoutedEventArgs e) => ToggleCapture(HotkeyCaptureTarget.Screenshot);
    private void OnSetQuickSearchHotkeyClick(object sender, RoutedEventArgs e) => ToggleCapture(HotkeyCaptureTarget.QuickSearch);
    private void OnSetClipboardHotkeyClick(object sender, RoutedEventArgs e) => ToggleCapture(HotkeyCaptureTarget.Clipboard);

    private (TextBlock Capture, TextBlock Error, Button Set) CaptureRow(HotkeyCaptureTarget target) => target switch
    {
        HotkeyCaptureTarget.Text => (HotkeyCapture, HotkeyError, SetHotkeyButton),
        HotkeyCaptureTarget.Screenshot => (ScreenshotHotkeyCapture, ScreenshotHotkeyError, SetScreenshotHotkeyButton),
        HotkeyCaptureTarget.QuickSearch => (QuickSearchHotkeyCapture, QuickSearchHotkeyError, SetQuickSearchHotkeyButton),
        _ => (ClipboardHotkeyCapture, ClipboardHotkeyError, SetClipboardHotkeyButton)
    };

    private void ToggleCapture(HotkeyCaptureTarget target)
    {
        var wasCapturing = _captureTarget == target;
        StopHotkeyCapture();
        if (wasCapturing)
            return;

        _captureTarget = target;
        var (capture, error, set) = CaptureRow(target);
        capture.Visibility = Visibility.Visible;
        error.Visibility = Visibility.Collapsed;
        set.Content = Strings.CommonCancel;
        PreviewKeyDown += OnHotkeyCapture;
    }

    private async void OnHotkeyCapture(object sender, KeyEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.None) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Ignore modifier-only keys
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        e.Handled = true;
        if (key == Key.Escape)
        {
            StopHotkeyCapture();
            return;
        }

        var modifiers = Keyboard.Modifiers;
        var binding = new HotkeyBinding
        {
            UseAlt = (modifiers & ModifierKeys.Alt) != 0,
            UseCtrl = (modifiers & ModifierKeys.Control) != 0,
            UseShift = (modifiers & ModifierKeys.Shift) != 0,
            UseWin = (modifiers & ModifierKeys.Windows) != 0,
            VirtualKey = (uint)KeyInterop.VirtualKeyFromKey(key)
        };

        var target = _captureTarget;
        StopHotkeyCapture();
        SetPending(target, binding);
        await ApplyHotkeysAsync();
    }

    /// <summary>"Turn off": the shortcut is freed (Explain selection can't be turned off).</summary>
    private async void OnClearHotkeyClick(object sender, RoutedEventArgs e)
    {
        StopHotkeyCapture();
        var target = ((sender as FrameworkElement)?.Tag as string) switch
        {
            "Screenshot" => HotkeyCaptureTarget.Screenshot,
            "QuickSearch" => HotkeyCaptureTarget.QuickSearch,
            "Clipboard" => HotkeyCaptureTarget.Clipboard,
            _ => HotkeyCaptureTarget.None
        };
        if (target == HotkeyCaptureTarget.None) return;
        SetPending(target, HotkeyBinding.Off);
        await ApplyHotkeysAsync();
    }

    private void SetPending(HotkeyCaptureTarget target, HotkeyBinding binding)
    {
        switch (target)
        {
            case HotkeyCaptureTarget.Text: _pendingHotkey = binding; break;
            case HotkeyCaptureTarget.Screenshot: _pendingScreenshotHotkey = binding; break;
            case HotkeyCaptureTarget.QuickSearch: _pendingQuickSearchHotkey = binding; break;
            case HotkeyCaptureTarget.Clipboard: _pendingClipboardHotkey = binding; break;
        }
    }

    /// <summary>Registers and saves the shortcuts shown. One that repeats another, or that another
    /// app has taken, goes back to its previous keys, with a note under it.</summary>
    private async Task ApplyHotkeysAsync()
    {
        var rows = new (HotkeyCaptureTarget Target, Func<HotkeyBinding> Pending, HotkeyBinding Saved, TextBlock Error)[]
        {
            (HotkeyCaptureTarget.Text, () => _pendingHotkey, _settingsManager.Hotkey, HotkeyError),
            (HotkeyCaptureTarget.Screenshot, () => _pendingScreenshotHotkey, _settingsManager.ScreenshotHotkey, ScreenshotHotkeyError),
            (HotkeyCaptureTarget.QuickSearch, () => _pendingQuickSearchHotkey, _settingsManager.QuickSearchHotkey, QuickSearchHotkeyError),
            (HotkeyCaptureTarget.Clipboard, () => _pendingClipboardHotkey, _settingsManager.ClipboardHotkey, ClipboardHotkeyError)
        };
        foreach (var row in rows)
            row.Error.Visibility = Visibility.Collapsed;

        void Revert((HotkeyCaptureTarget Target, Func<HotkeyBinding> Pending, HotkeyBinding Saved, TextBlock Error) row, string message)
        {
            SetPending(row.Target, row.Saved.Clone());
            row.Error.Text = message;
            row.Error.Visibility = Visibility.Visible;
        }

        // The same keys twice: the one just changed goes back.
        foreach (var row in rows.Where(r => !r.Pending().IsOff && !r.Pending().HasSameGestureAs(r.Saved)))
        {
            if (rows.Any(o => o.Target != row.Target && !o.Pending().IsOff && o.Pending().HasSameGestureAs(row.Pending())))
                Revert(row, Strings.SettingsHotkeysDifferent);
        }

        IReadOnlyList<HotkeyBinding> failed = [];
        if (_actions.TryRegisterHotkeys is not null)
        {
            failed = _actions.TryRegisterHotkeys(new HotkeySet(_pendingHotkey, _pendingScreenshotHotkey, _pendingQuickSearchHotkey, _pendingClipboardHotkey));
            foreach (var row in rows.Where(r => failed.Any(f => f.HasSameGestureAs(r.Pending()))))
                Revert(row, Strings.SettingsHotkeyInUse);
        }

        await _settingsManager.UpdateAsync(s =>
        {
            s.Hotkey = _pendingHotkey;
            s.ScreenshotHotkey = _pendingScreenshotHotkey;
            s.QuickSearchHotkey = _pendingQuickSearchHotkey;
            s.ClipboardHotkey = _pendingClipboardHotkey;
        });

        // A taken shortcut went back to its old keys, but registering the new set released them.
        if (failed.Count > 0)
            _actions.TryRegisterHotkeys?.Invoke(_settingsManager.Hotkeys);

        ShowHotkeys();
    }

    private void StopHotkeyCapture()
    {
        _captureTarget = HotkeyCaptureTarget.None;
        HotkeyCapture.Visibility = Visibility.Collapsed;
        ScreenshotHotkeyCapture.Visibility = Visibility.Collapsed;
        QuickSearchHotkeyCapture.Visibility = Visibility.Collapsed;
        ClipboardHotkeyCapture.Visibility = Visibility.Collapsed;
        SetHotkeyButton.Content = Strings.CommonSet;
        SetScreenshotHotkeyButton.Content = Strings.CommonSet;
        SetQuickSearchHotkeyButton.Content = Strings.CommonSet;
        SetClipboardHotkeyButton.Content = Strings.CommonSet;
        PreviewKeyDown -= OnHotkeyCapture;
    }

    /// <summary>Opens on the AI page (provider and key): where a first run starts.</summary>
    public void ShowAiPage() => SettingsTabs.SelectedIndex = 1;

    /// <summary>Selects a provider in the list and shows what goes with it: its default model and
    /// address as placeholders, its key page, and a line on what it costs.</summary>
    private void ShowProvider(ApiProvider provider)
    {
        _shownProvider = provider;
        _settingProvider = true;
        ProviderCombo.SelectedItem = ((IEnumerable<ProviderOption>)ProviderCombo.ItemsSource)
            .First(o => o.Provider.Id == provider.Id);
        _settingProvider = false;

        ModelPlaceholder.Text = provider.DefaultModel;
        BaseUrlPlaceholder.Text = provider.IsCustom ? "http://localhost:11434/v1" : provider.BaseUrl;
        GetKeyLink.Visibility = provider.KeyUrl is null ? Visibility.Collapsed : Visibility.Visible;
        ProviderNote.Text = provider.Id switch
        {
            ApiProviders.OpenAIId => Strings.SettingsProviderNoteOpenAI,
            ApiProviders.AnthropicId => Strings.SettingsProviderNoteAnthropic,
            ApiProviders.GeminiId => Strings.SettingsProviderNoteGemini,
            ApiProviders.OpenRouterId => Strings.SettingsProviderNoteOpenRouter,
            _ => Strings.SettingsProviderNoteCustom
        };
        if (provider.IsCustom)
            ApiAdvancedExpander.IsExpanded = true;
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingProvider || ProviderCombo.SelectedItem is not ProviderOption { Provider: var provider } ||
            provider.Id == _shownProvider.Id)
            return;

        // Keep the key typed for the previous provider, and bring back this one's.
        _providerKeys[_shownProvider.Id] = ApiKeyBox.Password.Trim();
        ApiKeyBox.Password = _providerKeys.TryGetValue(provider.Id, out var key) ? key : string.Empty;
        ApiKeyHint.Text = string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? Strings.SettingsApiKeyHint : string.Empty;
        ApiKeyTestResult.Visibility = Visibility.Collapsed;

        // A model or address belongs to one service; the new one's defaults show as placeholders.
        ModelBox.Text = string.Empty;
        if (!provider.IsCustom)
            BaseUrlBox.Text = string.Empty;

        ShowProvider(provider);
        ScheduleSave();
    }

    private void OnGetKeyClick(object sender, RoutedEventArgs e)
    {
        if (_shownProvider.KeyUrl is not { } url)
            return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open {url}: {ex.Message}");
        }
    }

    private async void OnTestApiKeyClick(object sender, RoutedEventArgs e)
    {
        var apiKey = ApiKeyBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ShowApiKeyTestResult(Strings.SettingsEnterApiKeyFirst, false);
            return;
        }

        TestApiKeyButton.IsEnabled = false;
        TestApiKeyButton.Content = Strings.SettingsTesting;

        try
        {
            // Reuse the normalization (env fallback, trailing-slash trim) from the model.
            var baseUrl = new AppSettings { Provider = _shownProvider.Id, BaseUrl = BaseUrlBox.Text.Trim() }.EffectiveBaseUrl;
            // OpenRouter lists its models to anyone, so ask about the key itself there.
            var path = _shownProvider.Id == ApiProviders.OpenRouterId ? "key" : "models";
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/{path}");
            OpenAIStreamingClient.SetAuthHeaders(request, baseUrl, apiKey);
            using var response = await client.SendAsync(request);

            if (response.IsSuccessStatusCode)
                ShowApiKeyTestResult(Strings.SettingsApiKeyValid, true);
            else if ((int)response.StatusCode is 401 or 403)
                ShowApiKeyTestResult(Strings.SettingsApiKeyInvalid, false);
            else
                ShowApiKeyTestResult(string.Format(Strings.SettingsApiError, (int)response.StatusCode), false);
        }
        catch
        {
            ShowApiKeyTestResult(Strings.SettingsConnectionFailed, false);
        }
        finally
        {
            TestApiKeyButton.IsEnabled = true;
            TestApiKeyButton.Content = Strings.SettingsTest;
        }
    }

    private void ShowApiKeyTestResult(string message, bool success)
    {
        ApiKeyTestResult.Text = message;
        ApiKeyTestResult.Foreground = (System.Windows.Media.Brush)FindResource(
            success ? "ClarifySuccess" : "ClarifyError");
        ApiKeyTestResult.Visibility = Visibility.Visible;
    }

    private void OnManageModesClick(object sender, RoutedEventArgs e)
    {
        var window = new ModesWindow(_settingsManager) { Owner = this };
        window.ShowDialog();
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (AutoStartCheck.IsChecked == true)
            AutoStartHelper.Enable();
        else
            AutoStartHelper.Disable();
    }

    // ---- Window, history, about ----

    private async void OnResetWindowClick(object sender, RoutedEventArgs e)
    {
        if (_actions.ResetWindow is null) return;
        ResetWindowButton.IsEnabled = false;
        await _actions.ResetWindow();
        ResetWindowHint.Text = Strings.SettingsResetWindowDone;
        ResetWindowButton.IsEnabled = true;
    }

    private void OnOpenHistoryClick(object sender, RoutedEventArgs e) => _actions.OpenHistory?.Invoke();

    private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (_actions.ClearHistory is null) return;
        var answer = MessageBox.Show(this, Strings.SettingsClearHistoryConfirm, "Clarify",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        await _actions.ClearHistory();
        HistoryClearedText.Visibility = Visibility.Visible;
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        // Found one already: the button now opens its page.
        if (_updateUrl is not null)
        {
            OpenUrl(_updateUrl);
            return;
        }
        if (_actions.CheckForUpdates is null) return;

        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButton.Content = Strings.SettingsChecking;
        var result = await _actions.CheckForUpdates();
        CheckUpdatesButton.IsEnabled = true;
        CheckUpdatesButton.Content = Strings.SettingsCheckNow;

        UpdateResultText.Visibility = Visibility.Visible;
        if (!result.Succeeded)
        {
            UpdateResultText.Text = Strings.SettingsUpdateCheckFailed;
            UpdateResultText.SetResourceReference(TextBlock.ForegroundProperty, "ClarifyError");
        }
        else if (result.Update is { } update)
        {
            _updateUrl = update.Url;
            UpdateResultText.Text = string.Format(Strings.SettingsUpdateAvailable, update.Tag);
            UpdateResultText.SetResourceReference(TextBlock.ForegroundProperty, "ClarifyButton");
            CheckUpdatesButton.Content = Strings.SettingsDownload;
        }
        else
        {
            UpdateResultText.Text = Strings.SettingsUpToDate;
            UpdateResultText.SetResourceReference(TextBlock.ForegroundProperty, "ClarifySuccess");
        }
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Logger.LogDirectory);
            OpenUrl(Logger.LogDirectory);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open the log folder: {ex.Message}");
        }
    }

    private void OnOpenProjectClick(object sender, RoutedEventArgs e) => OpenUrl(ProjectUrl);

    private void OnShowTutorialClick(object sender, RoutedEventArgs e) => _actions.ShowTutorial?.Invoke();

    private static void OpenUrl(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open {target}: {ex.Message}");
        }
    }

    /// <summary>Everything back to its default, except the AI provider and keys (and starting with
    /// Windows, which is the system's).</summary>
    private async void OnResetAllClick(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, Strings.SettingsResetAllConfirm, "Clarify",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        StopHotkeyCapture();
        _loading = true;
        ThemeSystem.IsChecked = true;
        TextSizeSlider.Value = 100;
        _textScaleTouched = true;
        QuickSearchNearMouse.IsChecked = true;
        HistoryEnabledCheck.IsChecked = true;
        UseContextCheck.IsChecked = true;
        CheckForUpdatesCheck.IsChecked = true;
        AnswerLengthCombo.SelectedItem = ((AnswerLengthOption[])AnswerLengthCombo.ItemsSource).First(o => o.Value == AnswerLength.Normal);
        ResponseLanguageCombo.SelectedItem = ResponseLanguages.Resolve(ResponseLanguages.Auto);
        VoiceLocalRadio.IsChecked = true;
        VoiceRateSlider.Value = 0;
        VoiceVolumeSlider.Value = 100;
        AutoReadCheck.IsChecked = false;
        PrefetchVoiceCheck.IsChecked = false;
        _loading = false;

        ThemeManager.Apply("System");
        _actions.ApplyTextScale?.Invoke(1.0);
        _pendingHotkey = HotkeyBinding.Default;
        _pendingScreenshotHotkey = HotkeyBinding.ScreenshotDefault;
        _pendingQuickSearchHotkey = HotkeyBinding.QuickSearchDefault;
        _pendingClipboardHotkey = HotkeyBinding.ClipboardDefault;
        await ApplyHotkeysAsync();
        await SaveAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_captureTarget != HotkeyCaptureTarget.None)
            StopHotkeyCapture();
        _saveTimer?.Stop();
        _previewSpeech?.Dispose();
        base.OnClosed(e);
    }
}
