using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Appearance;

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
    private bool _focusFirstItemOnOpen;
    private IntPtr _popupHwnd;
    private bool _themeSubscribed;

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

    public void ShowAt(FrameworkElement placementTarget, bool keyboardInvoked = false, bool useElementPlacement = false)
    {
        PlacementTarget = placementTarget;
        // Mouse right-click opens at the pointer. Keyboard invocation (Menu key / Shift+F10)
        // anchors under the focused/selected tile's bottom-left, or at the pointer when no
        // tile is focused.
        Placement = useElementPlacement ? PlacementMode.Bottom : PlacementMode.MousePoint;
        HorizontalOffset = 0;
        VerticalOffset = 0;
        _focusFirstItemOnOpen = keyboardInvoked;
        ApplySolidSurface();
        IsOpen = true;
    }

    /// <summary>
    /// Closes this menu for replacement by a newer one: cancels any pending action/callback so the
    /// old menu can never run or clean up state belonging to its replacement, then releases its
    /// native resources.
    /// </summary>
    public void DismissForReplacement()
    {
        _pendingAction = null;
        _disposeResourcesBeforeAction = false;
        _onClosed = null;
        _focusFirstItemOnOpen = false;
        DetachBackdrop();
        if (IsOpen)
        {
            IsOpen = false;
        }

        // Closed normally already disposed them; this covers a menu that never reached the
        // open state or whose popup close was suppressed.
        var resources = _resources;
        _resources = null;
        try { resources?.Dispose(); } catch { }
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

    protected override void OnKeyUp(KeyEventArgs e)
    {
        // WPF ContextMenu closes itself on the KeyUp of VK_APPS. Since our menu is opened from
        // the key's KeyDown (or Shift+F10), that KeyUp arrives at the freshly opened popup and
        // would dismiss it immediately. Swallow the Menu key release; Escape/Enter still work.
        if (e.Key == Key.Apps)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyUp(e);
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

        AttachAndApplyBackdrop();

        if (!_focusFirstItemOnOpen)
        {
            return;
        }

        _focusFirstItemOnOpen = false;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsOpen)
            {
                return;
            }

            var first = Items.OfType<MenuItem>()
                .FirstOrDefault(i => i.Focusable && i.IsEnabled && i.Visibility == Visibility.Visible);
            if (first is not null)
            {
                first.Focus();
                Keyboard.Focus(first);
            }
            else
            {
                Focus();
                Keyboard.Focus(this);
            }
        }, DispatcherPriority.Input);
    }

    private void OnClosedInternal(object? sender, RoutedEventArgs e)
    {
        DetachBackdrop();
        var action = _pendingAction;
        _pendingAction = null;
        bool disposeFirst = _disposeResourcesBeforeAction;
        _disposeResourcesBeforeAction = false;
        _focusFirstItemOnOpen = false;
        var resources = _resources;
        _resources = null;
        var callback = _onClosed;
        _onClosed = null;

        // Run the caller's close cleanup first (drag/menu state + focus restoration) so a menu
        // action such as Rename can claim focus afterwards, while resources remain alive until
        // the pending action has been invoked.
        try { callback?.Invoke(); } catch { }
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

    private Brush ResolveFlyoutBrush()
    {
        if (TryFindResource("FlyoutBackground") is Brush local)
        {
            return local;
        }

        if (Application.Current?.TryFindResource("FlyoutBackground") is Brush app)
        {
            return app;
        }

        return new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2C));
    }

    private Color ResolveBaseSurfaceColor()
        => ResolveFlyoutBrush() is SolidColorBrush solid
            ? solid.Color
            : Color.FromRgb(0x2C, 0x2C, 0x2C);

    private void ApplySolidSurface()
    {
        var brush = ResolveFlyoutBrush();
        Background = brush;
        Resources["Win11MenuSurfaceBrush"] = brush;
    }

    private void AttachAndApplyBackdrop()
    {
        try
        {
            _popupHwnd = (PresentationSource.FromVisual(this) as HwndSource)?.Handle ?? IntPtr.Zero;
            if (!_themeSubscribed)
            {
                ApplicationThemeManager.Changed += OnApplicationThemeChanged;
                _themeSubscribed = true;
            }

            UpdateBackdrop();
        }
        catch
        {
            ApplySolidSurface();
        }
    }

    private void UpdateBackdrop()
    {
        var backdrop = Win11MenuBackdrop.GetConfiguredBackdrop();
        var baseColor = ResolveBaseSurfaceColor();
        bool applied = Win11MenuBackdrop.ApplyNative(_popupHwnd, backdrop, baseColor);
        try
        {
            Logging.Log.Debug(
                "Win11 menu backdrop: requested={Backdrop}, hwnd=0x{Hwnd:X}, applied={Applied}, base=#{R:X2}{G:X2}{B:X2}",
                backdrop, _popupHwnd.ToInt64(), applied, baseColor.R, baseColor.G, baseColor.B);
        }
        catch { }
        var surface = applied ? Win11MenuBackdrop.CreateSurfaceBrush(baseColor) : ResolveFlyoutBrush();
        Background = surface;
        Resources["Win11MenuSurfaceBrush"] = surface;
    }

    private void OnApplicationThemeChanged(ApplicationTheme theme, Color systemAccent)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateBackdrop);
            return;
        }

        UpdateBackdrop();
    }

    private void DetachBackdrop()
    {
        if (_themeSubscribed)
        {
            _themeSubscribed = false;
            try { ApplicationThemeManager.Changed -= OnApplicationThemeChanged; } catch { }
        }

        if (_popupHwnd != IntPtr.Zero)
        {
            var hwnd = _popupHwnd;
            _popupHwnd = IntPtr.Zero;
            try { Win11MenuBackdrop.ClearNative(hwnd); } catch { }
        }
    }
}
