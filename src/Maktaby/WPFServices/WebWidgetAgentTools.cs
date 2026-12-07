using Maktaby.Controls.ContainersControls;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.ViewModels;
using System.Text.Json;

namespace Maktaby.WPFServices;

/// <summary>
/// Tools the AI agent uses while editing a web widget. They read and rewrite the same in-memory
/// documents the editor shows, and can reload the preview and report its render issues. Nothing
/// here touches the saved widget folder - the window's Save pipeline owns that, so every AI edit
/// stays a draft until the user saves.
/// </summary>
public sealed class WebWidgetAgentTools : IWidgetAgentTools
{
    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = false };

    private static readonly IReadOnlyList<AiToolDefinition> s_definitions = new List<AiToolDefinition>
    {
        new()
        {
            Name = "get_widget_files",
            Description = "Read the current widget HTML, CSS and JavaScript plus the manifest fields.",
            ParametersJson = """{"type":"object","properties":{}}""",
        },
        new()
        {
            Name = "write_widget_file",
            Description = "Replace the entire content of one widget file.",
            ParametersJson = """{"type":"object","properties":{"file":{"type":"string","enum":["html","css","js"]},"content":{"type":"string"}},"required":["file","content"]}""",
        },
        new()
        {
            Name = "edit_widget_file",
            Description = "Replace text inside one widget file. By default 'find' must occur exactly once.",
            ParametersJson = """{"type":"object","properties":{"file":{"type":"string","enum":["html","css","js"]},"find":{"type":"string"},"replace":{"type":"string"},"all":{"type":"boolean","description":"Replace every occurrence of 'find'."}},"required":["file","find","replace"]}""",
        },
        new()
        {
            Name = "set_manifest",
            Description = "Update manifest fields: name, author, description, version, width, height, resizable, allowNetwork, canSwitchTheme.",
            ParametersJson = """{"type":"object","properties":{"name":{"type":"string"},"author":{"type":"string"},"description":{"type":"string"},"version":{"type":"string"},"width":{"type":"integer"},"height":{"type":"integer"},"resizable":{"type":"boolean"},"allowNetwork":{"type":"boolean"},"canSwitchTheme":{"type":["boolean","null"]}},"additionalProperties":false}""",
        },
        new()
        {
            Name = "check_preview",
            Description = "Reload the preview from the current files and report load failures, a dead renderer or uncaught JavaScript errors. Call it after every edit and fix what it reports.",
            ParametersJson = """{"type":"object","properties":{}}""",
        },
    };

    private readonly WidgetDataViewModel _vm;
    private readonly Func<WebWidgetControl?> _preview;
    private readonly Action _refreshPreview;

    public WebWidgetAgentTools(WidgetDataViewModel vm, Func<WebWidgetControl?> preview, Action refreshPreview)
    {
        _vm = vm;
        _preview = preview;
        _refreshPreview = refreshPreview;
    }

    public IReadOnlyList<AiToolDefinition> Definitions => s_definitions;

    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken cancellationToken = default)
    {
        using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = args.RootElement;

        switch (name)
        {
            case "get_widget_files":
                return GetWidgetFiles();
            case "write_widget_file":
                return WriteWidgetFile(Str(root, "file"), Str(root, "content"));
            case "edit_widget_file":
                return EditWidgetFile(Str(root, "file"), Str(root, "find"), Str(root, "replace"), Bool(root, "all"));
            case "set_manifest":
                return SetManifest(root);
            case "check_preview":
                return await CheckPreviewAsync().ConfigureAwait(true);
            default:
                throw new InvalidOperationException($"Unknown tool '{name}'.");
        }
    }

    /// <summary>Instructions sent as the agent's system prompt for this editor session.</summary>
    public static string BuildSystemPrompt(string? slug)
    {
        string target = string.IsNullOrWhiteSpace(slug)
            ? "a new web widget the user is creating"
            : $"the existing web widget '{slug}'";

        return $"""
            You are the AI assistant inside Maktaby's web widget editor, helping with {target}.

            A Maktaby web widget is a self-contained HTML + CSS + JavaScript bundle rendered in
            WebView2 on the user's desktop. It has no build step and no external assets. The editor
            holds three documents (html, css, js) plus manifest fields, and shows a live preview.

            Rules:
            - Use the tools to read and change the files. Do not paste whole files into the chat.
            - After changing anything, call check_preview and fix every issue it reports.
            - Respect the manifest: never fetch from the network (no CDN, fonts, images, fetch/XHR)
              unless allowNetwork is true and the user asked for it. Prefer inline SVG and CSS.
            - Never reference local files (file: URLs) or try to reach the host application.
            - Keep the widget small and dependency-free. body background should stay transparent
              so it sits naturally on the desktop, unless the user wants a panel.
            - The user reviews your edits in the editor and saves manually. Never claim a change
              was saved.
            - Answer briefly; explain only what the user needs to decide.
            """;
    }

    private string GetWidgetFiles()
    {
        return JsonSerializer.Serialize(new
        {
            html = _vm.HtmlText,
            css = _vm.CssText,
            js = _vm.JsText,
            manifest = new
            {
                name = _vm.Name,
                author = _vm.Author,
                description = _vm.Description,
                version = _vm.Version,
                width = _vm.WidthText,
                height = _vm.HeightText,
                resizable = _vm.Resizable,
                allowNetwork = _vm.AllowNetwork,
                canSwitchTheme = _vm.CanSwitchTheme,
            },
        }, s_json);
    }

    private string WriteWidgetFile(string file, string content)
    {
        var document = Document(file);
        document.Text = content ?? "";
        return $"Wrote {document.TextLength} characters to {file}.";
    }

    private string EditWidgetFile(string file, string find, string replace, bool all)
    {
        if (string.IsNullOrEmpty(find))
        {
            throw new InvalidOperationException("'find' must not be empty.");
        }

        var document = Document(file);
        string text = document.Text ?? "";
        int first = text.IndexOf(find, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new InvalidOperationException($"'{find}' was not found in {file}.");
        }

        if (all)
        {
            int count = CountOccurrences(text, find);
            document.Text = text.Replace(find, replace ?? "", StringComparison.Ordinal);
            return $"Replaced {count} occurrence(s) in {file}.";
        }

        int second = text.IndexOf(find, first + find.Length, StringComparison.Ordinal);
        if (second >= 0)
        {
            throw new InvalidOperationException(
                $"'{find}' occurs more than once in {file}; pass all=true or a longer, unique 'find'.");
        }

        document.Replace(first, find.Length, replace ?? "");
        return $"Replaced one occurrence in {file}.";
    }

    private string SetManifest(JsonElement root)
    {
        var changed = new List<string>();
        if (root.TryGetProperty("name", out var name)) { _vm.Name = name.GetString() ?? ""; changed.Add("name"); }
        if (root.TryGetProperty("author", out var author)) { _vm.Author = author.GetString() ?? ""; changed.Add("author"); }
        if (root.TryGetProperty("description", out var description)) { _vm.Description = description.GetString() ?? ""; changed.Add("description"); }
        if (root.TryGetProperty("version", out var version)) { _vm.Version = version.GetString() ?? ""; changed.Add("version"); }
        if (root.TryGetProperty("width", out var width)) { _vm.WidthText = ScalarText(width); changed.Add("width"); }
        if (root.TryGetProperty("height", out var height)) { _vm.HeightText = ScalarText(height); changed.Add("height"); }
        if (root.TryGetProperty("resizable", out var resizable)) { _vm.Resizable = resizable.ValueKind == JsonValueKind.True; changed.Add("resizable"); }
        if (root.TryGetProperty("allowNetwork", out var allowNetwork)) { _vm.AllowNetwork = allowNetwork.ValueKind == JsonValueKind.True; changed.Add("allowNetwork"); }
        if (root.TryGetProperty("canSwitchTheme", out var canSwitchTheme))
        {
            _vm.CanSwitchTheme = canSwitchTheme.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
            changed.Add("canSwitchTheme");
        }

        return changed.Count == 0
            ? "No manifest field changed."
            : "Updated manifest: " + string.Join(", ", changed) + ".";
    }

    private async Task<string> CheckPreviewAsync()
    {
        _refreshPreview();
        var preview = _preview();
        if (preview is null)
        {
            return "Preview is not available yet.";
        }

        bool loaded = await preview.WaitForCurrentLoadAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        IReadOnlyList<string> issues = loaded
            ? preview.GetRenderIssues()
            : new[] { "Preview did not finish loading within 10 seconds." };

        return issues.Count == 0
            ? "Preview loaded with no render issues."
            : "Preview issues:\n- " + string.Join("\n- ", issues);
    }

    private ICSharpCode.AvalonEdit.Document.TextDocument Document(string file) => file switch
    {
        "html" => _vm.HtmlDocument,
        "css" => _vm.CssDocument,
        "js" => _vm.JsDocument,
        _ => throw new InvalidOperationException($"Unknown file '{file}'. Use html, css or js."),
    };

    private static int CountOccurrences(string text, string find)
    {
        int count = 0;
        for (int index = text.IndexOf(find, StringComparison.Ordinal); index >= 0; index = text.IndexOf(find, index + find.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private static string ScalarText(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetInt32().ToString(),
        JsonValueKind.String => element.GetString() ?? "",
        _ => element.ToString(),
    };

    private static string Str(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : throw new InvalidOperationException($"Missing string argument '{name}'.");

    private static bool Bool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
