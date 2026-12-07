using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Core.Services;
using Maktaby.Helpers;
using Maktaby.Shared.Interfaces;
using Maktaby.ViewModels;
using Maktaby.WidgetSdk;
using Maktaby.WPFServices;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Maktaby.Views;

/// <summary>
/// In-app editor for native (C#/WPF) widgets: manifest fields, source tabs, AI assistant, and a
/// preview that only runs after explicit consent. Works on a throwaway draft folder; Save writes
/// the widget into <c>UserWidgets</c> through <see cref="INativeWidgetService"/> and Cancel
/// deletes the draft.
/// </summary>
public partial class NativeWidgetEditorWindow : AppWindows.AppFluentWindow, INativeWidgetEditSession
{
    private static readonly JsonSerializerOptions s_manifestJson = new() { WriteIndented = true };
    private static readonly UTF8Encoding s_utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string DefaultSourceTemplate = """
        using Maktaby.WidgetSdk;

        public sealed class MyWidget : NativeWidgetControl
        {
            public MyWidget()
            {
                Content = new TextBlock
                {
                    Text = "Hello native widget",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
        }
        """;

    private readonly INativeWidgetService _native;
    private readonly IDialogService _dialogs;
    private readonly WidgetAiViewModel _ai;
    private readonly string _draftFolder;
    private readonly string? _originalSlug;
    private readonly bool _isNew;
    private readonly string _previewSlug = "widget_preview";
    private readonly Dictionary<string, TextEditor> _editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly NativePreviewSession _previewSession;
    private NativeWidgetManifest _manifest = new();
    private bool _closed;

    /// <summary>One compile at a time: the AI tool and a user click can overlap, and two writers
    /// on the same cached plugin.dll would corrupt it.</summary>
    private readonly SemaphoreSlim _compileGate = new(1, 1);

    /// <summary>Parameterless for the VS/Blend designer (delegates to new-widget mode).</summary>
    public NativeWidgetEditorWindow() : this(null, true)
    {
    }

    public NativeWidgetEditorWindow(string? slug, bool isNew)
    {
        InitializeComponent();
        Localization.Loc.ApplyTo(this);
        _originalSlug = slug;
        _isNew = isNew;
        _draftFolder = Path.Combine(SettingsService.AppDataDir, "WidgetDrafts", Guid.NewGuid().ToString("N"));

        if (HelperUI.IsInDesignMode)
        {
            _native = null!;
            _dialogs = null!;
            _ai = null!;
            _previewSession = null!;
            return;
        }

        _native = App.Services.GetRequiredService<INativeWidgetService>();
        _dialogs = App.Services.GetRequiredService<IDialogService>();
        _ai = new WidgetAiViewModel(
            App.Services.GetRequiredService<IWidgetAgent>(),
            App.Services.GetRequiredService<IAiKeyStore>(),
            App.Services.GetRequiredService<ISettingsService>(),
            App.Services.GetRequiredService<IAiConversationStore>(),
            App.Services.GetRequiredService<IDispatcher>());

        Directory.CreateDirectory(_draftFolder);
        _previewSession = new NativePreviewSession(_draftFolder);
        _previewSession.Exited += OnPreviewProcessExited;
        try
        {
            LoadDraft();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Native widget", MessageBoxButton.OK, MessageBoxImage.Error);
            Dispatcher.BeginInvoke(new Action(Close));
            return;
        }

        AiPanel.Initialize(_ai);
        _ai.AttachTools(
            new NativeWidgetAgentTools(this),
            NativeWidgetAgentTools.BuildSystemPrompt(),
            string.IsNullOrWhiteSpace(_originalSlug) ? null : "native:" + _originalSlug);
        _ai.PreviewProvider = CapturePreviewForAgentAsync;
        StorageText.Text = Localization.Loc.Get("NativeEditor.Storage", Path.Combine(SettingsService.AppDataDir, "UserWidgets"));
    }

    /// <summary>
    /// Compiles first (and hands the agent the errors when it fails), then captures the running
    /// preview. It never starts the preview itself: running widget code stays a consented action.
    /// </summary>
    private async Task<PreviewCapture> CapturePreviewForAgentAsync()
    {
        string result = await CompileAsync();
        if (!result.StartsWith("Compile succeeded", StringComparison.Ordinal))
        {
            return new PreviewCapture { Issues = new[] { result } };
        }

        if (!_previewSession.IsRunning)
        {
            return new PreviewCapture { Issues = new[] { "The preview is not running. Click Run preview first, then send it." } };
        }

        try
        {
            var png = _previewSession.CapturePng();
            return png is null
                ? new PreviewCapture { Issues = new[] { "The preview window could not be captured yet. Wait for it to appear and try again." } }
                : new PreviewCapture { ImagePng = png };
        }
        catch (Exception ex)
        {
            return new PreviewCapture { Issues = new[] { "The preview could not be captured: " + ex.Message } };
        }
    }

    private void LoadDraft()
    {
        if (_isNew)
        {
            _manifest = new NativeWidgetManifest { Name = "", Width = 300, Height = 220, SupportsTheme = true };
            AddEditor("Widget.cs", DefaultSourceTemplate);
            Title = Localization.Loc.Get("NativeEditor.NewTitle");
        }
        else
        {
            var info = _native.TryGetWidget(_originalSlug!, NativeWidgetSource.User)
                       ?? throw new InvalidOperationException($"Widget '{_originalSlug}' was not found.");

            _manifest = info.Manifest;
            var sources = Directory.EnumerateFiles(info.FolderPath, "*.cs", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (sources.Count == 0)
            {
                throw new InvalidOperationException("This widget ships only a compiled assembly; there are no sources to edit.");
            }

            foreach (var source in sources)
            {
                AddEditor(Path.GetFileName(source), File.ReadAllText(source));
            }

            CopySupportFiles(info);
            NameBox.IsEnabled = false; // the folder is the widget identity; renaming would orphan placements
            Title = Localization.Loc.Get("NativeEditor.EditTitle", info.Slug);
        }

        ApplyManifestToFields(_manifest);
        SaveManifestToDraft();
    }

    /// <summary>Brings XAML, third-party DLLs, langs and the thumbnail into the draft so it
    /// compiles and previews like the saved folder. Build outputs of the widget are skipped.</summary>
    private void CopySupportFiles(NativeWidgetInfo info)
    {
        foreach (var file in Directory.EnumerateFiles(info.FolderPath, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, WidgetFolder.NativeManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(name, "plugin.dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, info.Manifest.Assembly, StringComparison.OrdinalIgnoreCase)) continue;
            }
            File.Copy(file, Path.Combine(_draftFolder, name), overwrite: true);
        }

        var langs = Path.Combine(info.FolderPath, "langs");
        if (Directory.Exists(langs))
        {
            Directory.CreateDirectory(Path.Combine(_draftFolder, "langs"));
            foreach (var file in Directory.EnumerateFiles(langs))
            {
                File.Copy(file, Path.Combine(_draftFolder, "langs", Path.GetFileName(file)), overwrite: true);
            }
        }
    }

    private TabItem AddEditor(string fileName, string text)
    {
        var editor = new TextEditor
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            ShowLineNumbers = true,
            WordWrap = false,
            Padding = new Thickness(6, 4, 6, 4),
            SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#"),
            Text = text,
        };

        try
        {
            editor.Background = (Brush)FindResource("CardBackgroundFillColorDefaultBrush");
            editor.Foreground = (Brush)FindResource("TextFillColorPrimaryBrush");
            editor.LineNumbersForeground = (Brush)FindResource("TextFillColorTertiaryBrush");
        }
        catch { }

        var tab = new TabItem { Header = fileName, Content = editor };
        // Source tabs go before the AI tab, which is declared in XAML.
        EditorTabs.Items.Insert(EditorTabs.Items.Count - 1, tab);
        _editors[fileName] = editor;
        if (EditorTabs.SelectedIndex < 0)
        {
            EditorTabs.SelectedIndex = 0;
        }
        return tab;
    }

    private NativeWidgetManifest BuildManifest()
    {
        double.TryParse(WidthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double width);
        double.TryParse(HeightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double height);
        return new NativeWidgetManifest
        {
            Name = (NameBox.Text ?? "").Trim(),
            Author = _manifest.Author ?? "",
            Description = (DescBox.Text ?? "").Trim(),
            Version = string.IsNullOrWhiteSpace(VersionBox.Text) ? "1.0" : VersionBox.Text.Trim(),
            Width = width > 0 ? width : 300,
            Height = height > 0 ? height : 220,
            Resizable = ResizableBox.IsChecked == true,
            SupportsTheme = SupportsThemeBox.IsChecked == true,
            ShowTitleBar = ShowTitleBarBox.IsChecked == true,
            // Carried over, not editable here: they describe the widget's files, not its UI.
            Type = _manifest.Type,
            Thumbnail = _manifest.Thumbnail,
            AutoTheme = _manifest.AutoTheme,
        };
    }

    private void ApplyManifestToFields(NativeWidgetManifest manifest)
    {
        NameBox.Text = manifest.Name ?? "";
        DescBox.Text = manifest.Description ?? "";
        WidthBox.Text = manifest.Width.ToString(CultureInfo.InvariantCulture);
        HeightBox.Text = manifest.Height.ToString(CultureInfo.InvariantCulture);
        VersionBox.Text = manifest.Version ?? "1.0";
        ResizableBox.IsChecked = manifest.Resizable;
        SupportsThemeBox.IsChecked = manifest.SupportsTheme;
        ShowTitleBarBox.IsChecked = manifest.ShowTitleBar;
    }

    private void SaveManifestToDraft()
    {
        File.WriteAllText(
            Path.Combine(_draftFolder, WidgetFolder.NativeManifestFileName),
            JsonSerializer.Serialize(BuildManifest(), s_manifestJson),
            s_utf8NoBom);
    }

    private void WriteDraftFiles()
    {
        Directory.CreateDirectory(_draftFolder);
        SaveManifestToDraft();
        foreach (var (name, editor) in _editors)
        {
            File.WriteAllText(Path.Combine(_draftFolder, name), editor.Text, s_utf8NoBom);
        }
    }

    private NativeWidgetInfo PreviewInfo() => new(
        _previewSlug, NativeWidgetSource.User, _draftFolder, BuildManifest(), null, null);

    /// <summary>Compiles the draft through the same service pipeline a real widget uses. Never
    /// executes anything.</summary>
    public async Task<string> CompileAsync()
    {
        await _compileGate.WaitAsync();
        try
        {
            WriteDraftFiles();

            // Build the info on the UI thread: it reads the manifest TextBoxes, which only the
            // UI thread may touch. The record itself is plain data, safe to compile off-thread.
            var info = PreviewInfo();
            try
            {
                await Task.Run(() => _native.GetAssemblyPath(info));
                return "Compile succeeded.";
            }
            catch (NativeWidgetLoadException ex)
            {
                return "Compile failed:\n" + ex.Reason;
            }
            catch (Exception ex)
            {
                return "Compile failed:\n" + ex.Message;
            }
        }
        finally
        {
            _compileGate.Release();
        }
    }

    // ---- editor actions -----------------------------------------------------------------

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticsText.Text = Localization.Loc.Get("NativeEditor.Compiling");
        DiagnosticsText.Text = await CompileAsync();
    }

    private async void RunPreview_Click(object sender, RoutedEventArgs e)
    {
        string result = await CompileAsync();
        DiagnosticsText.Text = result;
        if (!result.StartsWith("Compile succeeded", StringComparison.Ordinal))
        {
            return;
        }

        bool consented = await _dialogs.ShowConfirmDangerAsync(
            Localization.Loc.Get("NativeEditor.ConsentBody"),
            Localization.Loc.Get("NativeEditor.ConsentTitle"),
            Localization.Loc.Get("NativeEditor.ConsentRun"));
        if (!consented)
        {
            return;
        }

        try
        {
            // Runs in a separate process: a hung or crashing plugin cannot take the app down,
            // and the process is killed when the editor closes or the preview is restarted.
            _previewSession.Start(PreviewTheme());
            DiagnosticsText.Text = Localization.Loc.Get("NativeEditor.PreviewRunning");
        }
        catch (Exception ex)
        {
            DiagnosticsText.Text = Localization.Loc.Get("NativeEditor.PreviewFailed") + "\n" + ex.Message;
        }
    }

    private void OnPreviewProcessExited(string? error)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            DiagnosticsText.Text = Localization.Loc.Get("NativeEditor.PreviewFailed") + "\n" + error;
        }
    }

    private static string PreviewTheme()
    {
        try
        {
            return ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Light ? "light" : "dark";
        }
        catch
        {
            return "dark";
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        string? nameError = WidgetSlugRules.Validate(NameBox.Text, _isNew ? s => _native.WidgetExists(s) : null);
        if (nameError is not null)
        {
            await _dialogs.ShowMessageAsync(nameError, "Native widget");
            try { NameBox.Focus(); } catch { }
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            string result = await CompileAsync();
            DiagnosticsText.Text = result;
            if (!result.StartsWith("Compile succeeded", StringComparison.Ordinal))
            {
                await _dialogs.ShowMessageAsync(Localization.Loc.Get("NativeEditor.FixErrorsBeforeSaving"), "Native widget");
                return;
            }

            WriteDraftFiles();
            var manifest = BuildManifest();
            string manifestJson = JsonSerializer.Serialize(manifest, s_manifestJson);
            var sources = _editors.ToDictionary(kv => kv.Key, kv => kv.Value.Text, StringComparer.OrdinalIgnoreCase);

            string savedSlug;
            if (_isNew)
            {
                savedSlug = _native.CreateUserWidget(manifest.Name, manifestJson, sources);
            }
            else
            {
                savedSlug = _originalSlug!;
                _native.UpdateUserWidget(savedSlug, manifestJson, sources);
            }

            var info = _native.TryGetWidget(savedSlug, NativeWidgetSource.User);
            if (info is not null)
            {
                bool trust = await _dialogs.ShowConfirmDangerAsync(
                    Localization.Loc.Get("NativeEditor.TrustBody", savedSlug),
                    Localization.Loc.Get("NativeEditor.TrustTitle"),
                    Localization.Loc.Get("NativeEditor.Trust"));
                if (trust)
                {
                    _native.Trust(info);
                    try
                    {
                        await _native.GenerateThumbnailAsync(info, (int)manifest.Width, (int)manifest.Height, force: true);
                    }
                    catch { }
                }
            }

            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(ex.Message, "Native widget");
        }
        finally
        {
            if (!_closed)
            {
                SaveButton.IsEnabled = true;
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        try { _ai?.Stop(); } catch { }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        try { _previewSession.Dispose(); } catch { }
        try { AiPanel.Detach(); } catch { }
        try
        {
            if (!string.IsNullOrEmpty(_draftFolder) && Directory.Exists(_draftFolder))
            {
                Directory.Delete(_draftFolder, recursive: true);
            }
        }
        catch { }
        base.OnClosed(e);
    }

    // ---- INativeWidgetEditSession -------------------------------------------------------

    public IReadOnlyList<string> SourceFileNames => _editors.Keys.ToList();

    public string ReadManifestJson() => JsonSerializer.Serialize(BuildManifest(), s_manifestJson);

    public string ReadFile(string fileName)
    {
        if (!_editors.TryGetValue(fileName, out var editor))
        {
            throw new InvalidOperationException(
                $"Unknown file '{fileName}'. Available: {string.Join(", ", _editors.Keys)}.");
        }
        return editor.Text;
    }

    public void WriteFile(string fileName, string content)
    {
        fileName = Path.GetFileName(fileName ?? "");
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Source files must be plain .cs file names.");
        }

        if (!_editors.TryGetValue(fileName, out var editor))
        {
            var tab = AddEditor(fileName, "");
            EditorTabs.SelectedItem = tab;
            editor = (TextEditor)tab.Content;
        }
        editor.Text = content;
    }

    public void UpdateManifest(string manifestJson)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Manifest content must be a JSON object.");
        }

        var manifest = BuildManifest();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            switch (property.Name.ToLowerInvariant())
            {
                case "name": manifest.Name = property.Value.GetString() ?? manifest.Name; break;
                case "author": manifest.Author = property.Value.GetString() ?? manifest.Author; break;
                case "description": manifest.Description = property.Value.GetString() ?? manifest.Description; break;
                case "version": manifest.Version = property.Value.GetString() ?? manifest.Version; break;
                case "width": manifest.Width = ReadDouble(property.Value, manifest.Width); break;
                case "height": manifest.Height = ReadDouble(property.Value, manifest.Height); break;
                case "resizable": manifest.Resizable = property.Value.ValueKind == JsonValueKind.True; break;
                case "supportstheme": manifest.SupportsTheme = property.Value.ValueKind == JsonValueKind.True; break;
                case "showtitlebar": manifest.ShowTitleBar = property.Value.ValueKind == JsonValueKind.True; break;
            }
        }

        _manifest = manifest;
        ApplyManifestToFields(manifest);
    }

    private static double ReadDouble(JsonElement element, double fallback)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDouble(out double number) => number,
            JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => fallback,
        };
    }
}
