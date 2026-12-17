using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;

namespace Clarify.Windows.Views;

/// <summary>"How to use Clarify": a short guide that also gets a new user going. A key pasted in
/// step 1 is recognized (Google, OpenAI, Claude, OpenRouter by how it starts), checked and saved;
/// step 2 has a sample sentence to try the shortcut on. <see cref="SetUpRequested"/> is true when
/// the user chose another service, or to change the key (the caller then opens Settings).</summary>
public partial class OnboardingWindow : Window
{
    private readonly Func<ApiProvider, string, Task> _saveKey;
    private int _check; // the latest key check; an older one finishing late is ignored

    /// <param name="connected">The service a key is saved for, or null when there's none yet.</param>
    /// <param name="saveKey">Saves a key that worked, for its service.</param>
    public OnboardingWindow(HotkeySet hotkeys, ApiProvider? connected, Func<ApiProvider, string, Task> saveKey)
    {
        InitializeComponent();
        _saveKey = saveKey;
        HotkeyText.Text = hotkeys.Text.DisplayText;

        SampleBox.Text = Strings.OnboardingTrySentence;
        Loaded += (_, _) => SelectSampleWord();

        if (connected is not null)
        {
            ShowConnected(connected);
            Loaded += (_, _) => SampleBox.Focus(); // a selection shows best with focus
        }
        else
        {
            SetTryEnabled(false);
            DoneButton.Content = Strings.OnboardingLater;
            Loaded += (_, _) => KeyBox.Focus();
        }

        // Step 3: the other shortcuts, leaving out any that are turned off.
        var rows = new (HotkeyBinding Binding, string Name)[]
        {
            (hotkeys.QuickSearch, Strings.OnboardingQuickSearch),
            (hotkeys.Screenshot, Strings.OnboardingScreenshot),
            (hotkeys.Clipboard, Strings.OnboardingClipboard)
        }.Where(r => !r.Binding.IsOff).ToList();

        foreach (var (binding, name) in rows)
        {
            var row = MoreShortcuts.RowDefinitions.Count;
            MoreShortcuts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var cap = new Border
            {
                Style = (Style)FindResource("KeyCap"),
                Margin = new Thickness(0, 3, 12, 3),
                Child = new TextBlock { Text = binding.DisplayText }
            };
            ((TextBlock)cap.Child).SetResourceReference(TextBlock.ForegroundProperty, "ClarifyBody");
            Grid.SetRow(cap, row);
            MoreShortcuts.Children.Add(cap);

            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.ForegroundProperty, "ClarifyBody");
            label.SetResourceReference(TextBlock.FontSizeProperty, "FontBody");
            Grid.SetRow(label, row);
            Grid.SetColumn(label, 1);
            MoreShortcuts.Children.Add(label);
        }

        if (rows.Count == 0)
            MoreCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>True when the user asked for Settings (another service, or changing the key).</summary>
    public bool SetUpRequested { get; private set; }

    /// <summary>True once a key is in, so the sample can be tried.</summary>
    public bool CanTrySample => SampleBox.IsEnabled;

    /// <summary>The sample sentence and the part of it selected; the sample word when nothing is.</summary>
    public (string Sentence, int Start, int Length) SampleSelection
    {
        get
        {
            if (SampleBox.SelectionLength == 0 || string.IsNullOrWhiteSpace(SampleBox.SelectedText))
                SelectSampleWord();
            return (SampleBox.Text, SampleBox.SelectionStart, SampleBox.SelectionLength);
        }
    }

    private void SelectSampleWord()
    {
        var word = Strings.OnboardingTryWord;
        var index = SampleBox.Text.IndexOf(word, StringComparison.Ordinal);
        if (index >= 0)
            SampleBox.Select(index, word.Length);
    }

    private void SetTryEnabled(bool enabled)
    {
        SampleBox.IsEnabled = enabled;
        SampleBox.Opacity = enabled ? 1 : 0.45;
        TryHint.Text = enabled ? Strings.OnboardingTryBody : Strings.OnboardingTryLocked;
    }

    private void ShowConnected(ApiProvider provider)
    {
        KeyPanel.Visibility = Visibility.Collapsed;
        ConnectedPanel.Visibility = Visibility.Visible;
        ConnectedText.Text = string.Format(Strings.OnboardingConnectedTo, provider.DisplayName);
        DoneButton.Content = Strings.OnboardingGotIt;
        DoneButton.IsDefault = true;
        SetTryEnabled(true);
    }

    private void OnGetKeyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(ApiProviders.Gemini.KeyUrl!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open the key page: {ex.Message}");
        }
    }

    /// <summary>A pasted key is recognized and checked at once; one that works is saved.</summary>
    private async void OnKeyChanged(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        KeyPlaceholder.Visibility = KeyBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var check = ++_check;

        if (key.Length == 0)
        {
            KeyStatus.Visibility = Visibility.Collapsed;
            return;
        }

        if (ApiProviders.DetectFromKey(key) is not { } provider)
        {
            ShowStatus(Strings.OnboardingKeyUnknown, "ClarifyError");
            return;
        }

        ShowStatus(Strings.OnboardingChecking, "ClarifyTertiary");
        var (outcome, status) = await ApiKeyTester.TestAsync(provider, provider.BaseUrl, key);
        if (check != _check)
            return;

        switch (outcome)
        {
            case ApiKeyTestOutcome.Valid:
                await _saveKey(provider, key);
                if (check != _check)
                    return;
                ShowConnected(provider);
                SampleBox.Focus();
                SelectSampleWord();
                break;
            case ApiKeyTestOutcome.Invalid:
                ShowStatus(string.Format(Strings.OnboardingKeyInvalid, provider.DisplayName), "ClarifyError");
                break;
            case ApiKeyTestOutcome.OtherError:
                ShowStatus(string.Format(Strings.OnboardingKeyError, provider.DisplayName, status), "ClarifyError");
                break;
            default:
                ShowStatus(string.Format(Strings.OnboardingKeyUnreachable, provider.DisplayName), "ClarifyError");
                break;
        }
    }

    private void ShowStatus(string text, string brush)
    {
        KeyStatus.Text = text;
        KeyStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
        KeyStatus.Visibility = Visibility.Visible;
    }

    private void OnOtherProviderClick(object sender, RoutedEventArgs e)
    {
        SetUpRequested = true;
        Close();
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => Close();
}
