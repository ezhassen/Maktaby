using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Maktaby.Core.Services;

/// <summary>
/// Stores each conversation as one JSON file under a caller-supplied root. Best-effort: an
/// unreadable or corrupt file yields an empty history rather than breaking the editor.
/// </summary>
public sealed class AiConversationStore : IAiConversationStore
{
    /// <summary>Older turns are dropped: the file is a convenience, not an archive, and the
    /// whole history is resent with every request.</summary>
    private const int MaxMessages = 60;

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true };

    private readonly string _root;

    public AiConversationStore(string root) => _root = root;

    public IReadOnlyList<AiChatMessage> Load(string key)
    {
        try
        {
            string path = PathFor(key);
            if (!File.Exists(path)) return Array.Empty<AiChatMessage>();
            var stored = JsonSerializer.Deserialize<List<StoredMessage>>(File.ReadAllText(path, Encoding.UTF8), s_json);
            if (stored is null) return Array.Empty<AiChatMessage>();
            return stored.Select(ToMessage).Where(m => m is not null).Select(m => m!).ToList();
        }
        catch
        {
            return Array.Empty<AiChatMessage>();
        }
    }

    public void Save(string key, IReadOnlyList<AiChatMessage> messages)
    {
        try
        {
            Directory.CreateDirectory(_root);
            // Images are deliberately not persisted (they can be hundreds of KB each and the
            // history already replaces them with a text marker after a run).
            var stored = messages
                .Where(m => m.Images is null or { Count: 0 })
                .TakeLast(MaxMessages)
                .Select(ToStored)
                .ToList();

            // Never start with an orphaned tool result: its assistant tool call was cut off.
            while (stored.Count > 0 && stored[0].Role == nameof(AiRole.Tool))
            {
                stored.RemoveAt(0);
            }

            File.WriteAllText(PathFor(key), JsonSerializer.Serialize(stored, s_json), Encoding.UTF8);
        }
        catch
        {
            // A conversation that cannot be saved must never fail the editor.
        }
    }

    public void Clear(string key)
    {
        try
        {
            string path = PathFor(key);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    private string PathFor(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new(key.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return Path.Combine(_root, safe + ".json");
    }

    private static StoredMessage ToStored(AiChatMessage message) => new()
    {
        Role = message.Role.ToString(),
        Content = message.Content,
        ToolCallId = message.ToolCallId,
        ToolName = message.ToolName,
        ToolCalls = message.ToolCalls?
            .Select(c => new StoredToolCall { Id = c.Id, Name = c.Name, ArgumentsJson = c.ArgumentsJson })
            .ToList(),
    };

    private static AiChatMessage? ToMessage(StoredMessage stored)
    {
        var role = Enum.TryParse<AiRole>(stored.Role, ignoreCase: true, out var parsed) ? parsed : AiRole.User;
        return new AiChatMessage
        {
            Role = role,
            Content = stored.Content ?? "",
            ToolCallId = stored.ToolCallId,
            ToolName = stored.ToolName,
            ToolCalls = stored.ToolCalls?
                .Select(c => new AiToolCall { Id = c.Id, Name = c.Name, ArgumentsJson = c.ArgumentsJson })
                .ToList(),
        };
    }

    private sealed class StoredMessage
    {
        public string Role { get; set; } = nameof(AiRole.User);

        public string Content { get; set; } = "";

        public string? ToolCallId { get; set; }

        public string? ToolName { get; set; }

        public List<StoredToolCall>? ToolCalls { get; set; }
    }

    private sealed class StoredToolCall
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public string ArgumentsJson { get; set; } = "{}";
    }
}
