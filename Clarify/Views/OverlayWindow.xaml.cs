using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
using Clarify.Windows.Views.Controls;

namespace Clarify.Windows.Views;

public partial class OverlayWindow : Window
{
    public const double PreferredWidth = 380;
    public const double PreferredHeight = 320;

    /// <summary>The tallest the overlay grows to fit an answer, until the user resizes it.</summary>
    public const double DefaultHeight = 420;

    private const double MinOverlayWidth = 300;
    private const double MinOverlayHeight = 180;
    private const double MinTextScale = 0.8;
    private const double MaxTextScale = 1.6;
    private const double TextScaleStep = 0.1;
    private const double ReadingFontSize = 14;
    private const double BodyFontSize = 13;

    private double _userWidth = PreferredWidth;
    /// <summary>The maximum height: the overlay fits its content up to this, then scrolls.</summary>
    private double _userHeight = DefaultHeight;
    /// <summary>The height reached in this lookup; the window doesn't get shorter than this until
    /// the next lookup (0 = nothing held).</summary>
    private double _holdHeight;
    /// <summary>The lookup's first answer hasn't finished yet; when it does, the window trims to fit
    /// it once before holding.</summary>
    private bool _trimPending = true;
    /// <summary>When the overlay opened above the selection: where its bottom edge stays, so it
    /// grows upward, away from the selection.</summary>
    private double? _anchoredBottom;
    private bool _clampQueued;
    private double _textScale = 1.0;
    private bool _isPinned;
    private string? _pronunciation;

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
    private bool _isDismissing;
    private string _renderedModeSignature = string.Empty;
    private readonly List<Button> _modeButtons = new();
    private Button? _moreButton;
    private bool _reflowHooked;
    private readonly OverlayPlacementResolver _placementResolver = new();

    public OverlayWindow()
    {
        InitializeComponent();
        Width = PreferredWidth;
        MaxHeight = DefaultHeight;
        UpdatePinVisual();

        // Selecting text in any answer (the explanation or a chat bubble) offers "Ask about this".
        AddHandler(System.Windows.Controls.Primitives.TextBoxBase.SelectionChangedEvent,
            new RoutedEventHandler(OnAnswerSelectionChanged));
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnAnswerMouseUp), true);
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnAnyScrollChanged));
        ChatInputBox.GotKeyboardFocus += (_, _) => HideAskButton(); // moved on to typing
        LookupBox.TextChanged += (_, _) => OnLookupBoxTextChanged();
        // Words selected in an open passage offer "Explain" (just those words).
        LookupBox.SelectionChanged += (_, _) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed)
                HideExplainPartButton(); // mid-drag: wait for the mouse-up
            else
                ShowExplainPartButton();
        };
        LookupBox.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) =>
            Dispatcher.BeginInvoke(ShowExplainPartButton, DispatcherPriority.Input)), true);
        AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnAnyPreviewMouseDown), true);

        ExplanationBlock.SizeChanged += (_, _) => UpdateAnswerAreaSize();
        SizeChanged += OnOverlaySizeChanged;
        ActionRow.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitActionRow();
        };

        // Drag the window by any empty spot: the margins, around the tabs, the details line, the
        // button row. Text, buttons, fields and scroll bars handle their own clicks first.
        MouseLeftButtonDown += OnBackgroundMouseLeftButtonDown;
        MouseMove += OnDragMouseMove;
        MouseLeftButtonUp += OnDragMouseLeftButtonUp;
        LostMouseCapture += (_, _) => EndTitleBarDrag(commitPlacement: true);
    }

    // ---- Lookup field: what is being looked up; type to look up something else ----

    private bool CanTypeLookup => _viewModel is not null && !LookupBox.IsReadOnly;

    /// <summary>Puts the cursor in the lookup field. Typing needs keyboard focus, which the overlay
    /// normally never takes, and the global shortcuts would act on Enter/Esc, so both are switched
    /// over until the field is left.</summary>
    private void BeginLookupEdit(bool selectAll = true)
    {
        if (!CanTypeLookup) return;

        UninstallKeyboardHook();
        HideAskButton();
        ApplyNonActivating(false);
        Activate();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LookupBox.Focus();
            Keyboard.Focus(LookupBox);
            if (selectAll)
                LookupBox.SelectAll();
            else
                LookupBox.CaretIndex = LookupBox.Text.Length;
        }), DispatcherPriority.Input);
    }

    /// <summary>Like an address bar: the first click selects everything, so typing replaces it;
    /// once in the field, clicks place the cursor as usual.</summary>
    private void OnLookupFieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (LookupBox.IsKeyboardFocused || !CanTypeLookup) return;
        // The search button and the speaker inside the field are buttons, not a way into the text.
        if (e.OriginalSource is DependencyObject source &&
            (SpeakSelectionButton.IsAncestorOf(source) || LookupIcon.IsAncestorOf(source)))
            return;
        BeginLookupEdit();
        e.Handled = true;
    }

    private void OnLookupBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        LookupBox.Opacity = 1;
        LookupDisplay.Visibility = Visibility.Collapsed;
        LookupField.SetResourceReference(Border.BorderBrushProperty, "ClarifyButton");
        LookupField.ToolTip = null; // the passage is open to read; back when the field is left
        LookupPlaceholder.Visibility = LookupBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // A passage opens in full, so its words can be read and selected.
        _editingPassage = _viewModel?.Phase is OverlayPhase.Result && SourceTextView.IsPassage(_lookupShownText);
        // The window grows while the passage is open; it goes back to its height afterwards.
        if (_editingPassage)
            _holdBeforeEdit = _holdHeight;
        ApplyLookupLayout();
    }

    private void OnLookupBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HideExplainPartButton();
        LookupField.SetResourceReference(Border.BorderBrushProperty, "ClarifyDivider");
        if (_editingPassage)
        {
            _editingPassage = false;
            _holdHeight = _holdBeforeEdit;
            ApplyHeldHeight();
        }
        ApplyLookupLayout();
        SyncLookupField(); // back to the text being looked up (an unsent edit is dropped)

        Dispatcher.BeginInvoke(new Action(() =>
        {
            // Back to the global shortcuts (Enter for chat, Esc to close) that typing turned off.
            if (!_isPinned && IsVisible && !LookupBox.IsKeyboardFocused &&
                _viewModel?.Phase is not (null or OverlayPhase.Empty or OverlayPhase.Chat or OverlayPhase.Search))
                InstallKeyboardHook();
        }), DispatcherPriority.Background);
    }

    private void OnLookupBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;

        switch (e.Key)
        {
            case Key.Enter:
                if (SubmitLookup())
                    e.Handled = true;
                break;
            case Key.Escape:
                // Nothing looked up yet (quick search): Esc closes. Otherwise it undoes the edit.
                if (_viewModel.Phase is OverlayPhase.Search or OverlayPhase.Error)
                    DismissOverlay();
                else
                    LeaveLookupField();
                e.Handled = true;
                break;
            case Key.Down when RecentPanel.Visibility == Visibility.Visible && RecentList.Children.Count > 0:
                ((UIElement)RecentList.Children[0]).Focus();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Looks up what is in the field: words selected in an unedited passage on their own,
    /// in its context; otherwise the field's text. False when the field is empty.</summary>
    private bool SubmitLookup()
    {
        if (_viewModel is null) return false;
        var text = LookupBox.Text.Trim();
        if (text.Length == 0) return false;

        if (_editingPassage && LookupBox.Text == _lookupShownText &&
            LookupBox.SelectionLength > 0 && LookupBox.SelectionLength < LookupBox.Text.Length)
        {
            var passage = LookupBox.Text;
            var (start, length) = WordSnap.Expand(passage, LookupBox.SelectionStart, LookupBox.SelectionLength);
            LeaveLookupField(); // first, so the field closes before the new lookup sizes the window
            _ = _viewModel.ExplainPartOfPassageAsync(passage, start, length);
            return true;
        }

        // An open passage closes first (as above); otherwise look up, then leave.
        if (_editingPassage)
        {
            LeaveLookupField();
            _ = _viewModel.LookUpTypedAsync(text);
        }
        else
        {
            _ = _viewModel.LookUpTypedAsync(text);
            LeaveLookupField();
        }
        return true;
    }

    /// <summary>The search button: looks up while the field is being edited, else opens it.</summary>
    private void OnLookupSearchClick(object sender, RoutedEventArgs e)
    {
        if (LookupBox.IsKeyboardFocused)
            SubmitLookup();
        else
            BeginLookupEdit();
    }

    private void LeaveLookupField()
    {
        if (!LookupBox.IsKeyboardFocused) return;

        // Somewhere harmless (the field's LostKeyboardFocus restores its text): the active tab,
        // or the window itself.
        FocusActiveModeChip();
        if (LookupBox.IsKeyboardFocused)
            Focus();
        if (LookupBox.IsKeyboardFocused)
            Keyboard.ClearFocus();
    }

    /// <summary>All of a passage, with (when the field can be edited) how to explain part of it.</summary>
    private ToolTip PassageToolTip(string text, bool canSelect)
    {
        var panel = new StackPanel { MaxWidth = 420 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (canSelect)
        {
            var tip = new TextBlock { Text = Strings.OverlayPassageTip, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Opacity = 0.7 };
            panel.Children.Add(tip);
        }
        return new ToolTip { Content = panel };
    }

    /// <summary>Shows the looked-up text in the field (unless the user is typing in it).</summary>
    private void SyncLookupField()
    {
        if (_viewModel is null) return;

        var text = _viewModel.Phase is OverlayPhase.Search or OverlayPhase.Error
            ? string.Empty
            : System.Text.RegularExpressions.Regex.Replace(_viewModel.SelectedFullText ?? string.Empty, @"\s+", " ").Trim();
        LookupBox.IsReadOnly = !_viewModel.CanTypeLookup;
        LookupField.Cursor = LookupBox.IsReadOnly ? Cursors.Arrow : Cursors.IBeam;
        // A passage reads as a quote (regular weight; all of it on hover), a word as a title.
        var isPassage = SourceTextView.IsPassage(text);
        LookupField.ToolTip = LookupBox.IsKeyboardFocused ? null
            : isPassage ? PassageToolTip(text, canSelect: !LookupBox.IsReadOnly)
            : LookupBox.IsReadOnly ? null : Strings.OverlayLookupTip;
        ToolTipService.SetShowDuration(LookupField, 60000);
        LookupPlaceholder.Visibility = text.Length == 0 && !LookupBox.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        // The chat has its own header (a back arrow); the original text is its first message.
        LookupField.Visibility = _viewModel.Phase == OverlayPhase.Chat ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = _viewModel.Phase == OverlayPhase.Chat ? Visibility.Visible : Visibility.Collapsed;
        SyncSpeakers();

        if (LookupBox.IsKeyboardFocused) return;
        var weight = isPassage ? FontWeights.Normal : FontWeights.SemiBold;
        LookupBox.FontWeight = weight;
        LookupDisplay.FontWeight = weight;
        _lookupShownText = text;
        LookupBox.Text = text;
        LookupDisplay.Text = text;
        LookupBox.Opacity = 0;
        LookupDisplay.Visibility = Visibility.Visible;
    }

    private void OnLookupBoxTextChanged()
    {
        if (LookupBox.IsKeyboardFocused)
            LookupPlaceholder.Visibility = LookupBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Quick search: the recent lookups under the empty field, newest first.</summary>
    private void BuildRecentList()
    {
        RecentList.Children.Clear();
        var recent = _viewModel?.RecentLookups ?? [];
        foreach (var item in recent)
        {
            var button = new Button
            {
                Style = (Style)FindResource("SubtleButton"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 4, 6, 4),
                Foreground = (Brush)FindResource("ClarifyBody"),
                Content = new TextBlock
                {
                    Text = item,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = (double)FindResource("OverlayBodySize")
                }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, item);
            button.Click += (_, _) => _ = _viewModel?.LookUpTypedAsync(item);
            RecentList.Children.Add(button);
        }
        RecentHeader.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentList.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Fit, then hold: the window fits its answer up to the maximum height ----

    // While an answer loads: room for a typical short answer (meaning + example) before any text
    // arrives, then growth two lines at a time.
    private const int ReservedLines = 5;
    private const int GrowLines = 2;

    private bool IsAnswerPhase => _viewModel?.Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming
        or OverlayPhase.Result or OverlayPhase.Chat;

    /// <summary>While an answer loads and streams, the answer area only grows, and by several lines
    /// at a time, so the window doesn't jump with every new line. Once the answer is complete the
    /// reserve goes; the window then fits the answer (the first one in a lookup) or keeps the
    /// height it reached (see <see cref="_holdHeight"/>).</summary>
    private void UpdateAnswerAreaSize()
    {
        if (_viewModel is null) return;

        var loading = _viewModel.Phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming;
        if (!loading || SizeToContent != SizeToContent.Height)
        {
            AnswerArea.ClearValue(MinHeightProperty);
            return;
        }

        var line = AnswerLineHeight;
        var reserved = ReservedLines * line;
        var step = GrowLines * line;
        // The empty box has a height of its own; only real text counts.
        var content = string.IsNullOrEmpty(_viewModel.ExplanationText) ? 0 : AnswerContent.ActualHeight;
        var target = content <= reserved ? reserved : reserved + Math.Ceiling((content - reserved) / step) * step;

        // Never past the maximum height, or the bottom of the answer would be cut off.
        var spare = double.IsInfinity(MaxHeight) ? double.MaxValue : MaxHeight - ActualHeight;
        var cap = AnswerArea.ActualHeight + Math.Max(0, spare);
        var next = Math.Min(target, cap);
        if (next > AnswerArea.MinHeight)
            AnswerArea.MinHeight = next;
    }

    private double AnswerLineHeight => (double)FindResource("OverlayReadingSize") * ExplanationBlock.LineSpacing;

    /// <summary>A new lookup (new selection, typed text, quick search) or the overlay opening:
    /// let go of the height held for the last one, so the window starts compact again.</summary>
    private void ReleaseHeldHeight()
    {
        _holdHeight = 0;
        ClearValue(MinHeightProperty);
        _trimPending = true;
    }

    /// <summary>Within a lookup the window only gets taller: Simplify, Summarize, chat and back
    /// keep the height it reached.</summary>
    private void HoldCurrentHeight()
    {
        if (_trimPending || !IsAnswerPhase || _resizeWorkArea is not null || ActualHeight <= _holdHeight)
            return;
        _holdHeight = ActualHeight;
        ApplyHeldHeight();
    }

    private void ApplyHeldHeight()
    {
        if (_holdHeight <= 0)
            ClearValue(MinHeightProperty);
        else
            MinHeight = double.IsInfinity(MaxHeight) ? _holdHeight : Math.Min(_holdHeight, MaxHeight);
    }

    /// <summary>The first answer of a lookup is done: drop the loading reserve and fit it exactly,
    /// then hold that height.</summary>
    private void TrimToFirstAnswer()
    {
        _trimPending = false;
        _holdHeight = 0;
        ClearValue(MinHeightProperty);
        Dispatcher.BeginInvoke(HoldCurrentHeight, DispatcherPriority.Loaded);
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged || !IsVisible || _resizeWorkArea is not null || _isDragging)
            return;

        HoldCurrentHeight();

        // Opened above the selection: keep the bottom edge put, so it grows upward.
        if (_anchoredBottom is { } bottom)
            Top = bottom - ActualHeight;

        // Grown past the screen edge: move it back on (once per layout pass).
        if (_clampQueued || e.NewSize.Height <= e.PreviousSize.Height)
            return;
        _clampQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _clampQueued = false;
            var area = _placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, PlacementWidth, ActualHeight);
            var clamped = OverlayPlacementResolver.ClampToWorkArea(area, Left, Top, PlacementWidth, ActualHeight);
            Left = clamped.Left;
            Top = clamped.Top;
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Chat, Copy and Read answer share the bottom row; when all three labels don't fit
    /// (a narrow window, a longer language), Read answer shows just its speaker (named on hover).</summary>
    private void FitActionRow()
    {
        if (ActionRow.ActualWidth <= 0 || HearButton.Visibility != Visibility.Visible)
            return;

        HearButtonText.Visibility = Visibility.Visible;
        var needed = 0.0;
        foreach (var button in new FrameworkElement[] { ChatButton, CopyButton, HearButton })
        {
            button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            needed += button.DesiredSize.Width; // includes each button's margin
        }
        if (needed > ActionRow.ActualWidth)
            HearButtonText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Lines a passage takes in the lookup field while it is open for editing.</summary>
    private const int LookupEditLines = 6;
    private bool _editingPassage;
    private double _holdBeforeEdit;
    private string _lookupShownText = string.Empty;

    /// <summary>The lookup field is one line, except while a passage is being edited: then it
    /// opens to show the passage (up to <see cref="LookupEditLines"/> lines, scrolling past that),
    /// where words can be selected and explained on their own. The search button and speaker stay
    /// level with the first line.</summary>
    private void ApplyLookupLayout()
    {
        var open = _editingPassage && LookupBox.IsKeyboardFocused;
        var line = LookupBox.FontSize * LookupBox.FontFamily.LineSpacing;
        LookupBox.TextWrapping = open ? TextWrapping.Wrap : TextWrapping.NoWrap;
        LookupBox.VerticalScrollBarVisibility = open ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        if (open)
            LookupBox.MaxHeight = LookupEditLines * line + 2;
        else
            LookupBox.ClearValue(MaxHeightProperty);

        var inner = Math.Max(LookupField.MinHeight - LookupField.BorderThickness.Top - LookupField.BorderThickness.Bottom, line);
        var align = open ? VerticalAlignment.Top : VerticalAlignment.Center;
        LookupTextArea.VerticalAlignment = align;
        var textTop = Math.Max(0, (inner - line) / 2);
        LookupTextArea.Margin = open ? new Thickness(0, textTop, 4, textTop) : new Thickness(0, 0, 4, 0);
        foreach (FrameworkElement element in new FrameworkElement[] { LookupIcon, SpeakSelectionButton })
        {
            element.VerticalAlignment = align;
            var height = element.ActualHeight > 0 ? element.ActualHeight : element.DesiredSize.Height;
            var top = open ? Math.Max(0, (inner - height) / 2) : 0;
            element.Margin = new Thickness(element.Margin.Left, top, element.Margin.Right, 0);
        }
        if (open)
            LookupBox.ScrollToHome();
    }

    /// <summary>The speaker in the lookup field reads the looked-up text; "Read answer" reads the
    /// answer.</summary>
    private void SyncSpeakers()
    {
        if (_viewModel is null) return;

        SpeakSelectionButton.Visibility = _viewModel.CanSpeakSelection && _viewModel.Phase != OverlayPhase.Chat
            ? Visibility.Visible
            : Visibility.Collapsed;
        SpeakSelectionGlyph.Foreground = (System.Windows.Media.Brush)FindResource(
            _viewModel.IsSpeakingSelection ? "ClarifyButton" : "ClarifyTertiary");
        var speakName = _viewModel.IsSpeakingSelection ? Strings.OverlayStopReading : Strings.OverlaySpeakSelectionName;
        System.Windows.Automation.AutomationProperties.SetName(SpeakSelectionButton, speakName);
        SpeakSelectionButton.ToolTip = speakName;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.Phase != OverlayPhase.Chat) return;
        _viewModel.ExitChatMode();
        DeactivateFromChat();
    }

    public event EventHandler? ManualPlacementCommitted;

    /// <summary>Raised when the user resizes the overlay or changes its text size, so the choice
    /// can be saved and reused.</summary>
    public event EventHandler<OverlaySizePreferences>? SizePreferencesChanged;

    /// <summary>Applies saved size preferences (0 or out-of-range values fall back to defaults).</summary>
    public void ApplySizePreferences(OverlaySizePreferences preferences)
    {
        _userWidth = preferences.Width >= MinOverlayWidth ? preferences.Width : PreferredWidth;
        _userHeight = preferences.Height >= MinOverlayHeight ? preferences.Height : DefaultHeight;
        _textScale = preferences.TextScale is >= MinTextScale and <= MaxTextScale ? preferences.TextScale : 1.0;
        Width = _userWidth;
        MaxHeight = _userHeight;
        ApplyHeldHeight();
        ApplyTextScale();
    }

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

    /// <summary>The height to place the window by: the maximum height when it will show an answer
    /// (so it has room to grow where it opens), otherwise its current height.</summary>
    public double PlacementHeight => IsAnswerPhase
        ? _userHeight
        : ActualHeight > 1 ? ActualHeight : PreferredHeight;

    public void ShowAtPlacement(OverlayPlacementResult placement)
    {
        // Remember the app the user triggered from. The overlay is non-activating, so this stays the
        // foreground window; we use it to ignore global shortcuts once the user moves to another window.
        _isDismissing = false;

        // (Not when the overlay itself has focus, as after a quick search: keep the app from before.)
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != new WindowInteropHelper(this).Handle)
            _originForegroundWindow = foreground;

        if (!_isNonActivating && _viewModel?.Phase != OverlayPhase.Chat)
            ApplyNonActivating(true);

        // A pinned overlay that is already open stays where the user put it.
        var keepPosition = _isPinned && IsVisible;
        if (!IsVisible)
            ReleaseHeldHeight();
        ApplySizing(placement.WorkArea);

        if (!keepPosition)
        {
            Left = placement.Left;
            Top = placement.Top;
            // Placed above the selection for its maximum height: until it grows that tall, keep
            // its bottom edge by the selection.
            _anchoredBottom = placement.OpensAbove ? placement.Top + PlacementHeight : null;
        }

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
            var workArea = keepPosition
                ? _placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, PlacementWidth, PlacementHeight)
                : placement.WorkArea;
            var clamped = OverlayPlacementResolver.ClampToWorkArea(
                workArea,
                Left,
                Top,
                PlacementWidth,
                PlacementHeight);
            Left = clamped.Left;
            Top = clamped.Top;
            if (_anchoredBottom is { } bottom && ActualHeight > 1)
                Top = bottom - ActualHeight;
        }, DispatcherPriority.Loaded);

        // Pinned, the overlay stays open alongside other work, so it leaves the keyboard alone:
        // its shortcuts work once it is clicked.
        // Quick search types into the overlay, so unlike a lookup it takes keyboard focus (given
        // back to the previous app when it closes).
        if (_viewModel?.Phase == OverlayPhase.Search)
        {
            SyncLookupField();
            BeginLookupEdit(selectAll: false);
        }
        else if (!_isPinned)
            InstallKeyboardHook();
    }

    /// <summary>The saved width, and as tall as the content needs up to the maximum height (both
    /// kept within the screen), but no shorter than the height held for this lookup.</summary>
    private void ApplySizing(MonitorWorkArea workArea)
    {
        var maxWidth = Math.Max(MinOverlayWidth, workArea.Right - workArea.Left);
        var maxHeight = Math.Max(MinOverlayHeight, workArea.Bottom - workArea.Top);
        Width = Math.Min(_userWidth, maxWidth);
        MaxHeight = Math.Min(_userHeight, maxHeight);
        ApplyHeldHeight();
        if (SizeToContent != SizeToContent.Height)
        {
            ClearValue(HeightProperty);
            SizeToContent = SizeToContent.Height;
        }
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
        if (!_isPinned)
            InstallKeyboardHook();
    }

    public void DismissOverlay()
    {
        if (!IsVisible || _isDismissing) return;
        _isDismissing = true;

        UninstallKeyboardHook();
        StopCursorBlink();
        HideAskButton();

        // If the overlay took focus (quick search, chat, editing), hand it back to the app the
        // user came from rather than whatever window Windows picks next.
        var giveFocusBack = IsActive && _originForegroundWindow != IntPtr.Zero;

        if (!_isNonActivating)
            ApplyNonActivating(true);

        AnimateOut(() =>
        {
            Hide();
            _isDismissing = false;
            if (giveFocusBack)
                NativeMethods.SetForegroundWindow(_originForegroundWindow);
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
        if (phase is null or OverlayPhase.Empty or OverlayPhase.Chat or OverlayPhase.Search)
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
                    if (ExplanationBlock.HasSelection)
                        CopyTextToClipboard(ExplanationBlock.Selection.Text);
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

        // A leading pronunciation line moves up next to the quoted word.
        var answer = AnswerFormatter.Format(_viewModel.ExplanationText, liftPronunciation: true);
        ExplanationBlock.Show(answer, showCursor: _cursorVisible);
        if (answer.Pronunciation != _pronunciation)
        {
            _pronunciation = answer.Pronunciation;
            SyncSourceText();
        }
    }

    private void ShowCopyFeedback()
    {
        CopyButtonText.Text = Strings.OverlayCopied;
        Dispatcher.BeginInvoke(FitActionRow, DispatcherPriority.Loaded);
        _copyFeedbackTimer?.Stop();
        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            CopyButtonText.Text = Strings.OverlayCopy;
            Dispatcher.BeginInvoke(FitActionRow, DispatcherPriority.Loaded);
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

            // A new lookup starts compact again (a mode switch keeps the selection, and the height).
            if (e.PropertyName == nameof(AppViewModel.SelectedPreview))
                ReleaseHeldHeight();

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

        var loading = phase is OverlayPhase.LoadingPreToken or OverlayPhase.LoadingStreaming;
        AnswerShimmer.Visibility = loading && !hasExplanation ? Visibility.Visible : Visibility.Collapsed;
        // The shimmer takes the answer's place (one stacks above the other).
        ExplanationBlock.Visibility = AnswerShimmer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        // The answer layout (tabs, details, answer, Chat/Copy) is up from the moment loading
        // starts, so the window doesn't change shape when the answer arrives.
        ResultPanel.Visibility = loading || phase == OverlayPhase.Result
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (phase == OverlayPhase.LoadingStreaming)
            StartCursorBlink();
        else
            StopCursorBlink();

        // Shown (dimmed) while loading too, so the buttons don't appear and push the window taller.
        ActionRow.Visibility = loading || phase == OverlayPhase.Result
            ? Visibility.Visible
            : Visibility.Collapsed;
        ActionRow.IsEnabled = phase == OverlayPhase.Result;
        ActionRow.Opacity = phase == OverlayPhase.Result ? 1 : 0.45;

        ChatPanel.Visibility = phase == OverlayPhase.Chat
            ? Visibility.Visible
            : Visibility.Collapsed;
        SyncLookupField(); // hidden in chat, which has a back arrow instead

        ErrorPanel.Visibility = phase == OverlayPhase.Error
            ? Visibility.Visible
            : Visibility.Collapsed;

        RecentPanel.Visibility = phase == OverlayPhase.Search
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (phase == OverlayPhase.Search && _lastPhase != OverlayPhase.Search)
            BuildRecentList();

        UpdateAnswerAreaSize();
        if (phase == OverlayPhase.Result && _trimPending)
            TrimToFirstAnswer();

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

        // The lookup field handles its own Enter and Esc.
        if (LookupBox.IsKeyboardFocused) return;

        if (e.Key == Key.F2)
        {
            BeginLookupEdit();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0)
        {
            ChangeTextScale(e.Key switch
            {
                Key.OemPlus or Key.Add => TextScaleStep,
                Key.OemMinus or Key.Subtract => -TextScaleStep,
                _ => 0
            });
            e.Handled = true;
            return;
        }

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

    // Clicking another window no longer closes the chat: the user can check the page they are
    // reading and come back. Esc (in the overlay) or × closes it.

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // Ctrl + wheel zooms the answer text. The overlay often isn't focused, so ask Windows
        // directly whether Ctrl is down rather than trusting WPF's keyboard state.
        if ((NativeMethods.GetAsyncKeyState(NativeMethods.VkControl) & 0x8000) != 0)
        {
            ChangeTextScale(e.Delta > 0 ? TextScaleStep : -TextScaleStep);
            e.Handled = true;
            return;
        }

        base.OnPreviewMouseWheel(e);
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
    /// text needs focus, so the first click into any answer or quoted text makes the overlay a
    /// normal, focusable window; <see cref="ShowAtPlacement"/> restores the non-activating style
    /// next time.</summary>
    private void OnAnyPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isNonActivating || FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is not { IsReadOnly: true })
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

    private TextBoxBase? _askSource;
    private string? _askText;

    private void OnAnswerSelectionChanged(object sender, RoutedEventArgs e)
    {
        // Answers are read-only boxes; the chat input is the only editable one and is ignored.
        if (e.OriginalSource is not TextBoxBase { IsReadOnly: true } box)
            return;

        if (!HasSelection(box))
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
        if (FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is { IsReadOnly: true } box)
            Dispatcher.BeginInvoke(() => ShowAskButton(box, snapToWords: true), DispatcherPriority.Input);
    }

    private void OnAnyScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.HorizontalChange != 0)
        {
            HideAskButton();
            HideExplainPartButton();
        }
    }

    /// <summary>Words (not all) selected in the unedited passage open in the lookup field.</summary>
    private bool HasPartOfPassageSelected =>
        _editingPassage && LookupBox.IsKeyboardFocused && LookupBox.Text == _lookupShownText &&
        LookupBox.SelectionLength > 0 && LookupBox.SelectionLength < LookupBox.Text.Length &&
        !string.IsNullOrWhiteSpace(LookupBox.SelectedText);

    /// <summary>Shows the "Explain" chip for the words selected in an open passage: it hangs from
    /// the field's bottom edge, under the selection, so it never covers the passage's text.</summary>
    private void ShowExplainPartButton()
    {
        if (!HasPartOfPassageSelected)
        {
            HideExplainPartButton();
            return;
        }

        var start = LookupBox.SelectionStart;
        var first = LookupBox.GetRectFromCharacterIndex(start);
        var last = LookupBox.GetRectFromCharacterIndex(start + LookupBox.SelectionLength - 1, trailingEdge: true);
        if (first.IsEmpty || last.IsEmpty)
        {
            HideExplainPartButton();
            return;
        }

        var toLayer = LookupBox.TransformToVisual(SelectionLayer);
        var top = toLayer.TransformBounds(first);
        var bottom = toLayer.TransformBounds(last);
        var field = LookupField.TransformToVisual(SelectionLayer).TransformBounds(new Rect(LookupField.RenderSize));

        ExplainPartButton.Visibility = Visibility.Visible;
        ExplainPartButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ExplainPartButton.DesiredSize;
        // Under the selection's last line (all of it when that line holds the whole selection).
        var oneLine = Math.Abs(top.Top - bottom.Top) < 1;
        var centreX = oneLine ? (top.Left + bottom.Right) / 2 : bottom.Right - size.Width / 2;
        var x = Math.Clamp(centreX - size.Width / 2, field.Left + 8, Math.Max(field.Left + 8, field.Right - size.Width - 8));
        var y = field.Bottom - size.Height * 0.4; // mostly below the edge, clear of the last line

        Canvas.SetLeft(ExplainPartButton, Math.Clamp(x, 0, Math.Max(0, SelectionLayer.ActualWidth - size.Width)));
        Canvas.SetTop(ExplainPartButton, Math.Clamp(y, 0, Math.Max(0, SelectionLayer.ActualHeight - size.Height)));
    }

    private void HideExplainPartButton() => ExplainPartButton.Visibility = Visibility.Collapsed;

    private void OnExplainPartClick(object sender, RoutedEventArgs e)
    {
        HideExplainPartButton();
        if (HasPartOfPassageSelected)
            SubmitLookup();
    }

    /// <summary>Shows the "Ask" chip just above the selection, centred on it when it sits on one
    /// line (below it only when there's no room above), so it never covers the text being read
    /// next. A mouse selection is first widened to whole words.</summary>
    private void ShowAskButton(TextBoxBase box, bool snapToWords = false)
    {
        if (_viewModel?.Phase is not (OverlayPhase.Result or OverlayPhase.Chat) || !box.IsVisible)
            return;

        var selection = box switch
        {
            TextBox text => SnapSelection(text, snapToWords),
            RichTextBox rich => SnapSelection(rich, snapToWords),
            _ => null
        };
        if (selection is not { } found)
        {
            HideAskButton();
            return;
        }

        var toLayer = box.TransformToVisual(SelectionLayer);
        var top = toLayer.TransformBounds(found.First);
        var bottom = toLayer.TransformBounds(found.Last);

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
        _askText = found.Text;
    }

    private readonly record struct AnswerSelection(string Text, Rect First, Rect Last);

    /// <summary>The selection in a plain text box (widened to whole words for a mouse selection),
    /// with the bounds of its first and last character; null when nothing usable is selected.</summary>
    private static AnswerSelection? SnapSelection(TextBox box, bool snapToWords)
    {
        var (start, length) = snapToWords
            ? WordSnap.Expand(box.Text, box.SelectionStart, box.SelectionLength)
            : (box.SelectionStart, box.SelectionLength);
        if (length == 0 || string.IsNullOrWhiteSpace(box.Text.Substring(start, length)))
            return null;

        if (start != box.SelectionStart || length != box.SelectionLength)
            box.Select(start, length); // the highlight shows exactly what will be quoted

        var first = box.GetRectFromCharacterIndex(start);
        var last = box.GetRectFromCharacterIndex(start + length - 1, trailingEdge: true);
        if (first.IsEmpty || last.IsEmpty)
            return null;

        return new AnswerSelection(box.Text.Substring(start, length).Trim(), first, last);
    }

    /// <summary>The same for a formatted answer. Words never span a bold label and its text, so
    /// widening stays within the run the selection starts or ends in.</summary>
    private static AnswerSelection? SnapSelection(RichTextBox box, bool snapToWords)
    {
        if (box.Selection.IsEmpty)
            return null;

        var start = box.Selection.Start;
        var end = box.Selection.End;
        if (snapToWords)
        {
            start = WidenToWord(start, LogicalDirection.Backward);
            end = WidenToWord(end, LogicalDirection.Forward);
            if (start.CompareTo(box.Selection.Start) != 0 || end.CompareTo(box.Selection.End) != 0)
                box.Selection.Select(start, end);
        }

        var text = new TextRange(start, end).Text.Trim();
        if (text.Length == 0)
            return null;

        var first = start.GetCharacterRect(LogicalDirection.Forward);
        var last = end.GetCharacterRect(LogicalDirection.Backward);
        if (first.IsEmpty || last.IsEmpty)
            return null;

        return new AnswerSelection(text, first, last);
    }

    /// <summary>Moves a selection edge out to the end of the word it cuts through, if any.</summary>
    private static TextPointer WidenToWord(TextPointer edge, LogicalDirection outward)
    {
        var inward = outward == LogicalDirection.Backward ? LogicalDirection.Forward : LogicalDirection.Backward;
        var inside = edge.GetTextInRun(inward);
        var outside = edge.GetTextInRun(outward);
        var insideChar = inward == LogicalDirection.Forward ? inside.FirstOrDefault() : inside.LastOrDefault();
        if (inside.Length == 0 || outside.Length == 0 || !WordSnap.IsWordChar(insideChar))
            return edge;

        var count = 0;
        if (outward == LogicalDirection.Backward)
            while (count < outside.Length && WordSnap.IsWordChar(outside[outside.Length - 1 - count])) count++;
        else
            while (count < outside.Length && WordSnap.IsWordChar(outside[count])) count++;

        return count == 0
            ? edge
            : edge.GetPositionAtOffset(outward == LogicalDirection.Backward ? -count : count) ?? edge;
    }

    private static bool HasSelection(TextBoxBase box) => box switch
    {
        TextBox text => text.SelectionLength > 0,
        RichTextBox rich => !rich.Selection.IsEmpty,
        _ => false
    };

    private static void ClearSelection(TextBoxBase? box)
    {
        switch (box)
        {
            case TextBox text:
                text.Select(text.SelectionStart, 0);
                break;
            case RichTextBox rich:
                rich.Selection.Select(rich.Selection.Start, rich.Selection.Start);
                break;
        }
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
            ClearSelection(source);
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

    /// <summary>Copies one chat reply; its icon turns into a check mark for a moment.</summary>
    private void OnCopyReplyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ConversationMessage message } button)
            return;

        CopyTextToClipboard(message.Content);
        if (button.Content is not TextBlock glyph)
            return;

        glyph.Text = "\uE73E"; // check mark
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            glyph.Text = "\uE8C8"; // copy
        };
        timer.Start();
    }

    private static void CopyTextToClipboard(string text)
    {
        try
        {
            ClipboardWatcher.SetText(text);
        }
        catch
        {
            // Clipboard may be locked by another app.
        }
    }

    /// <summary>A press on an empty spot (one no control took): start moving the window. A
    /// double-click along the top (beside the lookup field) resets its size.</summary>
    private void OnBackgroundMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.LeftButton != MouseButtonState.Pressed)
            return;

        if (e.ClickCount == 2)
        {
            if (e.GetPosition(TitleBar).Y <= TitleBar.ActualHeight)
                ResetSize();
            e.Handled = true;
            return;
        }

        HideAskButton();
        _isDragging = true;
        _anchoredBottom = null; // placed by hand now
        _dragStartCursorScreen = PointToScreen(e.GetPosition(this));
        _dragStartWindowPosition = new Point(Left, Top);
        CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void OnDragMouseMove(object sender, MouseEventArgs e)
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

    private void OnDragMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
            return;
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
        // are dropped as noise; a missing-context note shows beside the quoted text.)
        SyncSourceText();
        // "Read answer" (in the action row) reads the explanation; the speaker glyph beside the
        // details pronounces the selection.
        HearButton.Visibility = _viewModel.CanSpeakExplanation ? Visibility.Visible : Visibility.Collapsed;
        HearButtonText.Text = _viewModel.IsSpeakingExplanation ? Strings.OverlayStop : Strings.OverlayHear;
        HearGlyph.Text = _viewModel.IsSpeakingExplanation ? "\uE71A" : "\uE767"; // stop / speaker
        Dispatcher.BeginInvoke(FitActionRow, DispatcherPriority.Loaded);
        var hearName = _viewModel.IsSpeakingExplanation ? Strings.OverlayStopReading : Strings.OverlayHearName;
        System.Windows.Automation.AutomationProperties.SetName(HearButton, hearName);
        HearButton.ToolTip = hearName;

        SyncSpeakers();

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

    /// <summary>Shows the looked-up text in the lookup field, and its details (pronunciation, notes,
    /// "Show passage") above the explanation and at the top of the chat.</summary>
    private void SyncSourceText()
    {
        if (_viewModel is null) return;

        var hasPreview = !string.IsNullOrWhiteSpace(_viewModel.SelectedPreview);
        var text = hasPreview
            ? (string.IsNullOrWhiteSpace(_viewModel.SelectedFullText) ? _viewModel.SelectedPreview : _viewModel.SelectedFullText)
            : null;

        // Each collapses itself when it has nothing to show.
        ResultSource.SetText(text, _pronunciation, _viewModel.ConfidenceHintLabel, _viewModel.ConfidenceHint);
        SyncLookupField();
    }

    // ---- Pin: keep the overlay open and in place ----

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        UpdatePinVisual();

        if (_isPinned)
            UninstallKeyboardHook();
        else if (IsVisible && _viewModel?.Phase is not (null or OverlayPhase.Empty or OverlayPhase.Chat))
            InstallKeyboardHook();
    }

    private void UpdatePinVisual()
    {
        PinGlyph.Text = _isPinned ? "\uE840" : "\uE718"; // filled pin / outline pin
        PinGlyph.SetResourceReference(TextBlock.ForegroundProperty, _isPinned ? "ClarifyButton" : "ClarifyTertiary");
        var name = _isPinned ? Strings.OverlayUnpinName : Strings.OverlayPinName;
        PinButton.ToolTip = _isPinned ? Strings.OverlayUnpinHelp : Strings.OverlayPinHelp;
        System.Windows.Automation.AutomationProperties.SetName(PinButton, name);
        System.Windows.Automation.AutomationProperties.SetHelpText(PinButton, (string)PinButton.ToolTip);
    }

    // ---- Text size: Ctrl + wheel, Ctrl +/-, Ctrl+0 ----

    private void ChangeTextScale(double step)
    {
        var scale = step == 0 ? 1.0 : Math.Round(_textScale + step, 1);
        scale = Math.Clamp(scale, MinTextScale, MaxTextScale);
        if (Math.Abs(scale - _textScale) < 0.001)
            return;

        _textScale = scale;
        ApplyTextScale();
        HideAskButton();
        RaiseSizePreferencesChanged();
    }

    private void ApplyTextScale()
    {
        Resources["OverlayReadingSize"] = Math.Round(ReadingFontSize * _textScale, 1);
        Resources["OverlayBodySize"] = Math.Round(BodyFontSize * _textScale, 1);
        Dispatcher.BeginInvoke(ApplyLookupLayout, DispatcherPriority.Loaded); // lines got taller or shorter
    }

    // ---- Resizing: drag any edge or corner ----

    private Point _resizeStartCursor;
    private Rect _resizeStartBounds;
    private MonitorWorkArea? _resizeWorkArea;

    private void OnResizeDragStarted(object sender, DragStartedEventArgs e)
    {
        HideAskButton();
        _resizeStartCursor = CursorInDips();
        _resizeStartBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
        _resizeWorkArea = _placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, ActualWidth, ActualHeight);

        // Take over the height from SizeToContent so the window follows the mouse exactly.
        _anchoredBottom = null;
        SizeToContent = SizeToContent.Manual;
        MaxHeight = double.PositiveInfinity;
        ClearValue(MinHeightProperty);
        Height = _resizeStartBounds.Height;
    }

    private void OnResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string edges } || _resizeWorkArea is null)
            return;

        var cursor = CursorInDips();
        var dx = cursor.X - _resizeStartCursor.X;
        var dy = cursor.Y - _resizeStartCursor.Y;
        var area = _resizeWorkArea;
        var start = _resizeStartBounds;

        var left = start.Left;
        var top = start.Top;
        var width = start.Width;
        var height = start.Height;

        if (edges.Contains('R'))
            width = Math.Clamp(start.Width + dx, MinOverlayWidth, Math.Max(MinOverlayWidth, area.Right - start.Left));
        if (edges.Contains('L'))
        {
            width = Math.Clamp(start.Width - dx, MinOverlayWidth, Math.Max(MinOverlayWidth, start.Right - area.Left));
            left = start.Right - width;
        }
        if (edges.Contains('B'))
            height = Math.Clamp(start.Height + dy, MinOverlayHeight, Math.Max(MinOverlayHeight, area.Bottom - start.Top));
        if (edges.Contains('T'))
        {
            height = Math.Clamp(start.Height - dy, MinOverlayHeight, Math.Max(MinOverlayHeight, start.Bottom - area.Top));
            top = start.Bottom - height;
        }

        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    private void OnResizeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _resizeWorkArea = null;
        _userWidth = ActualWidth;
        _userHeight = ActualHeight;
        RaiseSizePreferencesChanged();

        // The new height is the maximum from now on, and this lookup keeps it (no snapping back
        // to fit); back to sizing by content, which can't change the height now.
        _holdHeight = ActualHeight;
        _trimPending = false;
        ApplySizing(_placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, ActualWidth, ActualHeight));

        // Dragging the left or top edge also moved the window; remember that like a title-bar move.
        if (sender is FrameworkElement { Tag: string edges } && (edges.Contains('L') || edges.Contains('T')))
            ManualPlacementCommitted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Double-clicking the title bar returns to the default size.</summary>
    private void ResetSize()
    {
        _userWidth = PreferredWidth;
        _userHeight = DefaultHeight;
        _holdHeight = 0;
        HideAskButton();
        ApplySizing(_placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, PreferredWidth, PlacementHeight));
        RaiseSizePreferencesChanged();
    }

    private void RaiseSizePreferencesChanged() =>
        SizePreferencesChanged?.Invoke(this, new OverlaySizePreferences(_userWidth, _userHeight, _textScale));

    private Point CursorInDips()
    {
        NativeMethods.GetCursorPos(out var pt);
        var device = new Point(pt.X, pt.Y);
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is { } target ? target.TransformFromDevice.Transform(device) : device;
    }

    private void EndTitleBarDrag(bool commitPlacement)
    {
        if (_isDragging)
        {
            _isDragging = false;
            Mouse.OverrideCursor = null;
            if (IsMouseCaptured)
                ReleaseMouseCapture();

            // By its height now: a short window can go near the bottom of the screen, and moves
            // back up if it grows past it.
            var monitor = _placementResolver.GetMonitorWorkAreaForOverlay(Left, Top, PlacementWidth, ActualHeight);
            var clamped = OverlayPlacementResolver.ClampToWorkArea(monitor, Left, Top, PlacementWidth, ActualHeight);
            Left = clamped.Left;
            Top = clamped.Top;

            if (commitPlacement)
                ManualPlacementCommitted?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>The overlay size and text zoom the user chose. Width and Height are in DIPs;
/// 0 means "use the default".</summary>
public sealed record OverlaySizePreferences(double Width, double Height, double TextScale);
