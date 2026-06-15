using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class TextCaptureServiceTests
{
    private static readonly CaptureRequest Request = new(
        ForegroundWindow: new IntPtr(1),
        AppName: "msedge",
        WindowTitle: "Article",
        AnchorX: 100,
        AnchorY: 200);

    [Fact]
    public async Task CaptureAsync_PrefersUiAutomationSelection_WhenAvailable()
    {
        var service = new TextCaptureService(
            new StubCaptureProvider(new CapturePayload("selected", "before", "after", CaptureMethod.UiAutomation, ContextConfidence.Full)),
            new StubCaptureProvider(null),
            new StubCaptureProvider(new CapturePayload("clipboard", null, null, CaptureMethod.Clipboard, ContextConfidence.SelectionOnly)),
            () => Request);

        var result = await service.CaptureAsync(CancellationToken.None);

        Assert.Equal("selected", result.SelectedText);
        Assert.Equal(CaptureMethod.UiAutomation, result.CaptureMethod);
        Assert.Equal(ContextConfidence.Full, result.ContextConfidence);
    }

    [Fact]
    public async Task CaptureAsync_FallsBackToClipboard_AndMergesValueContext()
    {
        var service = new TextCaptureService(
            new StubCaptureProvider(null),
            new StubCaptureProvider(new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.UiAutomation,
                ContextConfidence: ContextConfidence.Partial,
                FullText: "before selection after")),
            new StubCaptureProvider(new CapturePayload("selection", null, null, CaptureMethod.Clipboard, ContextConfidence.SelectionOnly)),
            () => Request);

        var result = await service.CaptureAsync(CancellationToken.None);

        Assert.Equal(CaptureMethod.Clipboard, result.CaptureMethod);
        Assert.Equal(ContextConfidence.Full, result.ContextConfidence);
        Assert.Equal("before", result.SurroundingTextBefore);
        Assert.Equal("after", result.SurroundingTextAfter);
    }

    [Fact]
    public async Task CaptureAsync_ReturnsNoSelection_WhenClipboardFallbackReportsNoSelection()
    {
        var service = new TextCaptureService(
            new StubCaptureProvider(null),
            new StubCaptureProvider(null),
            new StubCaptureProvider(new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly,
                FailureKind: CaptureErrorKind.NoSelection,
                FailureMessage: "Highlight some text, then press the hotkey again.")),
            () => Request);

        var result = await service.CaptureAsync(CancellationToken.None);

        Assert.Equal(CaptureErrorKind.NoSelection, result.CaptureErrorKind);
        Assert.Equal("Highlight some text, then press the hotkey again.", result.CaptureError);
    }

    private sealed class StubCaptureProvider : ITextCaptureProvider
    {
        private readonly CapturePayload? _payload;

        public StubCaptureProvider(CapturePayload? payload)
        {
            _payload = payload;
        }

        public string Name => "stub";

        public Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(_payload);
    }
}
