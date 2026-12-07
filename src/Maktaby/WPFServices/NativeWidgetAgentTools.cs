using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using System.Text;
using System.Text.Json;

namespace Maktaby.WPFServices;

/// <summary>
/// The editor state the native AI tools may see and change. Implemented by the native widget
/// editor; keeps the tools free of window and WPF details.
/// </summary>
public interface INativeWidgetEditSession
{
    /// <summary>C# source file names in the draft.</summary>
    IReadOnlyList<string> SourceFileNames { get; }

    /// <summary>The manifest as JSON, built from the editor fields.</summary>
    string ReadManifestJson();

    string ReadFile(string fileName);

    /// <summary>Replaces a source file's content, creating it (and its editor tab) when the
    /// file name is new. Only <c>.cs</c> file names are accepted.</summary>
    void WriteFile(string fileName, string content);

    /// <summary>Merges the JSON object's known fields into the editor's manifest fields.</summary>
    void UpdateManifest(string manifestJson);

    /// <summary>Compiles the draft and returns a human-readable result (errors included).</summary>
    Task<string> CompileAsync();
}

/// <summary>
/// Tools the AI agent uses while editing a native widget. They only touch the editor's draft
/// folder and can compile it - never run it: a native preview executes full-trust code and stays
/// a manual, consented action in the window.
/// </summary>
public sealed class NativeWidgetAgentTools : IWidgetAgentTools
{
    private static readonly IReadOnlyList<AiToolDefinition> s_definitions = new List<AiToolDefinition>
    {
        new()
        {
            Name = "get_widget_files",
            Description = "Read the manifest and every C# source file in the draft.",
            ParametersJson = """{"type":"object","properties":{}}""",
        },
        new()
        {
            Name = "write_widget_file",
            Description = "Write a C# source file: replaces its content, or creates it when the file name is new. Use 'manifest' to update the manifest with a JSON object instead.",
            ParametersJson = """{"type":"object","properties":{"file":{"type":"string"},"content":{"type":"string"}},"required":["file","content"]}""",
        },
        new()
        {
            Name = "edit_widget_file",
            Description = "Replace text inside one C# source file. By default 'find' must occur exactly once.",
            ParametersJson = """{"type":"object","properties":{"file":{"type":"string"},"find":{"type":"string"},"replace":{"type":"string"},"all":{"type":"boolean"}},"required":["file","find","replace"]}""",
        },
        new()
        {
            Name = "set_manifest",
            Description = "Update manifest fields: name, author, description, version, width, height, resizable, supportsTheme, showTitleBar.",
            ParametersJson = """{"type":"object","properties":{"name":{"type":"string"},"author":{"type":"string"},"description":{"type":"string"},"version":{"type":"string"},"width":{"type":"number"},"height":{"type":"number"},"resizable":{"type":"boolean"},"supportsTheme":{"type":"boolean"},"showTitleBar":{"type":"boolean"}},"additionalProperties":false}""",
        },
        new()
        {
            Name = "compile_widget",
            Description = "Compile the draft and return the diagnostics. Call it after edits and fix every error.",
            ParametersJson = """{"type":"object","properties":{}}""",
        },
    };

    private readonly INativeWidgetEditSession _session;

    public NativeWidgetAgentTools(INativeWidgetEditSession session) => _session = session;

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
                _session.UpdateManifest(root.GetRawText());
                return "Manifest updated.";
            case "compile_widget":
                string compiled = await _session.CompileAsync().ConfigureAwait(true);
                return WithLayoutReview(compiled);
            default:
                throw new InvalidOperationException($"Unknown tool '{name}'.");
        }
    }

    /// <summary>Instructions sent as the agent's system prompt for a native editor session.</summary>
    public static string BuildSystemPrompt()
    {
        return """
            You are the AI assistant inside Maktaby's native widget editor.

            A Maktaby native widget is a C#/WPF plugin compiled with Roslyn and loaded into the app.
            It derives from Maktaby.WidgetSdk.NativeWidgetControl (or implements INativeWidget) and
            builds its visual in code. The manifest (nwidget.json) carries name, author,
            description, version, width, height, resizable, supportsTheme and showTitleBar.

            LAYOUT CONTRACT - this is what makes a widget look right:
            - The host stretches your control to the widget window: the manifest width x height by
              default, and any size when resizable. Never set Width/Height on the control or on the
              root content.
            - Use a Grid as the root layout. Give anything that must scale star rows/columns
              (new GridLength(1, GridUnitType.Star)); use Auto only for intrinsically sized rows
              (a header or display line).
            - Center with HorizontalAlignment/VerticalAlignment = Center on the child, or a star cell.
              Never fake centering with margins.
            - Text: set TextWrapping/TextTrimming and modest FontSize values; a Viewbox is the safe
              way to scale a whole block. Check that nothing clips at the target size and at half of it.
            - Buttons and inputs in a uniform grid stretch by default: use Margin for gaps, not fixed
              Width/Height (a fixed size is fine only for a tiny icon or a ComboBox min width).
            - Prefer simple, flat visuals with generous spacing over dense nested panels.

            THEMING:
            - Override OnApplyTheme(string? theme) and build your brushes there (theme is "dark",
              "light" or the widget's own choice). Never use SystemColors.* - it ignores the app theme.
            - Keep a small palette (background, foreground, secondary text, accent, hover) as fields
              and reassign them in OnApplyTheme.

            MINIMAL ADAPTIVE EXAMPLE:

                using Maktaby.WidgetSdk;

                public sealed class MyWidget : NativeWidgetControl
                {
                    private readonly Border _card = new() { CornerRadius = new CornerRadius(10) };
                    private readonly TextBlock _title = new() { Text = "Title", FontWeight = FontWeights.SemiBold };

                    public MyWidget()
                    {
                        var grid = new Grid { Margin = new Thickness(12) };
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                        Grid.SetRow(_title, 0);
                        grid.Children.Add(_title);
                        var body = new ContentControl
                        {
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        Grid.SetRow(body, 1);
                        grid.Children.Add(body);
                        _card.Child = grid;
                        Content = _card;
                    }

                    protected override void OnApplyTheme(string? theme)
                    {
                        bool dark = theme != "light";
                        _card.Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(245, 245, 245));
                        _title.Foreground = new SolidColorBrush(dark ? Colors.White : Colors.Black);
                    }
                }

            Useful base members: DefineSetting/FindSetting for declared settings, OnApplyTheme and
            ApplyTheme for theming, OnSuspend/OnResume, and the L()/LPlural() localization helpers.
            The implicit usings include System, System.IO, System.Linq, System.Windows,
            System.Windows.Controls, System.Windows.Media and System.Windows.Shapes (so Path is
            ambiguous: alias it when you mean the shape).

            Rules:
            - Use the tools to read and change files; do not paste whole files into the chat.
            - write_widget_file creates a new .cs file when the name is new: keep one widget
              class per file and never declare the same type twice.
            - Keep the widget self-contained: no network, file system, process launch or reflection
              unless the user explicitly asks for it.
            - After every change call compile_widget and fix every reported error and layout hint.
            - The user runs the visual preview manually (it executes the code). Never claim you
              previewed or saved anything.
            - Answer briefly; explain only what the user needs to decide.
            """;
    }

    private string GetWidgetFiles()
    {
        var sb = new StringBuilder();
        sb.AppendLine("MANIFEST (nwidget.json):");
        sb.AppendLine(_session.ReadManifestJson());
        foreach (var name in _session.SourceFileNames)
        {
            sb.AppendLine();
            sb.AppendLine($"--- {name} ---");
            sb.AppendLine(_session.ReadFile(name));
        }
        return sb.ToString();
    }

    private string WriteWidgetFile(string file, string content)
    {
        if (string.Equals(file, "manifest", StringComparison.OrdinalIgnoreCase))
        {
            _session.UpdateManifest(content);
            return "Manifest updated.";
        }

        bool existed = _session.SourceFileNames.Contains(file, StringComparer.OrdinalIgnoreCase);
        _session.WriteFile(file, content);
        return existed
            ? $"Wrote {content?.Length ?? 0} characters to {file}."
            : $"Created {file} with {content?.Length ?? 0} characters.";
    }

    private string EditWidgetFile(string file, string find, string replace, bool all)
    {
        if (string.IsNullOrEmpty(find))
        {
            throw new InvalidOperationException("'find' must not be empty.");
        }

        string text = _session.ReadFile(file);
        int first = text.IndexOf(find, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new InvalidOperationException($"'{find}' was not found in {file}.");
        }

        if (all)
        {
            int count = CountOccurrences(text, find);
            _session.WriteFile(file, text.Replace(find, replace ?? "", StringComparison.Ordinal));
            return $"Replaced {count} occurrence(s) in {file}.";
        }

        int second = text.IndexOf(find, first + find.Length, StringComparison.Ordinal);
        if (second >= 0)
        {
            throw new InvalidOperationException(
                $"'{find}' occurs more than once in {file}; pass all=true or a longer, unique 'find'.");
        }

        _session.WriteFile(file, text[..first] + (replace ?? "") + text[(first + find.Length)..]);
        return $"Replaced one occurrence in {file}.";
    }

    private static int CountOccurrences(string text, string find)
    {
        int count = 0;
        for (int index = text.IndexOf(find, StringComparison.Ordinal); index >= 0; index = text.IndexOf(find, index + find.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    /// <summary>
    /// Appends a short self-review to a successful compile: the target size plus the layout and
    /// theming smells visible in the source. Deliberately cheap heuristics - hints for the model,
    /// not a validator.
    /// </summary>
    private string WithLayoutReview(string compileResult)
    {
        if (!compileResult.StartsWith("Compile succeeded", StringComparison.Ordinal))
        {
            return compileResult;
        }

        double width = 300, height = 220;
        bool resizable = true;
        try
        {
            using var manifest = JsonDocument.Parse(_session.ReadManifestJson());
            var root = manifest.RootElement;
            if (TryGet(root, "width", out var widthElement) && widthElement.TryGetDouble(out double widthValue)) width = widthValue;
            if (TryGet(root, "height", out var heightElement) && heightElement.TryGetDouble(out double heightValue)) height = heightValue;
            if (TryGet(root, "resizable", out var resizableElement)) resizable = resizableElement.ValueKind != JsonValueKind.False;
        }
        catch { }

        bool anyStar = false, anyViewbox = false, anySystemColors = false;
        foreach (var name in _session.SourceFileNames)
        {
            string text = _session.ReadFile(name);
            anyStar |= text.Contains("GridUnitType.Star", StringComparison.Ordinal);
            anyViewbox |= text.Contains("Viewbox", StringComparison.Ordinal);
            anySystemColors |= text.Contains("SystemColors.", StringComparison.Ordinal);
        }

        var sb = new StringBuilder(compileResult);
        sb.AppendLine();
        sb.AppendLine($"Target size: {width:0}x{height:0}{(resizable ? " (resizable)" : "")}.");
        if (resizable && !anyStar && !anyViewbox)
        {
            sb.AppendLine("- Hint: resizable, but there is no star-sized Grid row/column and no Viewbox, so the layout cannot adapt.");
        }
        if (anySystemColors)
        {
            sb.AppendLine("- Hint: SystemColors brushes ignore the app theme; build your own brushes in OnApplyTheme(theme).");
        }
        sb.AppendLine("- Review before finishing: the root stretches (no fixed root size), scaling parts use star sizing, content is centered where intended, and text cannot clip at the target size.");
        return sb.ToString();
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string Str(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : throw new InvalidOperationException($"Missing string argument '{name}'.");

    private static bool Bool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
