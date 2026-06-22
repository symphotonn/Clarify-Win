using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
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
        Screenshot
    }

    private readonly SettingsManager _settingsManager;
    private readonly Func<HotkeyBinding, HotkeyBinding, bool>? _tryRegisterHotkeys;
    private readonly Action? _restartApp;
    private HotkeyCaptureTarget _captureTarget;
    private HotkeyBinding _pendingHotkey;
    private HotkeyBinding _pendingScreenshotHotkey;
    private DispatcherTimer? _savedTimer;

    // Built lazily for the "Preview voice" button; reads a throwaway settings object so previews
    // reflect the unsaved control values without mutating the live settings.
    private SettingsManager? _previewSettings;
    private SpeechService? _previewSpeech;

    private static readonly string[] OpenAiVoices =
        { "alloy", "echo", "fable", "onyx", "nova", "shimmer" };
    private static readonly string[] OpenAiModels =
        { "tts-1", "tts-1-hd", "gpt-4o-mini-tts" };

    public SettingsWindow(SettingsManager settingsManager, Func<HotkeyBinding, HotkeyBinding, bool>? tryRegisterHotkeys = null, Action? restartApp = null)
    {
        _settingsManager = settingsManager;
        _tryRegisterHotkeys = tryRegisterHotkeys;
        _restartApp = restartApp;
        _pendingHotkey = settingsManager.Hotkey.Clone();
        _pendingScreenshotHotkey = settingsManager.ScreenshotHotkey.Clone();

        InitializeComponent();
        LoadSettings();
    }

    private void LoadSettings()
    {
        var settings = _settingsManager.Settings;

        ApiKeyBox.Password = settings.ApiKey;
        ModelBox.Text = settings.ModelName;
        BaseUrlBox.Text = settings.BaseUrl;
        if (_settingsManager.Settings.BaseUrlFromEnvironment)
            BaseUrlHint.Text = "Using CLARIFY_BASE_URL environment variable";

        if (_settingsManager.ApiKeyFromEnvironment)
            ApiKeyHint.Text = "Using OPENAI_API_KEY environment variable";
        else if (string.IsNullOrWhiteSpace(settings.ApiKey))
            ApiKeyHint.Text = "Required \u2014 an OpenAI key (platform.openai.com) or your endpoint's key";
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
        AutoStartCheck.IsChecked = AutoStartHelper.IsEnabled;
        HistoryEnabledCheck.IsChecked = settings.HistoryEnabled;
        UseContextCheck.IsChecked = settings.UseContext;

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
            await _previewSpeech.SpeakAsync("This is how Clarify will read text aloud.");
        }
        catch (Exception ex)
        {
            Logger.Error($"Voice preview failed: {ex.Message}");
            MessageBox.Show(
                $"Couldn't play the preview: {ex.Message}",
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
        SetHotkeyButton.Content = "Cancel";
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
        SetScreenshotHotkeyButton.Content = "Cancel";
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
        else
        {
            _pendingScreenshotHotkey = pendingBinding;
            ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        }

        StopHotkeyCapture();
        e.Handled = true;
    }

    private void StopHotkeyCapture()
    {
        _captureTarget = HotkeyCaptureTarget.None;
        HotkeyCapture.Visibility = Visibility.Collapsed;
        ScreenshotHotkeyCapture.Visibility = Visibility.Collapsed;
        SetHotkeyButton.Content = "Set";
        SetScreenshotHotkeyButton.Content = "Set";
        PreviewKeyDown -= OnHotkeyCapture;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var themeName = SelectedThemeName;
        var apiKey = ApiKeyBox.Password.Trim();
        var modelName = ModelBox.Text.Trim();
        var previousLanguage = LocalizationManager.Resolve(_settingsManager.DisplayLanguage).Code;

        // Test hotkey registration
        var hasConflict = _pendingHotkey.HasSameGestureAs(_pendingScreenshotHotkey);
        if (hasConflict)
        {
            var conflictMessage = "Text and screenshot hotkeys must be different.";
            HotkeyError.Text = conflictMessage;
            ScreenshotHotkeyError.Text = conflictMessage;
            HotkeyError.Visibility = Visibility.Visible;
            ScreenshotHotkeyError.Visibility = Visibility.Visible;
            return;
        }

        bool hotkeyOk = true;
        if (_tryRegisterHotkeys is not null)
        {
            hotkeyOk = _tryRegisterHotkeys(_pendingHotkey, _pendingScreenshotHotkey);
            if (!hotkeyOk)
            {
                var message = "One of these hotkeys is already in use.";
                HotkeyError.Text = message;
                ScreenshotHotkeyError.Text = message;
                HotkeyError.Visibility = Visibility.Visible;
                ScreenshotHotkeyError.Visibility = Visibility.Visible;
            }
            else
            {
                HotkeyError.Visibility = Visibility.Collapsed;
                ScreenshotHotkeyError.Visibility = Visibility.Collapsed;
            }
        }

        await _settingsManager.UpdateAsync(s =>
        {
            s.ApiKey = apiKey;
            s.ModelName = modelName;
            s.BaseUrl = BaseUrlBox.Text.Trim();
            s.ThemeName = themeName;
            s.HistoryEnabled = HistoryEnabledCheck.IsChecked != false;
            s.UseContext = UseContextCheck.IsChecked != false;
            s.ResponseLanguage = (ResponseLanguageCombo.SelectedItem as LanguageOption)?.Id ?? ResponseLanguages.Auto;
            s.DisplayLanguage = (DisplayLanguageCombo.SelectedItem as DisplayLanguageOption)?.Code ?? LocalizationManager.Auto;
            ApplyVoiceControlsTo(s);
            if (hotkeyOk)
            {
                s.Hotkey = _pendingHotkey;
                s.ScreenshotHotkey = _pendingScreenshotHotkey;
            }
        });

        ThemeManager.Apply(themeName);

        // A changed display language only takes effect on the next launch — offer to restart now.
        var newLanguage = LocalizationManager.Resolve(_settingsManager.DisplayLanguage).Code;
        if (newLanguage != previousLanguage && _restartApp is not null)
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

    private async void OnTestApiKeyClick(object sender, RoutedEventArgs e)
    {
        var apiKey = ApiKeyBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ShowApiKeyTestResult("Enter an API key first.", false);
            return;
        }

        TestApiKeyButton.IsEnabled = false;
        TestApiKeyButton.Content = "Testing...";

        try
        {
            // Reuse the normalization (env fallback, trailing-slash trim) from the model.
            var baseUrl = new AppSettings { BaseUrl = BaseUrlBox.Text.Trim() }.EffectiveBaseUrl;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await client.SendAsync(request);

            if (response.IsSuccessStatusCode)
                ShowApiKeyTestResult("Valid", true);
            else if ((int)response.StatusCode == 401)
                ShowApiKeyTestResult("Invalid key", false);
            else
                ShowApiKeyTestResult($"API error ({(int)response.StatusCode})", false);
        }
        catch
        {
            ShowApiKeyTestResult("Connection failed", false);
        }
        finally
        {
            TestApiKeyButton.IsEnabled = true;
            TestApiKeyButton.Content = "_Test";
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
        ApiKeyBox.Password = string.Empty;
        ModelBox.Text = string.Empty;
        BaseUrlBox.Text = string.Empty;
        VoiceEndpointBox.Text = string.Empty;
        VoiceKeyBox.Password = string.Empty;
        ThemeSystem.IsChecked = true;
        _pendingHotkey = HotkeyBinding.Default;
        _pendingScreenshotHotkey = HotkeyBinding.ScreenshotDefault;
        HotkeyDisplay.Text = _pendingHotkey.DisplayText;
        ScreenshotHotkeyDisplay.Text = _pendingScreenshotHotkey.DisplayText;
        ApiKeyHint.Text = "Required \u2014 an OpenAI key (platform.openai.com) or your endpoint's key";
        ApiKeyTestResult.Visibility = Visibility.Collapsed;
        HotkeyError.Visibility = Visibility.Collapsed;
        ScreenshotHotkeyError.Visibility = Visibility.Collapsed;
        HistoryEnabledCheck.IsChecked = true;
        UseContextCheck.IsChecked = true;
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
