using Maktaby.Controls;
using Maktaby.Controls.ContainersControls;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Helpers;
using Maktaby.Native;
using Maktaby.Shared.Interfaces;
using Maktaby.ViewModels;
using Maktaby.Views.HelpersViews;
using Maktaby.Win32.NativeMethods;
using Maktaby.Win32.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Maktaby.Views.Containers;

/// <summary>
/// Window for a <see cref="DesktopItemContainerType.BoxContainer"/>: shows the active tab's
/// <see cref="BoxControl"/>, a tab strip (only when more than one tab exists), and a header whose
/// title/menu operate on the selected box. Geometry and styling come from the <see cref="ContainerViewModel"/>
/// (i.e. the owning <see cref="DesktopItemContainer"/>). Movement/resize is delegated to
/// <see cref="WindowDragController"/>.
/// </summary>
[SupportedOSPlatform("windows10.0.14393")]
public partial class BoxContainerWindow : WidgetWindow
{
    public override ContainerViewModel ContainerViewModel => _vm;
    private readonly ContainerViewModel _vm;
    private readonly MainViewModel _host;
    private readonly IWindowPositioningService _positioning;
    private readonly Action _save;
    private readonly WindowDragController _drag;
    private System.Windows.Interop.HwndSourceHook? _layerHook;
    // HWND captured at attach time (OnLoaded), when the handle is guaranteed valid. By Closed
    // the HWND is usually destroyed, so re-resolving it there yields Zero and FromHwnd(Zero)
    // throws — detach must use this cached value instead.
    private IntPtr _layerHwnd = IntPtr.Zero;
    private readonly IMouseMonitor _mouseMonitor;
    private readonly IZOrderService _zOrder = App.Services.GetRequiredService<IZOrderService>();
    private readonly uint _currentProcessId = (uint)System.Environment.ProcessId;
    private readonly IDialogService _dialogs = App.Services!.GetRequiredService<IDialogService>();

    // Chrome (header buttons, tab strip, scrollbar) is shown only when the container is hovered or focused.
    private bool _mouseOver;
    private bool _keyboardFocused;
    private bool _isRenaming;
    private string? _renameOriginal;

    // Effective roll direction used for geometry/orientation. Starts at Top and follows either the
    // explicit user choice (_vm.RollDirection) or snap-based detection when _vm.RollDirection is null.
    private RollDirection _effectiveDir = RollDirection.Top;
    private DateTime? _lastTitleClick;

    // Resolved box title placement (per-box override or app default).
    private BoxTitlePosition _titlePosition = BoxTitlePosition.Center;

    // Active roll transition (CompositionTarget.Rendering driven, no window-property storyboard).
    private RollAnimation? _rollAnim;
    private const double RollAnimationDurationMs = 160d;
    // Top is height-only (top edge anchored): slightly longer quadratic ease-out keeps the
    // reveal visibly animated from the first frame without the sluggishness of smoothstep.
    private const double TopRollAnimationDurationMs = 180d;

    private sealed class RollAnimation
    {
        public RectD From;
        public RectD To;
        public double DurationMs;
        public bool UseQuadraticEaseOut;
        public long StartTimestamp;
        public EventHandler Handler = null!;
    }

    // Thickness of the TitleBar strip (unrotated header height). Captured once; for Left/Right rolls the
    // header is rotated and fills the full window height, so its measured height can no longer be used.
    private double _headerThickness = 30;
    // The tabs VM instance this window subscribed to (detached in OnClosed so a closed
    // window is never pinned by the long-lived view-model).
    private BoxContainerViewModel? _subscribedTabsVm;

    //static BoxContainerWindow()
    //{
    //      //Not needed any more when using surface 
    //    // Commit any active inline rename when a mouse button is pressed anywhere in the app
    //    // (covers clicks on the desktop, other containers, etc., where LostFocus may not fire).
    //    EventManager.RegisterClassHandler(
    //        typeof(Window),
    //        PreviewMouseDownEvent,
    //        new MouseButtonEventHandler(OnAnyPreviewMouseDown));
    //}

    //private static void OnAnyPreviewMouseDown(object sender, MouseButtonEventArgs e)
    //{
    //    if (Application.Current == null)
    //    {
    //        return;
    //    }

    //    foreach (var w in Application.Current.Windows.OfType<BoxContainerWindow>())
    //    {
    //        if (w._dragTab is not null)
    //        {
    //            w.CancelTabDrag();
    //        }
    //        w.TryCommitRename(e.OriginalSource);
    //    }

    //}

    private void TryCommitRename(object? originalSource)
    {
        if (!_isRenaming)
        {
            return;
        }

        if (originalSource is DependencyObject d && (d == TitleEdit || TitleEdit.IsAncestorOf(d)))
        {
            return; // clicks inside the editing box should not commit
        }

        CommitRename();
    }

    public BoxContainerWindow(ContainerViewModel vm, MainViewModel host, IWindowPositioningService positioning, Action save)
    {
        InitializeComponent();

        _vm = vm;
        _host = host;
        _positioning = positioning;
        _save = save;

        _mouseMonitor = App.Services.GetRequiredService<IMouseMonitor>();
        _mouseMonitor.MouseButtonDown += OnGlobalMouseDown;

        var monitor = App.Services.GetRequiredService<IMonitorService>();
        var dpi = App.Services.GetRequiredService<IDpiService>();
        var snapping = App.Services.GetRequiredService<IWindowSnappingService>();

        DataContext = vm;

        AllowDrop = true;
        DragEnter += Window_DragEnter;
        DragOver += Window_DragOver;
        DragLeave += Window_DragLeave;
        Drop += Window_Drop;
        // Keep chrome visible while any item drag is over this window (even when child already handled the event)
        AddHandler(DragEnterEvent, new DragEventHandler(Window_DragAnyEnter), true);
        AddHandler(DragOverEvent, new DragEventHandler(Window_DragAnyOver), true);
        AddHandler(DragLeaveEvent, new DragEventHandler(Window_DragAnyLeave), true);

        ApplyAppearance();

        Left = vm.Left;
        Top = vm.Top;
        Width = vm.Width;
        Height = vm.Height;

        _drag = new WindowDragController(
            this,
            monitor,
            dpi,
            snapping,
            _positioning,
            r => ApplyDraggedBounds(r),
            others => { foreach (var c in _host.Containers) if (c.Id != _vm.Id) others.Add(GetDropRect(c)); },
            _save,
            () => HeaderBorder.ActualHeight,
            getIsLocked: () => _vm.IsLocked);

        Loaded += OnLoaded;
        Closed += OnClosed;
        // Hidden windows (Temp Hide All, tray hide) miss nothing visually: suspend the folder
        // watcher while invisible; re-showing refreshes through ManageFolderWatcher if events
        // were missed. Self-subscription dies with the window — no detach needed.
        IsVisibleChanged += OnIsVisibleChanged;
        // Keep chrome pinned while the menu is open: opening it moves both the mouse and the
        // keyboard focus out of the window, which would otherwise hide the chrome underneath it.
        BoxMenu.Opened += (_, _) => UpdateChrome();
        BoxMenu.Closed += (_, _) => UpdateChrome();
        BoxMenu.Opened += BoxMenu_Opened;
        _vm.PropertyChanged += OnContainerPropertyChanged;
    }

    private void OnContainerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContainerViewModel.IsLocked))
        {
            UpdateLockVisuals();
            ApplyRoll();
        }
    }

    private void BoxMenu_Opened(object sender, RoutedEventArgs e)
    {
        SyncIconSizeChecks();
        SyncLockVisuals();
        //
        MenuSetRollDirAuto.IsChecked = _vm.RollDirection is null;
        MenuSetRollDirTop.IsChecked = _vm.RollDirection == RollDirection.Top;
        MenuSetRollDirLeft.IsChecked = _vm.RollDirection == RollDirection.Left;
        MenuSetRollDirRight.IsChecked = _vm.RollDirection == RollDirection.Right;
        MenuSetRollDirBottom.IsChecked = _vm.RollDirection == RollDirection.Bottom;

        var titlePosition = _host.GetEffectiveStyle(_vm)?.TitlePosition;
        MenuTitlePosDefault.IsChecked = titlePosition is null;
        MenuTitlePosLeft.IsChecked = titlePosition == BoxTitlePosition.Left;
        MenuTitlePosCenter.IsChecked = titlePosition == BoxTitlePosition.Center;
        MenuTitlePosRight.IsChecked = titlePosition == BoxTitlePosition.Right;

        if (_vm.ActiveBox != null)
        {
            bool isFolder = _vm.ActiveBox.BoxType == BoxType.FolderPortal;
            MenuBoxTypeDesktop.IsChecked = !isFolder;
            MenuBoxTypeFolder.IsChecked = isFolder;
            MenuFolderView.Visibility = isFolder ? Visibility.Visible : Visibility.Collapsed;
            MenuBoxType.Visibility = _vm.ActiveBox.IsDefault ? Visibility.Collapsed : Visibility.Visible;
            bool isIcons = _vm.ActiveBox.FolderPortalViewMode == FolderPortalViewMode.Icons;
            MenuFolderViewIcons.IsChecked = isIcons;
            MenuFolderViewDetails.IsChecked = !isIcons;
        }
    }

    /// <summary>Re-applies the window geometry from the view-model bounds (handles both the rolled and
    /// unrolled states). Used after a display/DPI/resolution change rescales the layout.</summary>
    public override void ApplyGeometry() => ApplyRoll();

    /// <summary>The on-screen rectangle <see cref="ApplyRoll"/> displays for the current roll state:
    /// the full home bounds when unrolled, the edge strip when rolled.</summary>
    public override RectD GetExpectedDisplayRect() => GetDisplayedRect();

    /// <summary>Computes the displayed rectangle without touching the window (shared by
    /// <see cref="ApplyRoll"/> and layout verification).</summary>
    private RectD GetDisplayedRect()
    {
        var home = RectD.FromXYWH(_vm.Left, _vm.Top, _vm.Width, _vm.Height);
        if (!_vm.IsRolled)
        {
            return home;
        }

        return ClampToWorkArea(GetRolledRect(home, _effectiveDir));
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        ApplyType();
        UpdateBody();
        if (_vm.BoxContainerVm != null)
        {
            // Loaded can refire (hide/show cycles); detach first so handlers never stack,
            // and remember the instance so OnClosed detaches from the right one.
            _subscribedTabsVm = _vm.BoxContainerVm;
            _subscribedTabsVm.SelectedIndexChanged -= OnSelectedTabChanged;
            _subscribedTabsVm.PropertyChanged -= OnBoxContainerVmPropertyChanged;
            _subscribedTabsVm.SelectedIndexChanged += OnSelectedTabChanged;
            _subscribedTabsVm.PropertyChanged += OnBoxContainerVmPropertyChanged;
        }

        UpdateChrome();
        if (_vm.RollDirection != null)
        {
            _effectiveDir = _vm.RollDirection.Value;
        }

        // Self-heal any off-screen bounds (e.g. from a rolled container dragged/snapped before this
        // guard existed) so the layout loads correctly.
        ClampBoundsToWorkArea();
        ApplyRoll();
        UpdateLockVisuals();
        // Loaded refires on every Hide→Show cycle without destroying the HWND: detach the
        // previous glue first, or the layer/minimize-prevention/drag HwndSource hooks stack
        // once per cycle with only the latest instance removable.
        if (_layerHwnd != IntPtr.Zero)
        {
            try { DesktopLayer.Detach(System.Windows.Interop.HwndSource.FromHwnd(_layerHwnd), _layerHook); } catch { }
            _layerHook = null;
            _layerHwnd = IntPtr.Zero;
        }
        try { _drag.Detach(); } catch { }
        _layerHwnd = new WindowInteropHelper(this).Handle;
        _layerHook = DesktopLayer.Attach(_layerHwnd, new DesktopLayer.Options
        {
            Kind = DesktopLayer.Kind.Box,
            DesktopManager = App.Services.GetRequiredService<DesktopManager>(),
        });
        _drag.Attach();
    }

    private void OnSelectedTabChanged()
    {
        UpdateBody();
        RefreshRemoveTabMenu();
        ReapplyFilterForActiveBox();
    }

    private void OnBoxContainerVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoxContainerViewModel.ShowTabs))
        {
            UpdateChrome();
        }
    }


    /// <summary>Adjusts which parts of the window are visible based on the container type.</summary>
    private void ApplyType()
    {
        bool isBox = _vm.BoxContainerVm != null;
        MenuAddTab.Visibility = isBox ? Visibility.Visible : Visibility.Collapsed;
        RefreshRemoveTabMenu();
        MenuRollDir.Visibility = isBox ? Visibility.Visible : Visibility.Collapsed;
        RollButton.Visibility = isBox ? Visibility.Visible : Visibility.Collapsed;
        LockButton.Visibility = isBox ? Visibility.Visible : Visibility.Collapsed;
        if (!isBox)
        {
            // Custom-type container: no tabbed box — show the placeholder (box kinds are
            // owned by UpdateBody, which OnLoaded calls right after this).
            ShowBodyChild(EnsurePlaceholder());
        }
        UpdateChrome();
    }

    private void RefreshRemoveTabMenu()
    {
        bool isBox = _vm.BoxContainerVm != null;
        MenuRemoveTab.Visibility = (isBox && !(_vm.ActiveBox?.IsDefault ?? false))
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Shows the header buttons, tab strip and scrollbar only while the container is hovered or focused;
    /// otherwise only the title (and content) remain, giving a clean desktop look.
    /// During an OLE drag the WPF `MouseLeave` fires (capture lost) while the physical cursor
    /// is still over the window – keep chrome visible via drag state + Win32 hit-test.
    /// An open context menu also pins the chrome: it pulls mouse and focus out of the window.
    /// </summary>
    public override void UpdateChrome()
    {
        // A tooltip popup lives in its own HWND and is closed by mouse-leave on its owner. We are a
        // desktop-band tool window that gets activated, z-order pinned and re-shown while the pointer
        // may not move at all, so that mouse-leave does not always arrive and the popup outlives the
        // moment it belonged to. Every chrome pass is a cheap place to re-establish that.
        Maktaby.Helpers.ToolTipGuard.Close();

        bool isBox = _vm.BoxContainerVm != null;
        bool isDragging = IsAnyDragging();
        if (isDragging)
        {
            // WPF MouseLeave is unreliable during capture (OLE drag) – sync _mouseOver from Win32 cursor
            _mouseOver = IsCursorOverWindow();
        }
        bool show = isBox && (_mouseOver || _keyboardFocused || BoxMenu?.IsOpen == true);
        Visibility headerButtonsVisibility = show ? Visibility.Visible : Visibility.Collapsed;
        MenuButton.Visibility = headerButtonsVisibility;
        RollButton.Visibility = headerButtonsVisibility;
        LockButton.Visibility = headerButtonsVisibility;

        bool filtering = FilterBorder?.Visibility == Visibility.Visible;
        if (!show && filtering && string.IsNullOrEmpty(_filterText))
        {
            // An open, empty search box that survives losing focus is just clutter on a window the
            // user is no longer using - and it hides the title. Dismissing here rather than on
            // Deactivated so every path that drops the chrome (blur, mouse-out, roll) agrees.
            // A box WITH text is the user's deliberate state and stays put.
            _suppressFilterDismiss = true;
            ExitFilterMode();
            _suppressFilterDismiss = false;
            filtering = false;
        }

        // While the box is open it stands in for the button, so the button goes away; otherwise the
        // button follows the chrome like every other header button.
        if (SearchButton is not null)
        {
            SearchButton.Visibility = filtering ? Visibility.Collapsed : headerButtonsVisibility;
        }

        // Tab strip: always visible when there is more than one tab; the header buttons and
        // scrollbar stay hidden until the container is hovered or focused. While rolled it is hidden.
        TabStrip.Visibility = isBox && _vm.BoxContainerVm!.ShowTabs && !_vm.IsRolled
            ? Visibility.Visible
            : Visibility.Collapsed;

        BoxContent?.UpdateChrome(show);
        FolderPortalContent?.UpdateChrome(show);
        ApplyTitlePosition();
        //SyncIconSizeChecks();
    }

    private bool IsCursorOverWindow()
    {
        if (!Win32Apis.GetCursorPos(out var pt)) return false;
        if (_layerHwnd == IntPtr.Zero) return false;
        if (!Win32Apis.GetWindowRect(_layerHwnd, out var rect)) return false;
        return pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= rect.Bottom;
    }

    /// <summary>Per-box icon size override from the menu: Auto/Default (null = follow the user
    /// default), Small (24), Mid (48), Large (96), or the custom slider. Applies immediately and
    /// persists.</summary>
    private void MenuSetIconSize_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ActiveBox is not { } active)
        {
            return;
        }

        var tag = (sender as FrameworkElement)?.Tag as string;
        active.Model.IconSize = tag switch
        {
            "Small" => 24,
            "Mid" => 48,
            "Large" => 96,
            _ => null, // Auto / Default
        };

        ApplyIconSize(active);
    }

    private void MenuIconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Keep value label in sync even while dragging (before the model update)
        // Header StackPanel lives inside ContextMenu popup namescope — field may be null until menu is opened.
        if (MenuIconSizeValueText != null)
            MenuIconSizeValueText.Text = $"{(int)Math.Round(e.NewValue)}px";
        else if (sender is Slider s && s.Parent is StackPanel sp)
        {
            var tb = sp.Children.OfType<System.Windows.Controls.TextBlock>().FirstOrDefault(t => t.Name == "MenuIconSizeValueText");
            if (tb != null) tb.Text = $"{(int)Math.Round(e.NewValue)}px";
        }

        // Programmatic positioning during sync must not re-apply/persist.
        if (_suppressIconSizeSlider || !IsLoaded || _vm.ActiveBox is not { } active)
        {
            return;
        }

        int value = (int)Math.Round(e.NewValue);
        if (active.Model.IconSize == value)
        {
            return;
        }

        active.Model.IconSize = value;
        ApplyIconSize(active);
    }

    private void ApplyIconSize(BoxViewModel active)
    {
        BoxContent?.RefreshIconSize();
        SyncIconSizeChecks();
        _save();
    }

    /// <summary>Guards programmatic slider positioning from re-applying/persisting icon size.</summary>
    private bool _suppressIconSizeSlider;

    /// <summary>Reflects which icon-size mode is active on the current box in the menu checkmarks,
    /// and positions the custom slider at the EFFECTIVE rendered size (so Auto shows the real px).</summary>
    private void SyncIconSizeChecks()
    {
        int? size = _vm.ActiveBox?.Model.IconSize;
        MenuIconSizeAuto.IsChecked = size is null;
        MenuIconSizeSmall.IsChecked = size == 24;
        MenuIconSizeMid.IsChecked = size == 48;
        MenuIconSizeLarge.IsChecked = size == 96;

        _suppressIconSizeSlider = true;
        if (MenuIconSizeSlider != null && BoxContent != null)
        {
            MenuIconSizeSlider.Value = BoxContent.IconSize; // effective: resolves Auto/default fallbacks
            if (MenuIconSizeValueText != null)
                MenuIconSizeValueText.Text = $"{(int)Math.Round(MenuIconSizeSlider.Value)}px";
        }
        _suppressIconSizeSlider = false;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _mouseOver = true;
        UpdateChrome();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _mouseOver = false;
        UpdateChrome();
    }

    private bool IsAnyDragging()
    {
        if (_drag.IsDragging || _tabDragging
            || BoxContent?.IsDragging == true || FolderPortalContent?.IsDragging == true)
            return true;
        return WindowDragController.DraggingSourceWindow != null;
    }

    private void Window_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _keyboardFocused = (bool)e.NewValue;
        UpdateChrome();
    }

    /// <summary>
    /// The filter text the window is filtering by, owned here rather than bound to the active box.
    /// See <see cref="ReapplyFilterForActiveBox"/> for why.
    /// </summary>
    private string _filterText = string.Empty;

    /// <summary>
    /// Set while <see cref="ExitFilterMode"/> is called from <see cref="UpdateChrome"/>. That call
    /// is the dismissal, so the box's own lost-focus handler must not run its extra bookkeeping.
    /// </summary>
    private bool _suppressFilterDismiss;

    /// <summary>Set while the box's text is changed in code, so it does not schedule a debounce pass.</summary>
    private bool _suppressFilterSchedule;

    private void SearchButton_Click(object sender, RoutedEventArgs e) => EnterFilterMode();

    /// <summary>Swaps the search button for the filter box and focuses it.</summary>
    private void EnterFilterMode()
    {
        if (FilterBorder is null) { return; }

        FilterBox.Text = _filterText;
        FilterBorder.Visibility = Visibility.Visible;
        // The chrome just rearranged itself; drop any tooltip that belonged to the old layout.
        Maktaby.Helpers.ToolTipGuard.Close();
        // The box would otherwise draw over the centred title on a narrow container, so the title
        // layer steps aside for as long as the box is up.
        TitleLayer.Visibility = Visibility.Collapsed;
        UpdateFilterPlaceholder();
        UpdateChrome();
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    /// <summary>Closes the filter box and reveals every item again.</summary>
    private void ExitFilterMode()
    {
        if (FilterBorder is null) { return; }

        _filterText = string.Empty;

        // Programmatic clear: suppress the debounce it would otherwise schedule, then apply directly.
        _suppressFilterSchedule = true;
        try
        {
            FilterBox.Clear();
        }
        finally
        {
            _suppressFilterSchedule = false;
        }

        FlushFilterNow(string.Empty);
        UpdateFilterPlaceholder();
        FilterBorder.Visibility = Visibility.Collapsed;
        TitleLayer.Visibility = Visibility.Visible;

        // UpdateChrome is what puts the search icon back. Nothing else does on this path: the click
        // that dismissed the box changed no VM state, so without this the icon would stay hidden
        // until the next hover or focus change.
        UpdateChrome();

        if (!_suppressFilterDismiss && !IsKeyboardFocusWithin)
        {
            // Give focus somewhere real instead of leaving it on a box that just disappeared.
            BoxContent?.FocusFirstVisibleItem();
        }
    }

    private void UpdateFilterPlaceholder()
    {
        bool empty = string.IsNullOrEmpty(FilterBox?.Text);

        if (FilterPlaceholder is { } placeholder)
        {
            placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        if (FilterClearButton is { } clear)
        {
            clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void FilterClearButton_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Keep the box alive across the click: without this the empty text would trip the
        // lost-focus dismissal and the user would lose the box they are still typing into.
        _suppressFilterDismiss = true;
    }

    private void FilterClearButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FilterBox.Clear();
            FilterBox.Focus();
        }
        finally
        {
            _suppressFilterDismiss = false;
        }
    }

    /// <summary>
    /// Pushes the window's filter into the box that is active now. Deliberately NOT a binding on
    /// <see cref="FilterBox"/>: the binding's source is <c>ActiveBox</c>, so it would replace the text
    /// with the newly selected box's own (empty) filter the moment the tab changes. The window owns
    /// the text instead, so the filter survives a tab switch and follows the user across tabs.
    /// </summary>
    /// <summary>
    /// How long typing must pause before the filter is applied. Filtering walks every item and
    /// re-collapses rows, which on a large folder is visible lag, and re-running it per keystroke
    /// made that worse. One deferred pass after the pause fixes both.
    /// </summary>
    private const int FilterDebounceMs = 350;

    private CancellationTokenSource? _filterDebounce;

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filterText = FilterBox?.Text ?? string.Empty;
        UpdateFilterPlaceholder();

        if (_suppressFilterSchedule)
        {
            return;
        }

        ScheduleFilterApply();
    }

    /// <summary>Restarts the debounce, cancelling any pass already pending for older text.</summary>
    private void ScheduleFilterApply()
    {
        _filterDebounce?.Cancel();
        _filterDebounce?.Dispose();
        var cts = new CancellationTokenSource();
        _filterDebounce = cts;
        _ = ApplyFilterAfterPauseAsync(cts.Token);
    }

    private async Task ApplyFilterAfterPauseAsync(CancellationToken token)
    {
        try
        {
            // Captured at schedule time: applying text the user has since replaced would fight the
            // newer keystrokes and, worse, leave the visible items out of step with the box.
            string text = _filterText;
            await Task.Delay(FilterDebounceMs, token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _vm.ActiveBox?.SetFilter(text);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer text.
        }
    }

    /// <summary>
    /// Cancels a pending debounced pass and applies <paramref name="text"/> right away. Used where
    /// waiting would be wrong: leaving filter mode, switching tabs, dropping items.
    /// </summary>
    private void FlushFilterNow(string text)
    {
        _filterDebounce?.Cancel();
        _filterDebounce?.Dispose();
        _filterDebounce = null;
        _vm.ActiveBox?.SetFilter(text);
    }

    /// <summary>
    /// Carries the filter onto a newly selected tab. A folder portal is re-enumerated first, because
    /// its items only exist after a refresh - filtering a stale list would hide everything that the
    /// refresh then loads, and the user would see an empty box.
    /// </summary>
    private async void ReapplyFilterForActiveBox()
    {
        if (_vm.ActiveBox is not { } active)
        {
            return;
        }

        // The refresh is NOT gated on filter mode being open. It used to be, and that was the bug:
        // clearing the filter auto-dismisses the box, so the next tab switch skipped the whole
        // method and the portal never re-read its folder. The watcher covers file changes, but not
        // a stale read from a watcher gap (a background tab, a rolled or hidden container), which is
        // exactly what a switch back needs to shake loose.

        // A debounced pass still pending belongs to the tab we are leaving; it must not land on this
        // one and filter it by text that was never typed here.
        _filterDebounce?.Cancel();
        _filterDebounce?.Dispose();
        _filterDebounce = null;

        bool filtering = FilterBorder?.Visibility == Visibility.Visible;
        if (filtering)
        {
            FilterBox.Text = _filterText;
        }

        try
        {
            if (active.IsFolderPortal && FolderPortalContent is { } portal)
            {
                await portal.RefreshFolderAsync();
            }
        }
        catch (Exception ex)
        {
            // A folder that cannot be read is a refresh failure, not a reason to tear down the app
            // mid-tab-switch; the filter still applies to whatever did load.
            Serilog.Log.Warning(ex, "Filter carry-over: refreshing folder {Folder} failed", active.CurrentFolderPath);
        }

        active.SetFilter(_filterText);
    }

    private void FilterBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressFilterDismiss)
        {
            // The clear button takes focus on MouseDown; the empty text is momentary, not a decision
            // to leave filter mode.
            return;
        }

        // Emptying the box is a legitimate way to finish, so collapse it once the text is gone.
        // Leaving it open with nothing typed would just hide the search button for no reason.
        if (FilterBox is { } box && string.IsNullOrEmpty(box.Text))
        {
            ExitFilterMode();
        }
    }

    private void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            // Escape belongs to the box while the box has focus; handled here rather than at window
            // level so the title rename's own Escape handler is unaffected.
            ExitFilterMode();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            // Commit and give the keyboard back to the items, filtered as they are.
            FocusFilteredItems();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Moves focus to the first visible item, so typing a filter and pressing Enter lands on a
    /// result instead of leaving focus in the box.
    /// </summary>
    private void FocusFilteredItems()
    {
        FilterBox?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

        if (BoxContent is { } box)
        {
            box.FocusFirstVisibleItem();
        }
        else if (FolderPortalContent is { } portal)
        {
            portal.FocusFirstVisibleItem();
        }
    }

    /// <summary>
    /// F5: refresh what is on screen. Icons are re-read from the shell with the cache invalidated -
    /// the user's explicit "this is wrong, get it again" - and a folder portal re-enumerates its
    /// folder, which is the only way to notice files added or removed behind our back.
    /// </summary>
    private async void RefreshActiveBox()
    {
        if (FolderPortalContent is { } portal && _vm.ActiveBox is { IsFolderPortal: true })
        {
            await portal.RefreshFolderAsync();
            return;
        }

        BoxContent?.ReloadAllIcons();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        // Losing activation is the single most common way a tooltip ends up stranded: the pointer is
        // already off the tile, so no mouse-leave is coming to close the popup it opened.
        Maktaby.Helpers.ToolTipGuard.Close();

        if (_isRenaming)
        {
            CommitRename();
        }
        // Avoid stale multi-selections persisting across windows and causing drops to surface.
        try { BoxContent?.ClearSelectionOnDeactivate(); } catch { }
        try { FolderPortalContent?.ClearSelectionOnDeactivate(); } catch { }
    }

    private void OnIsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            CancelRollAnimation(snap: true);
        }
        ManageFolderWatcher();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CancelRollAnimation(snap: false);
        _mouseMonitor.MouseButtonDown -= OnGlobalMouseDown;
        _vm.PropertyChanged -= OnContainerPropertyChanged;
        if (_subscribedTabsVm != null)
        {
            _subscribedTabsVm.SelectedIndexChanged -= OnSelectedTabChanged;
            _subscribedTabsVm.PropertyChanged -= OnBoxContainerVmPropertyChanged;
            _subscribedTabsVm = null;
        }
        // A pending hover-switch must not fire (and Activate()) after the window is gone.
        try { _tabHoverTimer?.Stop(); } catch { }
        _tabHoverTimer = null;
        // Same for a debounced filter pass: it would otherwise apply to a closed window's box.
        _filterDebounce?.Cancel();
        _filterDebounce?.Dispose();
        _filterDebounce = null;
        _pendingHoverTab = null;
        _drag.Detach();
        // Detach via the attach-time HWND: re-resolving the handle here would yield Zero (already
        // destroyed) and FromHwnd(Zero) throws. A destroyed-but-nonzero HWND resolves to null and
        // Detach no-ops — no exception on any close path.
        if (_layerHwnd != IntPtr.Zero)
        {
            try { DesktopLayer.Detach(System.Windows.Interop.HwndSource.FromHwnd(_layerHwnd), _layerHook); } catch { }
            _layerHwnd = IntPtr.Zero;
        }
        _layerHook = null;
        if (_watchedBox != null) { _watchedBox.StopWatching(); _watchedBox = null; }
        if (_vm.BoxContainerVm != null)
        {
            foreach (var t in _vm.BoxContainerVm.Tabs.Where(t => t.IsFolderPortal && t.IsWatching))
                t.StopWatching();
        }
    }

    /// <summary>Collapses the chrome when a mouse button is pressed on a window outside this application
    /// (the bare desktop, another app) — a desktop-glued window may not register that as a focus loss.</summary>    /// <summary>Box suspend = hide: folder watchers already suspend while invisible
    /// (ManageFolderWatcher) and reload on show, so hiding is the honest idle state.
    /// Hide goes through AllowHide like HideAllBoxes so MinimizePreventionHook never re-shows it.</summary>
    public override bool IsSuspended => !IsVisible;

    public override void Suspend()
    {
        if (!IsVisible) return;
        CancelRollAnimation(snap: true);
        try
        {
            if (_layerHwnd != IntPtr.Zero) Win32Apis.AllowHide(_layerHwnd);
            Hide();
        }
        catch { }
    }

    public override void Resume()
    {
        if (IsVisible) return;
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Show();
        }
        catch { }
    }

    private void OnGlobalMouseDown(object? sender, IntPtr hwnd)
    {
        if (!IsLoaded || hwnd == IntPtr.Zero)
        {
            return;
        }

        Win32Apis.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _currentProcessId)
        {
            return; // a window of our own app; natural focus handling covers it
        }

        _keyboardFocused = false;
        _mouseOver = false;
        if (_isRenaming)
        {
            CommitRename();
        }

        UpdateChrome();

    }

    internal void ApplyAppearance()
    {
        var settings = App.Services.GetRequiredService<ISettingsService>().UserSettings;
        var style = _host.GetEffectiveStyle(_vm);
        var palette = BoxAppearance.Resolve(settings, style, _vm.Transparency);

        // Window-scoped overrides so every DynamicResource consumer inside THIS box (items, folder
        // portal, tabs) follows the per-box palette instead of the app-wide default. BoxBackground
        // stays transparent: RootBorder paints the fill and BackgroundLayer carries the dim overlay
        // (and image) behind content, so content surfaces must never cover that layer.
        Resources["BoxBackground"] = Brushes.Transparent;
        Resources["BoxForeground"] = palette.Fore;
        Resources["BoxBorder"] = palette.Border;
        Resources["BoxHeaderBackground"] = palette.HeaderBack;
        Resources["BoxHeaderForeground"] = palette.HeaderFore;
        Resources["BoxHoverBackground"] = palette.Hover;
        Resources["BoxBorderThickness"] = palette.Thickness;

        RootBorder.Background = palette.Back;
        RootBorder.BorderBrush = palette.Border;
        RootBorder.BorderThickness = palette.Thickness;
        HeaderBorder.Background = palette.HeaderBack;
        TitleText.Foreground = palette.HeaderFore;
        TitleFolderIcon.Foreground = palette.HeaderFore;
        TitleEdit.Foreground = palette.HeaderFore;
        TitleEdit.CaretBrush = palette.HeaderFore;
        FilterBox.Foreground = palette.HeaderFore;
        FilterBox.CaretBrush = palette.HeaderFore;
        MenuButton.Foreground = palette.HeaderFore;
        MenuIcon.Foreground = palette.HeaderFore;
        SearchButton.Foreground = palette.HeaderFore;
        SearchIcon.Foreground = palette.HeaderFore;
        UndoButton.Foreground = palette.HeaderFore;
        UndoIcon.Foreground = palette.HeaderFore;
        RollButton.Foreground = palette.HeaderFore;
        RollIcon.Foreground = palette.HeaderFore;
        LockButton.Foreground = palette.HeaderFore;
        LockIcon.Foreground = palette.HeaderFore;
        //TabStrip.Background = palette.TabBack;
        TabStrip.BorderBrush = palette.HeaderBorder;

        _titlePosition = palette.TitlePosition;
        ApplyTitlePosition();
        ApplyBackgroundLayer(palette);
        ApplyBackgroundClip(BackgroundLayer.RenderSize);

        // Re-resolve per-box/default icon size (user may have changed DefaultBoxIconSize).
        BoxContent?.RefreshIconSize();
        FolderPortalContent?.RefreshIconSize();
    }

    /// <summary>Applies the resolved background image, WPF image blur and window dim overlay behind box content.</summary>
    private void ApplyBackgroundLayer(BoxPalette palette)
    {
        // Keep the layer available for both image and dim; with neither (image null, dim 0) it
        // contributes no pixels so the layered window's per-pixel alpha stays transparent.
        BackgroundLayer.Visibility = Visibility.Visible;
        BackgroundLayer.Opacity = 1;

        var image = BoxBackgroundImageCache.Get(palette.BackgroundImage);
        if (image is null && palette.BlurRadius > 0)
        {
            // No real background image but blur is enabled: show a generated frosted backdrop
            // derived from the resolved box fill/fore colors so the blur radius has a visible
            // effect. Still tied to the fill alpha below, so per-pixel transparency is preserved.
            Color fill = (palette.Back as SolidColorBrush)?.Color ?? Colors.Black;
            Color fore = (palette.Fore as SolidColorBrush)?.Color ?? Colors.White;
            image = BoxSyntheticBackdrop.Get(fill, fore);
        }

        if (image is null)
        {
            BackgroundImage.Source = null;
            BackgroundImage.Effect = null;
            BackgroundImage.Margin = new Thickness(0);
            BackgroundImage.Opacity = 1;
        }
        else
        {
            BackgroundImage.Source = image;
            // Respect the box's fill transparency for the image itself; dim keeps its own resolved opacity.
            BackgroundImage.Opacity = palette.Back.Opacity;

            if (palette.BlurRadius > 0)
            {
                double radius = palette.BlurRadius;
                BackgroundImage.Effect = new BlurEffect
                {
                    Radius = radius,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance,
                };
                // Overscan so the blurred edge falls outside the clipped layer instead of ringing inward.
                double overscan = 4 + radius * 2;
                BackgroundImage.Margin = new Thickness(-overscan);
            }
            else
            {
                BackgroundImage.Effect = null;
                BackgroundImage.Margin = new Thickness(0);
            }
        }

        // Window-background dim: works with or without an image; 0 collapses the overlay entirely
        // so no opaque/dim pixels are contributed to the layered window.
        BackdropDimLayer.Background = Brushes.Black;
        BackdropDimLayer.Opacity = palette.BackdropDim;
        BackdropDimLayer.Visibility = palette.BackdropDim > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackgroundLayer_SizeChanged(object sender, SizeChangedEventArgs e)
        => ApplyBackgroundClip(e.NewSize);

    private void ApplyBackgroundClip(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
        {
            BackgroundLayer.Clip = null;
            return;
        }

        double radius = Math.Max(0, RootBorder.CornerRadius.TopLeft - RootBorder.BorderThickness.Left);
        BackgroundLayer.Clip = new RectangleGeometry(new Rect(0, 0, size.Width, size.Height), radius, radius);
    }

    /// <summary>Positions and aligns the title / rename box according to <see cref="_titlePosition"/>.</summary>
    private void ApplyTitlePosition()
    {
        if (TitleLayer is null || TitleText is null || TitleEdit is null)
        {
            return;
        }

        double leftInset = 2;
        double rightInset = 2;

        // Each side contributes only while its own control is visible: chrome-hidden boxes can
        // still show Undo (bound to HasUndo), so right-side controls must not depend on the
        // chrome button's visibility.
        leftInset += ButtonExtent(MenuButton, 28) + ButtonExtent(SearchButton, 24);
        if (FilterBorder?.Visibility == Visibility.Visible)
        {
            leftInset += Math.Max(FilterBorder.ActualWidth, 120) + 4;
        }

        rightInset += ButtonExtent(UndoButton, 28)
            + ButtonExtent(LockButton, 28)
            + ButtonExtent(RollButton, 28);

        switch (_titlePosition)
        {
            case BoxTitlePosition.Left:
                TitleLayer.HorizontalAlignment = HorizontalAlignment.Left;
                TitleLayer.Margin = new Thickness(leftInset, 0, 0, 0);
                TitleText.TextAlignment = TextAlignment.Left;
                TitleEdit.HorizontalAlignment = HorizontalAlignment.Left;
                TitleEdit.TextAlignment = TextAlignment.Left;
                TitleEdit.Margin = new Thickness(leftInset, 0, 0, 0);
                break;
            case BoxTitlePosition.Right:
                TitleLayer.HorizontalAlignment = HorizontalAlignment.Right;
                TitleLayer.Margin = new Thickness(0, 0, rightInset, 0);
                TitleText.TextAlignment = TextAlignment.Right;
                TitleEdit.HorizontalAlignment = HorizontalAlignment.Right;
                TitleEdit.TextAlignment = TextAlignment.Right;
                TitleEdit.Margin = new Thickness(0, 0, rightInset, 0);
                break;
            default:
                TitleLayer.HorizontalAlignment = HorizontalAlignment.Center;
                TitleLayer.Margin = new Thickness(0);
                TitleText.TextAlignment = TextAlignment.Center;
                TitleEdit.HorizontalAlignment = HorizontalAlignment.Center;
                TitleEdit.TextAlignment = TextAlignment.Center;
                TitleEdit.Margin = new Thickness(0);
                break;
        }
    }

    private static double ButtonExtent(FrameworkElement element, double fallbackWidth)
    {
        if (element is null || element.Visibility != Visibility.Visible)
        {
            return 0;
        }

        double width = element.ActualWidth > 0 ? element.ActualWidth : fallbackWidth;
        return width + element.Margin.Left + element.Margin.Right;
    }

    private void MenuBoxSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Views.AppWindows.BoxSettingsWindow(_vm, _host, _save)
            {
                Owner = this,
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            Logging.Log.Warning(ex, "Could not open Box settings dialog");
        }
    }

    private void MenuSetTitlePosition_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string;
        BoxTitlePosition? position = tag switch
        {
            "Left" => BoxTitlePosition.Left,
            "Center" => BoxTitlePosition.Center,
            "Right" => BoxTitlePosition.Right,
            _ => null,
        };

        // Writes THIS container's own overrides only; an inherited parent style is never mutated.
        var own = _vm.Model.Style?.Clone() ?? new BoxStyleSettings();
        own.TitlePosition = position;
        _host.SetStyleFor(_vm, own);

        App.ApplyBoxAppearance();
        _save();
    }

    private BoxViewModel? _watchedBox;

    // Body children are built on demand into BodyContent (single cached instance per kind):
    // only the active content kind ever exists, so hidden controls never load, bind, or
    // handle input. Detached instances keep no subscriptions (both controls detach on Unloaded).
    private BoxControl? _boxContent;
    private FolderPortalControl? _folderPortalContent;
    private Border? _placeholder;

    public BoxControl? BoxContent => _boxContent;
    public FolderPortalControl? FolderPortalContent => _folderPortalContent;

    public void UpdateBody()
    {
        // Swapping the body unloads the tiles that owned any open tooltip, and an unloaded owner
        // never reports Closed - the popup would sit there until the window is hidden and shown.
        Maktaby.Helpers.ToolTipGuard.Close();

        if (_vm.ActiveBox != null)
        {
            bool isFolder = _vm.ActiveBox.BoxType == BoxType.FolderPortal;
            if (isFolder)
            {
                var fp = EnsureFolderPortalContent();
                fp.DataContext = _vm.ActiveBox;
                fp.Host = _host;
                fp.RequestSave = _save;
                ShowBodyChild(fp);
                // Keep placeholder logic in ApplyType, but ensure correct content state
                fp.UpdateView();
            }
            else
            {
                var bc = EnsureBoxContent();
                bc.DataContext = _vm.ActiveBox;
                bc.RequestSave = _save;
                bc.Host = _host;
                ShowBodyChild(bc);
            }
        }
        else
        {
            ShowBodyChild(null);
        }
        ManageFolderWatcher();
    }

    /// <summary>Shows <paramref name="visible"/> (adding it on first use), removing any other
    /// body child. Same-child calls are no-ops; <c>null</c> clears the body.</summary>
    private void ShowBodyChild(FrameworkElement? visible)
    {
        for (int i = BodyContent.Children.Count - 1; i >= 0; i--)
        {
            var c = BodyContent.Children[i];
            if (!ReferenceEquals(c, visible))
            {
                BodyContent.Children.RemoveAt(i);
            }
        }

        if (visible != null && !BodyContent.Children.Contains(visible))
        {
            BodyContent.Children.Add(visible);
        }
    }

    private BoxControl EnsureBoxContent()
    {
        if (_boxContent is null)
        {
            _boxContent = new BoxControl();
        }

        return _boxContent;
    }

    private FolderPortalControl EnsureFolderPortalContent()
    {
        if (_folderPortalContent is null)
        {
            _folderPortalContent = new FolderPortalControl();
        }

        return _folderPortalContent;
    }

    private Border EnsurePlaceholder()
    {
        if (_placeholder != null)
        {
            return _placeholder;
        }

        var title = new TextBlock
        {
            FontSize = 14,
            Foreground = Brushes.White,
            Text = Localization.Loc.Get("Box.CustomWidget"),
            TextAlignment = TextAlignment.Center,
        };
        var sub = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xcc, 0xcc, 0xcc)),
            TextAlignment = TextAlignment.Center,
        };
        sub.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("CustomTypeName"));
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(title);
        panel.Children.Add(sub);
        _placeholder = new Border { Padding = new Thickness(16), Child = panel };
        return _placeholder;
    }

    internal void ManageFolderWatcher()
    {
        // Stop previous watched box if it is no longer active
        if (_watchedBox != null && _watchedBox != _vm.ActiveBox)
        {
            _watchedBox.StopWatching();
            _watchedBox = null;
        }

        bool shouldWatch = _vm.ActiveBox != null
            && _vm.ActiveBox.IsFolderPortal
            && _vm.ActiveBox.HasFolder
            && !_vm.IsRolled
            && IsVisible;

        if (shouldWatch)
        {
            _watchedBox = _vm.ActiveBox!;
            _watchedBox.StartWatching();
            // Lazy: loads only when never loaded for this path (tab switches back are instant).
            _ = _watchedBox.EnsureFolderLoadedAsync();
        }
        else
        {
            if (_watchedBox != null)
            {
                _watchedBox.StopWatching();
                _watchedBox = null;
            }
            // Ensure no other tab is left watching (e.g. after roll)
            if (_vm.BoxContainerVm != null)
            {
                foreach (var t in _vm.BoxContainerVm.Tabs.Where(t => t.IsFolderPortal && t.IsWatching))
                    t.StopWatching();
            }
        }
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isRenaming)
        {
            CommitRename();
            return;
        }

        // A fast double-click toggles roll. Two distinct clicks separated by a gap (a "slow double-click",
        // like Explorer's rename gesture) starts an inline rename.
        if (e.ClickCount == 2)
        {
            _lastTitleClick = null;
            RollButton_Click(sender, e);
            return;
        }

        if (_lastTitleClick != null && _vm.ActiveBox != null &&
            (DateTime.UtcNow - _lastTitleClick.Value).TotalMilliseconds <= 1200)
        {
            _lastTitleClick = null;
            BeginRename();
            return;
        }

        _lastTitleClick = DateTime.UtcNow;
        _vm.DragStartBounds = _vm.Bounds;
        _drag.BeginTitleDrag(e);
    }

    private void TitleArea_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            // A right-click that belongs to a drag (cancel it, or the release that just ended one)
            // must not open the box menu either - same guard the box body uses.
            if (WindowDragController.IsContextMenuSuppressed)
            {
                e.Handled = true;
                return;
            }
            // Commits an in-progress rename first so the menu never opens over the editor.
            if (_isRenaming) CommitRename();
            BoxMenu.PlacementTarget = HeaderBorder;
            BoxMenu.Placement = PlacementMode.MousePoint;
            BoxMenu.IsOpen = true;
            e.Handled = true;
        }
        catch { }
    }

    private void MenuRename_Click(object sender, RoutedEventArgs e)
    {
        try { BeginRename(); } catch { }
    }

    private void TitleArea_MouseMove(object sender, MouseEventArgs e)
    {
        _drag.TitleDrag(e);
        if (_drag.IsDragging)
        {
            _lastTitleClick = null; // a real drag cancels the pending rename gesture
            UpdateMergeTargetDuringDrag();
        }
    }

    private void TitleArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool wasDragging = _drag.IsDragging;
        _drag.EndTitleDrag(e);
        if (wasDragging)
        {
            CompleteMergeIfAny();
            if (_vm.RollDirection == null)
            {
                var dir = DetectRollDirection();
                if (dir != null)
                {
                    _effectiveDir = dir.Value;
                }
                else
                {
                    _effectiveDir = RollDirection.Top;//restore to default
                }
            }
            else
            {
                _effectiveDir = _vm.RollDirection.Value;
            }

            if (_vm.IsRolled)
            {
                ApplyRoll();
            }
        }
        else
        {
            _mergeTarget = null;
        }
        _vm.DragStartBounds = null;
    }

    private void AddTab_Click(object sender, RoutedEventArgs e)
    {
        _vm.AddTabCommand.Execute(null);
        UpdateBody();
    }

    private async void RemoveTab_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ActiveBox is { IsDefault: true })
        {
            await _dialogs.ShowMessageAsync(Localization.Loc.Get("Box.CannotDeleteDefault"), new DialogOptions { Title = Localization.Loc.Get("Box.CannotDeleteDefaultTitle") });
            return;
        }

        if (_vm.ActiveBox is { Items.Count: > 0 })
        {
            var confirmed = await _dialogs.ShowConfirmAsync(
                Localization.Loc.Get("Box.ConfirmDelete"),
                new DialogOptions { Title = Localization.Loc.Get("Dialog.ConfirmDeleteTitle"), PrimaryButtonText = Localization.Loc.Get("Dialog.Delete"), PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Danger });
            if (!confirmed)
            {
                return;
            }
        }

        _vm.RemoveTabCommand.Execute(null);
        UpdateBody();
    }

    private void AddFolderPortal_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.BoxContainerVm == null) return;
        var vm = _vm.BoxContainerVm.AddTab("Folder Portal");
        vm.BoxType = BoxType.FolderPortal;
        vm.FolderPath = null;
        vm.FolderPortalViewMode = FolderPortalViewMode.Details;
        UpdateBody();
        _save();
    }

    private async void MenuBoxType_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ActiveBox is null || _vm.ActiveBox.IsDefault) return;
        var tag = (sender as FrameworkElement)?.Tag as string;
        BoxType newType = tag == "FolderPortal" ? BoxType.FolderPortal : BoxType.DesktopItems;
        if (_vm.ActiveBox.BoxType == newType) return;

        // DesktopItems -> FolderPortal with items: move to default box
        if (_vm.ActiveBox.BoxType == BoxType.DesktopItems && newType == BoxType.FolderPortal && _vm.ActiveBox.Items.Count > 0)
        {
            var confirmed = await _dialogs.ShowConfirmAsync(
                Localization.Loc.Get("Box.ConfirmSwitch"),
                new DialogOptions { Title = Localization.Loc.Get("Box.ConfirmSwitchTitle"), PrimaryButtonText = Localization.Loc.Get("Box.Switch"), PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Caution });
            if (!confirmed) return;

            // Move items to default via BoxContainerViewModel helper (reuse MoveDesktopItemsToDefault)
            var doomed = _vm.ActiveBox.Model;
            var boxService = App.Services.GetRequiredService<IBoxService>();
            var defaultBox = boxService.GetBoxes().FirstOrDefault(b => b.IsDefault);
            if (defaultBox != null && defaultBox.Id != doomed.Id)
            {
                foreach (var item in doomed.Items.ToList())
                    defaultBox.Items.Add(item);
            }
            doomed.Items.Clear();
            // The BoxViewModel Items will update via CollectionChanged
        }

        _vm.ActiveBox.BoxType = newType;
        if (newType == BoxType.FolderPortal)
        {
            // Ensure view mode valid
            if (_vm.ActiveBox.FolderPath == null) _vm.ActiveBox.FolderPath = null;
        }
        UpdateBody();
        _save();
    }

    private void MenuFolderView_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.ActiveBox is null || _vm.ActiveBox.BoxType != BoxType.FolderPortal) return;
        var tag = (sender as FrameworkElement)?.Tag as string;
        _vm.ActiveBox.FolderPortalViewMode = tag == "Details" ? FolderPortalViewMode.Details : FolderPortalViewMode.Icons;
        UpdateBody();
        _save();
    }

    private void RollButton_Click(object sender, RoutedEventArgs e)
    {
        // Lock only blocks window move/resize — rolling is still allowed.
        _vm.IsRolled = !_vm.IsRolled;
        ApplyRoll(animate: true);
        _save();
    }

    private void LockButton_Click(object sender, RoutedEventArgs e) => ToggleLock();

    private void ToggleLock()
    {
        _vm.IsLocked = !_vm.IsLocked;
        // UpdateLockVisuals + ApplyRoll also run via OnContainerPropertyChanged, but apply
        // immediately so the title bar and menu stay in sync even if the event is delayed.
        UpdateLockVisuals();
        ApplyRoll();
        _save();
    }

    /// <summary>Keeps the title-bar lock button and the context-menu lock item visually in sync.</summary>
    private void UpdateLockVisuals() => SyncLockVisuals();

    private void SyncLockVisuals()
    {
        bool locked = _vm.IsLocked;
        LockIcon.Symbol = locked
            ? Wpf.Ui.Controls.SymbolRegular.LockClosed24
            : Wpf.Ui.Controls.SymbolRegular.LockOpen24;
        //LockButton.ToolTip = locked ? "Unlock" : "Lock";
        MenuLockItem.IsChecked = locked;
        //MenuLockItem.Header = locked ? "Unlock" : "Lock";
        MenuLockItem.Icon = Application.Current.FindResource(locked ? "ItemIcon_Locked" : "ItemIcon_UnLocked") as object ?? MenuLockItem.Icon;
    }

    /// <summary>
    /// Sets the roll direction. A non-null value is an explicit user choice (persisted, overrides snap
    /// detection) and immediately rolls the container to that edge. <c>null</c> restores auto-detection.
    /// </summary>
    private void SetRollDirection(RollDirection? dir)
    {
        _vm.RollDirection = dir;
        if (dir == null)
        {
            var detected = DetectRollDirection();
            if (detected != null)
            {
                _effectiveDir = detected.Value;
            }
        }
        else
        {
            _effectiveDir = dir.Value;
            _vm.IsRolled = true;
        }

        if (_vm.IsRolled)
        {
            ApplyRoll(animate: true);
            _save();
        }
    }

    private void MenuSetRollDir_Click(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)?.Tag as string;
        RollDirection? dir = tag switch
        {
            "Top" => RollDirection.Top,
            "Bottom" => RollDirection.Bottom,
            "Left" => RollDirection.Left,
            "Right" => RollDirection.Right,
            _ => null,
        };
        SetRollDirection(dir);
    }

    /// <summary>
    /// Builds the on-screen rectangle for the rolled TitleBar strip, snapped to the given edge of the full
    /// (unrolled) <see cref="DesktopItemContainer"/> bounds.
    /// </summary>
    private RectD GetRolledRect(RectD full, RollDirection dir)
    {
        double headerH = _headerThickness;
        double stripW = headerH;
        return dir switch
        {
            RollDirection.Bottom => RectD.FromXYWH(full.X, full.Y + full.Height - headerH, full.Width, headerH),
            RollDirection.Left => RectD.FromXYWH(full.X, full.Y, stripW, full.Height),
            RollDirection.Right => RectD.FromXYWH(full.X + full.Width - stripW, full.Y, stripW, full.Height),
            _ => RectD.FromXYWH(full.X, full.Y, full.Width, headerH), // Top
        };
    }

    /// <summary>Applies the current roll state and direction to the window geometry, chrome and TitleBar orientation.</summary>
    private void ApplyRoll(bool animate = false)
    {
        // An animation still in flight is completed first so a new transition starts from a known
        // rect (and any non-user apply snaps straight to the final state).
        if (_rollAnim is { } running)
        {
            var target = running.To;
            StopRollAnimationHandler();
            try
            {
                Left = target.X;
                Top = target.Y;
                Width = target.Width;
                Height = target.Height;
            }
            catch { }
        }

        if (animate && CanAnimateRoll())
        {
            var from = RectD.FromXYWH(Left, Top, Width, Height);
            var to = GetDisplayedRect();
            if (!RectsClose(from, to))
            {
                StartRollAnimation(from, to);
                return;
            }
        }

        ApplyRollFinal();
    }

    private void ApplyRollFinal()
    {
        // Clear the animation-only fixed body size before normal layout/UpdateChrome so the final
        // unrolled size, wrapping and scrollbars are exact (and rolled stays collapsed).
        BodyContent.Width = double.NaN;
        BodyContent.Height = double.NaN;
        BodyContent.HorizontalAlignment = HorizontalAlignment.Stretch;
        BodyContent.VerticalAlignment = VerticalAlignment.Stretch;

        // Capture the unrotated header thickness. Once rolled Left/Right the header is rotated and spans
        // the full window height, so its measured height can no longer stand in for the strip thickness.
        // Measure with infinity so we get the natural (unrolled) header height even while the window is
        // already collapsed into a rolled strip; ActualHeight would just echo the strip height and shrink
        // the title bar on every toggle. Never let it shrink below the largest value seen.
        if (HeaderContent.LayoutTransform == null)
        {
            HeaderBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (HeaderBorder.DesiredSize.Height > 0)
            {
                _headerThickness = Math.Max(_headerThickness, HeaderBorder.DesiredSize.Height);
            }
        }

        // Animations temporarily relax Max/Min; restore the unrestricted maximum for both states.
        MaxWidth = double.PositiveInfinity;
        MaxHeight = double.PositiveInfinity;

        if (!_vm.IsRolled)
        {
            BodyContent.Visibility = Visibility.Visible;
            MinHeight = 120;
            MinWidth = 160;
            ResizeMode = _vm.IsLocked ? ResizeMode.NoResize : ResizeMode.CanResize;
            Left = _vm.Left;
            Top = _vm.Top;
            Width = _vm.Width;
            Height = _vm.Height;
            ApplyTitleOrientation(RollDirection.Top);
            UpdateChrome();
            UpdateRollIcon();
            UpdateLockVisuals();
            ManageFolderWatcher();
            return;
        }

        ResizeMode = ResizeMode.NoResize;

        var rect = GetDisplayedRect();

        BodyContent.Visibility = Visibility.Collapsed;
        TabStrip.Visibility = Visibility.Collapsed;

        double headerH = _headerThickness;
        double stripW = headerH;
        MinHeight = _effectiveDir is RollDirection.Top or RollDirection.Bottom ? headerH : 120;
        MinWidth = _effectiveDir is RollDirection.Left or RollDirection.Right ? stripW : 160;

        Left = rect.X;
        Top = rect.Y;
        Width = rect.Width;
        Height = rect.Height;

        ApplyTitleOrientation(_effectiveDir);
        UpdateChrome();
        UpdateRollIcon();
        ManageFolderWatcher();
    }

    private static bool RectsClose(RectD a, RectD b)
        => Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5
        && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;

    private bool CanAnimateRoll()
    {
        try
        {
            if (!IsLoaded || !IsVisible || WindowState != WindowState.Normal || IsClosing || IsClosed)
            {
                return false;
            }
            if (_drag.IsDragging || WindowDragController.IsTitleDragging || IsAnyDragging())
            {
                return false;
            }
            if (new WindowInteropHelper(this).Handle == IntPtr.Zero)
            {
                return false;
            }
            if (!SystemParameters.ClientAreaAnimation || !SystemParameters.UIEffects)
            {
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartRollAnimation(RectD from, RectD to)
    {
        // Relax or disable size coercion BEFORE any intermediate frame is applied so WPF never
        // clamps the window back to MinWidth/MinHeight mid-flight.
        ResizeMode = ResizeMode.NoResize;
        MinWidth = 0;
        MinHeight = 0;
        MaxWidth = double.PositiveInfinity;
        MaxHeight = double.PositiveInfinity;

        // Keep the body visible while the window shrinks/grows so it is clipped naturally by the
        // window instead of blanking out mid-transition; the final pass collapses/reveals it.
        // Keep/include the TabStrip for the whole transition when the box has tabs so it is
        // clipped/revealed with the window instead of popping in at the end (which shifted the
        // body down). Pin the body to a fixed max content size so ScrollViewers/scrollbars/item
        // wrapping lay out ONCE at animation start instead of reflowing on every frame.
        BodyContent.Visibility = Visibility.Visible;
        bool hasTabs = _vm.BoxContainerVm?.ShowTabs == true;
        TabStrip.Visibility = hasTabs ? Visibility.Visible : Visibility.Collapsed;
        double bodyW = Math.Max(from.Width, to.Width);
        double tabH = 0;
        if (hasTabs)
        {
            TabStrip.Measure(new Size(bodyW, double.PositiveInfinity));
            tabH = TabStrip.DesiredSize.Height;
            if (tabH <= 0 && TabStrip.ActualHeight > 0)
            {
                tabH = TabStrip.ActualHeight;
            }
            if (tabH <= 0)
            {
                tabH = 30;
            }
        }

        double bodyH = Math.Max(0, Math.Max(from.Height, to.Height) - _headerThickness - tabH);
        BodyContent.Width = bodyW;
        BodyContent.Height = bodyH;
        BodyContent.HorizontalAlignment = HorizontalAlignment.Left;
        BodyContent.VerticalAlignment = VerticalAlignment.Top;
        if (_vm.IsRolled)
        {
            try { ManageFolderWatcher(); } catch { }
        }

        // Horizontal rolls need the header rotated for the whole transition.
        ApplyTitleOrientation(_vm.IsRolled ? _effectiveDir : RollDirection.Top);
        UpdateRollIcon();

        bool topDirection = _effectiveDir == RollDirection.Top;
        var anim = new RollAnimation
        {
            From = from,
            To = to,
            DurationMs = topDirection ? TopRollAnimationDurationMs : RollAnimationDurationMs,
            UseQuadraticEaseOut = topDirection,
            StartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
        };
        anim.Handler = OnRollAnimationFrame;
        _rollAnim = anim;
        CompositionTarget.Rendering += anim.Handler;
    }

    private void OnRollAnimationFrame(object? sender, EventArgs e)
    {
        var anim = _rollAnim;
        if (anim is null)
        {
            return;
        }

        double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - anim.StartTimestamp)
            * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double t = elapsedMs / anim.DurationMs;
        if (t >= 1.0 || double.IsNaN(t))
        {
            CompleteRollAnimation();
            return;
        }
        if (t < 0)
        {
            t = 0;
        }

        double eased;
        if (anim.UseQuadraticEaseOut)
        {
            // Quadratic ease-out for the height-only Top unroll: immediate response on the first
            // frame, with ~90% of the height change by ~123 ms and a visible tail to 180 ms.
            double inv = 1.0 - t;
            eased = 1.0 - inv * inv;
        }
        else
        {
            // Cubic ease-out for the directions that also move the window origin.
            double inv = 1.0 - t;
            eased = 1.0 - inv * inv * inv;
        }
        var from = anim.From;
        var to = anim.To;
        try
        {
            Left = from.X + (to.X - from.X) * eased;
            Top = from.Y + (to.Y - from.Y) * eased;
            Width = from.Width + (to.Width - from.Width) * eased;
            Height = from.Height + (to.Height - from.Height) * eased;
        }
        catch
        {
            CompleteRollAnimation();
        }
    }

    private void CompleteRollAnimation()
    {
        var anim = _rollAnim;
        if (anim is null)
        {
            return;
        }
        StopRollAnimationHandler();
        try
        {
            Left = anim.To.X;
            Top = anim.To.Y;
            Width = anim.To.Width;
            Height = anim.To.Height;
        }
        catch { }
        ApplyRollFinal();
    }

    private void StopRollAnimationHandler()
    {
        var anim = _rollAnim;
        if (anim is null)
        {
            return;
        }
        _rollAnim = null;
        try { CompositionTarget.Rendering -= anim.Handler; } catch { }
    }

    /// <summary>Stops any roll transition; with <paramref name="snap"/> the final state is applied immediately.</summary>
    private void CancelRollAnimation(bool snap)
    {
        var anim = _rollAnim;
        if (anim is null)
        {
            return;
        }
        StopRollAnimationHandler();
        if (!snap)
        {
            return;
        }
        try
        {
            Left = anim.To.X;
            Top = anim.To.Y;
            Width = anim.To.Width;
            Height = anim.To.Height;
            ApplyRollFinal();
        }
        catch { }
    }

    /// <summary>
    /// Positions the TitleBar on the rolled edge and rotates the header content so a Left/Right roll reads
    /// as a vertical TitleBar. When not rolled the TitleBar stays at the top, unrotated.
    /// </summary>
    private void ApplyTitleOrientation(RollDirection dir)
    {
        DockPanel.SetDock(HeaderBorder, dir switch
        {
            RollDirection.Bottom => Dock.Bottom,
            RollDirection.Left => Dock.Left,
            RollDirection.Right => Dock.Right,
            _ => Dock.Top,
        });

        double angle = dir switch
        {
            RollDirection.Left => 90,
            RollDirection.Right => -90,
            _ => 0,
        };
        HeaderContent.LayoutTransform = angle == 0 ? null! : new RotateTransform(-90);
    }

    private void UpdateRollIcon()
    {
        if (!_vm.IsRolled)
        {
            RollIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Subtract24;//FullScreenMinimize24, ArrowMinimize24,ArrowMinimizeVertical24
            RollButton.ToolTip = Localization.Loc.Get("Box.Roll");
            return;
        }

        RollIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.FullScreenMaximize24;
        RollButton.ToolTip = Localization.Loc.Get("Box.Unroll");
    }

    /// <summary>
    /// Maps a dragged/displayed bounds rectangle back onto the (unrolled) container bounds. The collapsed
    /// dimension is preserved so the "home" size survives rolling; the moved strip anchors the home rect.
    /// </summary>
    private void ApplyDraggedBounds(RectD r)
    {
        double headerH = _headerThickness;
        double stripW = headerH;

        if (!_vm.IsRolled)
        {
            _vm.Left = r.X;
            _vm.Top = r.Y;
            _vm.Width = r.Width;
            _vm.Height = r.Height;
            ClampBoundsToWorkArea();
            return;
        }

        switch (_effectiveDir)
        {
            case RollDirection.Top:
                _vm.Left = r.X;
                _vm.Top = r.Y;
                break;
            case RollDirection.Bottom:
                _vm.Left = r.X;
                _vm.Top = r.Y - _vm.Height + headerH;
                break;
            case RollDirection.Left:
                _vm.Left = r.X;
                _vm.Top = r.Y;
                break;
            case RollDirection.Right:
                _vm.Left = r.X - _vm.Width + stripW;
                _vm.Top = r.Y;
                break;
        }

        // The collapsed strip implies a full-size home; keep that home within the work area so a rolled
        // container can never be dragged/snapped into an off-screen position (and then saved that way).
        ClampBoundsToWorkArea();
    }

    private void ClampBoundsToWorkArea()
    {
        // Live primary area, not the cached SystemParameters.WorkArea: the cache can still hold
        // pre-change values while a scale switch settles.
        var wa = DesktopManager.GetPrimaryWorkAreaDip();
        _vm.Left = Math.Max(wa.X, Math.Min(_vm.Left, wa.Right - _vm.Width));
        _vm.Top = Math.Max(wa.Y, Math.Min(_vm.Top, wa.Bottom - _vm.Height));
    }

    private static RectD ClampToWorkArea(RectD rect)
    {
        var wa = DesktopManager.GetPrimaryWorkAreaDip();
        double x = Math.Max(wa.X, Math.Min(rect.X, wa.Right - rect.Width));
        double y = Math.Max(wa.Y, Math.Min(rect.Y, wa.Bottom - rect.Height));
        return RectD.FromXYWH(x, y, rect.Width, rect.Height);
    }

    /// <summary>
    /// Detects which work-area edge the TitleBar is flush against after a drag (i.e. where it snapped) and
    /// returns that as the roll direction. Horizontal edges (Top/Bottom) take priority over vertical ones so
    /// a corner snap (e.g. TopLeft, bottomRight) yields a Top/Bottom roll, not Left/Right. Returns null when
    /// not near any edge (caller keeps the current value).
    /// </summary>
    private RollDirection? DetectRollDirection()
    {
        var wa = SystemParameters.WorkArea;
        double left = this.Left, top = this.Top, right = this.Left + this.Width, bottom = this.Top + this.Height;
        double dl = left - wa.Left;
        double dr = wa.Right - right;
        double dt = top - wa.Top;
        double db = wa.Bottom - bottom;
        double threshold = 40;

        bool nearH = dt <= threshold || db <= threshold;
        bool nearV = dl <= threshold || dr <= threshold;

        if (nearH)
        {
            return dt <= db ? RollDirection.Top : RollDirection.Bottom;
        }

        if (nearV)
        {
            return dl <= dr ? RollDirection.Left : RollDirection.Right;
        }

        return null;
    }

    private void TitleText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Rename is now driven by a slow double-click on the TitleBar (see TitleArea_MouseLeftButtonDown);
        // let the event bubble to the TitleBar handler. This stub keeps the XAML wiring intact.
    }

    private void BeginRename()
    {
        if (_vm.ActiveBox == null || _isRenaming)
        {
            return;
        }

        _isRenaming = true;
        // Snapshot: the box commits every keystroke (PropertyChanged), so cancel must
        // restore rather than just hide the editor.
        _renameOriginal = _vm.ActiveBox.Name;
        TitleEdit.Text = _vm.ActiveBox.Name;
        TitleText.Visibility = Visibility.Collapsed;
        // The icon sits in the title layer, which the centred editor overlays - on a narrow box they
        // collide. SetCurrentValue, not assignment: assigning would drop the IsFolderPortal binding
        // and leave the icon showing on every later box.
        TitleFolderIcon.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        TitleEdit.Visibility = Visibility.Visible;
        TitleEdit.Focus();
        TitleEdit.SelectAll();
    }

    private void TitleEdit_LostFocus(object sender, RoutedEventArgs e) => CommitRename();

    private void TitleEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRename();
        }
        else if (e.Key == Key.Escape)
        {
            try
            {
                if (_vm.ActiveBox != null && _renameOriginal != null)
                    _vm.ActiveBox.Name = _renameOriginal;
            }
            catch { }
            _renameOriginal = null;
            _isRenaming = false;
            TitleEdit.Visibility = Visibility.Collapsed;
            TitleText.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
            TitleText.Visibility = Visibility.Visible;
            e.Handled = true;
        }
    }

    private void CommitRename()
    {
        if (!_isRenaming)
        {
            return;
        }

        _isRenaming = false;
        _renameOriginal = null;

        if (_vm.ActiveBox != null)
        {
            _vm.ActiveBox.Name = TitleEdit.Text;
        }

        TitleText.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();

        TitleEdit.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        // Restore the icon from its binding by re-evaluating it, not by hard-coding a value.
        BindingOperations.GetBindingExpression(TitleFolderIcon, UIElement.VisibilityProperty)?.UpdateTarget();
        _save();
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        BoxMenu.PlacementTarget = MenuButton;
        BoxMenu.IsOpen = true;
    }

    private async void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.BoxContainerVm != null && _vm.BoxContainerVm.Tabs.Any(t => t.Items.Count > 0))
        {
            if (_vm.BoxContainerVm.Tabs.Any(t => t.IsDefault == true))
            {
                await _dialogs.ShowMessageAsync(Localization.Loc.Get("Box.CannotDeleteDefault"), new DialogOptions { Title = Localization.Loc.Get("Box.CannotDeleteDefaultTitle") });
                return;
            }

            var confirmed = await _dialogs.ShowConfirmAsync(
                Localization.Loc.Get("Box.ConfirmDelete"),
                new DialogOptions { Title = Localization.Loc.Get("Dialog.ConfirmDeleteTitle"), PrimaryButtonText = Localization.Loc.Get("Dialog.Delete"), PrimaryButtonAppearance = Wpf.Ui.Controls.ControlAppearance.Danger });
            if (!confirmed)
            {
                return;
            }
        }

        _host.RemoveContainer(_vm);
        _save();
        Close();
    }

    private async void MenuHide_Click(object sender, RoutedEventArgs e)
    {
        await ContainerHideHint.MaybeShowAsync(this);
        App.Services.GetRequiredService<DesktopManager>().HideContainer(_vm.Id);
        _save();
    }

    private void MenuLock_Click(object sender, RoutedEventArgs e) => ToggleLock();

    // --- Tab drag (custom mouse-driven; no OLE, so the OS "no-drop" cursor never appears) ---

    private BoxViewModel? _dragTab;
    private bool _tabDragging;
    private bool _suppressTabDragUntilMouseUp;
    private Point _dragStart;
    private Point _lastDragPoint;
    private Point _lastWindowRel;           // last window-relative cursor point, for the debug A/B compare
    private BoxContainerWindow? _dropWindow;    // container currently under the cursor (owns the drop visuals)
    private int _tabDropIndex = -1;             // insertion index within _dropWindow
    private ContainerViewModel? _mergeTarget;
    private Brush? _origBorderBrush;
    private Thickness _origBorderThickness;
    private bool _tabStripTempShown;
    private Button? _dragButton;            // the tab button being dragged; hidden while dragging
    private UIElement? _dragContainer;        // ItemContainer ContentPresenter collapsed so TabStripPanel snaps remaining tabs
    private TabDragGhostWindow? _tabGhost;
    private Point _tabGhostOffset;
    private double _dragTabOriginalWidth;
    private double _dragTabOriginalHeight;

    private TabStripPanel? GetTabPanel() => FindVisualChild<TabStripPanel>(TabItems);
    private static TabStripPanel? GetTabPanelFor(BoxContainerWindow w) => FindVisualChild<TabStripPanel>(w.TabItems);

    /// <summary>When true, a click-through overlay draws the computed drop-target rectangles and cursor
    /// point during a tab drag, so the coordinate maths can be verified visually. Set to false to disable.</summary>
    public static bool DragDebugEnabled = false;
    private DragDebugOverlay? _debugOverlay;

    private void Tab_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { Tag: BoxViewModel box })
        {
            _dragTab = box;
            _dragButton = (Button)sender;
            _tabDragging = false;
            _dragStart = e.GetPosition(this);
        }
    }

    private void Tab_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_suppressTabDragUntilMouseUp)
        {
            if (e.LeftButton == MouseButtonState.Released) _suppressTabDragUntilMouseUp = false;
            return;
        }

        if (_dragTab == null)
        {
            return;
        }

        if (_vm.IsLocked)
        {
            return;
        }

        if (!_tabDragging)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            if (!IsActive) return;

            if ((e.GetPosition(this) - _dragStart).Length < SystemParameters.MinimumHorizontalDragDistance)
            {
                return;
            }

            _tabDragging = true;
            WindowDragController.DraggingSourceWindow = this;
            Mouse.OverrideCursor = Cursors.SizeAll;
            // Chrome-like: collapse the dragged container so TabStripPanel snaps remaining tabs to fill its space.
            // The ghost shows the dragged tab; panel GapIndex will show insertion gap in target window.
            double ghostW = _dragButton != null && _dragButton.ActualWidth > 0 ? _dragButton.ActualWidth : 120;
            double ghostH = _dragButton != null && _dragButton.ActualHeight > 0 ? _dragButton.ActualHeight : TabStrip.ActualHeight > 0 ? TabStrip.ActualHeight : 28;
            _dragTabOriginalWidth = ghostW;
            _dragTabOriginalHeight = ghostH;
            if (_vm.BoxContainerVm != null)
            {
                int fromIdx = _vm.BoxContainerVm.Tabs.IndexOf(_dragTab!);
                if (fromIdx >= 0 && TabItems.ItemContainerGenerator.ContainerFromIndex(fromIdx) is UIElement c)
                {
                    _dragContainer = c;
                    _dragContainer.Visibility = Visibility.Collapsed;
                }
                else if (_dragButton != null)
                {
                    _dragButton.Visibility = Visibility.Collapsed;
                }
            }
            _tabGhost = new TabDragGhostWindow(_dragTab.Name, _dragTab.IsFolderPortal, ghostW, ghostH);
            _tabGhostOffset = _dragButton != null ? e.GetPosition(_dragButton) : new Point(ghostW / 2, ghostH / 2);
            _tabGhost.Show();
            PositionTabGhost(e);
            RootBorder.CaptureMouse();

            if (DragDebugEnabled)
            {
                _debugOverlay ??= new DragDebugOverlay();
                if (!_debugOverlay.IsVisible)
                {
                    _debugOverlay.Show();
                }
            }
        }

        _lastWindowRel = e.GetPosition(this);
        _lastDragPoint = GetScreenDragPoint(e);
        UpdateTabDropTarget(_lastDragPoint);
        PositionTabGhost(e);
    }

    /// <summary>
    /// Screen (DIP) cursor position used for hit-testing in <c>FindContainerWindowAt</c>.
    /// <c>e.GetPosition(this)</c> stays accurate while the tab button holds mouse capture (and even when
    /// the cursor is over another window), and <c>PointToScreen</c> maps it to the same DIP screen space
    /// that every <c>w.PointToScreen</c> / <c>FindContainerWindowAt</c> comparison uses. We deliberately
    /// avoid converting <c>GetCursorPos</c>'s device pixels, because that requires the primary-monitor DPI
    /// while <c>VisualTreeHelper.GetDpi(this)</c> may report a different (non-primary) monitor's DPI.
    /// </summary>
    private Point GetScreenDragPoint(MouseEventArgs e) => this.PointToScreen(e.GetPosition(this));

    private void PositionTabGhost(MouseEventArgs e)
    {
        if (_tabGhost == null || _dragButton == null) return;
        if (!Win32Apis.GetCursorPos(out POINT pt)) return;
        var ghostSrc = PresentationSource.FromVisual(_tabGhost);
        if (ghostSrc == null) return;

        // Match ghost width to target tabs if they are wider; restore original in empty area.
        if (_dropWindow != null)
        {
            var targetPanel = GetTabPanelFor(_dropWindow);
            if (targetPanel != null && _dropWindow._vm.BoxContainerVm != null)
            {
                _dropWindow.TabStrip.UpdateLayout();
                int visible = _dropWindow._vm.BoxContainerVm.Tabs.Count;
                // Target shows gap while dragging, so available width for tabs is W - GapWidth
                double stripW = _dropWindow.TabStrip.ActualWidth;
                double gap = targetPanel.GapIndex >= 0 ? targetPanel.GapWidth : 0;
                double targetTabW = visible > 0 ? (stripW - gap) / visible : _dragTabOriginalWidth;
                // Only enlarge (as requested) — keep original width when target tabs are narrower
                double desiredW = targetTabW < _dragTabOriginalWidth ? targetTabW : _dragTabOriginalWidth;
                if (System.Math.Abs(_tabGhost.Width - desiredW) > 0.5)
                    _tabGhost.Width = desiredW;
            }
        }
        else
        {
            if (System.Math.Abs(_tabGhost.Width - _dragTabOriginalWidth) > 0.5)
                _tabGhost.Width = _dragTabOriginalWidth;
        }

        Point cursorGhost = ghostSrc.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        double x = cursorGhost.X - _tabGhostOffset.X;
        double y;
        if (_dropWindow != null)
        {
            _dropWindow.TabStrip.UpdateLayout();
            FrameworkElement tabRef = _dropWindow.TabStrip;
            Point tabScreenPhysical = tabRef.PointToScreen(new Point(0, 0));
            Point tabScreenGhost = ghostSrc.CompositionTarget.TransformFromDevice.Transform(tabScreenPhysical);
            double tabH = tabRef.ActualHeight;
            y = tabScreenGhost.Y + (tabH - _tabGhost.Height) / 2;
            Point stripScreenPhysical = _dropWindow.TabStrip.PointToScreen(new Point(0, 0));
            Point stripGhost = ghostSrc.CompositionTarget.TransformFromDevice.Transform(stripScreenPhysical);
            double stripW = _dropWindow.TabStrip.ActualWidth;
            double minX = stripGhost.X;
            double maxX = stripGhost.X + stripW - _tabGhost.Width;
            x = Math.Max(minX, Math.Min(x, maxX));
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - _tabGhost.Width));
            y = cursorGhost.Y - _tabGhostOffset.Y;
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - _tabGhost.Height));
        }
        _tabGhost.Left = x;
        _tabGhost.Top = y;
    }

    internal double GetTabStripScreenY() => TabStrip.PointToScreen(new Point(0, 0)).Y;

    private void Tab_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragTab == null)
        {
            return;
        }

        if (_tabDragging)
        {
            // Recompute from the release point so a stale last-move position can't drive the drop.
            _lastWindowRel = e.GetPosition(this);
            _lastDragPoint = GetScreenDragPoint(e);
            UpdateTabDropTarget(_lastDragPoint);

            Mouse.Capture(null);
            Mouse.OverrideCursor = null;
            PerformTabDrop();
            _dropWindow?.UpdateChrome();
            ClearTabDropVisuals();
            _debugOverlay?.Hide();
            this.UpdateChrome();
            // Chrome-like cleanup: ghost and source gap
            if (_tabGhost != null) { _tabGhost.Close(); _tabGhost = null; }
            if (_dragContainer != null) { _dragContainer.Visibility = Visibility.Visible; _dragContainer = null; }
            else if (_dragButton != null) _dragButton.Visibility = Visibility.Visible;
            _tabDragging = false;
            var srcTabWin = WindowDragController.DraggingSourceWindow;
            if (WindowDragController.DraggingSourceWindow == this) WindowDragController.DraggingSourceWindow = null;
            (srcTabWin as WidgetWindow)?.UpdateChrome();
            ClearTabGap();
        }
        else if (_vm.BoxContainerVm != null)
        {
            // A plain click (no drag) selects the tab.
            int idx = _vm.BoxContainerVm.Tabs.IndexOf(_dragTab);
            if (idx >= 0)
            {
                _vm.BoxContainerVm.SelectedIndex = idx;
                UpdateBody();
            }
        }

        _dragButton = null;
        _dragTab = null;
        _tabDragging = false;
        var srcTabWin2 = WindowDragController.DraggingSourceWindow;
        if (WindowDragController.DraggingSourceWindow == this) WindowDragController.DraggingSourceWindow = null;
        (srcTabWin2 as WidgetWindow)?.UpdateChrome();
    }

    /// <summary>
    /// Owner of the Ctrl+C / Ctrl+X / Ctrl+V shortcuts, for BOTH body types.
    /// </summary>
    /// <remarks>
    /// <para>
    /// These live at window level on purpose. They used to be split: paste was handled here but
    /// only for <see cref="BoxType.DesktopItems"/>, while copy and cut sat in each control's own
    /// key handler and therefore only fired when an item happened to be focused - and not at all in
    /// a folder portal, because the window-level branch skipped them. That split is exactly how
    /// "paste works in a box, copy and cut do nothing in a portal" happened.
    /// </para>
    /// <para>
    /// A Window tunnels <c>PreviewKeyDown</c> ahead of every focused element, so handling it here
    /// and marking it handled is sufficient and leaves exactly one owner. The controls therefore
    /// do NOT also handle these keys: two owners would drift apart, which is the bug this replaced.
    /// </para>
    /// </remarks>
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_tabDragging && e.Key == Key.Escape)
        {
            CancelTabDrag();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            // Escape leaves filter mode, but ONLY when nothing is being renamed: the title editor
            // and the per-item rename popups own Escape while they are open, and a Window tunnels
            // PreviewKeyDown ahead of them, so handling it here unconditionally would close the
            // filter instead of cancelling the rename the user asked to cancel.
            bool renaming = _isRenaming ||
                            BoxContent?.HasRenamingItem == true ||
                            FolderPortalContent?.HasRenamingItem == true;

            if (!renaming && FilterBorder?.Visibility == Visibility.Visible)
            {
                ExitFilterMode();
                e.Handled = true;
                return;
            }

            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Z && _vm.HasUndo)
        {
            _vm.UndoCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5)
        {
            RefreshActiveBox();
            e.Handled = true;
            return;
        }

        // Ctrl+F and F4 both mean "search this box". When the box is already up, EnterFilterMode
        // is exactly the "let me type a different search" behaviour: it focuses and selects what is
        // there, so the next keystroke replaces it instead of appending.
        bool openSearch = e.Key == Key.F4 ||
                          (e.Key == Key.F &&
                           (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control);

        if (openSearch)
        {
            // While a name is being edited the editor owns the keyboard - stealing focus would commit
            // the rename mid-word, and the same reason ESC defers to it above.
            if (!_isRenaming)
            {
                EnterFilterMode();
                e.Handled = true;
            }

            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        // Menu key / Shift+F10 opens the same custom item menu; text boxes keep their own
        // context-menu behavior (filter box, inline rename). Route to whichever body has focus,
        // falling back to the active tab's body.
        if ((key == Key.Apps || (shift && key == Key.F10)) &&
            e.OriginalSource is not TextBoxBase &&
            e.OriginalSource is not PasswordBox &&
            !_isRenaming &&
            BoxContent?.HasRenamingItem != true &&
            FolderPortalContent?.HasRenamingItem != true)
        {
            bool keyboardMenuHandled;
            if (BoxContent is { IsKeyboardFocusWithin: true } focusedBox)
            {
                keyboardMenuHandled = focusedBox.ShowKeyboardContextMenu();
            }
            else if (FolderPortalContent is { IsKeyboardFocusWithin: true } focusedPortal)
            {
                keyboardMenuHandled = focusedPortal.ShowKeyboardContextMenu();
            }
            else if (_vm.ActiveBox?.BoxType == BoxType.FolderPortal && FolderPortalContent is { } activePortal)
            {
                keyboardMenuHandled = activePortal.ShowKeyboardContextMenu();
            }
            else
            {
                keyboardMenuHandled = BoxContent?.ShowKeyboardContextMenu() == true;
            }

            if (keyboardMenuHandled)
            {
                e.Handled = true;
                return;
            }
        }

        // Ctrl+A: select all (works even with no focused item).
        if (ctrl && key == Key.A)
        {
            if (_vm.ActiveBox?.BoxType == BoxType.FolderPortal)
            {
                FolderPortalContent?.SelectAllFolderItems();
            }
            else if (BoxContent?.DataContext is Maktaby.ViewModels.BoxViewModel boxVm)
            {
                foreach (var it in boxVm.Items) it.IsSelected = true;
            }
            e.Handled = true;
            return;
        }

        if (!ctrl || key is not (Key.C or Key.X or Key.V))
        {
            return;
        }

        // Never steal a keystroke from a text box - the box title and the rename popups live in
        // this window, and typing "c" into a name must not copy anything.
        if (e.OriginalSource is TextBox or PasswordBox) { return; }

        bool handled;

        if (_vm.ActiveBox?.BoxType == BoxType.FolderPortal)
        {
            var portal = FolderPortalContent;
            handled = portal is null
                ? false
                : key switch
                {
                    Key.C => portal.CopySelectedItems(cut: false),
                    Key.X => portal.CopySelectedItems(cut: true),
                    _ => await portal.PasteIntoFolderAsync(),
                };
        }
        else if (BoxContent is { } box)
        {
            handled = key switch
            {
                Key.C => box.CopySelectedItems(cut: false),
                Key.X => box.CopySelectedItems(cut: true),
                _ => await box.PasteFromClipboard() > 0,
            };
        }
        else
        {
            handled = false;
        }

        if (handled) { e.Handled = true; }
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Any non-left click cancels tab drag (right/middle/XButton).
        if (_tabDragging && e.ChangedButton != MouseButton.Left)
        {
            CancelTabDrag();
            e.Handled = true;
        }
    }

    private void CancelTabDrag()
    {
        if (_dragTab is null)
        {
            return;
        }

        _suppressTabDragUntilMouseUp = true;
        if (_tabGhost != null) { _tabGhost.Close(); _tabGhost = null; }
        if (_dragContainer != null) { _dragContainer.Visibility = Visibility.Visible; _dragContainer = null; }
        else if (_dragButton != null) _dragButton.Visibility = Visibility.Visible;
        _dragTab = null;
        _tabDragging = false;
        if (WindowDragController.DraggingSourceWindow == this) WindowDragController.DraggingSourceWindow = null;
        _dragButton = null;
        Mouse.OverrideCursor = null;
        Mouse.Capture(null);
        ClearTabDropVisuals();
        ClearTabGap();
        _debugOverlay?.Hide();
    }

    private System.Windows.Threading.DispatcherTimer? _tabHoverTimer;
    private BoxViewModel? _pendingHoverTab;

    private void TabItem_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DndFormats.BoxItems) && !e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent("Shell IDList Array")) return;
        if (sender is Button { Tag: BoxViewModel vm } && _vm.BoxContainerVm != null)
        {
            _pendingHoverTab = vm;
            StartTabHoverTimer();
            e.Effects = DragDropEffects.Copy | DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void TabItem_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DndFormats.BoxItems) && !e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent("Shell IDList Array")) return;
        if (sender is Button { Tag: BoxViewModel vm } && _vm.BoxContainerVm != null)
        {
            if (_pendingHoverTab != vm)
            {
                _pendingHoverTab = vm;
                StartTabHoverTimer();
            }
            BringToFrontForDrag();
            e.Effects = DragDropEffects.Copy | DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void TabItem_DragLeave(object sender, DragEventArgs e)
    {
        // Leaving the tab cancels its pending switch: a fast sweep across the strip arms and
        // cancels each tab in turn, so only a genuine 400 ms dwell ever fires. (Position checks
        // can't do this — IsMouseOver freezes inside an OLE drag loop and cursor math proved
        // fragile here; routed enter/leave is the reliable signal.)
        if (sender is Button { Tag: BoxViewModel vm } && ReferenceEquals(_pendingHoverTab, vm))
        {
            _pendingHoverTab = null;
            try { _tabHoverTimer?.Stop(); } catch { }
        }
    }

    private void StartTabHoverTimer()
    {
        _tabHoverTimer?.Stop();
        _tabHoverTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _tabHoverTimer.Tick += (s, ev) =>
        {
            _tabHoverTimer.Stop();
            var pending = _pendingHoverTab;
            _pendingHoverTab = null;
            if (pending is null || _vm.BoxContainerVm is null || !_vm.BoxContainerVm.Tabs.Contains(pending))
            {
                return;
            }

            // No position check here by design: leaving the button cancels via DragLeave
            // above, so a firing timer always means an uninterrupted 400 ms dwell.
            int idx = _vm.BoxContainerVm.Tabs.IndexOf(pending);
            if (idx >= 0 && idx != _vm.BoxContainerVm.SelectedIndex)
            {
                _vm.BoxContainerVm.SelectedIndex = idx;
                UpdateBody();
                Activate();
            }
        };
        _tabHoverTimer.Start();
    }

    private async void TabItem_Drop(object sender, DragEventArgs e)
    {
        _tabHoverTimer?.Stop();
        _pendingHoverTab = null;
        if (sender is not Button { Tag: BoxViewModel targetBox } || _vm.BoxContainerVm == null) return;
        int idx = _vm.BoxContainerVm.Tabs.IndexOf(targetBox);
        if (idx >= 0 && idx != _vm.BoxContainerVm.SelectedIndex)
        {
            _vm.BoxContainerVm.SelectedIndex = idx;
            UpdateBody();
            Activate();
        }
        // Direct drop onto tab appends to that box
        if (e.Data.GetDataPresent(DndFormats.BoxItems) || e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent("Shell IDList Array"))
        {
            var moved = await DropHelper.AddToBoxAsync(targetBox, _host, e, -1);
            if (e.Handled)
            {
                if (moved != null && moved.Count > 0)
                {
                    foreach (var m in moved)
                    {
                        var vm = targetBox.Items.FirstOrDefault(i => i.Model == m);
                        if (vm != null) vm.IsSelected = true;
                    }
                }

                // The moved items arrive as new item instances whose IsFilteredOut is default, so an
                // active filter has to be re-applied or the arrivals show regardless of it.
                targetBox.SetFilter(_filterText);
                _save();
            }
        }
        e.Handled = true;
    }

    /// <summary>
    /// The tab strip uses a <see cref="UniformGrid"/> whose column count is bound to the tab count. While a
    /// tab is dragged (and collapsed) we drop the column count by one so the remaining tabs fill the strip
    /// instead of leaving a gap. The binding reasserts the real count once the model changes on drop.
    /// </summary>
    private void SetTabColumnsForDrag()
    {
        if (_vm.BoxContainerVm == null)
        {
            return;
        }

        var ug = FindVisualChild<UniformGrid>(TabItems);
        if (ug != null)
        {
            if (_tabDragging)
            {
                // Do NOT shrink Columns to count-1: UniformGrid with Rows=1 and 3 children + Columns=2
                // wraps the 3rd child to row 1 (clipped by MaxHeight 36) so right tabs "disappear".
                // Keep original binding; the dragged tab's cell stays empty but visible tabs stay in
                // row 0. Gap-fill is handled by animating suffix tabs left (see AnimateTabGap) if needed.
                // Intentionally keep Columns = Tabs.Count to avoid wrap.
            }
            else
            {
                // Restore the binding so future tab-count changes keep the strip in sync.
                BindingOperations.SetBinding(
                    ug,
                    UniformGrid.ColumnsProperty,
                    new Binding("BoxContainerVm.Tabs.Count") { Source = this.DataContext, Mode = BindingMode.OneWay });
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t)
            {
                return t;
            }

            var inner = FindVisualChild<T>(child);
            if (inner != null)
            {
                return inner;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves and renders the drop target for the current cursor position. The target window owns
    /// the visual feedback (vertical insertion indicator + a temporarily-revealed tab strip), so the
    /// same logic drives both reordering within this container and merging into another.
    /// </summary>
    private void UpdateTabDropTarget(Point p)
    {
        var target = FindContainerWindowAt(p);

        if (target != _dropWindow)
        {
            // Cursor left the previous target: clear its indicator and gap
            _dropWindow?.HideTabDropIndicator();
            _dropWindow?.ClearTabGap();
            _dropWindow?.RestoreTabStripTemp();
            _dropWindow = target;

            if (target != null)
            {
                target.ShowTabStripTemp();    // reveal the strip if it was hidden (single tab)
                target.BringToFrontForDrag(); // keep the target (and its indicator) above neighbours
            }
        }

        if (target == null)
        {
            _tabDropIndex = -1;
            return;
        }

        // Always show the vertical drop indicator while the cursor is over a container.
        _tabDropIndex = target.ComputeInsertionIndex(p);
        target.ShowTabDropIndicator(_tabDropIndex);
        target.AnimateTabGap(_tabDropIndex);

        DrawTabDragDebug(p);
    }

    private void DrawTabDragDebug(Point p)
    {
        if (_debugOverlay is not { IsVisible: true })
        {
            return;
        }

        _debugOverlay.Clear();

        // Cursor markers: red computed dot, blue WPF reference dot (should coincide), a full crosshair,
        // and a live coordinate read-out, so the exact cursor position can be read against the rectangles.
        var oldScreen = this.PointToScreen(_lastWindowRel);
        _debugOverlay.DrawPoint(p.X, p.Y, Brushes.Red, "cursor (calc)");
        _debugOverlay.DrawPoint(oldScreen.X, oldScreen.Y, Brushes.Blue, "cursor (ref)");
        _debugOverlay.DrawCrosshair(p.X, p.Y, Brushes.Red);
        _debugOverlay.DrawTextAt(p.X, p.Y, $"cursor {p.X:0},{p.Y:0}", Brushes.Red);

        const double tolerance = 50;

        // Each container: actual window bounds (white), tolerance hit area (yellow/cyan), and every
        // visible tab rectangle with its index, so gaps and misalignment are easy to spot.
        foreach (var w in Application.Current.Windows.OfType<BoxContainerWindow>())
        {
            if (w._vm?.BoxContainerVm == null)
            {
                continue;
            }

            var tl = w.PointToScreen(new Point(0, 0));
            bool isSelf = w == this;
            Brush boundsStroke = isSelf ? Brushes.Yellow : Brushes.Cyan;

            _debugOverlay.DrawRect(tl.X, tl.Y, w.ActualWidth, w.ActualHeight, Brushes.White, isSelf ? "SELF" : "OTHER");
            _debugOverlay.DrawRect(tl.X - tolerance, tl.Y - tolerance, w.ActualWidth + tolerance * 2, w.ActualHeight + tolerance * 2, boundsStroke);

            var bounds = w.GetVisibleTabBounds();
            for (int i = 0; i < bounds.Count; i++)
            {
                _debugOverlay.DrawRect(bounds[i].Left, tl.Y, bounds[i].Right - bounds[i].Left, 30, boundsStroke, $"{(isSelf ? "S" : "O")}{i}");
            }
        }

        // The gap left by the hidden dragged tab in the source window — visualises the "tabs not filling
        // width" problem by outlining exactly where the collapsed tab used to sit. Computed from the
        // uniform-grid cell geometry so it stays valid even before the strip has fully laid out.
        //if (_dragTab != null && _vm.BoxContainerVm != null)
        //{
        //    int from = _vm.BoxContainerVm.Tabs.IndexOf(_dragTab);
        //    int count = _vm.BoxContainerVm.Tabs.Count;
        //    if (from >= 0 && count > 0)
        //    {
        //        var stripTl = TabStrip.PointToScreen(new Point(0, 0));
        //        double innerLeft = stripTl.X + TabStrip.Padding.Left;
        //        double innerRight = TabStrip.PointToScreen(new Point(TabStrip.ActualWidth, 0)).X - TabStrip.Padding.Right;
        //        double innerW = innerRight - innerLeft;
        //        double cell = innerW / count;
        //        double gapLeft = innerLeft + from * cell;

        //        _debugOverlay.DrawRect(gapLeft, stripTl.Y, cell, TabStrip.ActualHeight, Brushes.Magenta, "GAP");
        //    }
        //}

        var target = FindContainerWindowAt(p);
        if (target != null)
        {
            var itl = target.PointToScreen(new Point(0, 0));
            _debugOverlay.DrawRect(itl.X, itl.Y, target.ActualWidth, target.ActualHeight, Brushes.Lime, "TARGET");

            foreach (var (l, r) in target.GetVisibleTabBounds())
            {
                _debugOverlay.DrawRect(l, itl.Y, r - l, 30, Brushes.Orange);
            }

            _debugOverlay.DrawText(
                $"cursor p        = {p.X:0},{p.Y:0}\n" +
                $"target          = {(target == this ? "SELF" : target.TitleText?.Text ?? "?")}\n" +
                $"insertion index = {_tabDropIndex}");
        }
        else
        {
            _debugOverlay.DrawText(
                $"cursor p        = {p.X:0},{p.Y:0}\n" +
                $"target          = NONE (empty desktop, would spawn new container)");
        }
    }

    private void ClearTabDropVisuals()
    {
        _dropWindow?.HideTabDropIndicator();
        _dropWindow?.ClearTabGap();
        _dropWindow?.RestoreTabStripTemp();
        _dropWindow = null;
        _tabDropIndex = -1;
        ClearTabGap();
        UpdateChrome();
    }

    private void PerformTabDrop()
    {
        if (_dragTab == null)
        {
            return;
        }

        var box = _dragTab.Model;

        if (_dropWindow == null)
        {
            // Released over empty desktop: create a new container at the cursor.
            // GetCursorPos (device px) divided by THIS window's DPI gives true screen DIPs.
            // The old PointToScreen value is device-pixel space and was fed straight into the DIP
            // WorkArea math — on any scaled display the container landed far from the cursor.
            Point p;
            var dpi = VisualTreeHelper.GetDpi(this);
            if (Win32Apis.GetCursorPos(out POINT cp))
            {
                p = new Point(cp.X / dpi.DpiScaleX, cp.Y / dpi.DpiScaleY);
            }
            else
            {
                p = new Point(_lastDragPoint.X / dpi.DpiScaleX, _lastDragPoint.Y / dpi.DpiScaleY);
            }

            var wa = SystemParameters.WorkArea;
            double left = Math.Max(wa.Left, Math.Min(p.X, wa.Right - 240));
            double top = Math.Max(wa.Top, Math.Min(p.Y, wa.Bottom - 200));
            _host.MoveBoxToNewContainer(box, _vm, left, top);
            _vm.ClearUndoState();
            _save();
            // Activate the newly created container window.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var newVm = _host.Containers.FirstOrDefault(c => c.BoxContainerVm != null && c.BoxContainerVm.Tabs.Any(t => t.Model == box));
                var newWin = newVm != null ? FindWindowFor(newVm) : null;
                newWin?.Activate();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (_dropWindow == this && _vm.BoxContainerVm != null)
        {
            int from = _vm.BoxContainerVm.Tabs.IndexOf(_dragTab);
            _vm.BoxContainerVm.MoveTab(from, _tabDropIndex);
            _vm.ClearUndoState();
            Activate();
            _save();
        }
        else
        {
            // Merge into another container at the indicated insertion index; make it the active tab.
            var targetVm = _dropWindow._vm;
            _host.MoveBoxToContainer(box, _vm, targetVm, _tabDropIndex);
            _vm.ClearUndoState();
            targetVm.ClearUndoState();
            // Activate target window so dropped tab selection is visible.
            _dropWindow.Activate();
            // Ensure the moved box becomes active tab in target (MoveBoxToContainer may already, but enforce)
            if (targetVm.BoxContainerVm != null)
            {
                var movedIdx = targetVm.BoxContainerVm.Tabs.IndexOf(_dragTab);
                if (movedIdx >= 0) targetVm.BoxContainerVm.SelectedIndex = movedIdx;
            }
            _save();
        }
    }

    const double tolerance = 5;
    private BoxContainerWindow? FindContainerWindowAt(Point p)
    {
        // A small tolerance lets a dragged tab "stick" to a container when the cursor is just outside
        // its window edge (e.g. nudged past the right edge, or over a rolled container's collapsed body)
        // instead of being treated as empty desktop — which would otherwise spawn a brand-new container.

        BoxContainerWindow? self = null;
        BoxContainerWindow? other = null;

        foreach (var w in Application.Current.Windows.OfType<BoxContainerWindow>())
        {
            if (w._vm.BoxContainerVm == null)
            {
                continue; // Custom widgets are not tab targets.
            }
            //checks using local point instead (works)
            var localPoint = w.PointFromScreen(p);

            if (localPoint.X < -tolerance ||
                localPoint.Y < -tolerance ||
                localPoint.X > w.ActualWidth + tolerance ||
                localPoint.Y > w.ActualHeight + tolerance)
            {
                continue;
            }

            // Prefer another container over the source when both contain the point (e.g. stacked
            // containers), so dragging onto an overlapping neighbor merges into it.
            if (w == this)
            {
                self = w;
            }
            else
            {
                other ??= w;
            }
        }

        return other ?? self;
    }

    /// <summary>
    /// Returns the on-screen left/right edges of every visible tab except the one being dragged (which is
    /// conceptually lifted out of the strip), in left-to-right order. Used to compute both the insertion
    /// index and where to draw the drop indicator.
    /// </summary>
    private List<(double Left, double Right)> GetVisibleTabBounds(bool includeDraggingTap = true)
    {
        var bounds = new List<(double, double)>();
        if (TabItems.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
        {
            return bounds;
        }

        int from = _dragTab != null && _vm.BoxContainerVm != null && _vm.BoxContainerVm.Tabs.Contains(_dragTab)
            ? _vm.BoxContainerVm.Tabs.IndexOf(_dragTab)
            : -1;

        int count = TabItems.Items.Count;
        for (int i = 0; i < count; i++)
        {
            if (!includeDraggingTap && i == from)
            {
                continue; // the dragged tab is lifted out; it defines no gap
            }

            if (TabItems.ItemContainerGenerator.ContainerFromIndex(i) is not UIElement container || !container.IsVisible)
            {
                continue;
            }

            // PointToScreen includes RenderTransform (our gap animation). For hit-testing we need the
            // layout bounds without the animated offset, otherwise thresholds drift as we animate.
            double tx = 0;
            if (container.RenderTransform is TranslateTransform tt) tx = tt.X;
            var sLeft = container.PointToScreen(new Point(-tx, 0)).X;
            var sRight = container.PointToScreen(new Point(container.RenderSize.Width - tx, 0)).X;
            bounds.Add((sLeft, sRight));
            //bounds.Add((topLeft.X, topLeft.X + container.RenderSize.Width));
        }

        return bounds;
    }

    private int ComputeInsertionIndex(Point screenP)
    {
        var bounds = GetVisibleTabBounds(includeDraggingTap: false);
        int index = 0;
        for (int bi = 0; bi < bounds.Count; bi++)
        {
            var (left, right) = bounds[bi];
            var tWidth = right - left;
            bool isLast = bi == bounds.Count - 1;
            // Small gap: most of tab is "before", only near right edge counts as "after".
            // Far-right tab gets larger zone so dropping at end is easy.
            var threshold = right - (isLast ? tWidth * 0.5 : Math.Min(tWidth * 0.25, 20));
            if (screenP.X > threshold)
            {
                index++;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    private void ShowTabDropIndicator(int index)
    {
        // Use actual visible tab bounds so indicator stays aligned even with UniformGrid rounding
        // and small-gap shift (not full tab width). Falls back to estimated layout if not generated.
        var bounds = GetVisibleTabBounds(includeDraggingTap: false);
        double localX;
        if (bounds.Count == 0)
        {
            localX = TabStrip.Padding.Left;
        }
        else if (index <= 0)
        {
            var screenBoundaryX = bounds[0].Left;
            localX = TabStrip.PointFromScreen(new Point(screenBoundaryX, 0)).X;
        }
        else if (index >= bounds.Count)
        {
            var screenBoundaryX = bounds[^1].Right;
            localX = TabStrip.PointFromScreen(new Point(screenBoundaryX, 0)).X - 1.5;
        }
        else
        {
            var screenBoundaryX = bounds[index].Left;
            localX = TabStrip.PointFromScreen(new Point(screenBoundaryX, 0)).X;
        }
        TabDropIndicator.Margin = new Thickness(localX, 0, 0, 0);
        TabDropIndicator.Visibility = Visibility.Visible;
    }

    private void HideTabDropIndicator() => TabDropIndicator.Visibility = Visibility.Collapsed;

    private const double TabGapWidth = 22;
    private int _animatedGapIndex = int.MinValue;

    private void AnimateTabGap(int index)
    {
        // TabStripPanel reserves GapWidth at GapIndex via layout (no TranslateTransform overflow).
        // Layout distributes remaining width uniformly so last tab never clips beyond window.
        if (index == _animatedGapIndex) return;
        _animatedGapIndex = index;
        var panel = GetTabPanel();
        if (panel != null) panel.GapIndex = index;
    }

    private void ClearTabGap()
    {
        _animatedGapIndex = int.MinValue;
        var panel = GetTabPanel();
        if (panel != null) panel.GapIndex = -1;
    }

    private void ClearAllTabGaps()
    {
        foreach (var w in System.Windows.Application.Current.Windows.OfType<BoxContainerWindow>())
            w.ClearTabGap();
    }

    private void Window_DragEnter(object sender, DragEventArgs e) => HandleContainerDragOver(e);

    private void Window_DragOver(object sender, DragEventArgs e) => HandleContainerDragOver(e);

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        // Only clear the highlight when the pointer actually leaves the window, not when it crosses
        // between child elements (which also raise DragLeave that bubbles here).
        if (e.OriginalSource is DependencyObject d && RootBorder.IsAncestorOf(d))
        {
            return;
        }

        HideDropHighlight();
    }

    private void Window_DragAnyEnter(object sender, DragEventArgs e)
    {
        (WindowDragController.DraggingSourceWindow as WidgetWindow)?.UpdateChrome();
        UpdateChrome();
    }
    private void Window_DragAnyOver(object sender, DragEventArgs e)
    {
        (WindowDragController.DraggingSourceWindow as WidgetWindow)?.UpdateChrome();
        UpdateChrome();
    }
    private void Window_DragAnyLeave(object sender, DragEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        (WindowDragController.DraggingSourceWindow as WidgetWindow)?.UpdateChrome();
        UpdateChrome();
    }, System.Windows.Threading.DispatcherPriority.Input);

    private void Window_Drop(object sender, DragEventArgs e)
    {
        HideDropHighlight();

        if (!IsValidContainerDrop(e))
        {
            // Dropped back onto its own (or an invalid) container: treat as a cancel, never a move.
            e.Handled = true;
            return;
        }

        var source = (ContainerViewModel)e.Data.GetData(DndFormats.SourceContainer)!;
        var box = e.Data.GetData(DndFormats.Box) as Box;

        if (box != null)
        {
            Activate();
            _host.MoveBoxToContainer(box, source, _vm);
            // Activate target and select moved box
            Activate();
            if (_vm.BoxContainerVm != null && box != null)
            {
                var tab = _vm.BoxContainerVm.Tabs.FirstOrDefault(t => t.Model == box);
                if (tab != null) _vm.BoxContainerVm.SelectedIndex = _vm.BoxContainerVm.Tabs.IndexOf(tab);
                UpdateBody();
            }
        }
        else
        {
            Activate();
            _host.MergeContainersWithUndo(source, _vm);
            Activate();
        }

        e.Handled = true;
        _save();
    }

    private void HandleContainerDragOver(DragEventArgs e)
    {
        if (IsValidContainerDrop(e))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            ShowDropHighlight();
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            HideDropHighlight();
        }
    }

    private bool IsValidContainerDrop(DragEventArgs e)
    {
        // Only BoxContainer-type containers participate; drop must originate from a different BoxContainer.
        if (_vm.BoxContainerVm == null || !e.Data.GetDataPresent(DndFormats.SourceContainer))
        {
            return false;
        }

        if (e.Data.GetData(DndFormats.SourceContainer) is not ContainerViewModel source)
        {
            return false;
        }

        return source.Id != _vm.Id && source.BoxContainerVm != null;
    }

    internal void ShowDropHighlight()
    {
        if (_origBorderBrush == null)
        {
            _origBorderBrush = RootBorder.BorderBrush;
            _origBorderThickness = RootBorder.BorderThickness;
        }

        RootBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0xB0));
        RootBorder.BorderThickness = new Thickness(3);
    }

    internal void HideDropHighlight()
    {
        if (_origBorderBrush == null)
        {
            return;
        }

        RootBorder.BorderBrush = _origBorderBrush;
        RootBorder.BorderThickness = _origBorderThickness;
        _origBorderBrush = null;
    }

    /// <summary>Raises this window above its sibling containers so its drop highlight is visible during a drag.</summary>
    internal void BringToFrontForDrag()
    {
        if (_layerHwnd != IntPtr.Zero) return;
        _zOrder.SetZOrder(_layerHwnd, ZOrderTarget.Top);
    }

    /// <summary>Reveals the tab strip while the cursor is over this container during a drag, even when it is
    /// normally hidden (a single tab). <see cref="RestoreTabStripTemp"/> reverts to the bound visibility.</summary>
    internal void ShowTabStripTemp()
    {
        if (TabStrip.Visibility != Visibility.Visible)
        {
            TabStrip.Visibility = Visibility.Visible;
            _tabStripTempShown = true;
        }
    }

    internal void RestoreTabStripTemp()
    {
        if (_tabStripTempShown)
        {
            _tabStripTempShown = false;
            UpdateChrome(); // re-establish the hover/focus-driven visibility
        }
    }

    /// <summary>
    /// While the existing window-move gesture is in progress, checks whether this container's centre is
    /// over another <see cref="DesktopItemContainerType.BoxContainer"/>. If so, that container is highlighted
    /// as the merge target; on release <see cref="CompleteMergeIfAny"/> merges into it.
    /// </summary>
    private void UpdateMergeTargetDuringDrag()
    {
        if (_vm.BoxContainerVm == null)
        {
            return;
        }

        // Track the pointer itself, not the dragged window's centre, so a merge triggers based on
        // where the cursor actually is rather than the (possibly large) window bounds.
        if (!Win32Apis.GetCursorPos(out var cursorPt))
        {
            return;
        }

        var relative = PointFromScreen(new Point(cursorPt.X, cursorPt.Y));
        double cx = Left + relative.X;
        double cy = Top + relative.Y;

        var newTarget = _host.Containers.FirstOrDefault(c =>
            c.Id != _vm.Id &&
            c.BoxContainerVm != null &&
            !c.IsRolled &&
            ContainsPoint(GetDropRect(c), cx, cy));

        if (newTarget == _mergeTarget)
        {
            return;
        }

        // While merging onto another container, hide the snap guides so only the drop highlight shows.
        _drag.EnableGuides = newTarget == null;

        if (_mergeTarget != null)
        {
            FindWindowFor(_mergeTarget)?.HideDropHighlight();
        }

        _mergeTarget = newTarget;
        if (_mergeTarget != null)
        {
            FindWindowFor(_mergeTarget)?.ShowDropHighlight();
        }
    }

    private void CompleteMergeIfAny()
    {
        var target = _mergeTarget;
        _mergeTarget = null;
        _drag.EnableGuides = true;

        if (target == null)
        {
            return;
        }

        FindWindowFor(target)?.HideDropHighlight();
        FindWindowFor(target)?.Activate();
        foreach (var c in _host.Containers)
        {
            c.ClearUndoState();
        }
        _host.MergeContainersWithUndo(_vm, target);
        _save();
    }

    private static BoxContainerWindow? FindWindowFor(ContainerViewModel vm)
    {
        foreach (Window w in Application.Current.Windows)
        {
            if (w is BoxContainerWindow bw && bw.DataContext == vm)
            {
                return bw;
            }
        }

        return null;
    }

    /// <summary>
    /// The rectangle used for drop / snap detection against <paramref name="c"/>. When the container is
    /// rolled this is its on-screen strip (the visible title bar), not the full (hidden) unrolled bounds.
    /// </summary>
    private static RectD GetDropRect(ContainerViewModel c)
    {
        var w = FindWindowFor(c);
        if (w != null)
        {
            return RectD.FromXYWH(w.Left, w.Top, w.Width, w.Height);
        }

        return c.Bounds;
    }

    private static bool ContainsPoint(RectD r, double x, double y)
    {
        return x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;
    }
}
