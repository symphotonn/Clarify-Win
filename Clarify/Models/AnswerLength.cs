namespace Clarify.Windows.Models;

/// <summary>How much Clarify writes for a lookup: the reader's preference, applied on top of each
/// mode's own length.</summary>
public enum AnswerLength
{
    Short,
    Normal,
    Detailed
}
