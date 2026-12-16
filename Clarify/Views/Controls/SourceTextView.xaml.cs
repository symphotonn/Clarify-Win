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
        ExpandedScroller.MaxHeight = 4 * ExpandedText.FontSize * ExpandedText.FontFamily.LineSpacing;
    }

    /// <summary>Whether a new passage starts open (otherwise folded behind "Show passage").</summary>
    public bool OpenPassageByDefault { get; set; }

    /// <summary>Raised when the passage is shown or hidden.</summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>The overlay shows the passage itself (in its lookup field, opened with a chevron
    /// there); this control then shows only the details line. Otherwise "Show passage" opens it
    /// here, in a small box of its own.</summary>
    public bool ShowsPassageElsewhere { get; set; }

    /// <summary>The passage is open (whichever control shows it).</summary>
    public bool IsPassageOpen => _expanded && IsPassage(_text);

    /// <summary>The looked-up text.</summary>
    public string Text => _text;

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
            // The separator stays upright; only the note is in italics.
            if (DetailsText.Inlines.Count > 0)
                DetailsText.Inlines.Add(new Run(" · "));
            // Non-breaking, so the note wraps as one piece.
            DetailsText.Inlines.Add(new Run(note.Replace(' ', ' ')) { FontStyle = FontStyles.Italic });
        }
        DetailsText.Visibility = DetailsText.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsText.ToolTip = string.IsNullOrWhiteSpace(noteDetail) ? null : noteDetail;
        System.Windows.Automation.AutomationProperties.SetHelpText(DetailsText, noteDetail ?? string.Empty);

        var isPassage = IsPassage(text);
        ToggleButton.Visibility = isPassage && !ShowsPassageElsewhere ? Visibility.Visible : Visibility.Collapsed;
        ExpandedText.Text = text;
        ApplyExpanded(isPassage);

        Visibility = DetailsText.Visibility == Visibility.Visible || ToggleButton.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnToggleClick(object sender, RoutedEventArgs e) => TogglePassage();

    /// <summary>Opens or closes the passage.</summary>
    public void TogglePassage()
    {
        if (!IsPassage(_text)) return;
        _expanded = !_expanded;
        ApplyExpanded(true);
    }

    private void ApplyExpanded(bool isPassage)
    {
        var show = _expanded && isPassage;
        ExpandedFrame.Visibility = show && !ShowsPassageElsewhere ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            ExpandedScroller.ScrollToTop();
        UpdateToggleText();
        ExpandedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateToggleText()
    {
        ToggleText.Text = _expanded ? Strings.OverlayHidePassage : Strings.OverlayShowPassage;
        System.Windows.Automation.AutomationProperties.SetName(ToggleButton, ToggleText.Text);
    }
}
