using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Maktaby.Native;
using Maktaby.Win32.NativeMethods;
using Wpf.Ui.Appearance;

namespace Maktaby.Controls;

/// <summary>One row/action-button group of the custom Win11-style context menu.</summary>
public sealed class Win11MenuNode
{
    public bool IsSeparator { get; set; }
    public bool IsFooter { get; set; }
    public string Header { get; set; } = string.Empty;
    public string? Glyph { get; set; }
    /// <summary>WPF-UI Fluent symbol icon (preferred for migrated app menus); falls back to Glyph.</summary>
    public Wpf.Ui.Controls.SymbolRegular? Symbol { get; set; }
    public string? ToolTip { get; set; }
    public string? Shortcut { get; set; }
    public Action? Action { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Bold { get; set; }
    public bool Checkable { get; set; }
    public bool Checked { get; set; }
    /// <summary>Destructive action: orange-red foreground while enabled.</summary>
    public bool Danger { get; set; }
    /// <summary>Positive/confirm action (e.g. Enable Maktaby): lime-green foreground while enabled.</summary>
    public bool Success { get; set; }
    /// <summary>Keep the menu open after the action runs (used by the tray Live Wallpaper toggles).</summary>
    public bool KeepOpen { get; set; }
    /// <summary>Arbitrary row content (e.g. the Box menu icon-size slider); not keyboard-navigable.</summary>
    public Func<FrameworkElement>? CustomContent { get; set; }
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

/// <summary>Menu row with a single visual highlight state owned by Win11ContextMenu (not WPF's
/// MenuItem selection/hover timers).</summary>
public sealed class Win11MenuItem : MenuItem
{
    public static readonly DependencyProperty IsMenuHighlightedProperty = DependencyProperty.Register(
        nameof(IsMenuHighlighted),
        typeof(bool),
        typeof(Win11MenuItem),
        new FrameworkPropertyMetadata(false));

    public bool IsMenuHighlighted
    {
        get => (bool)GetValue(IsMenuHighlightedProperty);
        set => SetValue(IsMenuHighlightedProperty, value);
    }

    internal Action<Win11MenuItem>? Hovered;
    internal Action<Win11MenuItem>? Unhovered;

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        // Intentionally skip MenuItem's base (it marks IsSelected/IsHighlighted automatically,
        // which leaves stale highlights when there is no MenuBase). Win11ContextMenu owns
        // highlight state explicitly.
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        // Skip MenuItem's built-in hover selection/timers; the host updates one highlight.
        Hovered?.Invoke(this);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        Unhovered?.Invoke(this);
    }
}

/// <summary>
/// Win11-style item menu hosted in a real borderless top-level window (plain Window + WindowChrome
/// + WPF-UI WindowBackdrop) so the selected DWM system backdrop renders natively and the window
/// hugs its content. Submenus are matching child windows of the same type.
/// </summary>
public partial class Win11ContextMenu : Window
{
    private readonly FontFamily _iconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly List<MenuItem> _rootMenuItems = new();
    private readonly List<(Win11MenuNode Node, MenuItem Item)> _builtNodes = new();
    private readonly Dictionary<MenuItem, List<Win11MenuNode>> _childrenByItem = new();
    private readonly List<Win11ContextMenu> _childWindows = new();
    private readonly Win11ContextMenu? _parentMenu;
    private readonly Win11ContextMenu _rootMenu;
    private readonly DispatcherTimer _submenuHoverTimer;
    private DispatcherTimer? _submenuCloseTimer;
    private readonly TranslateTransform _openTranslate;
    private readonly ScaleTransform _openScale;
    private bool _openedByHover;

    private Action? _pendingAction;
    private bool _disposeResourcesBeforeAction;
    private IDisposable? _resources;
    private Action? _onClosed;
    private bool _focusFirstItemOnOpen;
    private IntPtr _popupHwnd;
    private bool _themeSubscribed;
    private bool _isOpen;
    private bool _closing;
    private bool _deactivateCheckPending;
    private MenuItem? _focusedItem;
    private Win11MenuItem? _highlightedItem;
    private Point _desiredPointDip;
    private Rect _workArea = Rect.Empty;
    private Win11ContextMenu? _openChild;
    private MenuItem? _submenuAnchorItem;
    private MenuItem? _hoverHeaderItem;

    // Application-wide single active root menu. Root menus are UI-thread-only WPF windows; keeping
    // the current root here lets ANY ShowAt* call close/replace a previous root menu synchronously
    // (running the old owner's close cleanup before the new menu shows and activates) instead of
    // leaving the old menu's Deactivated/Closed path to steal activation and dismiss the new one.
    private static Win11ContextMenu? s_activeRootMenu;

    public Win11ContextMenu() : this(null)
    {
    }

    internal Win11ContextMenu(Win11ContextMenu? parent)
    {
        _parentMenu = parent;
        _rootMenu = parent?._rootMenu ?? this;
        InitializeComponent();

        // Plain window chrome: no title bar/non-client caption area, but keep the DWM glass
        // frame so the system backdrop renders (matching WPF-UI's FluentWindow chrome).
        try
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
        }
        catch { }

        _openScale = new ScaleTransform(1, 1);
        _openTranslate = new TranslateTransform(0, 0);
        var transforms = new TransformGroup();
        transforms.Children.Add(_openScale);
        transforms.Children.Add(_openTranslate);
        SurfaceBorder.RenderTransform = transforms;
        SurfaceBorder.RenderTransformOrigin = new Point(0, 0);

        _submenuHoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(180),
        };
        _submenuHoverTimer.Tick += OnSubmenuHoverTick;

        if (ReferenceEquals(_rootMenu, this))
        {
            _submenuCloseTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(350),
            };
            _submenuCloseTimer.Tick += OnSubmenuCloseTick;
        }

        SourceInitialized += OnSourceInitializedInternal;
        Loaded += OnLoadedInternal;
        Closed += OnClosedInternal;
        Deactivated += OnDeactivatedInternal;
        PreviewKeyDown += OnPreviewKeyDownInternal;
        MouseEnter += (_, _) => _rootMenu.CancelSubmenuCloseTimer();
        MouseLeave += (_, _) =>
        {
            if (_rootMenu.HasHoverSubmenuOpen())
            {
                _rootMenu.ScheduleSubmenuCloseCheck();
            }
        };
    }

    public void SetContent(IEnumerable<Win11MenuNode> nodes, IDisposable? resources = null, Action? onClosed = null)
    {
        ActionHost.Children.Clear();
        ItemsHost.Children.Clear();
        FooterHost.Children.Clear();
        _rootMenuItems.Clear();
        _builtNodes.Clear();
        _childrenByItem.Clear();
        _focusedItem = null;
        _highlightedItem = null;
        _pendingAction = null;
        _disposeResourcesBeforeAction = false;
        _resources = resources;
        _onClosed = onClosed;

        var list = nodes.ToList();
        Win11MenuNode? actionNode = null;
        if (list.Count > 0 && list[0].Actions is { Count: > 0 })
        {
            actionNode = list[0];
            list.RemoveAt(0);
        }

        Win11MenuNode? footerNode = null;
        Win11MenuNode? footerSeparator = null;
        if (list.Count > 0 && list[^1].IsFooter)
        {
            footerNode = list[^1];
            list.RemoveAt(list.Count - 1);
            if (list.Count > 0 && list[^1].IsSeparator)
            {
                footerSeparator = list[^1];
                list.RemoveAt(list.Count - 1);
            }
        }

        if (actionNode is not null)
        {
            var actionItem = BuildNode(actionNode);
            if (actionItem is not null)
            {
                ActionHost.Children.Add(actionItem);
            }
        }
        ActionHost.Visibility = ActionHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var node in list)
        {
            var item = BuildNode(node);
            if (item is null)
            {
                continue;
            }

            ItemsHost.Children.Add(item);
            if (item is MenuItem menuItem && menuItem.Focusable)
            {
                _rootMenuItems.Add(menuItem);
            }
        }

        if (footerSeparator is not null)
        {
            var sep = BuildNode(footerSeparator);
            if (sep is not null)
            {
                FooterHost.Children.Add(sep);
            }
        }

        if (footerNode is not null)
        {
            var footerItem = BuildNode(footerNode);
            if (footerItem is not null)
            {
                FooterHost.Children.Add(footerItem);
                if (footerItem is MenuItem footerMenu && footerMenu.Focusable)
                {
                    _rootMenuItems.Add(footerMenu);
                }
            }
        }
        FooterHost.Visibility = FooterHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            SurfaceBorder.InvalidateMeasure();
            InvalidateMeasure();
        }
        catch { }
    }

    public void ShowAt(FrameworkElement placementTarget, bool keyboardInvoked = false, bool useElementPlacement = false)
    {
        ShowAtCore(
            ComputeDesiredPoint(placementTarget, useElementPlacement),
            ComputeWorkArea(placementTarget),
            keyboardInvoked);
    }

    /// <summary>
    /// Shows the menu at an explicit physical screen point (cursor/tray icon/marquee release),
    /// deriving the DIP coordinates and target-monitor work area from that point rather than from
    /// a window handle (tray icons live in a hidden off-screen host).
    /// </summary>
    public void ShowAtScreenPoint(Point physicalPoint, Visual? coordinateSource, bool keyboardInvoked = false)
    {
        ShowAtCore(
            ToDip(coordinateSource, physicalPoint),
            ComputeWorkAreaAtPoint(physicalPoint, coordinateSource),
            keyboardInvoked);
    }

    private void ShowAtCore(Point desiredPointDip, Rect workArea, bool keyboardInvoked)
    {
        // Any new root menu replaces whichever root menu is currently open, regardless of which
        // control/window owns it. Close the old one (and run its owner cleanup) BEFORE showing and
        // activating the new one; its queued Deactivated check is neutralised by _closing/_isOpen.
        DismissActiveRootMenuForReplacement();

        _desiredPointDip = desiredPointDip;
        _workArea = workArea;
        ApplyWidthConstraints();
        _focusFirstItemOnOpen = keyboardInvoked;
        _closing = false;
        _isOpen = true;

        Left = _desiredPointDip.X;
        Top = _desiredPointDip.Y;
        MenuScroll.MaxHeight = Math.Max(80, _workArea.Height - 16);
        ApplySolidSurface();
        PrepareOpenAnimation();
        s_activeRootMenu = this;
        try
        {
            Show();
        }
        catch
        {
            if (ReferenceEquals(s_activeRootMenu, this))
            {
                s_activeRootMenu = null;
            }
            throw;
        }
    }

    private static void DismissActiveRootMenuForReplacement()
    {
        var active = s_activeRootMenu;
        if (active is null)
        {
            return;
        }

        s_activeRootMenu = null;
        try { active.CloseForReplacement(); } catch { }
    }

    /// <summary>
    /// Replaces an active menu: cancels any pending action, then closes the root normally so the
    /// previous owner's onClosed cleanup runs synchronously (clearing its active-menu field and
    /// restoring state) while the replacement is not on screen yet. Resources are disposed by
    /// OnClosedInternal; no queued action/callback can outlive this call.
    /// </summary>
    private void CloseForReplacement()
    {
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.CloseForReplacement();
            return;
        }

        if (_closing)
        {
            return;
        }

        _pendingAction = null;
        _disposeResourcesBeforeAction = false;
        _focusFirstItemOnOpen = false;
        // A replacement menu is about to show/activate; the old owner must not grab focus back.
        SuppressOwnerFocusRestore = true;
        CloseRootMenu();
    }

    /// <summary>
    /// Set when this root menu closes because a new Win11 menu replaces it, or because the user
    /// activated another top-level window of this process (another Box/widget/app window). Owner
    /// close callbacks must still run their state cleanup but must NOT reactivate the old owner or
    /// refocus the old target: doing so steals activation from the newly activated/newly shown
    /// menu and was what made a freshly opened Box header menu disappear (or swallowed the click).
    /// </summary>
    public bool SuppressOwnerFocusRestore { get; private set; }

    /// <summary>True while this menu (root or submenu) is open.</summary>
    public bool IsMenuOpen => _isOpen;

    /// <summary>Normal close (runs pending close cleanup/action, unlike DismissForReplacement).</summary>
    public void CloseMenu()
    {
        if (!_isOpen && _closing) return;
        _rootMenu.CloseRootMenu();
    }

    /// <summary>
    /// Re-applies mutable node state (header, icon, tooltip, enabled, checked, colours) to the
    /// already-built rows and open submenus. Used by keep-open toggles and the live icon-size
    /// slider without rebuilding the menu window.
    /// </summary>
    public void RefreshNodeStates()
    {
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.RefreshNodeStates();
            return;
        }

        RefreshLocalNodeStates();
    }

    private void RefreshLocalNodeStates()
    {
        foreach (var (node, item) in _builtNodes)
        {
            if (item is not Win11MenuItem menuItem) continue;
            menuItem.IsEnabled = node.Enabled;
            menuItem.Header = node.Header;
            menuItem.InputGestureText = node.Shortcut ?? string.Empty;
            menuItem.ToolTip = node.ToolTip;
            if (node.Checkable || node.Checked)
            {
                menuItem.IsCheckable = true;
                menuItem.IsChecked = node.Checked;
            }
            menuItem.Icon = CreateNodeIcon(node);
            ApplyNodeVisuals(menuItem, node);
        }

        foreach (var child in _childWindows.ToList())
        {
            child.RefreshLocalNodeStates();
        }
    }

    internal void ShowSubmenu(Win11ContextMenu parent, FrameworkElement anchorItem, bool keyboardTriggered)
    {
        _submenuAnchorItem = anchorItem is MenuItem mi ? mi : null;
        _focusFirstItemOnOpen = keyboardTriggered;
        _openedByHover = !keyboardTriggered;
        _workArea = parent._workArea;
        ApplyWidthConstraints();
        _closing = false;
        _isOpen = true;

        Left = parent.Left + parent.ActualWidth;
        Top = parent.Top;
        MenuScroll.MaxHeight = Math.Max(80, _workArea.Height - 16);
        ApplySolidSurface();
        PrepareOpenAnimation();
        Show();
    }

    /// <summary>
    /// Closes this menu for replacement by a newer one: cancels any pending action/callback so the
    /// old menu can never run or clean up state belonging to its replacement, then releases its
    /// native resources and window.
    /// </summary>
    public void DismissForReplacement()
    {
        _pendingAction = null;
        _disposeResourcesBeforeAction = false;
        _onClosed = null;
        _focusFirstItemOnOpen = false;
        var resources = _resources;
        _resources = null;
        try { resources?.Dispose(); } catch { }
        if (ReferenceEquals(_rootMenu, this) && ReferenceEquals(s_activeRootMenu, this))
        {
            s_activeRootMenu = null;
        }
        CloseWindowInternal();
    }

    private FrameworkElement? BuildNode(Win11MenuNode node)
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

            return new MenuItem
            {
                Header = panel,
                Style = (Style)FindResource("Win11ActionRowStyle"),
                StaysOpenOnClick = true,
            };
        }

        if (node.CustomContent is not null)
        {
            return node.CustomContent();
        }

        var menuItem = new Win11MenuItem
        {
            Header = node.Header,
            Style = (Style)FindResource("Win11MenuItemStyle"),
            IsEnabled = node.Enabled,
            InputGestureText = node.Shortcut ?? string.Empty,
            ToolTip = node.ToolTip,
        };
        menuItem.Hovered += item => OnMenuItemMouseEnter(item);
        menuItem.Unhovered += item => OnMenuItemMouseLeave(item);

        menuItem.Icon = CreateNodeIcon(node);
        ApplyNodeVisuals(menuItem, node);
        _builtNodes.Add((node, menuItem));

        if (node.Checkable || node.Checked)
        {
            menuItem.IsCheckable = true;
            menuItem.IsChecked = node.Checked;
        }

        if (node.Children.Count > 0)
        {
            _childrenByItem[menuItem] = node.Children.ToList();
            // Keep HasItems true so the template renders the submenu chevron; actual submenu
            // content is hosted in a matching child top-level window.
            menuItem.Items.Add(new Separator());

            var captured = menuItem;
            menuItem.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!captured.IsEnabled) return;
                e.Handled = true;
                OpenSubmenu(captured, keyboardTriggered: false);
            };
            menuItem.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (captured.IsEnabled) e.Handled = true;
            };
        }
        else if (node.Action is not null || node.KeepOpen)
        {
            var action = node.Action;
            if (node.KeepOpen)
            {
                menuItem.Click += (_, _) =>
                {
                    if (node.Checkable) node.Checked = menuItem.IsChecked;
                    try { action?.Invoke(); } catch { }
                    RefreshNodeStates();
                };
            }
            else
            {
                bool disposeFirst = node.DisposeResourcesBeforeAction;
                menuItem.Click += (_, _) => QueueAndClose(action, disposeFirst);
            }
        }

        return menuItem;
    }

    private FrameworkElement? CreateNodeIcon(Win11MenuNode node)
    {
        if (node.Symbol is { } symbol)
        {
            var icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = symbol, FontSize = 16 };
            try
            {
                if (Application.Current?.TryFindResource("FluentSystemIcons") is FontFamily ff)
                {
                    icon.FontFamily = ff;
                }
            }
            catch { }
            return icon;
        }

        if (!string.IsNullOrEmpty(node.Glyph))
        {
            return CreateGlyph(node.Glyph);
        }

        return null;
    }

    private static void ApplyNodeVisuals(Win11MenuItem menuItem, Win11MenuNode node)
    {
        if (node.Bold)
        {
            menuItem.FontWeight = FontWeights.SemiBold;
        }

        if (node.Enabled && node.Danger)
        {
            menuItem.Foreground = System.Windows.Media.Brushes.OrangeRed;
        }
        else if (node.Enabled && node.Success)
        {
            menuItem.Foreground = System.Windows.Media.Brushes.LimeGreen;
        }
        else
        {
            menuItem.ClearValue(Control.ForegroundProperty);
        }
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
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.QueueAndClose(action, disposeFirst);
            return;
        }

        _pendingAction = action;
        _disposeResourcesBeforeAction = disposeFirst;
        CloseRootMenu();
    }

    private void CloseRootMenu()
    {
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.CloseRootMenu();
            return;
        }

        _rootMenu.CancelSubmenuCloseTimer();
        _rootMenu.ClearAllHighlights();
        CloseOwnChildMenus();
        CloseWindowInternal();
    }

    private void CloseWindowInternal()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        CancelHoverTimer();
        _rootMenu.CancelSubmenuCloseTimer();
        ClearLocalHighlight();
        CloseOwnChildMenus();
        DetachAnimations();
        DetachBackdrop();

        if (IsLoaded || IsVisible)
        {
            try
            {
                Close();
                return;
            }
            catch
            {
                // Fall through to explicit cleanup if the window could not be closed normally.
            }
        }

        OnClosedInternal(this, EventArgs.Empty);
    }

    private void CloseOwnChildMenus()
    {
        CancelHoverTimer();
        _hoverHeaderItem = null;
        _openChild = null;
        foreach (var child in _childWindows.ToList())
        {
            try { child.CloseFromParent(); } catch { }
        }
        _childWindows.Clear();
        foreach (var item in _childrenByItem.Keys)
        {
            item.IsSubmenuOpen = false;
        }
    }

    private void CloseFromParent()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        CancelHoverTimer();
        _rootMenu.CancelSubmenuCloseTimer();
        ClearLocalHighlight();
        CloseOwnChildMenus();
        DetachAnimations();
        DetachBackdrop();
        if (IsLoaded || IsVisible)
        {
            try
            {
                Close();
                return;
            }
            catch { }
        }

        OnClosedInternal(this, EventArgs.Empty);
    }

    private void CloseSubmenuAndReturnToParent()
    {
        var parent = _parentMenu;
        var anchor = _submenuAnchorItem;
        if (parent is null)
        {
            CloseRootMenu();
            return;
        }

        CloseWindowInternal();
        parent.ActivateMenuWindow();
        if (anchor is not null && anchor.IsEnabled)
        {
            parent.FocusRootItem(anchor);
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        // Do not let the Menu-key release toggle/close the just-opened menu.
        if (e.Key == Key.Apps)
        {
            e.Handled = true;
            return;
        }

        base.OnKeyUp(e);
    }

    private void OnSourceInitializedInternal(object? sender, EventArgs e)
    {
        _popupHwnd = new WindowInteropHelper(this).Handle;
        if (_popupHwnd == IntPtr.Zero)
        {
            return;
        }

        Win32Apis.MakeToolWindow(_popupHwnd);
        Win32Apis.TrySetWindowCornerPreference(_popupHwnd, Win32Constants.DWMWCP_ROUND);
        Win32Apis.TrySetWindowImmersiveDarkMode(_popupHwnd, IsDarkTheme());
        EnsureTransparentComposition(_popupHwnd);
        AttachAndApplyBackdrop();
    }

    private void OnLoadedInternal(object sender, RoutedEventArgs e)
    {
        if (_popupHwnd == IntPtr.Zero)
        {
            _popupHwnd = new WindowInteropHelper(this).Handle;
        }

        EnsureTransparentComposition(_popupHwnd);
        ConstrainHeightToWorkArea();
        UpdateLayout();

        if (_parentMenu is not null && _submenuAnchorItem is not null)
        {
            PositionSubmenu();
        }
        else
        {
            PositionMenu();
        }

        UpdateBackdrop();
        ActivateMenuWindow();

        if (_focusFirstItemOnOpen)
        {
            _focusFirstItemOnOpen = false;
            Dispatcher.BeginInvoke(FocusFirstItem, DispatcherPriority.Input);
        }
        else
        {
            Focus();
            Keyboard.Focus(this);
        }

        PlayOpenAnimation();

        try
        {
            Logging.Log.Debug(
                "Win11 menu layout: kind={Kind}, window={W:0.#}x{H:0.#}, surface={SW:0.#}x{SH:0.#}, action={AW:0.#}, scroll={VW:0.#}x{VH:0.#}, footer={FW:0.#}, work={WW:0.#}x{WH:0.#}",
                _parentMenu is null ? "root" : "submenu",
                ActualWidth, ActualHeight,
                SurfaceBorder.ActualWidth, SurfaceBorder.ActualHeight,
                ActionHost.ActualHeight,
                MenuScroll.ActualWidth, MenuScroll.ActualHeight,
                FooterHost.ActualHeight,
                _workArea.Width, _workArea.Height);
        }
        catch { }
    }

    internal void FocusFirstItem()
    {
        if (!_isOpen || _closing)
        {
            return;
        }

        var items = GetNavigableItems();
        if (items.Count > 0)
        {
            FocusRootItem(items[0]);
        }
        else
        {
            Focus();
            Keyboard.Focus(this);
        }
    }

    private void OnDeactivatedInternal(object? sender, EventArgs e)
    {
        if (!_isOpen || _closing)
        {
            return;
        }

        var root = _rootMenu;
        if (root._deactivateCheckPending)
        {
            return;
        }

        root._deactivateCheckPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            root._deactivateCheckPending = false;
            if (!root._closing && root._isOpen && !root.IsFamilyWindowActive())
            {
                root.SuppressOwnerFocusRestore = root.IsForegroundOtherProcessWindow();
                root.CloseRootMenu();
            }
        }, DispatcherPriority.Input);
    }

    private bool IsForegroundOtherProcessWindow()
    {
        try
        {
            var fg = Win32Apis.GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                return false;
            }

            _ = Win32Apis.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                return false;
            }

            return !IsMenuFamilyWindow(fg);
        }
        catch
        {
            return false;
        }
    }

    private bool IsMenuFamilyWindow(IntPtr hwnd)
    {
        if (_popupHwnd != IntPtr.Zero && _popupHwnd == hwnd)
        {
            return true;
        }

        foreach (var child in _childWindows)
        {
            if (child.IsMenuFamilyWindow(hwnd))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsFamilyWindowActive()
    {
        if (IsActive)
        {
            return true;
        }

        foreach (var child in _childWindows)
        {
            if (child.IsFamilyWindowActive())
            {
                return true;
            }
        }

        return false;
    }

    private void OnPreviewKeyDownInternal(object sender, KeyEventArgs e)
    {
        if (_closing)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        if (key == Key.Apps || (shift && key == Key.F10))
        {
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.Escape:
                _rootMenu.CloseRootMenu();
                e.Handled = true;
                return;
            case Key.Down:
                MoveKeyboardFocus(1);
                e.Handled = true;
                return;
            case Key.Up:
                MoveKeyboardFocus(-1);
                e.Handled = true;
                return;
            case Key.Home:
                FocusItemAt(0);
                e.Handled = true;
                return;
            case Key.End:
                FocusItemAt(_rootMenuItems.Count - 1);
                e.Handled = true;
                return;
            case Key.Enter:
                InvokeFocusedItem();
                e.Handled = true;
                return;
            case Key.Right:
                if (_focusedItem is { HasItems: true } header && _childrenByItem.ContainsKey(header))
                {
                    OpenSubmenu(header, keyboardTriggered: true);
                    e.Handled = true;
                }
                return;
            case Key.Left:
                if (_openChild is not null)
                {
                    CloseOpenSubmenu(reactivateParent: true);
                    e.Handled = true;
                }
                else if (_parentMenu is not null)
                {
                    CloseSubmenuAndReturnToParent();
                    e.Handled = true;
                }
                else
                {
                    CloseRootMenu();
                    e.Handled = true;
                }
                return;
        }
    }

    private List<MenuItem> GetNavigableItems()
        => _rootMenuItems.Where(i => i.IsEnabled && i.Visibility == Visibility.Visible).ToList();

    private void MoveKeyboardFocus(int delta)
    {
        var items = GetNavigableItems();
        if (items.Count == 0)
        {
            return;
        }

        int index = _focusedItem is not null ? items.IndexOf(_focusedItem) : -1;
        if (index < 0)
        {
            index = delta > 0 ? 0 : items.Count - 1;
        }
        else
        {
            index = (index + delta + items.Count) % items.Count;
        }

        FocusRootItem(items[index]);
    }

    private void FocusItemAt(int index)
    {
        var items = GetNavigableItems();
        if (items.Count == 0)
        {
            return;
        }

        FocusRootItem(items[Math.Clamp(index, 0, items.Count - 1)]);
    }

    private void FocusRootItem(MenuItem item)
    {
        _focusedItem = item;
        SetSingleHighlight(item);
        item.Focus();
        Keyboard.Focus(item);
        try { item.BringIntoView(); } catch { }
    }

    private void SetSingleHighlight(MenuItem? item)
    {
        _rootMenu.ClearAllHighlights();
        if (item is Win11MenuItem { IsEnabled: true } menuItem)
        {
            _highlightedItem = menuItem;
            menuItem.IsMenuHighlighted = true;
        }
    }

    private void ClearAllHighlights()
    {
        ClearLocalHighlight();
        foreach (var child in _childWindows)
        {
            child.ClearAllHighlights();
        }
    }

    private void ClearLocalHighlight()
    {
        if (_highlightedItem is not null)
        {
            _highlightedItem.IsMenuHighlighted = false;
            _highlightedItem = null;
        }
    }

    private void InvokeFocusedItem()
    {
        if (_focusedItem is not { } item || !item.IsEnabled)
        {
            return;
        }

        if (_childrenByItem.ContainsKey(item))
        {
            OpenSubmenu(item, keyboardTriggered: true);
            return;
        }

        if (item.IsCheckable)
        {
            item.IsChecked = !item.IsChecked;
        }

        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }

    private void OnMenuItemMouseEnter(Win11MenuItem item)
    {
        if (_closing)
        {
            return;
        }

        _rootMenu.CancelSubmenuCloseTimer();
        _focusedItem = item;
        SetSingleHighlight(item);

        if (_childrenByItem.ContainsKey(item))
        {
            if (_openChild is { } open && !ReferenceEquals(open._submenuAnchorItem, item))
            {
                CloseOpenSubmenu(reactivateParent: true);
            }

            if (ReferenceEquals(_openChild?.SubmenuAnchorItem, item))
            {
                CancelHoverTimer();
                return;
            }

            StartSubmenuHoverTimer(item);
        }
        else
        {
            CancelHoverTimer();
            if (_openChild is not null)
            {
                CloseOpenSubmenu(reactivateParent: true);
            }
        }
    }

    private void OnMenuItemMouseLeave(Win11MenuItem item)
    {
        if (_childrenByItem.ContainsKey(item) && ReferenceEquals(_hoverHeaderItem, item))
        {
            CancelHoverTimer();
        }

        if (ReferenceEquals(_highlightedItem, item) && !item.IsKeyboardFocusWithin)
        {
            item.IsMenuHighlighted = false;
            _highlightedItem = null;
        }

        if (_openChild is { } child &&
            ReferenceEquals(child._submenuAnchorItem, item) &&
            child._openedByHover &&
            !_closing)
        {
            _rootMenu.ScheduleSubmenuCloseCheck();
        }
    }

    private void StartSubmenuHoverTimer(MenuItem item)
    {
        CancelHoverTimer();
        _hoverHeaderItem = item;
        _submenuHoverTimer.Stop();
        _submenuHoverTimer.Start();
    }

    private void CancelHoverTimer()
    {
        _submenuHoverTimer.Stop();
        _hoverHeaderItem = null;
    }

    private void OnSubmenuHoverTick(object? sender, EventArgs e)
    {
        _submenuHoverTimer.Stop();
        var item = _hoverHeaderItem;
        _hoverHeaderItem = null;
        if (item is null || _closing || !_isOpen || !item.IsEnabled)
        {
            return;
        }

        if (item.IsMouseOver)
        {
            OpenSubmenu(item, keyboardTriggered: false);
        }
    }

    private void OpenSubmenu(MenuItem headerItem, bool keyboardTriggered)
    {
        if (!_childrenByItem.TryGetValue(headerItem, out var childNodes) || childNodes.Count == 0)
        {
            CloseOpenSubmenu(reactivateParent: true);
            return;
        }

        if (!headerItem.IsEnabled)
        {
            return;
        }

        if (_openChild is { } existing &&
            ReferenceEquals(existing.SubmenuAnchorItem, headerItem) &&
            !existing._closing)
        {
            if (keyboardTriggered)
            {
                existing.ActivateMenuWindow();
                existing.FocusFirstItem();
            }
            return;
        }

        CancelHoverTimer();
        if (_openChild is not null)
        {
            CloseOpenSubmenu(reactivateParent: false);
        }
        headerItem.IsSubmenuOpen = true;

        var child = new Win11ContextMenu(this);
        child.SetContent(childNodes);
        _openChild = child;
        _childWindows.Add(child);
        child.ShowSubmenu(this, headerItem, keyboardTriggered);
    }

    private void CloseOpenSubmenu(bool reactivateParent)
    {
        var child = _openChild;
        _openChild = null;
        if (child is null)
        {
            return;
        }

        if (_submenuAnchorItem is not null)
        {
            _submenuAnchorItem.IsSubmenuOpen = false;
        }

        if (child._submenuAnchorItem is { } anchor)
        {
            anchor.IsSubmenuOpen = false;
        }

        try { child.CloseFromParent(); } catch { }
        _childWindows.Remove(child);

        if (!_rootMenu.HasHoverSubmenuOpen())
        {
            _rootMenu.CancelSubmenuCloseTimer();
        }

        if (reactivateParent && !_closing)
        {
            _rootMenu.ClearAllHighlights();
            ActivateMenuWindow();
            Focus();
            Keyboard.Focus(this);
        }
    }

    private bool HasHoverSubmenuOpen()
    {
        if (_openChild is not { } child || child._closing)
        {
            return false;
        }

        return child._openedByHover || child.HasHoverSubmenuOpen();
    }

    private void ScheduleSubmenuCloseCheck()
    {
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.ScheduleSubmenuCloseCheck();
            return;
        }

        if (_closing || _submenuCloseTimer is null || !HasHoverSubmenuOpen())
        {
            return;
        }

        _submenuCloseTimer.Stop();
        _submenuCloseTimer.Start();
    }

    private void CancelSubmenuCloseTimer()
    {
        if (!ReferenceEquals(_rootMenu, this))
        {
            _rootMenu.CancelSubmenuCloseTimer();
            return;
        }

        _submenuCloseTimer?.Stop();
    }

    private void OnSubmenuCloseTick(object? sender, EventArgs e)
    {
        _submenuCloseTimer?.Stop();
        if (_closing || !HasHoverSubmenuOpen())
        {
            return;
        }

        if (!Win32Apis.GetCursorPos(out var cursor))
        {
            return;
        }

        CloseHoverSubmenusAway(new Point(cursor.X, cursor.Y));
    }

    private void CloseHoverSubmenusAway(Point cursorPhysical)
    {
        if (_openChild is { } child && !child._closing)
        {
            child.CloseHoverSubmenusAway(cursorPhysical);
        }

        if (_openChild is { } open &&
            open._openedByHover &&
            !open._closing &&
            !IsCursorOverThisSubmenuChain(cursorPhysical))
        {
            CloseOpenSubmenu(reactivateParent: true);
        }
    }

    private bool IsCursorOverThisSubmenuChain(Point cursorPhysical)
    {
        if (_openChild is not { } child)
        {
            return false;
        }

        if (child._submenuAnchorItem is { } anchor && IsCursorOverElement(anchor, cursorPhysical))
        {
            return true;
        }

        return child.IsCursorOverWindowTree(cursorPhysical);
    }

    private bool IsCursorOverWindowTree(Point cursorPhysical)
    {
        if (_popupHwnd != IntPtr.Zero &&
            Win32Apis.GetWindowRect(_popupHwnd, out RECT rect) &&
            cursorPhysical.X >= rect.Left &&
            cursorPhysical.X < rect.Right &&
            cursorPhysical.Y >= rect.Top &&
            cursorPhysical.Y < rect.Bottom)
        {
            return true;
        }

        foreach (var child in _childWindows)
        {
            if (child.IsCursorOverWindowTree(cursorPhysical))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCursorOverElement(FrameworkElement element, Point cursorPhysical)
    {
        try
        {
            if (!element.IsLoaded || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return false;
            }

            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return cursorPhysical.X >= Math.Min(topLeft.X, bottomRight.X) &&
                   cursorPhysical.X < Math.Max(topLeft.X, bottomRight.X) &&
                   cursorPhysical.Y >= Math.Min(topLeft.Y, bottomRight.Y) &&
                   cursorPhysical.Y < Math.Max(topLeft.Y, bottomRight.Y);
        }
        catch
        {
            return false;
        }
    }

    private void OnClosedInternal(object? sender, EventArgs e)
    {
        _isOpen = false;
        _closing = true;
        if (ReferenceEquals(_rootMenu, this) && ReferenceEquals(s_activeRootMenu, this))
        {
            s_activeRootMenu = null;
        }

        CancelHoverTimer();
        _rootMenu.CancelSubmenuCloseTimer();
        ClearLocalHighlight();
        CloseOwnChildMenus();
        DetachAnimations();
        DetachBackdrop();

        if (_parentMenu is not null)
        {
            _parentMenu._childWindows.Remove(this);
            if (ReferenceEquals(_parentMenu._openChild, this))
            {
                _parentMenu._openChild = null;
            }

            if (_submenuAnchorItem is not null)
            {
                _submenuAnchorItem.IsSubmenuOpen = false;
            }
        }

        if (!ReferenceEquals(_rootMenu, this))
        {
            return;
        }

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

    private Point ComputeDesiredPoint(FrameworkElement placementTarget, bool useElementPlacement)
    {
        if (useElementPlacement && placementTarget is not null)
        {
            var physical = placementTarget.PointToScreen(new Point(0, placementTarget.ActualHeight));
            return ToDip(placementTarget, physical);
        }

        if (Win32Apis.GetCursorPos(out var cursor))
        {
            return ToDip(placementTarget, new Point(cursor.X, cursor.Y));
        }

        if (placementTarget is not null)
        {
            var physical = placementTarget.PointToScreen(new Point(0, 0));
            return ToDip(placementTarget, physical);
        }

        return new Point(0, 0);
    }

    private static Point ToDip(Visual? visual, Point devicePoint)
    {
        if (visual is not null && PresentationSource.FromVisual(visual)?.CompositionTarget is { } target)
        {
            return target.TransformFromDevice.Transform(devicePoint);
        }

        if (Application.Current?.MainWindow is { } mainWindow &&
            PresentationSource.FromVisual(mainWindow)?.CompositionTarget is { } mainTarget)
        {
            return mainTarget.TransformFromDevice.Transform(devicePoint);
        }

        return devicePoint;
    }

    private static Rect ComputeWorkAreaAtPoint(Point physicalPoint, Visual? coordinateSource)
    {
        try
        {
            var pt = new POINT { X = (int)Math.Round(physicalPoint.X), Y = (int)Math.Round(physicalPoint.Y) };
            if (Win32Apis.GetMonitorWorkAreaAtPoint(pt) is { } wa)
            {
                var tl = ToDip(coordinateSource, new Point(wa.left, wa.top));
                var br = ToDip(coordinateSource, new Point(wa.right, wa.bottom));
                return new Rect(tl.X, tl.Y, Math.Max(0, br.X - tl.X), Math.Max(0, br.Y - tl.Y));
            }
        }
        catch { }

        try
        {
            return SystemParameters.WorkArea;
        }
        catch
        {
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }
    }

    private static Rect ComputeWorkArea(FrameworkElement placementTarget)
    {
        try
        {
            IntPtr hwnd = IntPtr.Zero;
            if (Window.GetWindow(placementTarget) is { } window)
            {
                hwnd = new WindowInteropHelper(window).Handle;
            }

            if (hwnd != IntPtr.Zero)
            {
                var monitor = Win32Apis.MonitorFromWindow(hwnd, Win32Constants.MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = default(MONITORINFO);
                    info.Size = (uint)Marshal.SizeOf<MONITORINFO>();
                    if (Win32Apis.GetMonitorInfo(monitor, ref info))
                    {
                        var work = info.Work;
                        var source = PresentationSource.FromVisual(placementTarget)?.CompositionTarget;
                        if (source is not null)
                        {
                            var tl = source.TransformFromDevice.Transform(new Point(work.Left, work.Top));
                            var br = source.TransformFromDevice.Transform(new Point(work.Right, work.Bottom));
                            return new Rect(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
                        }

                        return new Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
                    }
                }
            }
        }
        catch { }

        try
        {
            return SystemParameters.WorkArea;
        }
        catch
        {
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }
    }

    private void ApplyWidthConstraints()
    {
        double availableWidth = Math.Max(120, _workArea.Width - 12);
        double minWidth = Math.Min(176, availableWidth);
        double maxWidth = Math.Max(minWidth, Math.Min(380, availableWidth));
        MinWidth = minWidth;
        MaxWidth = maxWidth;
    }

    private void ConstrainHeightToWorkArea()
    {
        double fixedHeight =
            SurfaceBorder.BorderThickness.Top + SurfaceBorder.BorderThickness.Bottom +
            SurfaceBorder.Padding.Top + SurfaceBorder.Padding.Bottom +
            (ActionHost.Visibility == Visibility.Visible ? ActionHost.ActualHeight : 0) +
            (FooterHost.Visibility == Visibility.Visible ? FooterHost.ActualHeight : 0);

        double available = _workArea.Height - 12 - fixedHeight;
        MenuScroll.MaxHeight = Math.Max(80, available);
    }

    private void PositionMenu()
    {
        double width = ActualWidth > 0 ? ActualWidth : MinWidth;
        double height = ActualHeight > 0 ? ActualHeight : 0;
        double left = Math.Max(_workArea.Left + 4, Math.Min(_desiredPointDip.X, _workArea.Right - width - 4));
        double top = Math.Max(_workArea.Top + 4, Math.Min(_desiredPointDip.Y, _workArea.Bottom - height - 4));
        Left = left;
        Top = top;
    }

    private void PositionSubmenu()
    {
        var parent = _parentMenu;
        var anchor = _submenuAnchorItem;
        if (parent is null || anchor is null)
        {
            PositionMenu();
            return;
        }

        double width = ActualWidth > 0 ? ActualWidth : MinWidth;
        double height = ActualHeight > 0 ? ActualHeight : 0;
        double anchorTop = parent.Top;
        try
        {
            anchorTop = parent.Top + anchor.TranslatePoint(new Point(0, 0), parent).Y;
        }
        catch { }

        double left = parent.Left + parent.ActualWidth - 2;
        if (left + width > _workArea.Right - 6)
        {
            left = parent.Left - width + 2;
        }
        left = Math.Max(_workArea.Left + 6, Math.Min(left, _workArea.Right - width - 6));
        double top = Math.Max(_workArea.Top + 6, Math.Min(anchorTop - 6, _workArea.Bottom - height - 6));
        Left = left;
        Top = top;
    }

    private void ActivateMenuWindow()
    {
        try
        {
            Activate();
            if (!IsActive && _popupHwnd != IntPtr.Zero)
            {
                Win32Apis.SetForegroundWindow(_popupHwnd);
            }
        }
        catch
        {
            // Activation failure must not break showing the menu.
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

    private bool IsDarkTheme()
    {
        try
        {
            var theme = ApplicationThemeManager.GetAppTheme();
            if (theme == ApplicationTheme.Dark) return true;
            if (theme == ApplicationTheme.Light) return false;
        }
        catch
        {
            // Fall back to the surface luminance.
        }

        var c = ResolveBaseSurfaceColor();
        return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) < 128;
    }

    private void ApplySolidSurface()
    {
        var solid = ResolveFlyoutBrush();
        SurfaceBorder.Background = solid;
        Resources["Win11MenuSurfaceBrush"] = solid;
    }

    private void AttachAndApplyBackdrop()
    {
        try
        {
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

    private static void EnsureTransparentComposition(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is not null)
            {
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
        }
        catch { }
    }

    private void UpdateBackdrop()
    {
        var backdrop = Win11MenuBackdrop.GetConfiguredBackdrop();
        ApplyBackdropDirect(backdrop);

        var baseColor = ResolveBaseSurfaceColor();
        bool layered = Win32Apis.IsWindowLayered(_popupHwnd);
        int dwmBackdrop = Win32Apis.GetSystemBackdrop(_popupHwnd);
        bool applied = Win11MenuBackdrop.IsBackdropApplied(backdrop, dwmBackdrop);
        bool dark = IsDarkTheme();
        if (_popupHwnd != IntPtr.Zero)
        {
            Win32Apis.TrySetWindowImmersiveDarkMode(_popupHwnd, dark);
            if (applied)
            {
                EnsureTransparentComposition(_popupHwnd);
            }
        }

        try
        {
            Logging.Log.Debug(
                "Win11 menu window backdrop: requested={Backdrop}, hwnd=0x{Hwnd:X}, layered={Layered}, applied={Applied}, dwmBackdrop={DwmBackdrop}, dark={Dark}, base=#{R:X2}{G:X2}{B:X2}",
                backdrop, _popupHwnd.ToInt64(), layered, applied, dwmBackdrop, dark, baseColor.R, baseColor.G, baseColor.B);
        }
        catch { }

        var solid = ResolveFlyoutBrush();
        var surface = applied ? Brushes.Transparent : solid;
        SurfaceBorder.Background = surface;
        Resources["Win11MenuSurfaceBrush"] = surface;
    }

    private void ApplyBackdropDirect(Wpf.Ui.Controls.WindowBackdropType backdrop)
    {
        try
        {
            if (!Win11MenuBackdrop.IsBackdropActive(backdrop) ||
                !Wpf.Ui.Controls.WindowBackdrop.IsSupported(backdrop))
            {
                _ = Wpf.Ui.Controls.WindowBackdrop.RemoveBackdrop(this);
                return;
            }

            _ = Wpf.Ui.Controls.WindowBackdrop.RemoveBackdrop(this);
            _ = Wpf.Ui.Controls.WindowBackdrop.RemoveBackground(this);
            _ = Wpf.Ui.Controls.WindowBackdrop.ApplyBackdrop(this, backdrop);
            _ = Wpf.Ui.Controls.WindowBackdrop.RemoveTitlebarBackground(this);
        }
        catch
        {
            // Fall back to the solid surface if WPF-UI's backdrop helper fails.
        }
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

    private static bool AnimationsEnabled()
    {
        try
        {
            return SystemParameters.ClientAreaAnimation;
        }
        catch
        {
            return true;
        }
    }

    private void PrepareOpenAnimation()
    {
        if (!AnimationsEnabled())
        {
            SurfaceBorder.BeginAnimation(OpacityProperty, null);
            _openTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            _openScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _openScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            SurfaceBorder.Opacity = 1;
            _openTranslate.Y = 0;
            _openScale.ScaleX = 1;
            _openScale.ScaleY = 1;
            return;
        }

        SurfaceBorder.Opacity = 0;
        _openTranslate.Y = 5;
        _openScale.ScaleX = 0.98;
        _openScale.ScaleY = 0.98;
    }

    private void PlayOpenAnimation()
    {
        if (!AnimationsEnabled())
        {
            SurfaceBorder.Opacity = 1;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(140);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

        SurfaceBorder.Opacity = 1;
        _openTranslate.Y = 0;
        _openScale.ScaleX = 1;
        _openScale.ScaleY = 1;

        SurfaceBorder.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        _openTranslate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(5, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        var scaleAnim = new DoubleAnimation(0.98, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        _openScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        _openScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void DetachAnimations()
    {
        try
        {
            SurfaceBorder.BeginAnimation(OpacityProperty, null);
            _openTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            _openScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _openScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            SurfaceBorder.Opacity = 1;
            _openTranslate.Y = 0;
            _openScale.ScaleX = 1;
            _openScale.ScaleY = 1;
        }
        catch { }
    }

    internal MenuItem? SubmenuAnchorItem => _submenuAnchorItem;
}
