using Maktaby.Core.Models;

namespace Maktaby.Core.Interfaces;

/// <summary>
/// Sends a conversation (with optional tool definitions) to an AI chat model and returns its reply.
/// Implementations talk to a provider over the network; nothing here touches UI or the widget files.
/// </summary>
public interface IAiChatProvider
{
    Task<AiChatMessage> CompleteAsync(
        AiProviderConfig config,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition> tools,
        CancellationToken cancellationToken = default,
        Action<string>? onTextDelta = null);
}
