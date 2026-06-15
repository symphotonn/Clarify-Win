using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Clarify.Windows.Models;
using Clarify.Windows.Services;

namespace Clarify.Windows.Views;

public partial class ModesWindow : Window
{
    private readonly SettingsManager _settingsManager;
    private readonly ObservableCollection<ReaderMode> _modes;
    private string _defaultId;

    public ModesWindow(SettingsManager settingsManager)
    {
        _settingsManager = settingsManager;
        InitializeComponent();

        // Work on clones so Cancel discards cleanly.
        _modes = new ObservableCollection<ReaderMode>(_settingsManager.Modes.Select(m => m.Clone()));
        _defaultId = _settingsManager.ResolveDefaultMode().Id;

        LengthCombo.ItemsSource = Enum.GetValues(typeof(ModeLength));
        ModeList.ItemsSource = _modes;
        if (_modes.Count > 0)
            ModeList.SelectedIndex = 0;
        UpdateEnabledCount();
    }

    private int EnabledCount => _modes.Count(m => m.Enabled);

    private void UpdateEnabledCount() =>
        EnabledCountText.Text = $"{EnabledCount} of {ReaderModeDefaults.MaxEnabledModes} modes shown in the overlay.";

    private void OnEnabledToggled(object sender, RoutedEventArgs e)
    {
        // Enforce the cap on the way up; reverting re-enters this handler as an Unchecked event.
        if (sender is CheckBox { IsChecked: true } cb && EnabledCount > ReaderModeDefaults.MaxEnabledModes)
        {
            cb.IsChecked = false;
            MessageBox.Show(
                $"The overlay shows up to {ReaderModeDefaults.MaxEnabledModes} modes. Turn one off to enable another.",
                "Clarify", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        UpdateEnabledCount();
    }

    private ReaderMode? Selected => ModeList.SelectedItem as ReaderMode;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DefaultBadge.Visibility = Selected is not null && Selected.Id == _defaultId
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        // POCO has no change notification; refresh the list so the row label tracks edits.
        ModeList.Items.Refresh();
    }

    private void OnAddMode(object sender, RoutedEventArgs e)
    {
        var mode = new ReaderMode
        {
            Name = "New mode",
            // Start disabled if the overlay is already full; the user can swap one out to enable it.
            Enabled = EnabledCount < ReaderModeDefaults.MaxEnabledModes,
            Length = ModeLength.Short,
            Instruction = "Describe what the AI should do with the selected text."
        };
        _modes.Add(mode);
        ModeList.SelectedItem = mode;
        UpdateEnabledCount();
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void OnDeleteMode(object sender, RoutedEventArgs e)
    {
        if (Selected is null) return;
        if (_modes.Count <= 1)
        {
            MessageBox.Show("Keep at least one mode.", "Clarify", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var removed = Selected;
        var index = _modes.IndexOf(removed);
        _modes.Remove(removed);

        if (removed.Id == _defaultId)
            _defaultId = _modes[0].Id;

        ModeList.SelectedIndex = Math.Min(index, _modes.Count - 1);
        UpdateEnabledCount();
    }

    private void OnMoveUp(object sender, RoutedEventArgs e) => Move(-1);

    private void OnMoveDown(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (Selected is null) return;
        var index = _modes.IndexOf(Selected);
        var target = index + delta;
        if (target < 0 || target >= _modes.Count) return;

        _modes.Move(index, target);
        ModeList.SelectedIndex = target;
    }

    private void OnSetDefault(object sender, RoutedEventArgs e)
    {
        if (Selected is null) return;
        _defaultId = Selected.Id;
        OnSelectionChanged(sender, null!);
    }

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Replace all modes with the built-in Explain / Simplify / Summarize defaults?",
            "Reset modes",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK) return;

        _modes.Clear();
        foreach (var mode in ReaderModeDefaults.CreateDefaults())
            _modes.Add(mode);
        _defaultId = ReaderModeDefaults.DefaultModeId;
        ModeList.SelectedIndex = 0;
        UpdateEnabledCount();
    }

    private async void OnDone(object sender, RoutedEventArgs e)
    {
        foreach (var mode in _modes)
        {
            mode.Name = string.IsNullOrWhiteSpace(mode.Name) ? "Untitled" : mode.Name.Trim();
            mode.Instruction = mode.Instruction?.Trim() ?? string.Empty;
        }

        if (!_modes.Any(m => m.Enabled))
        {
            MessageBox.Show("Enable at least one mode.", "Clarify", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Ensure the default points at an enabled mode.
        if (!_modes.Any(m => m.Id == _defaultId && m.Enabled))
            _defaultId = _modes.First(m => m.Enabled).Id;

        var snapshot = _modes.Select(m => m.Clone()).ToList();
        await _settingsManager.UpdateAsync(s =>
        {
            s.Modes = snapshot;
            s.DefaultModeId = _defaultId;
        });

        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
