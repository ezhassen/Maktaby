using Maktaby.ViewModels;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Maktaby.Controls;

/// <summary>
/// The AI chat surface shared by the web and native widget editors: connection settings, the
/// conversation and the prompt. The host owns the <see cref="WidgetAiViewModel"/> (and therefore
/// the tools the agent can call) and hands it over through <see cref="Initialize"/>.
/// </summary>
public partial class WidgetAiPanel : UserControl
{
    private WidgetAiViewModel? _vm;
    private bool _scrollQueued;

    public WidgetAiPanel() => InitializeComponent();

    public void Initialize(WidgetAiViewModel vm)
    {
        Detach();
        _vm = vm;
        DataContext = vm;
        vm.Messages.CollectionChanged += OnMessagesChanged;
    }

    /// <summary>Stops an in-flight run and drops the collection hook. Call from the host's close.</summary>
    public void Detach()
    {
        if (_vm is null)
        {
            return;
        }

        try { _vm.Messages.CollectionChanged -= OnMessagesChanged; } catch { }
        try { _vm.Stop(); } catch { }
        _vm = null;
        _scrollQueued = false;
    }

    private void AiSend_Click(object sender, RoutedEventArgs e) => _ = _vm?.SendAsync();

    private void AiAttachPreview_Click(object sender, RoutedEventArgs e) => _ = _vm?.AttachPreviewAsync();

    private void AiRemovePreview_Click(object sender, RoutedEventArgs e) => _vm?.ClearAttachedPreview();

    private void AiStop_Click(object sender, RoutedEventArgs e) => _vm?.Stop();

    private void AiSaveConnection_Click(object sender, RoutedEventArgs e)
    {
        _vm?.SaveConnection(AiKeyBox.Password);
        AiKeyBox.Clear();
    }

    private void AiClearChat_Click(object sender, RoutedEventArgs e) => _vm?.ClearConversation();

    private void AiPromptBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+Enter sends; plain Enter stays a newline in the multi-line prompt.
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = _vm?.SendAsync();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_vm is null || _scrollQueued || AiMessagesList.Items.Count == 0)
        {
            return;
        }

        // Never scroll synchronously from inside the notification: ScrollIntoView forces layout
        // while the item generator is still processing this very change, which corrupts its
        // accumulated count when a history is restored (or answers stream in quickly).
        _scrollQueued = true;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _scrollQueued = false;
                try
                {
                    if (_vm is not null && AiMessagesList.Items.Count > 0)
                    {
                        AiMessagesList.ScrollIntoView(AiMessagesList.Items[^1]);
                    }
                }
                catch { }
            }));
        }
        catch
        {
            _scrollQueued = false;
        }
    }
}
