using Maktaby.ViewModels;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maktaby.Controls;

/// <summary>
/// The AI chat surface shared by the web and native widget editors: connection settings, the
/// conversation and the prompt. The host owns the <see cref="WidgetAiViewModel"/> (and therefore
/// the tools the agent can call) and hands it over through <see cref="Initialize"/>.
/// </summary>
public partial class WidgetAiPanel : UserControl
{
    private WidgetAiViewModel? _vm;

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
    }

    private void AiSend_Click(object sender, RoutedEventArgs e) => _ = _vm?.SendAsync();

    private void AiSendPreview_Click(object sender, RoutedEventArgs e) => _ = _vm?.SendPreviewAsync();

    private void AiStop_Click(object sender, RoutedEventArgs e) => _vm?.Stop();

    private void AiSaveConnection_Click(object sender, RoutedEventArgs e)
    {
        _vm?.SaveConnection(AiKeyBox.Password);
        AiKeyBox.Clear();
    }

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
        try
        {
            if (AiMessagesList.Items.Count > 0)
            {
                AiMessagesList.ScrollIntoView(AiMessagesList.Items[^1]);
            }
        }
        catch { }
    }
}
