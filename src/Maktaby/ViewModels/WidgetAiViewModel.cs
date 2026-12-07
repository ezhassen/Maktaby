using CommunityToolkit.Mvvm.ComponentModel;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Localization;
using Maktaby.Settings;
using System.Collections.ObjectModel;
using System.Text;

namespace Maktaby.ViewModels;

/// <summary>
/// State for the AI tab of the widget editors: connection settings, the conversation shown to
/// the user, and the agent run. The window attaches the tools once the preview control exists.
/// </summary>
public sealed partial class WidgetAiViewModel : ObservableObject
{
    private readonly IWidgetAgent _agent;
    private readonly IAiKeyStore _keyStore;
    private readonly ISettingsService _settings;
    private readonly IAiConversationStore _conversations;
    private readonly IDispatcher _dispatcher;
    private WidgetAgentContext? _context;
    private CancellationTokenSource? _cts;
    private string? _conversationKey;

    // Streaming deltas arrive on the provider's thread. They are coalesced here and flushed
    // through the dispatcher, because Messages is bound to a WPF ListBox: mutating it (or raising
    // PropertyChanged) off the UI thread corrupts the item generator during layout.
    private readonly object _streamGate = new();
    private readonly StringBuilder _pendingStreamText = new();
    private WidgetAiEntry? _streamingEntry;
    private bool _streamFlushQueued;
    private int _streamGeneration;

    public WidgetAiViewModel(IWidgetAgent agent, IAiKeyStore keyStore, ISettingsService settings, IAiConversationStore conversations, IDispatcher dispatcher)
    {
        _agent = agent;
        _keyStore = keyStore;
        _settings = settings;
        _conversations = conversations;
        _dispatcher = dispatcher;
        Endpoint = settings.UserSettings.AiEndpoint ?? "";
        Model = settings.UserSettings.AiModel ?? "";
        Prompt = "";
        Status = Loc.Get("Ai.PreviewHint");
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

    /// <summary>Binds the agent to this editor session (documents, manifest, preview) and
    /// resumes the stored conversation when a key is given.</summary>
    public void AttachTools(IWidgetAgentTools tools, string systemPrompt, string? conversationKey = null)
    {
        _conversationKey = conversationKey;
        _context = new WidgetAgentContext
        {
            Provider = BuildProvider(),
            Tools = tools,
            SystemPrompt = systemPrompt,
        };

        if (string.IsNullOrEmpty(conversationKey))
        {
            return;
        }

        foreach (var message in _conversations.Load(conversationKey))
        {
            _context.Messages.Add(message);
            if (message.Role is AiRole.User or AiRole.Assistant && !string.IsNullOrWhiteSpace(message.Content))
            {
                Messages.Add(new WidgetAiEntry(
                    message.Role == AiRole.User ? Loc.Get("Ai.RoleYou") : Loc.Get("Ai.RoleAssistant"),
                    message.Content));
            }
        }
    }

    /// <summary>Drops the visible and stored conversation for this editor target.</summary>
    public void ClearConversation()
    {
        Messages.Clear();
        _context?.Messages.Clear();
        if (!string.IsNullOrEmpty(_conversationKey))
        {
            _conversations.Clear(_conversationKey);
        }
        Status = Loc.Get("Ai.Cleared");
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
            Status = Loc.Get("Ai.NotAvailable");
            return;
        }

        Status = Loc.Get("Ai.ReadingPreview");
        PreviewCapture capture;
        try
        {
            capture = await PreviewProvider();
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Ai.PreviewFailed", ex.Message);
            return;
        }

        if (capture.Issues.Count > 0)
        {
            await RunPromptAsync(
                Loc.Get("Ai.FixIssues") + "\n- " + string.Join("\n- ", capture.Issues),
                image: null);
            return;
        }

        if (capture.ImagePng is null)
        {
            await RunPromptAsync(Loc.Get("Ai.NoCapture"), image: null);
            return;
        }

        await RunPromptAsync(
            Loc.Get("Ai.ScreenshotPrompt"),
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
            Status = Loc.Get("Ai.NotReady");
            return false;
        }

        if (string.IsNullOrWhiteSpace(Endpoint) || string.IsNullOrWhiteSpace(Model))
        {
            Status = Loc.Get("Ai.NeedConnection");
            return false;
        }

        string? key = _keyStore.Read();
        if (string.IsNullOrWhiteSpace(key))
        {
            Status = Loc.Get("Ai.NeedKey");
            return false;
        }

        Messages.Add(new WidgetAiEntry(
            Loc.Get("Ai.RoleYou"),
            image is null ? prompt : prompt + "\n" + Loc.Get("Ai.ScreenshotAttached")));
        _context.Provider = BuildProvider();

        var userMessage = image is null
            ? AiChatMessage.User(prompt)
            : AiChatMessage.User(prompt, new[] { image });

        IsBusy = true;
        Status = Loc.Get("Ai.Thinking");
        _cts = new CancellationTokenSource();
        ResetStreamingState();
        _context.OnTextDelta = AppendStreamingDelta;
        try
        {
            var result = await _agent.RunAsync(_context, userMessage, _cts.Token);
            FlushStreamingDelta();
            // Streamed text is already on screen; add the final answer only when nothing streamed.
            bool streamed;
            lock (_streamGate)
            {
                streamed = _streamingEntry is not null;
            }
            if (!streamed && !string.IsNullOrWhiteSpace(result.Text))
            {
                Messages.Add(new WidgetAiEntry(Loc.Get("Ai.RoleAssistant"), result.Text));
            }
            Status = result.HitStepLimit ? Loc.Get("Ai.StepLimit") : Loc.Get("Ai.Done");
        }
        catch (OperationCanceledException)
        {
            Status = Loc.Get("Ai.Stopped");
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Ai.Failed", ex.Message);
            Messages.Add(new WidgetAiEntry(Loc.Get("Ai.RoleError"), ex.Message));
        }
        finally
        {
            _context.OnTextDelta = null;
            FlushStreamingDelta();

            if (image is not null)
            {
                // Resending the image on every later turn would be wasteful: the run saw it,
                // the history keeps a text marker instead.
                int index = _context.Messages.IndexOf(userMessage);
                if (index >= 0)
                {
                    _context.Messages[index] = AiChatMessage.User(Loc.Get("Ai.ScreenshotMarker"));
                }
            }

            if (!string.IsNullOrEmpty(_conversationKey))
            {
                _conversations.Save(_conversationKey, _context.Messages);
            }

            ResetStreamingState();
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }

        return true;
    }

    /// <summary>Provider callback: may run on any thread, so it only buffers text and schedules
    /// one dispatcher flush. The bound collection is never touched here.</summary>
    private void AppendStreamingDelta(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        int generation;
        lock (_streamGate)
        {
            generation = _streamGeneration;
            _pendingStreamText.Append(text);
            if (_streamFlushQueued)
            {
                return;
            }
            _streamFlushQueued = true;
        }

        _dispatcher.BeginInvoke(() => FlushStreamingDelta(generation));
    }

    private void FlushStreamingDelta(int? generation = null)
    {
        string text;
        lock (_streamGate)
        {
            if (generation is not null && generation.Value != _streamGeneration)
            {
                return;
            }

            _streamFlushQueued = false;
            if (_pendingStreamText.Length == 0)
            {
                return;
            }

            text = _pendingStreamText.ToString();
            _pendingStreamText.Clear();
        }

        if (_streamingEntry is null)
        {
            _streamingEntry = new WidgetAiEntry(Loc.Get("Ai.RoleAssistant"), "");
            Messages.Add(_streamingEntry);
        }
        _streamingEntry.Text += text;
    }

    private void ResetStreamingState()
    {
        lock (_streamGate)
        {
            // Invalidates any flush still queued for the run that just ended.
            _streamGeneration++;
            _pendingStreamText.Clear();
            _streamFlushQueued = false;
            _streamingEntry = null;
        }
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
        Status = Loc.Get("Ai.ConnectionSaved");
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
            ? Loc.Get("Ai.KeyNone")
            : Loc.Get("Ai.KeySaved");
    }
}

/// <summary>One line of the AI conversation shown in the editor's AI tab. Text is mutable so a
/// streamed answer can grow in place.</summary>
public sealed class WidgetAiEntry : System.ComponentModel.INotifyPropertyChanged
{
    private string _text;

    public WidgetAiEntry(string role, string text)
    {
        Role = role;
        _text = text;
    }

    public string Role { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Result of reading the live preview: render issues, or a PNG when it is healthy.</summary>
public sealed class PreviewCapture
{
    public byte[]? ImagePng { get; init; }

    public IReadOnlyList<string> Issues { get; init; } = Array.Empty<string>();
}
