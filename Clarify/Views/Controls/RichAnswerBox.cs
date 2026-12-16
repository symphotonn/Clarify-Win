using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Views.Controls;

/// <summary>Shows an answer as formatted, selectable text: bold labels, even section gaps and
/// list items (see <see cref="AnswerFormatter"/>). Read-only; style it with SelectableRichText so
/// it looks like plain text and the mouse wheel scrolls the surrounding ScrollViewer.</summary>
public sealed class RichAnswerBox : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(RichAnswerBox),
        new PropertyMetadata(string.Empty, (d, _) => ((RichAnswerBox)d).ShowText()));

    /// <summary>Line height as a multiple of the font size.</summary>
    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(RichAnswerBox),
        new PropertyMetadata(1.45, (d, _) => ((RichAnswerBox)d).Rebuild()));

    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas");

    private FormattedAnswer _answer = new([], null);
    private bool _showCursor;

    public RichAnswerBox()
    {
        var document = new FlowDocument { PagePadding = new Thickness(0) };
        document.SetBinding(FlowDocument.FontFamilyProperty, new Binding(nameof(FontFamily)) { Source = this });
        document.SetBinding(FlowDocument.FontSizeProperty, new Binding(nameof(FontSize)) { Source = this });
        document.SetBinding(FlowDocument.ForegroundProperty, new Binding(nameof(Foreground)) { Source = this });
        Document = document;
        // The text box puts 5px of padding back on its document; the text should line up with the
        // rest of the window.
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(FlowDocument.PagePaddingProperty, typeof(FlowDocument))
            .AddValueChanged(document, (_, _) =>
            {
                if (document.PagePadding != new Thickness(0))
                    document.PagePadding = new Thickness(0);
            });
        document.PagePadding = new Thickness(0);
    }

    /// <summary>Raw answer text; formatted on every change. Bind this for chat bubbles.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    public bool HasSelection => !Selection.IsEmpty;

    /// <summary>Shows an already formatted answer, with a blinking-cursor glyph at the end while
    /// it streams in.</summary>
    public void Show(FormattedAnswer answer, bool showCursor = false)
    {
        _answer = answer;
        _showCursor = showCursor;
        Rebuild();
    }

    private void ShowText() => Show(AnswerFormatter.Format(Text));

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty)
            Rebuild(); // gaps and indents are proportional to the font size
    }

    private void Rebuild()
    {
        var document = Document;
        var size = FontSize;
        document.LineHeight = Math.Round(size * LineSpacing);
        document.Blocks.Clear();

        foreach (var line in _answer.Paragraphs)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, line.SpaceBefore ? Math.Round(size * 0.6) : 0, 0, 0)
            };

            if (line.IsBullet)
            {
                paragraph.Margin = new Thickness(Math.Round(size * 1.1), paragraph.Margin.Top, 0, 0);
                paragraph.TextIndent = -Math.Round(size * 0.85);
                paragraph.Inlines.Add(new Run("•  "));
            }

            if (line.IsMuted)
                paragraph.SetResourceReference(TextElement.ForegroundProperty, "ClarifyTertiary");

            foreach (var span in line.Spans)
            {
                if (span.Text.Length == 0) continue;
                var run = new Run(span.Text);
                if (span.Bold)
                    run.FontWeight = FontWeights.SemiBold;
                if (span.Italic)
                    run.FontStyle = FontStyles.Italic;
                if (span.Code)
                    run.FontFamily = CodeFont;
                paragraph.Inlines.Add(run);
            }

            document.Blocks.Add(paragraph);
        }

        if (_showCursor)
        {
            if (document.Blocks.LastBlock is not Paragraph last)
                document.Blocks.Add(last = new Paragraph { Margin = new Thickness(0) });
            last.Inlines.Add(new Run(" ▎"));
        }
    }
}
