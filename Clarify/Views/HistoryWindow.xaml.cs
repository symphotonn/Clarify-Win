using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Clarify.Windows.ViewModels;

namespace Clarify.Windows.Views;

public partial class HistoryWindow : Window
{
    private readonly HistoryStore _historyStore;
    private readonly AppViewModel _viewModel;
    private readonly SettingsManager _settingsManager;

    public ObservableCollection<HistoryEntry> Entries { get; } = new();

    public HistoryWindow(HistoryStore historyStore, AppViewModel viewModel, SettingsManager settingsManager)
    {
        _historyStore = historyStore;
        _viewModel = viewModel;
        _settingsManager = settingsManager;

        InitializeComponent();
        HistoryItems.ItemsSource = Entries;
        Loaded += async (_, _) => await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        Entries.Clear();

        if (!_settingsManager.HistoryEnabled)
        {
            HistoryStatus.Text = "History is disabled in Settings.";
            EmptyStateDetail.Text = "Turn on “Save recent history” in Settings to keep recent captures.";
            EmptyState.Visibility = Visibility.Visible;
            return;
        }

        var entries = await _historyStore.LoadAsync();
        foreach (var entry in entries)
            Entries.Add(entry);

        HistoryStatus.Text = Entries.Count == 0
            ? "No recent captures yet."
            : $"Showing {Entries.Count} recent capture{(Entries.Count == 1 ? string.Empty : "s")}.";

        EmptyStateDetail.Text = "Captures you make will appear here.";
        EmptyState.Visibility = Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntry entry })
        {
            _viewModel.LoadHistoryEntry(entry);
            Activate();
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: HistoryEntry entry } && !string.IsNullOrWhiteSpace(entry.ResponseText))
        {
            try
            {
                Clipboard.SetText(entry.ResponseText);
                HistoryStatus.Text = "Copied response to clipboard.";
            }
            catch
            {
                HistoryStatus.Text = "Could not access the clipboard right now.";
            }
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private async void OnClearClick(object sender, RoutedEventArgs e)
    {
        await _historyStore.ClearAsync();
        await RefreshAsync();
        HistoryStatus.Text = "History cleared.";
    }
}
