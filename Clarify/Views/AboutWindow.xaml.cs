using System.Reflection;
using System.Windows;
using Clarify.Windows.Resources;

namespace Clarify.Windows.Views;

public partial class AboutWindow : Window
{
    public AboutWindow(string? hotkeyDisplay = null)
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = string.Format(Strings.AboutVersion, version?.ToString(3) ?? "1.0.0");

        if (!string.IsNullOrWhiteSpace(hotkeyDisplay))
        {
            HotkeyInfo.Text = string.Format(Strings.AboutHotkey, hotkeyDisplay);
            HotkeyInfo.Visibility = Visibility.Visible;
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e) => Close();
}
