namespace Maktaby.Core.Models;

/// <summary>Who produced a chat message.</summary>
public enum AiRole
{
    System,
    User,
    Assistant,
    Tool,
}

/// <summary>One tool invocation requested by the model.</summary>
public sealed class AiToolCall
{
    /// <summary>Provider-assigned id, echoed back on the tool result.</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Raw JSON arguments (a JSON object), as the model produced them.</summary>
    public string ArgumentsJson { get; init; } = "{}";
}

/// <summary>An image attached to a user message (base64 payload, no data-URL prefix).</summary>
public sealed class AiImage
{
    public AiImage(string mediaType, string base64Data)
    {
        MediaType = mediaType;
        Base64Data = base64Data;
    }

    public string MediaType { get; }

    public string Base64Data { get; }
}

/// <summary>One message of an AI conversation, in provider-neutral form.</summary>
public sealed class AiChatMessage
{
    public AiRole Role { get; init; }

    public string Content { get; init; } = "";

    /// <summary>For <see cref="AiRole.User"/>: images sent along with the text.</summary>
    public IReadOnlyList<AiImage>? Images { get; init; }

    /// <summary>For <see cref="AiRole.Tool"/>: the call this is the result of.</summary>
    public string? ToolCallId { get; init; }

    /// <summary>For <see cref="AiRole.Tool"/>: the tool name.</summary>
    public string? ToolName { get; init; }

    /// <summary>For <see cref="AiRole.Assistant"/>: the calls the model wants executed.</summary>
    public IReadOnlyList<AiToolCall>? ToolCalls { get; init; }

    public static AiChatMessage System(string content) => new() { Role = AiRole.System, Content = content };

    public static AiChatMessage User(string content) => new() { Role = AiRole.User, Content = content };

    public static AiChatMessage User(string content, IReadOnlyList<AiImage> images)
        => new() { Role = AiRole.User, Content = content, Images = images };

    public static AiChatMessage Assistant(string content, IReadOnlyList<AiToolCall>? toolCalls = null)
        => new() { Role = AiRole.Assistant, Content = content, ToolCalls = toolCalls };

    public static AiChatMessage ToolResult(AiToolCall call, string content)
        => new() { Role = AiRole.Tool, Content = content, ToolCallId = call.Id, ToolName = call.Name };
}

/// <summary>One function the model may call, described for the provider's tool schema.</summary>
public sealed class AiToolDefinition
{
    public required string Name { get; init; }

    public required string Description { get; init; }

    /// <summary>JSON Schema of the arguments object.</summary>
    public string ParametersJson { get; init; } = """{"type":"object","properties":{}}""";
}

/// <summary>Everything needed to reach one OpenAI-compatible chat endpoint.</summary>
public sealed class AiProviderConfig
{
    /// <summary>Base URL (for example <c>https://api.openai.com/v1</c>) or the full
    /// <c>/chat/completions</c> URL.</summary>
    public string Endpoint { get; init; } = "";

    public string Model { get; init; } = "";

    public string ApiKey { get; init; } = "";
}

/// <summary>What an agent run produced.</summary>
public sealed class WidgetAgentResult
{
    public string Text { get; init; } = "";

    /// <summary>True when the loop stopped because of <see cref="WidgetAgentContext.MaxSteps"/>.</summary>
    public bool HitStepLimit { get; init; }
}
