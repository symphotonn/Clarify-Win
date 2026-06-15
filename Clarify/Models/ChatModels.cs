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
}

public sealed class ChatSession
{
    public List<ConversationMessage> Messages { get; } = new();

    public IReadOnlyList<ConversationMessage> VisibleMessages =>
        Messages.Where(message => message.Role != ConversationRole.System).ToList();
}
