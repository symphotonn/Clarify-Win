namespace Clarify.Windows.Models;

public sealed record PromptParts(
    string Instructions,
    string Input,
    int MaxOutputTokens);

public enum OverlayPhase
{
    PermissionRequired,
    LoadingPreToken,
    LoadingStreaming,
    Result,
    Chat,
    Error,
    Empty,

    /// <summary>Quick search: an empty box waiting for the user to type what to look up.</summary>
    Search
}
