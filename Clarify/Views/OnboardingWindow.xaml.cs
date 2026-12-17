using System.Windows;
using System.Windows.Controls;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;

namespace Clarify.Windows.Views;

/// <summary>"How to use Clarify": a short guide. <see cref="Window.DialogResult"/> is true when
/// the user chose to set up the AI (the caller then opens Settings on the AI page).</summary>
public partial class OnboardingWindow : Window
{
    public OnboardingWindow(HotkeySet hotkeys, bool hasApiKey)
    {
        InitializeComponent();
        HotkeyText.Text = hotkeys.Text.DisplayText;

        // Step 1: a button until a key is saved, then just "Connected".
        if (hasApiKey)
        {
            SetUpButton.Visibility = Visibility.Collapsed;
            ConnectedText.Visibility = Visibility.Visible;
            DoneButton.IsDefault = true;
        }
        else
        {
            SetUpButton.IsDefault = true;
            DoneButton.Content = Strings.OnboardingLater;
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

    private void OnSetUpClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnDoneClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
