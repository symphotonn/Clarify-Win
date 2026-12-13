using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Clarify.Windows.Resources;

namespace Clarify.Windows.Views.Controls;

/// <summary>Shows the captured selection in quotes, clamped to two lines. When it is longer, a
/// "Show more" link expands it to the full text (scrollable and selectable); "Show less" folds it
/// back. A pronunciation, when known, follows the quoted word.</summary>
public partial class SourceTextView : UserControl
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private string _text = string.Empty;
    private string? _pronunciation;
    private bool _expanded;
    private bool _canEdit;
    private Run? _quoteRun;
    private string? _noteDetail;

    public SourceTextView()
    {
        InitializeComponent();
        CollapsedText.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) UpdateToggle();
        };
        UpdateToggleText();
    }

    /// <summary>The user asked to edit (clicked the text). The host makes its window focusable, then calls
    /// <see cref="BeginEdit"/>.</summary>
    public event EventHandler? EditRequested;

    /// <summary>The user pressed Enter in the edit box; the argument is the new text.</summary>
    public event EventHandler<string>? EditCommitted;

    /// <summary>Editing ended, committed or not.</summary>
    public event EventHandler? EditEnded;

    public bool IsEditing => EditView.Visibility == Visibility.Visible;

    /// <summary>Whether the text can be edited (a text lookup that has an answer to replace).</summary>
    public bool CanEdit
    {
        get => _canEdit;
        set
        {
            if (_canEdit == value) return;
            _canEdit = value;
            if (!value && IsEditing)
                EndEdit();
            CollapsedText.Cursor = value ? Cursors.IBeam : null;
            UpdateHoverAndTip();
        }
    }

    public void BeginEdit()
    {
        if (!_canEdit || IsEditing) return;

        EditBox.Text = _text;
        ReadView.Visibility = Visibility.Collapsed;
        EditView.Visibility = Visibility.Visible;
        // After layout, or the focus request goes to a box that isn't visible yet.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            EditBox.Focus();
            Keyboard.Focus(EditBox);
            EditBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    public void EndEdit()
    {
        if (!IsEditing) return;
        EditView.Visibility = Visibility.Collapsed;
        ReadView.Visibility = Visibility.Visible;
        EditEnded?.Invoke(this, EventArgs.Empty);
    }

    private void OnCollapsedTextClick(object sender, MouseButtonEventArgs e)
    {
        if (_canEdit)
        {
            RequestEdit();
            e.Handled = true;
        }
    }

    private void RequestEdit() => EditRequested?.Invoke(this, EventArgs.Empty);

    private void OnEditBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
            {
                var text = EditBox.Text.Trim();
                EndEdit();
                if (text.Length > 0 && text != _text)
                    EditCommitted?.Invoke(this, text);
                e.Handled = true;
                break;
            }
            case Key.Escape:
                EndEdit();
                e.Handled = true;
                break;
        }
    }

    // Clicking elsewhere (or another app) cancels, like Esc.
    private void OnEditBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndEdit();

    private void OnCollapsedTextHover(object sender, MouseEventArgs e) => UpdateHoverAndTip();

    /// <summary>The only sign that the text can be edited: it takes the accent color under the
    /// mouse (with an I-beam cursor), and the tooltip says so.</summary>
    private void UpdateHoverAndTip()
    {
        if (_quoteRun is not null)
        {
            if (_canEdit && CollapsedText.IsMouseOver)
                _quoteRun.SetResourceReference(TextElement.ForegroundProperty, "ClarifyButton");
            else
                _quoteRun.ClearValue(TextElement.ForegroundProperty);
        }

        var tips = new[] { _canEdit ? Strings.OverlayEditSourceTip : null, _noteDetail }
            .Where(t => !string.IsNullOrWhiteSpace(t));
        var tip = string.Join("\n", tips);
        CollapsedText.ToolTip = tip.Length == 0 ? null : tip;
    }

    /// <summary>Shows <paramref name="text"/>; <paramref name="note"/> is a short muted marker after
    /// it (such as "general meaning"), with <paramref name="noteDetail"/> as its hover explanation.</summary>
    public void SetText(string? text, string? pronunciation, string? note = null, string? noteDetail = null)
    {
        text = text?.Trim() ?? string.Empty;
        if (text != _text)
            _expanded = false; // a new selection always starts folded

        _text = text;
        _pronunciation = string.IsNullOrWhiteSpace(pronunciation) ? null : pronunciation.Trim();

        CollapsedText.Inlines.Clear();
        _quoteRun = new Run($"“{Whitespace.Replace(text, " ")}”");
        CollapsedText.Inlines.Add(_quoteRun);
        if (_pronunciation is not null)
            CollapsedText.Inlines.Add(new Run("   " + _pronunciation) { FontWeight = FontWeights.Normal });
        if (!string.IsNullOrWhiteSpace(note)) // non-breaking, so the marker wraps as one piece
            CollapsedText.Inlines.Add(new Run("   ·\u00A0" + note.Replace(' ', '\u00A0')) { FontWeight = FontWeights.Normal, FontStyle = FontStyles.Italic });
        _noteDetail = noteDetail;
        UpdateHoverAndTip();
        System.Windows.Automation.AutomationProperties.SetHelpText(CollapsedText, noteDetail ?? string.Empty);
        ExpandedText.Text = $"“{text}”";

        ApplyExpanded();
        Dispatcher.BeginInvoke(new Action(UpdateToggle), DispatcherPriority.Loaded);
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpanded();
        UpdateToggle();
    }

    private void ApplyExpanded()
    {
        CollapsedText.Visibility = _expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedScroller.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        if (_expanded)
            ExpandedScroller.ScrollToTop();
        UpdateToggleText();
    }

    private void UpdateToggleText()
    {
        ToggleText.Text = _expanded ? Strings.OverlayShowLess : Strings.OverlayShowMore;
        System.Windows.Automation.AutomationProperties.SetName(ToggleButton, ToggleText.Text);
    }

    /// <summary>The link is shown only when the two-line view actually cuts something off (or the
    /// text is open), measured at the current width.</summary>
    private void UpdateToggle()
    {
        var width = CollapsedText.ActualWidth > 0 ? CollapsedText.ActualWidth : ExpandedScroller.ActualWidth;
        if (_expanded)
        {
            ToggleButton.Visibility = Visibility.Visible;
            return;
        }
        if (width <= 0 || _text.Length == 0)
        {
            ToggleButton.Visibility = Visibility.Collapsed;
            return;
        }

        var probe = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            LineStackingStrategy = CollapsedText.LineStackingStrategy,
            LineHeight = CollapsedText.LineHeight,
            FontFamily = CollapsedText.FontFamily,
            FontSize = CollapsedText.FontSize,
            FontWeight = CollapsedText.FontWeight
        };
        foreach (var inline in CollapsedText.Inlines.OfType<Run>())
            probe.Inlines.Add(new Run(inline.Text) { FontWeight = inline.FontWeight, FontStyle = inline.FontStyle });
        probe.Measure(new Size(width, double.PositiveInfinity));

        var cutOff = probe.DesiredSize.Height > CollapsedText.MaxHeight + 0.5;
        ToggleButton.Visibility = cutOff ? Visibility.Visible : Visibility.Collapsed;
    }
}
