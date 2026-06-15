namespace Clarify.Windows.Models;

/// <summary>Controls the response length budget for a mode.</summary>
public enum ModeLength
{
    Short,
    Medium,
    Long
}

/// <summary>
/// A user-customizable reader mode (the overlay tabs: Explain / Simplify / Summarize / …).
/// Persisted in <see cref="AppSettings.Modes"/>; drives the prompt and the overlay tabs.
/// </summary>
public sealed class ReaderMode
{
    /// <summary>Stable id. Built-ins use fixed slugs; custom modes use a GUID.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Tab label.</summary>
    public string Name { get; set; } = "Custom";

    public bool Enabled { get; set; } = true;

    /// <summary>The "Primary task" instruction handed to the model.</summary>
    public string Instruction { get; set; } = string.Empty;

    /// <summary>Extra per-mode constraints (one phrase each). Optional for custom modes.</summary>
    public List<string> Constraints { get; set; } = [];

    public ModeLength Length { get; set; } = ModeLength.Short;

    /// <summary>Built-ins can be reset to defaults; they may still be renamed/edited/deleted.</summary>
    public bool IsBuiltIn { get; set; }

    public ReaderMode Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        Instruction = Instruction,
        Constraints = [.. Constraints],
        Length = Length,
        IsBuiltIn = IsBuiltIn
    };
}

/// <summary>Factory for the three built-in modes (mirrors the original hardcoded prompts).</summary>
public static class ReaderModeDefaults
{
    public const string ExplainId = "explain";
    public const string SimplifyId = "simplify";
    public const string SummarizeId = "summarize";

    public const string DefaultModeId = ExplainId;

    /// <summary>Max modes that can be enabled (shown as overlay tabs) at once. Keeps the fixed-width
    /// tab strip legible; the overlay's "More" menu only ever has to absorb long custom names.</summary>
    public const int MaxEnabledModes = 5;

    public static List<ReaderMode> CreateDefaults() =>
    [
        new ReaderMode
        {
            Id = ExplainId,
            Name = "Explain",
            IsBuiltIn = true,
            Length = ModeLength.Short,
            Instruction = "Explain what the selected text means in the simplest everyday words possible. Answer directly in the first sentence.",
            Constraints =
            [
                "1-2 very short sentences, about 45 words max.",
                "answer what it means first. No background, no examples, no filler.",
                "if context is limited, give only the most likely meaning and stop.",
                "do not mention ambiguity unless it changes the main meaning."
            ]
        },
        new ReaderMode
        {
            Id = SimplifyId,
            Name = "Simplify",
            IsBuiltIn = true,
            Length = ModeLength.Short,
            Instruction = "Rewrite the selected text in plainer language without changing its meaning or adding new facts. Make it easy for a beginner to read quickly.",
            Constraints =
            [
                "return 1-2 short sentences in very plain English.",
                "preserve the meaning, but cut extra detail.",
                "do not add new facts, examples, or jargon."
            ]
        },
        new ReaderMode
        {
            Id = SummarizeId,
            Name = "Summarize",
            IsBuiltIn = true,
            Length = ModeLength.Medium,
            Instruction = "Summarize the selected text into the shortest useful version for a busy reader.",
            Constraints =
            [
                "return at most 3 bullet points.",
                "each bullet should be one short, simple sentence.",
                "keep only the main point and the most useful detail."
            ]
        }
    ];

    public static int MaxTokensFor(ModeLength length) => length switch
    {
        ModeLength.Short => 140,
        ModeLength.Medium => 200,
        ModeLength.Long => 320,
        _ => 140
    };

    /// <summary>Generic length constraint used for custom modes that declare no explicit constraints.</summary>
    public static string LengthConstraint(ModeLength length) => length switch
    {
        ModeLength.Short => "keep it to 1-2 short sentences.",
        ModeLength.Medium => "keep it brief — a few short sentences or up to 3 bullet points.",
        ModeLength.Long => "be thorough but stay concise and skip filler.",
        _ => "keep it concise."
    };
}
