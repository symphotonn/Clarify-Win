using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Clarify.Windows.Utilities;
using Clarify.Windows.ViewModels;

namespace Clarify.Windows.Views;

public partial class OverlayWindow : Window
{
    public const double PreferredWidth = 380;
    public const double PreferredHeight = 320;

    private AppViewModel? _viewModel;
    private bool _isNonActivating = true;
    private KeyboardHook? _keyboardHook;
    private DispatcherTimer? _cursorBlinkTimer;
    private DispatcherTimer? _copyFeedbackTimer;
    private bool _cursorVisible;
    private bool _isDragging;
    private Point _dragStartCursorScreen;
    private Point _dragStartWindowPosition;
    private OverlayPhase? _lastPhase;
    private IntPtr _originForegroundWindow;
    private string _renderedModeSignature = string.Empty;
    private readonly List<Button> _modeButtons = new();
    private Button? _moreButton;
    private bool _reflowHooked;
    private readonly OverlayPlacementResolver _placementResolver = new();

    public OverlayWindow()
    {
        InitializeComponent();
        Width = PreferredWidth;

        // Selecting text in any answer (the explanation or a chat bubble) offers "Ask about this".
        AddHandler(System.Windows.Controls.Primitives.TextBoxBase.SelectionChangedEvent,
            new RoutedEventHandler(OnAnswerSelectionChanged));
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnAnswerMouseUp), true);
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnAnyScrollChanged));
        ChatInputBox.GotKeyboardFocus += (_, _) => HideAskButton(); // moved on to typing
    }

    public event EventHandler? ManualPlacementCommitted;

    public void Bind(AppViewModel viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Messages.CollectionChanged -= OnChatMessagesChanged;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ChatMessages.ItemsSource = _viewModel.Messages;
        _viewModel.Messages.CollectionChanged += OnChatMessagesChanged;
        SyncMetadata();
        UpdateActionButtons();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyNonActivating(true);
    }

    private void ApplyNonActivating(bool nonActivating)
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle == IntPtr.Zero) return;

        var exStyle = NativeMethods.GetWindowLongPtr(helper.Handle, NativeMethods.GwlExstyle);

        if (nonActivating)
            exStyle |= NativeMethods.WsExNoactivate | NativeMethods.WsExToolwindow;
        else
        {
            exStyle &= ~NativeMethods.WsExNoactivate;
            exStyle &= ~NativeMethods.WsExToolwindow;
        }

        NativeMethods.SetWindowLongPtr(helper.Handle, NativeMethods.GwlExstyle, exStyle);
        _isNonActivating = nonActivating;
    }

    public double PlacementWidth => Width > 0 ? Width : PreferredWidth;

    public double PlacementHeight => ActualHeight > 1 ? ActualHeight : PreferredHeight;

    public void ShowAtPlacement(OverlayPlacementResult placement)
    {
        // Remember the app the user triggered from. The overlay is non-activating, so this stays the
        // foreground window; we use it to ignore global shortcuts once the user moves to another window.
        _originForegroundWindow = NativeMethods.GetForegroundWindow();

        if (!_isNonActivating && _viewModel?.Phase != OverlayPhase.Chat)
            ApplyNonActivating(true);

        Left = placement.Left;
        Top = placement.Top;

        if (!IsVisible)
        {
            Show();
            AnimateIn();
        }
        else
        {
            Show();
        }

        Dispatcher.BeginInvoke(() =>
        {
            var clamped = OverlayPlacementResolver.ClampToWorkArea(
                placement.WorkArea,
                Left,
                Top,
                PlacementWidth,
                PlacementHeight);
            Left = clamped.Left;
            Top = clamped.Top;
        }, DispatcherPriority.Loaded);

        InstallKeyboardHook();
    }

    public void ActivateForChat()
    {
        UninstallKeyboardHook();
        ApplyNonActivating(false);
        Activate();
        // Defer until the chat panel has laid out, otherwise focus falls back to the
        // scroll viewer (which then paints a dotted focus rectangle) instead of the input.
        Dispatcher.BeginInvoke(new Action(() => ChatInputBox.Focus()), DispatcherPriority.Input);
    }

    public void DeactivateFromChat()
    {
        ApplyNonActivating(true);
        InstallKeyboardHook();
    }

    public void DismissOverlay()
    {
        if (!IsVisible) return;

        UninstallKeyboardHook();
        StopCursorBlink();
        HideAskButton();

        if (!_isNonActivating)
            ApplyNonActivating(true);

        AnimateOut(() =>
        {
            Hide();
            _viewModel?.Dismiss();
        });
    }

    private void InstallKeyboardHook()
    {
        if (_keyboardHook is not null) return;
        _keyboardHook = new KeyboardHook();
        _keyboardHook.KeyPressed += OnGlobalKeyPressed;
        _keyboardHook.Install();
    }

    private void UninstallKeyboardHook()
    {
        if (_keyboardHook is null) return;
        _keyboardHook.KeyPressed -= OnGlobalKeyPressed;
        _keyboardHook.Dispose();
        _keyboardHook = null;
    }

    private void OnGlobalKeyPressed(int vkCode, bool ctrlDown)
    {
        var phase = _viewModel?.Phase;
        if (phase is null or OverlayPhase.Empty or OverlayPhase.Chat)
            return;

        // Esc dismisses from anywhere (harmless). The action keys (Enter/Ctrl+C/digits) would otherwise
        // hijack normal typing in other apps, so only honor them while the user is still in the window
        // they triggered from (or has focused the overlay itself).
        if (vkCode != 0x1B && !ForegroundIsOriginOrOverlay())
            return;

        Dispatcher.BeginInvoke(() =>
        {
            switch (vkCode)
            {
                case 0x1B:
                    DismissOverlay();
                    break;
                case 0x0D when phase == OverlayPhase.Result:
                    _viewModel!.EnterChatMode();
                    ActivateForChat();
                    break;
                case 0x43 when ctrlDown && phase == OverlayPhase.Result:
                    // Copy what the user selected in the explanation, or all of it when nothing is.
                    if (ExplanationBlock.SelectionLength > 0)
                        CopyTextToClipboard(ExplanationBlock.SelectedText);
                    else
                        _viewModel!.CopyToClipboard();
                    ShowCopyFeedback();
                    break;
                case >= 0x31 and <= 0x39 when phase == OverlayPhase.Result:
                {
                    var index = vkCode - 0x31; // '1' -> 0
                    var modes = _viewModel!.EnabledModes;
                    if (index < modes.Count)
                        _ = _viewModel!.SwitchModeAsync(modes[index]);
                    break;
                }
            }
        });
    }

    /// <summary>True when the user is still focused on the window they triggered from (the overlay is
    /// non-activating, so that window stays foreground) or has clicked into the overlay itself.</summary>
    private bool ForegroundIsOriginOrOverlay()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == _originForegroundWindow && foreground != IntPtr.Zero)
            return true;
        return foreground == new WindowInteropHelper(this).Handle;
    }

    private void StartCursorBlink()
    {
        if (_cursorBlinkTimer is not null) return;
        _cursorVisible = true;
        _cursorBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _cursorBlinkTimer.Tick += (_, _) =>
        {
            _cursorVisible = !_cursorVisible;
            UpdateDisplayText();
        };
        _cursorBlinkTimer.Start();
        UpdateDisplayText();
    }

    private void StopCursorBlink()
    {
        _cursorBlinkTimer?.Stop();
        _cursorBlinkTimer = null;
        _cursorVisible = false;
        UpdateDisplayText();
    }

    private void UpdateDisplayText()
    {
        if (_viewModel is null) return;
        var text = _viewModel.ExplanationText;
        ExplanationBlock.Text = _cursorVisible ? text + " ▎" : text;
    }

    private void ShowCopyFeedback()
    {
        CopyButtonText.Text = Strings.OverlayCopied;
        _copyFeedbackTimer?.Stop();
        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            CopyButtonText.Text = Strings.OverlayCopy;
            _copyFeedbackTimer.Stop();
        };
        _copyFeedbackTimer.Start();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AppViewModel.Phase)
            or nameof(AppViewModel.ExplanationText)
            or nameof(AppViewModel.ErrorMessage)
            or nameof(AppViewModel.CurrentMode)
            or nameof(AppViewModel.SourceBadge)
            or nameof(AppViewModel.ConfidenceHint)
            or nameof(AppViewModel.SelectedPreview)
            or nameof(AppViewModel.PreviewLabel)
            or nameof(AppViewModel.SupportsReaderActionSwitching)
            or nameof(AppViewModel.CanSpeakSelection)
            or nameof(AppViewModel.IsSpeakingSelection)
            or nameof(AppViewModel.CanSpeakExplanation)
            or nameof(AppViewModel.IsSpeakingExplanation)
            or nameof(AppViewModel.QuotedText)))
            return;

        if (_viewModel is null) return;

        Dispatcher.Invoke(() =>
        {
            if (e.PropertyName == nameof(AppViewModel.QuotedText))
                UpdateQuoteChip();

            if (e.PropertyName == nameof(AppViewModel.ExplanationText))
                UpdateDisplayText();

            if (e.PropertyName == nameof(AppViewModel.ErrorMessage))
                ErrorBlock.Text = _viewModel.ErrorMessage;

            if (e.PropertyName == nameof(AppViewModel.Phase))
                UpdatePhaseVisibility();

            if (e.PropertyName is nameof(AppViewModel.SourceBadge)
                or nameof(AppViewModel.ConfidenceHint)
                or nameof(AppViewModel.SelectedPreview)
                or nameof(AppViewModel.PreviewLabel)
                or nameof(AppViewModel.SupportsReaderActionSwitching)
                or nameof(AppViewModel.CanSpeakSelection)
                or nameof(AppViewModel.IsSpeakingSelection)
                or nameof(AppViewModel.CanSpeakExplanation)
                or nameof(AppViewModel.IsSpeakingExplanation))
            {
                SyncMetadata();
            }

            if (e.PropertyName == nameof(AppViewModel.CurrentMode))
                UpdateActionButtons();
        });
    }

    private void UpdatePhaseVisibility()
    {
        if (_viewModel is null) return;

        var phase = _viewModel.Phase;
        var hasExplanation = !string.IsNullOrEmpty(_viewModel.ExplanationText);
        HideAskButton();

        LoadingPanel.Visibility =
            (phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming) && !hasExplanation
                ? Visibility.Visible
                : Visibility.Collapsed;

        ResultPanel.Visibility =
            (phase is OverlayPhase.LoadingStreaming or OverlayPhase.Result) && hasExplanation
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (phase == OverlayPhase.LoadingStreaming)
            StartCursorBlink();
        else
            StopCursorBlink();

        ActionRow.Visibility = phase == OverlayPhase.Result
            ? Visibility.Visible
            : Visibility.Collapsed;

        ChatPanel.Visibility = phase == OverlayPhase.Chat
            ? Visibility.Visible
            : Visibility.Collapsed;

        ErrorPanel.Visibility = phase == OverlayPhase.Error
            ? Visibility.Visible
            : Visibility.Collapsed;

        SyncMetadata();
        UpdateActionButtons();

        // On entering Result, align keyboard focus to the active mode chip so the
        // focus ring (if shown) coincides with the accent "selected" chip instead
        // of landing on an arbitrary one.
        if (phase == OverlayPhase.Result && _lastPhase != OverlayPhase.Result)
            Dispatcher.BeginInvoke(new Action(FocusActiveModeChip), DispatcherPriority.Input);

        _lastPhase = phase;

        if (phase == OverlayPhase.Empty && IsVisible)
        {
            UninstallKeyboardHook();
            StopCursorBlink();
            if (!_isNonActivating)
                ApplyNonActivating(true);
            Hide();
        }
    }

    private void FocusActiveModeChip()
    {
        if (_viewModel is null) return;

        foreach (var button in _modeButtons)
        {
            if (button.DataContext is ReaderMode mode && mode.Id == _viewModel.CurrentMode.Id)
            {
                // Active mode hidden in the overflow menu — focus the More button instead.
                (button.Visibility == Visibility.Visible ? button : _moreButton)?.Focus();
                return;
            }
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_viewModel is null) return;

        switch (e.Key)
        {
            case Key.Escape:
                if (_viewModel.Phase == OverlayPhase.Chat && _viewModel.QuotedText is not null)
                {
                    // First Esc drops a pending quote; the next one leaves chat.
                    _viewModel.QuotedText = null;
                }
                else if (_viewModel.Phase == OverlayPhase.Chat)
                {
                    _viewModel.ExitChatMode();
                    DeactivateFromChat();
                }
                else
                {
                    DismissOverlay();
                }
                e.Handled = true;
                break;

            case Key.Enter when _viewModel.Phase == OverlayPhase.Chat:
                // A pending quote can be sent on its own ("explain this part").
                if (!string.IsNullOrWhiteSpace(ChatInputBox.Text) || _viewModel.QuotedText is not null)
                {
                    _viewModel.ChatInput = ChatInputBox.Text;
                    ChatInputBox.Text = string.Empty;
                    _ = _viewModel.SendChatMessageAsync();
                }
                e.Handled = true;
                break;
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_viewModel?.Phase == OverlayPhase.Chat)
            DismissOverlay();
    }

    protected override void OnClosed(EventArgs e)
    {
        UninstallKeyboardHook();
        StopCursorBlink();
        _copyFeedbackTimer?.Stop();

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Messages.CollectionChanged -= OnChatMessagesChanged;
        }

        EndTitleBarDrag(commitPlacement: false);
        base.OnClosed(e);
    }

    private void OnChatClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.EnterChatMode();
        ActivateForChat();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DismissOverlay();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.CopyToClipboard();
        ShowCopyFeedback();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _ = _viewModel.RetryCurrentActionAsync();
    }

    private void OnHearClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _ = _viewModel.ToggleExplanationSpeechAsync();
    }

    private void OnSpeakSelectionClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _ = _viewModel.ToggleSelectionSpeechAsync();
    }

    private void OnModeTabClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is FrameworkElement { DataContext: ReaderMode mode })
            _ = _viewModel.SwitchModeAsync(mode);
    }

    /// <summary>The overlay opens without taking focus, so the app being read keeps it. Selecting
    /// text needs focus, so the first click into the explanation makes the overlay a normal,
    /// focusable window; <see cref="ShowAtPlacement"/> restores the non-activating style next time.</summary>
    private void OnSelectableTextMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isNonActivating)
            return;

        ApplyNonActivating(false);
        Activate();
    }

    /// <summary>Keeps the newest chat message in view: jumps to it when one is added, and follows a
    /// streaming answer while the reader is at the bottom (never pulls them back down if they
    /// scrolled up to reread).</summary>
    private void OnChatMessagesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (var item in e.NewItems.OfType<ConversationMessage>())
                item.PropertyChanged += OnChatMessageContentChanged;

        Dispatcher.BeginInvoke(new Action(() => ChatScroller.ScrollToEnd()), DispatcherPriority.Loaded);
    }

    private void OnChatMessageContentChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ChatScroller.VerticalOffset >= ChatScroller.ScrollableHeight - 24)
                ChatScroller.ScrollToEnd();
        }), DispatcherPriority.Loaded);
    }

    // ---- "Ask": select text in an answer, then quote it into a follow-up ----

    private TextBox? _askSource;
    private string? _askText;

    private void OnAnswerSelectionChanged(object sender, RoutedEventArgs e)
    {
        // Answers are read-only boxes; the chat input is the only editable one and is ignored.
        if (e.OriginalSource is not TextBox { IsReadOnly: true } box)
            return;

        if (box.SelectionLength == 0)
        {
            if (_askSource is null || ReferenceEquals(box, _askSource))
                HideAskButton();
            return;
        }

        // Mid-drag: wait for the mouse-up so the button doesn't chase the cursor.
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            HideAskButton();
            return;
        }

        ShowAskButton(box); // keyboard selection (Shift+arrows, Ctrl+A)
    }

    private void OnAnswerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<TextBox>(e.OriginalSource as DependencyObject) is { IsReadOnly: true } box)
            Dispatcher.BeginInvoke(() => ShowAskButton(box, snapToWords: true), DispatcherPriority.Input);
    }

    private void OnAnyScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.HorizontalChange != 0)
            HideAskButton();
    }

    /// <summary>Shows the "Ask" chip just above the selection, centred on it when it sits on one
    /// line (below it only when there's no room above), so it never covers the text being read
    /// next. A mouse selection is first widened to whole words.</summary>
    private void ShowAskButton(TextBox box, bool snapToWords = false)
    {
        if (_viewModel?.Phase is not (OverlayPhase.Result or OverlayPhase.Chat) || !box.IsVisible)
            return;

        var (start, length) = snapToWords
            ? WordSnap.Expand(box.Text, box.SelectionStart, box.SelectionLength)
            : (box.SelectionStart, box.SelectionLength);
        if (length == 0 || string.IsNullOrWhiteSpace(box.Text.Substring(start, length)))
        {
            HideAskButton();
            return;
        }

        if (start != box.SelectionStart || length != box.SelectionLength)
            box.Select(start, length); // the highlight shows exactly what will be quoted

        var first = box.GetRectFromCharacterIndex(start);
        var last = box.GetRectFromCharacterIndex(start + length - 1, trailingEdge: true);
        if (first.IsEmpty || last.IsEmpty)
            return;

        var toLayer = box.TransformToVisual(SelectionLayer);
        var top = toLayer.TransformBounds(first);
        var bottom = toLayer.TransformBounds(last);

        AskButton.Visibility = Visibility.Visible;
        AskButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = AskButton.DesiredSize;
        var maxX = Math.Max(0, SelectionLayer.ActualWidth - size.Width);
        var maxY = Math.Max(0, SelectionLayer.ActualHeight - size.Height);

        var oneLine = Math.Abs(top.Top - bottom.Top) < 1;
        var centreX = oneLine ? (top.Left + bottom.Right) / 2 : top.Left + size.Width / 2;
        var y = top.Top - size.Height - 3;
        if (y < 0)
            y = bottom.Bottom + 3;

        Canvas.SetLeft(AskButton, Math.Clamp(centreX - size.Width / 2, 0, maxX));
        Canvas.SetTop(AskButton, Math.Clamp(y, 0, maxY));

        _askSource = box;
        _askText = box.Text.Substring(start, length).Trim();
    }

    private void HideAskButton()
    {
        AskButton.Visibility = Visibility.Collapsed;
        _askSource = null;
        _askText = null;
    }

    private void OnAskAboutSelectionClick(object sender, RoutedEventArgs e)
    {
        var text = _askText;
        var source = _askSource;
        HideAskButton();
        if (_viewModel is null || string.IsNullOrWhiteSpace(text))
            return;

        if (_viewModel.Phase == OverlayPhase.Result)
        {
            _viewModel.EnterChatMode();
            ActivateForChat();
        }
        else if (_viewModel.Phase == OverlayPhase.Chat)
        {
            source?.Select(source.SelectionStart, 0);
            Dispatcher.BeginInvoke(new Action(() => ChatInputBox.Focus()), DispatcherPriority.Input);
        }
        else
        {
            return;
        }

        _viewModel.QuotedText = text;
    }

    private void OnRemoveQuoteClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.QuotedText = null;
        ChatInputBox.Focus();
    }

    private void UpdateQuoteChip()
    {
        var quote = _viewModel?.QuotedText;
        QuoteChip.Visibility = quote is null ? Visibility.Collapsed : Visibility.Visible;
        QuoteChipText.Text = quote ?? string.Empty;
        QuoteChipText.ToolTip = quote;
        ChatPlaceholder.Text = quote is null ? Strings.OverlayChatInputPlaceholder : Strings.OverlayQuotePlaceholder;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null and not T)
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        return node as T;
    }

    private static void CopyTextToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Clipboard may be locked by another app.
        }
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        _isDragging = true;
        _dragStartCursorScreen = PointToScreen(e.GetPosition(this));
        _dragStartWindowPosition = new Point(Left, Top);
        TitleBar.CaptureMouse();
        e.Handled = true;
    }

    private void OnTitleBarMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || e.LeftButton != MouseButtonState.Pressed)
            return;

        var cursorScreen = PointToScreen(e.GetPosition(this));
        var deltaX = cursorScreen.X - _dragStartCursorScreen.X;
        var deltaY = cursorScreen.Y - _dragStartCursorScreen.Y;

        Left = _dragStartWindowPosition.X + deltaX;
        Top = _dragStartWindowPosition.Y + deltaY;
        e.Handled = true;
    }

    private void OnTitleBarMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndTitleBarDrag(commitPlacement: true);
        e.Handled = true;
    }

    private void AnimateIn()
    {
        OuterBorder.Opacity = 0;
        BorderScale.ScaleX = 0.97;
        BorderScale.ScaleY = 0.97;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var scaleX = new DoubleAnimation(0.97, 1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var scaleY = new DoubleAnimation(0.97, 1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        OuterBorder.BeginAnimation(OpacityProperty, fadeIn);
        BorderScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        BorderScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    private void AnimateOut(Action onComplete)
    {
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var scaleX = new DoubleAnimation(1.0, 0.98, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var scaleY = new DoubleAnimation(1.0, 0.98, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        fadeOut.Completed += (_, _) => onComplete();

        OuterBorder.BeginAnimation(OpacityProperty, fadeOut);
        BorderScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        BorderScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    private void SyncMetadata()
    {
        if (_viewModel is null) return;

        // One-line context: just the quoted selection. (Source app + capture detail
        // are dropped as noise; degraded-capture warnings still show via ConfidenceHintBlock.)
        var hasPreview = !string.IsNullOrWhiteSpace(_viewModel.SelectedPreview);
        var previewText = hasPreview ? $"“{_viewModel.SelectedPreview}”" : string.Empty;
        var fullText = string.IsNullOrWhiteSpace(_viewModel.SelectedFullText) ? null : _viewModel.SelectedFullText;
        PreviewContentBlock.Text = previewText;
        PreviewContentBlock.ToolTip = fullText;
        PreviewContentBlock.Visibility = hasPreview ? Visibility.Visible : Visibility.Collapsed;
        // The chat view keeps the original selection in sight too.
        ChatSourceBlock.Text = previewText;
        ChatSourceBlock.ToolTip = fullText;
        ChatSourceBlock.Visibility = PreviewContentBlock.Visibility;
        ConfidenceHintBlock.Text = _viewModel.ConfidenceHint;
        ConfidenceHintBlock.Visibility = string.IsNullOrWhiteSpace(_viewModel.ConfidenceHint)
            ? Visibility.Collapsed
            : Visibility.Visible;
        // Hear (right) reads the explanation; the speaker glyph (left) pronounces the selection.
        HearButton.Visibility = _viewModel.CanSpeakExplanation ? Visibility.Visible : Visibility.Collapsed;
        HearButtonText.Text = _viewModel.IsSpeakingExplanation ? Strings.OverlayStop : Strings.OverlayHear;
        System.Windows.Automation.AutomationProperties.SetName(
            HearButton,
            _viewModel.IsSpeakingExplanation ? Strings.OverlayStopReading : Strings.OverlayHearName);

        SpeakSelectionButton.Visibility = _viewModel.CanSpeakSelection ? Visibility.Visible : Visibility.Collapsed;
        SpeakSelectionGlyph.Foreground = _viewModel.IsSpeakingSelection
            ? (System.Windows.Media.Brush)FindResource("ClarifyButton")
            : (System.Windows.Media.Brush)FindResource("ClarifyTertiary");
        System.Windows.Automation.AutomationProperties.SetName(
            SpeakSelectionButton,
            _viewModel.IsSpeakingSelection ? Strings.OverlayStopReading : Strings.OverlaySpeakSelectionName);

        RebuildModeTabsIfNeeded();
        // A lone tab is just noise — only show the strip when there's an actual choice to make.
        var showTabs = _viewModel.SupportsReaderActionSwitching && _viewModel.EnabledModes.Count > 1;
        ModeTabsPanel.Visibility = showTabs ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Rebuilds the tab strip from the enabled modes, but only when the set/labels change
    /// (so streaming property updates don't churn the buttons or steal focus).</summary>
    private void RebuildModeTabsIfNeeded()
    {
        if (_viewModel is null) return;

        var modes = _viewModel.EnabledModes;
        var signature = string.Join("", modes.Select(m => $"{m.Id}={m.Name}"));
        if (signature != _renderedModeSignature || _modeButtons.Count != modes.Count)
        {
        _renderedModeSignature = signature;
        ModeTabsPanel.Children.Clear();
        _modeButtons.Clear();
        _moreButton = null;

        for (var i = 0; i < modes.Count; i++)
        {
            var mode = modes[i];
            var button = new Button
            {
                Style = (Style)FindResource("TabButton"),
                Content = mode.Name,
                DataContext = mode,
                ToolTip = string.Format(Strings.OverlayModeTabTooltip, mode.Name, i + 1),
                Margin = i == 0 ? new Thickness(0) : new Thickness(20, 0, 0, 0)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, mode.Name);
            System.Windows.Automation.AutomationProperties.SetHelpText(button, string.Format(Strings.OverlayModeTabHelp, mode.Name, i + 1));
            button.Click += OnModeTabClick;
            _modeButtons.Add(button);
            ModeTabsPanel.Children.Add(button);
        }

        _moreButton = new Button
        {
            Style = (Style)FindResource("TabButton"),
            Content = Strings.OverlayMore,
            Margin = new Thickness(20, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            ContextMenu = new ContextMenu { Style = (Style)FindResource("ThemedContextMenu") }
        };
        System.Windows.Automation.AutomationProperties.SetName(_moreButton, Strings.OverlayMoreModesName);
        _moreButton.Click += OnMoreClick;
        ModeTabsPanel.Children.Add(_moreButton);
        }

        if (!_reflowHooked && ModeTabsPanel.Parent is FrameworkElement reflowParent)
        {
            reflowParent.SizeChanged += (_, _) => ReflowModeTabs();
            _reflowHooked = true;
        }

        // Width isn't known until layout; defer the fit pass, then keep active state in sync.
        Dispatcher.BeginInvoke(new Action(ReflowModeTabs), DispatcherPriority.Loaded);
        UpdateActionButtons();
    }

    /// <summary>Greedily keeps the tabs that fit the overlay width and drops the rest into the "More"
    /// menu. Stable order — the active mode may live in the menu (the More button then carries the
    /// active underline). The 1–9 keys still reach every enabled mode regardless of visibility.</summary>
    private void ReflowModeTabs()
    {
        if (_viewModel is null || _moreButton is null || _modeButtons.Count == 0) return;
        if (ModeTabsPanel.Parent is not FrameworkElement parent) return;

        var available = parent.ActualWidth;
        if (available <= 0) return; // not laid out yet; SizeChanged will re-run us.

        // Reset to visible first — a Collapsed element measures to zero, which would corrupt the fit pass.
        foreach (var b in _modeButtons) b.Visibility = Visibility.Visible;

        static double Extent(Button b)
        {
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return b.DesiredSize.Width + b.Margin.Left + b.Margin.Right;
        }

        double total = 0;
        foreach (var b in _modeButtons) total += Extent(b);

        var overflow = new List<Button>();
        if (total <= available)
        {
            foreach (var b in _modeButtons) b.Visibility = Visibility.Visible;
        }
        else
        {
            var budget = available - Extent(_moreButton);
            double used = 0;
            foreach (var b in _modeButtons)
            {
                var w = Extent(b);
                if (used + w <= budget)
                {
                    used += w;
                    b.Visibility = Visibility.Visible;
                }
                else
                {
                    b.Visibility = Visibility.Collapsed;
                    overflow.Add(b);
                }
            }
        }

        if (overflow.Count == 0)
        {
            _moreButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            var menu = _moreButton.ContextMenu!;
            menu.Items.Clear();
            foreach (var b in overflow)
            {
                if (b.DataContext is not ReaderMode mode) continue;
                var item = new MenuItem
                {
                    Style = (Style)FindResource("ThemedMenuItem"),
                    Header = mode.Name,
                    InputGestureText = (_modeButtons.IndexOf(b) + 1).ToString(),
                    DataContext = mode,
                    IsChecked = mode.Id == _viewModel.CurrentMode.Id
                };
                item.Click += OnModeTabClick;
                menu.Items.Add(item);
            }
            _moreButton.Visibility = Visibility.Visible;
        }

        UpdateActionButtons();
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void UpdateActionButtons()
    {
        if (_viewModel is null) return;

        var activeInOverflow = false;
        foreach (var button in _modeButtons)
        {
            if (button.DataContext is not ReaderMode mode) continue;
            var isActive = mode.Id == _viewModel.CurrentMode.Id;
            button.Tag = isActive ? "active" : null;
            if (isActive && button.Visibility != Visibility.Visible)
                activeInOverflow = true;
        }

        // Surface the current selection on the More button when it's hidden inside the menu.
        if (_moreButton is not null)
            _moreButton.Tag = activeInOverflow ? "active" : null;
    }

    private void EndTitleBarDrag(bool commitPlacement)
    {
        if (_isDragging)
        {
            _isDragging = false;
            if (TitleBar.IsMouseCaptured)
                TitleBar.ReleaseMouseCapture();

            var monitor = _placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, PlacementWidth, PlacementHeight);
            var clamped = OverlayPlacementResolver.ClampToWorkArea(monitor, Left, Top, PlacementWidth, PlacementHeight);
            Left = clamped.Left;
            Top = clamped.Top;

            if (commitPlacement)
                ManualPlacementCommitted?.Invoke(this, EventArgs.Empty);
        }
    }
}
