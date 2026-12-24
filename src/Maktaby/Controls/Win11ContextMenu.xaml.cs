using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maktaby.Controls;

/// <summary>One row/action-button group of the custom Win11-style context menu.</summary>
public sealed class Win11MenuNode
{
    public bool IsSeparator { get; set; }
    public string Header { get; set; } = string.Empty;
    public string? Glyph { get; set; }
    public string? Shortcut { get; set; }
    public Action? Action { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Bold { get; set; }
    public bool Checkable { get; set; }
    public bool Checked { get; set; }
    public bool DisposeResourcesBeforeAction { get; set; }
    public List<Win11ActionButton>? Actions { get; set; }
    public List<Win11MenuNode> Children { get; } = new();
}

/// <summary>One icon-only button in the top action row.</summary>
public sealed class Win11ActionButton
{
    public string Glyph { get; set; } = string.Empty;
    public string ToolTip { get; set; } = string.Empty;
    public Action? Action { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Win11-style context menu control: rounded flyout, icon column, hover highlights, submenu
/// popups, check marks, top icon action row and the "Show more options" footer. All entries are
/// built on demand by the caller; native COM resources can be attached and are disposed on close
/// after any pending native command has been invoked.
/// </summary>
public partial class Win11ContextMenu : ContextMenu
{
    private readonly FontFamily _iconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private Action? _pendingAction;
    private bool _disposeResourcesBeforeAction;
    private IDisposable? _resources;
    private Action? _onClosed;

    public Win11ContextMenu()
    {
        InitializeComponent();
        Opened += OnOpenedInternal;
        Closed += OnClosedInternal;
    }

    public void SetContent(IEnumerable<Win11MenuNode> nodes, IDisposable? resources = null, Action? onClosed = null)
    {
        Items.Clear();
        _pendingAction = null;
        _disposeResourcesBeforeAction = false;
        _resources = resources;
        _onClosed = onClosed;

        foreach (var node in nodes)
        {
            var item = BuildNode(node);
            if (item is not null)
            {
                Items.Add(item);
            }
        }
    }

    public void ShowAt(FrameworkElement placementTarget)
    {
        PlacementTarget = placementTarget;
        Placement = PlacementMode.MousePoint;
        IsOpen = true;
    }

    private Control? BuildNode(Win11MenuNode node)
    {
        if (node.IsSeparator)
        {
            return new Separator();
        }

        if (node.Actions is { Count: > 0 } actions)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(4, 2, 4, 2),
            };
            foreach (var action in actions)
            {
                var button = new Button
                {
                    Style = (Style)FindResource("Win11IconButtonStyle"),
                    Content = CreateGlyph(action.Glyph),
                    ToolTip = action.ToolTip,
                    IsEnabled = action.Enabled,
                };
                var captured = action;
                button.Click += (_, e) =>
                {
                    e.Handled = true;
                    QueueAndClose(captured.Action, disposeFirst: false);
                };
                panel.Children.Add(button);
            }

            var row = new MenuItem
            {
                Header = panel,
                Style = (Style)FindResource("Win11ActionRowStyle"),
                StaysOpenOnClick = true,
            };
            return row;
        }

        var menuItem = new MenuItem
        {
            Header = node.Header,
            Style = (Style)FindResource("Win11MenuItemStyle"),
            IsEnabled = node.Enabled,
            InputGestureText = node.Shortcut ?? string.Empty,
        };

        if (!string.IsNullOrEmpty(node.Glyph))
        {
            menuItem.Icon = CreateGlyph(node.Glyph);
        }

        if (node.Bold)
        {
            menuItem.FontWeight = FontWeights.SemiBold;
        }

        if (node.Checkable || node.Checked)
        {
            menuItem.IsCheckable = true;
            menuItem.IsChecked = node.Checked;
        }

        if (node.Children.Count > 0)
        {
            foreach (var child in node.Children)
            {
                var childItem = BuildNode(child);
                if (childItem is not null)
                {
                    menuItem.Items.Add(childItem);
                }
            }
        }
        else if (node.Action is not null)
        {
            var action = node.Action;
            bool disposeFirst = node.DisposeResourcesBeforeAction;
            menuItem.Click += (_, _) => QueueAndClose(action, disposeFirst);
        }

        return menuItem;
    }

    private TextBlock CreateGlyph(string? glyph)
        => new()
        {
            Text = glyph ?? "\uE8B7",
            FontFamily = _iconFont,
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

    private void QueueAndClose(Action? action, bool disposeFirst)
    {
        _pendingAction = action;
        _disposeResourcesBeforeAction = disposeFirst;
        IsOpen = false;
    }

    private void OnOpenedInternal(object sender, RoutedEventArgs e)
    {
        try
        {
            MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 16);
        }
        catch
        {
            MaxHeight = 600;
        }
    }

    private void OnClosedInternal(object? sender, RoutedEventArgs e)
    {
        var action = _pendingAction;
        _pendingAction = null;
        bool disposeFirst = _disposeResourcesBeforeAction;
        _disposeResourcesBeforeAction = false;
        var resources = _resources;
        _resources = null;
        var callback = _onClosed;
        _onClosed = null;

        try
        {
            if (disposeFirst)
            {
                try { resources?.Dispose(); } catch { }
                if (action is not null)
                {
                    Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
                }
            }
            else
            {
                try
                {
                    action?.Invoke();
                }
                catch
                {
                    // A shell action failure must never leave the menu resources leaked.
                }
                finally
                {
                    try { resources?.Dispose(); } catch { }
                }
            }
        }
        finally
        {
            try { callback?.Invoke(); } catch { }
        }
    }
}
