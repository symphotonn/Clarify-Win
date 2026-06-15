using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Controls;

namespace Clarify.Windows.Views;

public sealed record SnipSelectionResult(
    int PixelLeft,
    int PixelTop,
    int PixelWidth,
    int PixelHeight,
    double AnchorX,
    double AnchorY);

public partial class SnipOverlayWindow : Window
{
    private readonly TaskCompletionSource<SnipSelectionResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Point? _dragStartCanvasPoint;
    private Point? _dragStartScreenPoint;

    public SnipOverlayWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    public static async Task<SnipSelectionResult?> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var window = new SnipOverlayWindow();

        using var registration = cancellationToken.Register(() =>
        {
            window.Dispatcher.Invoke(() =>
            {
                if (window.IsVisible)
                    window.Close();
            });
        });

        window.Show();
        window.Activate();
        window.Focus();

        var result = await window._completion.Task;
        return result;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Complete(null);
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartCanvasPoint = e.GetPosition(RootCanvas);
        _dragStartScreenPoint = PointToScreen(_dragStartCanvasPoint.Value);
        RootCanvas.CaptureMouse();
        UpdateSelectionVisual(_dragStartCanvasPoint.Value, _dragStartCanvasPoint.Value);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStartCanvasPoint is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        UpdateSelectionVisual(_dragStartCanvasPoint.Value, e.GetPosition(RootCanvas));
    }

    private async void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStartCanvasPoint is null || _dragStartScreenPoint is null)
            return;

        var endCanvasPoint = e.GetPosition(RootCanvas);
        var endScreenPoint = PointToScreen(endCanvasPoint);
        RootCanvas.ReleaseMouseCapture();

        var pixelLeft = (int)Math.Round(Math.Min(_dragStartScreenPoint.Value.X, endScreenPoint.X));
        var pixelTop = (int)Math.Round(Math.Min(_dragStartScreenPoint.Value.Y, endScreenPoint.Y));
        var pixelWidth = (int)Math.Round(Math.Abs(endScreenPoint.X - _dragStartScreenPoint.Value.X));
        var pixelHeight = (int)Math.Round(Math.Abs(endScreenPoint.Y - _dragStartScreenPoint.Value.Y));

        _dragStartCanvasPoint = null;
        _dragStartScreenPoint = null;

        if (pixelWidth < 6 || pixelHeight < 6)
        {
            ResetSelectionVisual();
            return;
        }

        Hide();
        await Task.Delay(80);

        Complete(new SnipSelectionResult(
            pixelLeft,
            pixelTop,
            pixelWidth,
            pixelHeight,
            pixelLeft + (pixelWidth / 2.0),
            pixelTop + (pixelHeight / 2.0)));
    }

    private void UpdateSelectionVisual(Point start, Point end)
    {
        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);

        ApplyRect(SelectionFill, left, top, width, height);
        ApplyRect(SelectionBorder, left, top, width, height);
        SelectionFill.Visibility = Visibility.Visible;
        SelectionBorder.Visibility = Visibility.Visible;
    }

    private void ResetSelectionVisual()
    {
        SelectionFill.Visibility = Visibility.Collapsed;
        SelectionBorder.Visibility = Visibility.Collapsed;
    }

    private static void ApplyRect(Shape shape, double left, double top, double width, double height)
    {
        Canvas.SetLeft(shape, left);
        Canvas.SetTop(shape, top);
        shape.Width = width;
        shape.Height = height;
    }

    private void Complete(SnipSelectionResult? result)
    {
        if (!_completion.Task.IsCompleted)
            _completion.TrySetResult(result);

        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_completion.Task.IsCompleted)
            _completion.TrySetResult(null);

        base.OnClosed(e);
    }
}
