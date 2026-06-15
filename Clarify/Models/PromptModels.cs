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
    Empty
}
