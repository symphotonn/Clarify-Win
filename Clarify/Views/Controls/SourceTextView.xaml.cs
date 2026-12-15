using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Clarify.Windows.Resources;

namespace Clarify.Windows.Views.Controls;

/// <summary>Details of the looked-up text, shown under the lookup field: its pronunciation, a
/// quiet note (such as "general meaning", explained on hover), and, for a passage too long for the
/// field, "Show passage" to read all of it. Collapses itself when there is nothing to show.</summary>
public partial class SourceTextView : UserControl
{
    private string _text = string.Empty;
    private bool _expanded;

    public SourceTextView()
    {
        InitializeComponent();
        UpdateToggleText();
        PassageMaxHeight = 4 * PassageLineHeight;
    }

    /// <summary>Whether a new passage starts open (otherwise folded behind "Show passage").</summary>
    public bool OpenPassageByDefault { get; set; }

    /// <summary>Raised when the passage is shown or hidden.</summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>The tallest the open passage may be; it scrolls past that.</summary>
    public double PassageMaxHeight
    {
        get => ExpandedScroller.MaxHeight;
        set => ExpandedScroller.MaxHeight = value;
    }

    /// <summary>How tall the open passage is now (0 when hidden).</summary>
    public double PassageActualHeight =>
        ExpandedFrame.Visibility == Visibility.Visible ? ExpandedScroller.ActualHeight : 0;

    /// <summary>One line of passage text.</summary>
    public double PassageLineHeight => ExpandedText.FontSize * ExpandedText.FontFamily.LineSpacing;

    /// <summary>A passage rather than a word or phrase: it won't fit in the one-line field.</summary>
    public static bool IsPassage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        return text.Contains('\n') || text.Length > 60 ||
               text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 8;
    }

    public void SetText(string? text, string? pronunciation, string? note = null, string? noteDetail = null)
    {
        text = text?.Trim() ?? string.Empty;
        if (text != _text)
            _expanded = OpenPassageByDefault; // a new lookup starts as the user chose
        _text = text;

        DetailsText.Inlines.Clear();
        if (!string.IsNullOrWhiteSpace(pronunciation))
            DetailsText.Inlines.Add(new Run(pronunciation.Trim()));
        if (!string.IsNullOrWhiteSpace(note))
        {
            var prefix = DetailsText.Inlines.Count > 0 ? "  · " : string.Empty;
            // Non-breaking, so the note wraps as one piece.
            DetailsText.Inlines.Add(new Run(prefix + note.Replace(' ', ' ')) { FontStyle = FontStyles.Italic });
        }
        DetailsText.Visibility = DetailsText.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsText.ToolTip = string.IsNullOrWhiteSpace(noteDetail) ? null : noteDetail;
        System.Windows.Automation.AutomationProperties.SetHelpText(DetailsText, noteDetail ?? string.Empty);

        var isPassage = IsPassage(text);
        ToggleButton.Visibility = isPassage ? Visibility.Visible : Visibility.Collapsed;
        ExpandedText.Text = text;
        ApplyExpanded(isPassage);

        Visibility = DetailsText.Visibility == Visibility.Visible || isPassage
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpanded(true);
    }

    private void ApplyExpanded(bool isPassage)
    {
        var show = _expanded && isPassage;
        var changed = (ExpandedFrame.Visibility == Visibility.Visible) != show;
        ExpandedFrame.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            ExpandedScroller.ScrollToTop();
        UpdateToggleText();
        if (changed)
            ExpandedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateToggleText()
    {
        ToggleText.Text = _expanded ? Strings.OverlayHidePassage : Strings.OverlayShowPassage;
        System.Windows.Automation.AutomationProperties.SetName(ToggleButton, ToggleText.Text);
    }
}
