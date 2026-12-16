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

    private readonly SettingsManager _settingsManager;
    /// <summary>Registers the shortcuts and returns the ones that couldn't be.</summary>
    private readonly Func<HotkeySet, IReadOnlyList<HotkeyBinding>>? _tryRegisterHotkeys;
    private readonly Action? _restartApp;
    private HotkeyCaptureTarget _captureTarget;
    private HotkeyBinding _pendingHotkey;
    private HotkeyBinding _pendingScreenshotHotkey;
    private HotkeyBinding _pendingQuickSearchHotkey;
    private HotkeyBinding _pendingClipboardHotkey;
    private DispatcherTimer? _savedTimer;

    // The provider shown, and the keys typed for the others (so switching back doesn't lose one).
    private sealed record ProviderOption(ApiProvider Provider, string Name);
    private readonly Dictionary<string, string> _providerKeys = new(StringComparer.OrdinalIgnoreCase);
    private ApiProvider _shownProvider = ApiProviders.OpenAI;
    private bool _settingProvider;

    // Built lazily for the "Preview voice" button; reads a throwaway settings object so previews
    // reflect the unsaved control values without mutating the live settings.
    private SettingsManager? _previewSettings;
    private SpeechService? _previewSpeech;

    private static readonly string[] OpenAiVoices =
        { "alloy", "echo", "fable", "onyx", "nova", "shimmer" };
    private static readonly string[] OpenAiModels =
        { "tts-1", "tts-1-hd", "gpt-4o-mini-tts" };

    public SettingsWindow(SettingsManager settingsManager, Func<HotkeySet, IReadOnlyList<HotkeyBinding>>? tryRegisterHotkeys = null, Action? restartApp = null)
    {
        _settingsManager = settingsManager;
        _tryRegisterHotkeys = tryRegisterHotkeys;
        _restartApp = restartApp;
        _pendingHotkey = settingsManager.Hotkey.Clone();
        _pendingScreenshotHotkey = settingsManager.ScreenshotHotkey.Clone();
        _pendingQuickSearchHotkey = settingsManager.QuickSearchHotkey.Clone();
        _pendingClipboardHotkey = settingsManager.ClipboardHotkey.Clone();

        InitializeComponent();
        LoadSettings();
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

        HotkeyDisplay.Text = _pendingHotkey.DisplayText;
        ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        QuickSearchHotkeyDisplay.Text = _pendingQuickSearchHotkey.DisplayText;
        ClipboardHotkeyDisplay.Text = _pendingClipboardHotkey.DisplayText;
        (settings.QuickSearchAtTopCenter ? QuickSearchTopCenter : QuickSearchNearMouse).IsChecked = true;
        AutoStartCheck.IsChecked = AutoStartHelper.IsEnabled;
        HistoryEnabledCheck.IsChecked = settings.HistoryEnabled;
        UseContextCheck.IsChecked = settings.UseContext;
        ShowPassageOpenCheck.IsChecked = settings.ShowPassageOpen;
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

    private void OnSetHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.Text)
        {
            StopHotkeyCapture();
            return;
        }

        StopHotkeyCapture();
        _captureTarget = HotkeyCaptureTarget.Text;
        HotkeyCapture.Visibility = Visibility.Visible;
        HotkeyError.Visibility = Visibility.Collapsed;
        SetHotkeyButton.Content = Strings.CommonCancel;
        PreviewKeyDown += OnHotkeyCapture;
    }

    private void OnSetScreenshotHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.Screenshot)
        {
            StopHotkeyCapture();
            return;
        }

        StopHotkeyCapture();
        _captureTarget = HotkeyCaptureTarget.Screenshot;
        ScreenshotHotkeyCapture.Visibility = Visibility.Visible;
        ScreenshotHotkeyError.Visibility = Visibility.Collapsed;
        SetScreenshotHotkeyButton.Content = Strings.CommonCancel;
        PreviewKeyDown += OnHotkeyCapture;
    }

    private void OnSetQuickSearchHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.QuickSearch)
        {
            StopHotkeyCapture();
            return;
        }

        StopHotkeyCapture();
        _captureTarget = HotkeyCaptureTarget.QuickSearch;
        QuickSearchHotkeyCapture.Visibility = Visibility.Visible;
        QuickSearchHotkeyError.Visibility = Visibility.Collapsed;
        SetQuickSearchHotkeyButton.Content = Strings.CommonCancel;
        PreviewKeyDown += OnHotkeyCapture;
    }

    private void OnSetClipboardHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.Clipboard)
        {
            StopHotkeyCapture();
            return;
        }

        StopHotkeyCapture();
        _captureTarget = HotkeyCaptureTarget.Clipboard;
        ClipboardHotkeyCapture.Visibility = Visibility.Visible;
        ClipboardHotkeyError.Visibility = Visibility.Collapsed;
        SetClipboardHotkeyButton.Content = Strings.CommonCancel;
        PreviewKeyDown += OnHotkeyCapture;
    }

    private void OnHotkeyCapture(object sender, KeyEventArgs e)
    {
        if (_captureTarget == HotkeyCaptureTarget.None) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Ignore modifier-only keys
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        if (key == Key.Escape)
        {
            StopHotkeyCapture();
            e.Handled = true;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        var vk = KeyInterop.VirtualKeyFromKey(key);

        var pendingBinding = new HotkeyBinding
        {
            UseAlt = (modifiers & ModifierKeys.Alt) != 0,
            UseCtrl = (modifiers & ModifierKeys.Control) != 0,
            UseShift = (modifiers & ModifierKeys.Shift) != 0,
            UseWin = (modifiers & ModifierKeys.Windows) != 0,
            VirtualKey = (uint)vk
        };

        if (_captureTarget == HotkeyCaptureTarget.Text)
        {
            _pendingHotkey = pendingBinding;
            HotkeyDisplay.Text = _pendingHotkey.DisplayText;
        }
        else if (_captureTarget == HotkeyCaptureTarget.Screenshot)
        {
            _pendingScreenshotHotkey = pendingBinding;
            ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        }
        else if (_captureTarget == HotkeyCaptureTarget.Clipboard)
        {
            _pendingClipboardHotkey = pendingBinding;
            ClipboardHotkeyDisplay.Text = _pendingClipboardHotkey.DisplayText;
        }
        else
        {
            _pendingQuickSearchHotkey = pendingBinding;
            QuickSearchHotkeyDisplay.Text = _pendingQuickSearchHotkey.DisplayText;
        }

        StopHotkeyCapture();
        e.Handled = true;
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

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var themeName = SelectedThemeName;
        var apiKey = ApiKeyBox.Password.Trim();
        var modelName = ModelBox.Text.Trim();
        // Compare against the language actually applied to the running UI, not the saved setting:
        // declining a previous restart leaves the setting already updated while the chrome still shows
        // the startup language. Comparing against the saved value would then never re-offer the restart.
        var appliedLanguage = LocalizationManager.Current is { } applied
            ? LocalizationManager.Resolve(applied.Name).Code
            : LocalizationManager.Auto;

        // Each shortcut must differ from the others, and be free; errors show under the one at fault.
        var rows = new (HotkeyBinding Binding, TextBlock Error)[]
        {
            (_pendingHotkey, HotkeyError),
            (_pendingScreenshotHotkey, ScreenshotHotkeyError),
            (_pendingQuickSearchHotkey, QuickSearchHotkeyError),
            (_pendingClipboardHotkey, ClipboardHotkeyError)
        };
        foreach (var (_, error) in rows)
            error.Visibility = Visibility.Collapsed;

        var duplicates = rows.Where(r => rows.Count(o => o.Binding.HasSameGestureAs(r.Binding)) > 1).ToList();
        if (duplicates.Count > 0)
        {
            foreach (var (_, error) in duplicates)
            {
                error.Text = Strings.SettingsHotkeysDifferent;
                error.Visibility = Visibility.Visible;
            }
            return;
        }

        IReadOnlyList<HotkeyBinding> failed = [];
        if (_tryRegisterHotkeys is not null)
        {
            failed = _tryRegisterHotkeys(new HotkeySet(_pendingHotkey, _pendingScreenshotHotkey, _pendingQuickSearchHotkey, _pendingClipboardHotkey));
            foreach (var (_, error) in rows.Where(r => failed.Any(f => f.HasSameGestureAs(r.Binding))))
            {
                error.Text = Strings.SettingsHotkeyInUse;
                error.Visibility = Visibility.Visible;
            }
        }

        await _settingsManager.UpdateAsync(s =>
        {
            s.Provider = _shownProvider.Id;
            s.ApiKey = apiKey;
            s.OtherProviderKeys = _providerKeys
                .Where(k => k.Key != _shownProvider.Id && !string.IsNullOrWhiteSpace(k.Value))
                .ToDictionary(k => k.Key, k => k.Value);
            s.ModelName = modelName;
            s.BaseUrl = BaseUrlBox.Text.Trim();
            s.ThemeName = themeName;
            s.HistoryEnabled = HistoryEnabledCheck.IsChecked != false;
            s.UseContext = UseContextCheck.IsChecked != false;
            s.ShowPassageOpen = ShowPassageOpenCheck.IsChecked == true;
            s.CheckForUpdates = CheckForUpdatesCheck.IsChecked != false;
            s.ResponseLanguage = (ResponseLanguageCombo.SelectedItem as LanguageOption)?.Id ?? ResponseLanguages.Auto;
            s.DisplayLanguage = (DisplayLanguageCombo.SelectedItem as DisplayLanguageOption)?.Code ?? LocalizationManager.Auto;
            ApplyVoiceControlsTo(s);
            // Keep each shortcut that works; one that is taken keeps its previous value.
            bool Works(HotkeyBinding b) => !failed.Any(f => f.HasSameGestureAs(b));
            if (Works(_pendingHotkey)) s.Hotkey = _pendingHotkey;
            if (Works(_pendingScreenshotHotkey)) s.ScreenshotHotkey = _pendingScreenshotHotkey;
            if (Works(_pendingQuickSearchHotkey)) s.QuickSearchHotkey = _pendingQuickSearchHotkey;
            if (Works(_pendingClipboardHotkey)) s.ClipboardHotkey = _pendingClipboardHotkey;
            s.QuickSearchAtTopCenter = QuickSearchTopCenter.IsChecked == true;
        });

        // A taken shortcut kept its old value above, but registering the new set released that old
        // value: register what was saved, so every shortcut in Settings works again.
        if (failed.Count > 0)
            _tryRegisterHotkeys?.Invoke(_settingsManager.Hotkeys);

        ThemeManager.Apply(themeName);

        // A changed display language only takes effect on the next launch — offer to restart now.
        var newLanguage = LocalizationManager.Resolve(_settingsManager.DisplayLanguage).Code;
        if (newLanguage != appliedLanguage && _restartApp is not null)
        {
            var restart = MessageBox.Show(
                Strings.SettingsRestartPrompt,
                Strings.SettingsRestartTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (restart == MessageBoxResult.Yes)
            {
                _restartApp();
                return;
            }
        }

        // Show saved banner
        SavedBanner.Visibility = Visibility.Visible;
        _savedTimer?.Stop();
        _savedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _savedTimer.Tick += (_, _) =>
        {
            SavedBanner.Visibility = Visibility.Collapsed;
            _savedTimer.Stop();
        };
        _savedTimer.Start();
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

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _providerKeys.Clear();
        ShowProvider(ApiProviders.OpenAI);
        ApiKeyBox.Password = string.Empty;
        ModelBox.Text = string.Empty;
        BaseUrlBox.Text = string.Empty;
        VoiceEndpointBox.Text = string.Empty;
        VoiceKeyBox.Password = string.Empty;
        ThemeSystem.IsChecked = true;
        _pendingHotkey = HotkeyBinding.Default;
        _pendingScreenshotHotkey = HotkeyBinding.ScreenshotDefault;
        _pendingQuickSearchHotkey = HotkeyBinding.QuickSearchDefault;
        QuickSearchHotkeyDisplay.Text = _pendingQuickSearchHotkey.DisplayText;
        QuickSearchNearMouse.IsChecked = true;
        QuickSearchHotkeyError.Visibility = Visibility.Collapsed;
        _pendingClipboardHotkey = HotkeyBinding.ClipboardDefault;
        ClipboardHotkeyDisplay.Text = _pendingClipboardHotkey.DisplayText;
        ClipboardHotkeyError.Visibility = Visibility.Collapsed;
        HotkeyDisplay.Text = _pendingHotkey.DisplayText;
        ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        ApiKeyHint.Text = Strings.SettingsApiKeyHint;
        ApiKeyTestResult.Visibility = Visibility.Collapsed;
        HotkeyError.Visibility = Visibility.Collapsed;
        ScreenshotHotkeyError.Visibility = Visibility.Collapsed;
        HistoryEnabledCheck.IsChecked = true;
        UseContextCheck.IsChecked = true;
        ShowPassageOpenCheck.IsChecked = false;
        CheckForUpdatesCheck.IsChecked = true;
        ResponseLanguageCombo.SelectedItem = ResponseLanguages.Resolve(ResponseLanguages.Auto);
        DisplayLanguageCombo.SelectedItem = ((IReadOnlyList<DisplayLanguageOption>)DisplayLanguageCombo.ItemsSource)
            .FirstOrDefault(o => o.Code == LocalizationManager.Auto);
        AutoReadCheck.IsChecked = false;
        PrefetchVoiceCheck.IsChecked = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_captureTarget != HotkeyCaptureTarget.None)
        {
            StopHotkeyCapture();
        }

        _savedTimer?.Stop();
        _previewSpeech?.Dispose();
        base.OnClosed(e);
    }
}
