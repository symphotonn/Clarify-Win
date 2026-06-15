using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Clarify.Windows.Views.Controls;

public sealed class ShimmerControl : UserControl
{
    private Storyboard? _storyboard;

    public ShimmerControl()
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical };

        double[] widthPercents = [0.92, 0.75, 0.55];
        int[] delayMs = [0, 150, 300];

        for (int i = 0; i < 3; i++)
        {
            var bar = CreateBar(widthPercents[i], delayMs[i]);
            panel.Children.Add(bar);
        }

        Content = panel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static Border CreateBar(double widthPercent, int delayMs)
    {
        var border = new Border
        {
            Height = 14,
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = new ShimmerBarData(widthPercent, delayMs)
        };

        // Theme-aware placeholder fill that tracks the active theme's surface brush.
        border.SetResourceReference(Border.BackgroundProperty, "ClarifySurface");

        border.SetBinding(WidthProperty, new System.Windows.Data.Binding("ActualWidth")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ShimmerControl), 1),
            Converter = new WidthPercentConverter(),
            ConverterParameter = widthPercent
        });

        return border;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _storyboard?.Stop();
        _storyboard = null;
    }

    private void StartAnimation()
    {
        _storyboard = new Storyboard();

        var panel = (StackPanel)Content;
        foreach (Border bar in panel.Children)
        {
            if (bar.Tag is not ShimmerBarData data) continue;

            // Pulse opacity animation for shimmer effect
            var animation = new DoubleAnimation
            {
                From = 0.3,
                To = 1.0,
                Duration = TimeSpan.FromSeconds(0.75),
                BeginTime = TimeSpan.FromMilliseconds(data.DelayMs),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };

            Storyboard.SetTarget(animation, bar);
            Storyboard.SetTargetProperty(animation, new PropertyPath(OpacityProperty));
            _storyboard.Children.Add(animation);
        }

        _storyboard.Begin();
    }

    private sealed record ShimmerBarData(double WidthPercent, int DelayMs);

    private sealed class WidthPercentConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is double actualWidth && parameter is double percent)
                return actualWidth * percent;
            return 100.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotImplementedException();
    }
}
