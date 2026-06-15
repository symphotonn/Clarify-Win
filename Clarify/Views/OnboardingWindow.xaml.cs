using System.Windows;

namespace Clarify.Windows.Views;

public partial class OnboardingWindow : Window
{
    public OnboardingWindow(string hotkeyDisplay)
    {
        InitializeComponent();
        HotkeyText.Text = hotkeyDisplay;
    }

    private void OnGetStartedClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
