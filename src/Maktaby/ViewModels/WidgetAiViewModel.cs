using CommunityToolkit.Mvvm.ComponentModel;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Settings;
using System.Collections.ObjectModel;

namespace Maktaby.ViewModels;

/// <summary>
/// State for the AI tab of the web widget editor: connection settings, the conversation shown to
/// the user, and the agent run. The window attaches the tools once the preview control exists.
/// </summary>
public sealed partial class WidgetAiViewModel : ObservableObject
{
    private readonly IWidgetAgent _agent;
    private readonly IAiKeyStore _keyStore;
    private readonly ISettingsService _settings;
    private WidgetAgentContext? _context;
    private CancellationTokenSource? _cts;

    public WidgetAiViewModel(IWidgetAgent agent, IAiKeyStore keyStore, ISettingsService settings)
    {
        _agent = agent;
        _keyStore = keyStore;
        _settings = settings;
        Endpoint = settings.UserSettings.AiEndpoint ?? "";
        Model = settings.UserSettings.AiModel ?? "";
        Prompt = "";
        Status = "Preview feature - review every change before saving.";
        KeyHint = "";
        UpdateKeyHint();
    }

    /// <summary>Conversation as displayed; the agent's own history lives in the context.</summary>
    public ObservableCollection<WidgetAiEntry> Messages { get; } = new();

    /// <summary>Captures the live preview, refreshing it first. Set by the editor window.</summary>
    public Func<Task<PreviewCapture>>? PreviewProvider { get; set; }

    [ObservableProperty]
    public partial string Endpoint { get; set; }

    [ObservableProperty]
    public partial string Model { get; set; }

    [ObservableProperty]
    public partial string Prompt { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    public partial string KeyHint { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Binds the agent to this editor session (documents, manifest, preview).</summary>
    public void AttachTools(IWidgetAgentTools tools, string systemPrompt)
    {
        _context = new WidgetAgentContext
        {
            Provider = BuildProvider(),
            Tools = tools,
            SystemPrompt = systemPrompt,
        };
    }

    public async Task SendAsync()
    {
        string prompt = (Prompt ?? "").Trim();
        if (prompt.Length == 0)
        {
            return;
        }

        if (await RunPromptAsync(prompt, image: null))
        {
            Prompt = "";
        }
    }

    /// <summary>
    /// Refreshes the preview and sends it to the agent: the render issues when there are any,
    /// otherwise a screenshot the model can look at.
    /// </summary>
    public async Task SendPreviewAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (PreviewProvider is null)
        {
            Status = "Preview capture is not available here.";
            return;
        }

        Status = "Reading the preview...";
        PreviewCapture capture;
        try
        {
            capture = await PreviewProvider();
        }
        catch (Exception ex)
        {
            Status = "Preview failed: " + ex.Message;
            return;
        }

        if (capture.Issues.Count > 0)
        {
            await RunPromptAsync(
                "The preview reports these problems - fix them:\n- " + string.Join("\n- ", capture.Issues),
                image: null);
            return;
        }

        if (capture.ImagePng is null)
        {
            await RunPromptAsync("The preview could not be captured. Check the widget and try again.", image: null);
            return;
        }

        await RunPromptAsync(
            "Here is a screenshot of the current widget preview. Check the layout, sizing and centering, and improve them if they look wrong.",
            new AiImage("image/png", Convert.ToBase64String(capture.ImagePng)));
    }

    private async Task<bool> RunPromptAsync(string prompt, AiImage? image)
    {
        if (IsBusy)
        {
            return false;
        }

        if (_context is null)
        {
            Status = "The editor is not ready yet.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Endpoint) || string.IsNullOrWhiteSpace(Model))
        {
            Status = "Set the endpoint and model in Connection first.";
            return false;
        }

        string? key = _keyStore.Read();
        if (string.IsNullOrWhiteSpace(key))
        {
            Status = "Save an API key in Connection first.";
            return false;
        }

        Messages.Add(new WidgetAiEntry("You", image is null ? prompt : prompt + "\n[screenshot attached]"));
        _context.Provider = BuildProvider();

        var userMessage = image is null
            ? AiChatMessage.User(prompt)
            : AiChatMessage.User(prompt, new[] { image });

        IsBusy = true;
        Status = "Thinking...";
        _cts = new CancellationTokenSource();
        try
        {
            var result = await _agent.RunAsync(_context, userMessage, _cts.Token);
            if (!string.IsNullOrWhiteSpace(result.Text))
            {
                Messages.Add(new WidgetAiEntry("Assistant", result.Text));
            }
            Status = result.HitStepLimit ? "Stopped at the step limit." : "Done.";
        }
        catch (OperationCanceledException)
        {
            Status = "Stopped.";
        }
        catch (Exception ex)
        {
            Status = "Error: " + ex.Message;
            Messages.Add(new WidgetAiEntry("Error", ex.Message));
        }
        finally
        {
            if (image is not null)
            {
                // Resending the image on every later turn would be wasteful: the run saw it,
                // the history keeps a text marker instead.
                int index = _context.Messages.IndexOf(userMessage);
                if (index >= 0)
                {
                    _context.Messages[index] = AiChatMessage.User("[preview screenshot was sent]");
                }
            }

            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }

        return true;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
    }

    /// <summary>Persists the endpoint/model and (when supplied) a new API key.</summary>
    public void SaveConnection(string? newApiKey)
    {
        _settings.UserSettings.AiEndpoint = string.IsNullOrWhiteSpace(Endpoint) ? null : Endpoint.Trim();
        _settings.UserSettings.AiModel = string.IsNullOrWhiteSpace(Model) ? null : Model.Trim();
        _settings.Save();

        if (!string.IsNullOrWhiteSpace(newApiKey))
        {
            _keyStore.Write(newApiKey.Trim());
        }

        if (_context is not null)
        {
            _context.Provider = BuildProvider();
        }

        UpdateKeyHint();
        Status = "Connection saved.";
    }

    private AiProviderConfig BuildProvider() => new()
    {
        Endpoint = (Endpoint ?? "").Trim(),
        Model = (Model ?? "").Trim(),
        ApiKey = _keyStore.Read()?.Trim() ?? "",
    };

    private void UpdateKeyHint()
    {
        KeyHint = string.IsNullOrEmpty(_keyStore.Read())
            ? "No API key saved yet."
            : "An API key is saved in Windows Credential Manager. Type a new one to replace it.";
    }
}

/// <summary>One line of the AI conversation shown in the editor's AI tab.</summary>
public sealed class WidgetAiEntry
{
    public WidgetAiEntry(string role, string text)
    {
        Role = role;
        Text = text;
    }

    public string Role { get; }

    public string Text { get; }
}

/// <summary>Result of reading the live preview: render issues, or a PNG when it is healthy.</summary>
public sealed class PreviewCapture
{
    public byte[]? ImagePng { get; init; }

    public IReadOnlyList<string> Issues { get; init; } = Array.Empty<string>();
}
