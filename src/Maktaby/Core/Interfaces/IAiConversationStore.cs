using Maktaby.Core.Models;

namespace Maktaby.Core.Interfaces;

/// <summary>
/// Persists an AI conversation per editor target so reopening a widget resumes the chat.
/// Text and tool history only - images are never stored.
/// </summary>
public interface IAiConversationStore
{
    IReadOnlyList<AiChatMessage> Load(string key);

    void Save(string key, IReadOnlyList<AiChatMessage> messages);

    void Clear(string key);
}
