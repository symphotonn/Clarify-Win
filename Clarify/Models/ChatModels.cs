using Clarify.Windows.Utilities;

namespace Clarify.Windows.Models;

public enum ConversationRole
{
    System,
    Assistant,
    User
}

public sealed class ConversationMessage : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ConversationRole Role { get; init; }

    private string _content = string.Empty;

    public string Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    /// <summary>Text the user selected and asked about ("Ask about this"); shown above their
    /// question in the bubble. Null for an ordinary message.</summary>
    public string? Quote { get; init; }

    /// <summary>What is sent to the model: the question, preceded by the quoted passage if any.</summary>
    public string RequestContent => string.IsNullOrWhiteSpace(Quote)
        ? Content
        : $"About this passage:\n\"\"\"\n{Quote.Trim()}\n\"\"\"\n\n{Content}";
}

public sealed class ChatSession
{
    public List<ConversationMessage> Messages { get; } = new();

    public IReadOnlyList<ConversationMessage> VisibleMessages =>
        Messages.Where(message => message.Role != ConversationRole.System).ToList();
}
