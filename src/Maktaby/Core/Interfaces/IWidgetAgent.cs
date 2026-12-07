using Maktaby.Core.Models;

namespace Maktaby.Core.Interfaces;

/// <summary>
/// Executes the tools the model asks for during one editor session. Implemented by the UI layer,
/// which owns the widget documents, the manifest fields and the preview control.
/// </summary>
public interface IWidgetAgentTools
{
    IReadOnlyList<AiToolDefinition> Definitions { get; }

    /// <summary>Runs one tool call and returns its result as text for the model.</summary>
    Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken cancellationToken = default);
}

/// <summary>One agent conversation bound to an editor session.</summary>
public sealed class WidgetAgentContext
{
    public required AiProviderConfig Provider { get; set; }

    public required IWidgetAgentTools Tools { get; init; }

    /// <summary>Instructions describing the widget format, the tools and the safety rules.</summary>
    public required string SystemPrompt { get; init; }

    /// <summary>Upper bound on model turns per user prompt (each turn may run several tools).</summary>
    public int MaxSteps { get; init; } = 12;

    /// <summary>Receives each streamed fragment of the assistant's text, for live display.</summary>
    public Action<string>? OnTextDelta { get; set; }

    /// <summary>Full conversation kept across prompts (the system prompt is not stored here).</summary>
    public List<AiChatMessage> Messages { get; } = new();
}

/// <summary>
/// Runs a bounded tool-calling loop: ask the model, execute the tools it requests, feed the results
/// back, repeat until it answers without a tool call.
/// </summary>
public interface IWidgetAgent
{
    Task<WidgetAgentResult> RunAsync(
        WidgetAgentContext context,
        string userPrompt,
        CancellationToken cancellationToken = default);

    /// <summary>Same loop, but the user turn carries content the string form cannot express
    /// (for example a preview screenshot).</summary>
    Task<WidgetAgentResult> RunAsync(
        WidgetAgentContext context,
        AiChatMessage userMessage,
        CancellationToken cancellationToken = default);
}
