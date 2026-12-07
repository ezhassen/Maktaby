using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Maktaby.Core.Services;

/// <summary>
/// Chat provider for any OpenAI-compatible endpoint (<c>POST {base}/chat/completions</c> with
/// function tools). One implementation serves OpenAI, gateways, OpenRouter, Ollama and LM Studio -
/// the endpoint and model are user settings, so there is no vendor SDK and no new package.
/// </summary>
public sealed class OpenAiCompatibleChatProvider : IAiChatProvider
{
    private static readonly HttpClient s_http = new() { Timeout = TimeSpan.FromMinutes(2) };

    public async Task<AiChatMessage> CompleteAsync(
        AiProviderConfig config,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition> tools,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.Endpoint))
        {
            throw new InvalidOperationException("AI endpoint is not configured.");
        }

        if (string.IsNullOrWhiteSpace(config.Model))
        {
            throw new InvalidOperationException("AI model is not configured.");
        }

        var body = BuildRequestBody(config, messages, tools);
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl(config.Endpoint));
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        }

        using var response = await s_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        string payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"AI request failed ({(int)response.StatusCode} {response.ReasonPhrase}): {Truncate(payload, 600)}");
        }

        return ParseResponse(payload);
    }

    /// <summary>Accepts a base URL or a full completions URL; never doubles the suffix.</summary>
    private static string BuildUrl(string endpoint)
    {
        string trimmed = endpoint.Trim().TrimEnd('/');
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + "/chat/completions";
    }

    private static JsonObject BuildRequestBody(
        AiProviderConfig config,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition> tools)
    {
        var messageArray = new JsonArray();
        foreach (var message in messages)
        {
            var obj = new JsonObject { ["role"] = RoleName(message.Role) };
            if (message.Role == AiRole.Tool)
            {
                obj["content"] = message.Content;
                obj["tool_call_id"] = message.ToolCallId;
            }
            else if (message.Role == AiRole.Assistant && message.ToolCalls is { Count: > 0 })
            {
                // Strict gateways reject "" on a tool-call turn; null is the documented shape.
                obj["content"] = string.IsNullOrEmpty(message.Content) ? null : message.Content;
                var calls = new JsonArray();
                foreach (var call in message.ToolCalls)
                {
                    calls.Add(new JsonObject
                    {
                        ["id"] = call.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = call.ArgumentsJson,
                        },
                    });
                }
                obj["tool_calls"] = calls;
            }
            else if (message.Role == AiRole.User && message.Images is { Count: > 0 })
            {
                // OpenAI vision shape: content is an array of text/image parts.
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(message.Content))
                {
                    parts.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
                }
                foreach (var image in message.Images)
                {
                    parts.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = $"data:{image.MediaType};base64,{image.Base64Data}",
                        },
                    });
                }
                obj["content"] = parts;
            }
            else
            {
                obj["content"] = message.Content;
            }
            messageArray.Add(obj);
        }

        var body = new JsonObject
        {
            ["model"] = config.Model.Trim(),
            ["messages"] = messageArray,
        };

        if (tools.Count > 0)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                JsonNode? parameters = null;
                try { parameters = JsonNode.Parse(tool.ParametersJson); } catch { }
                toolArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = parameters ?? new JsonObject { ["type"] = "object" },
                    },
                });
            }
            body["tools"] = toolArray;
            body["tool_choice"] = "auto";
        }

        return body;
    }

    private static AiChatMessage ParseResponse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0
                || !choices[0].TryGetProperty("message", out var message))
            {
                throw new InvalidOperationException("AI response has no message: " + Truncate(payload, 600));
            }

            string content = message.TryGetProperty("content", out var contentElement)
                && contentElement.ValueKind == JsonValueKind.String
                    ? contentElement.GetString() ?? ""
                    : "";

            List<AiToolCall>? calls = null;
            if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
            {
                foreach (var call in toolCalls.EnumerateArray())
                {
                    if (!call.TryGetProperty("function", out var function))
                    {
                        continue;
                    }
                    calls ??= new List<AiToolCall>();
                    calls.Add(new AiToolCall
                    {
                        Id = call.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                        Name = function.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                        ArgumentsJson = function.TryGetProperty("arguments", out var args) ? args.GetString() ?? "{}" : "{}",
                    });
                }
            }

            return AiChatMessage.Assistant(content, calls);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("AI response is not valid JSON: " + Truncate(payload, 600));
        }
    }

    private static string RoleName(AiRole role) => role switch
    {
        AiRole.System => "system",
        AiRole.User => "user",
        AiRole.Assistant => "assistant",
        AiRole.Tool => "tool",
        _ => "user",
    };

    private static string Truncate(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
}
