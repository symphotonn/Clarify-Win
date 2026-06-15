using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using Clarify.Windows.Models;
using Clarify.Windows.Views;

namespace Clarify.Windows.Services;

public interface IScreenshotCaptureService
{
    Task<ContextInfo?> CaptureAsync(CancellationToken cancellationToken = default);
}

public sealed class ScreenshotCaptureService : IScreenshotCaptureService
{
    public async Task<ContextInfo?> CaptureAsync(CancellationToken cancellationToken = default)
    {
        var request = CaptureRequestFactory.CreateForegroundRequest();
        var selection = await SnipOverlayWindow.CaptureAsync(cancellationToken);
        if (selection is null)
            return null;

        using var bitmap = new Bitmap(selection.PixelWidth, selection.PixelHeight, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                selection.PixelLeft,
                selection.PixelTop,
                0,
                0,
                new System.Drawing.Size(selection.PixelWidth, selection.PixelHeight),
                CopyPixelOperation.SourceCopy);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);

        return new ContextInfo(
            CaptureKind: CaptureKind.Screenshot,
            SelectedText: null,
            AppName: request.AppName,
            WindowTitle: request.WindowTitle,
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Screenshot,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: selection.AnchorX,
            AnchorY: selection.AnchorY,
            ImageBytes: stream.ToArray(),
            ImageMimeType: "image/png");
    }
}
