namespace Clarify.Windows.Models;

public enum CompletionStopReason
{
    Stop,
    Length,
    DoneMarker,
    Fallback,
    Unknown
}

public abstract record StreamEvent;

public sealed record DeltaEvent(string Text) : StreamEvent;

public sealed record DoneEvent(CompletionStopReason Reason) : StreamEvent;

public sealed record ErrorEvent(string Message) : StreamEvent;
