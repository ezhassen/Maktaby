using Maktaby.WidgetSdk;
using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Helpers;
using Maktaby.ViewModels;
using Maktaby.Win32.NativeMethods;
using Maktaby.Win32.Services;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Maktaby.Controls;
using Maktaby.Native;
using Wpf.Ui.Appearance;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using Maktaby.Shared.Helpers;
using static Maktaby.Native.Win32Constants;

namespace Maktaby.Views.Containers;

/// <summary>Host window for a native plugin widget (<see cref="DesktopItemContainerType.NativeWidget"/>).
/// Mirrors <see cref="WebWidgetWindow"/>: borderless tool window glued to the desktop layer with an
/// external <see cref="WidgetChromeOverlay"/> (shared via <see cref="IWidgetChromeOwner"/>),
/// manifest-driven resize behavior, visibility-driven plugin suspend/resume, and hybrid
/// interaction detection (WPF routed events on the plugin visual merged with the plugin's
/// opt-in <see cref="INativeWidget"/> events).</summary>
public partial class NativeWidgetWindow : WidgetWindow, IWidgetChromeOwner
{
    public override ContainerViewModel ContainerViewModel { get; }
    Window IWidgetChromeOwner.Window => this;

    private readonly DesktopItemContainer _container;
    private readonly INativeWidgetService _widgetService;
    private INativeWidget? _plugin;
    private NativeWidgetInfo? _info;
    // Settings the widget writes on its own - the weather tab bar persists the chosen view
    // straight from a click, without the Settings dialog ever opening. Without this the value
    // lives only in memory and the next launch silently reverts to the stored file.
    private Maktaby.WidgetSdk.IWidgetSettingsProvider? _pluginProvider;
    private readonly List<EventHandler> _settingsSaveHooks = new();
    private System.Windows.Threading.DispatcherTimer? _settingsSaveTimer;
    private int _loadGeneration;
    private WidgetChromeOverlay? _chromeOverlay;
    private WindowDragController? _drag;
    private IntPtr _layerHwnd = IntPtr.Zero;
    private HwndSource? _hwndSource;
    private HwndSourceHook? _layerHook;
    private bool _isHover;
    private bool _isActive;
    private readonly DesktopManager _desktopManager;
    private bool ShowChromeOnHover = false;

    // ---- render-tier (tier 0 / software rasterization) state ----
    /// <summary>Shared tier-0 fallback: drops the plugin visual tree's cached render-target
    /// bitmaps and freezes the chrome overlay, restoring both on recovery. See
    /// <see cref="Helpers.SoftwareRenderingFallback"/> for why each matters.</summary>
    private readonly Helpers.SoftwareRenderingFallback _softwareFallback = new();

    /// <summary>Live plugin instance, if one is attached (used by auto-pause/diagnostics).</summary>
    internal INativeWidget? Widget => _plugin;
    /// <summary>Live chrome overlay, if one has been created (used by layout diagnostics).</summary>
    internal WidgetChromeOverlay? ChromeOverlay => _chromeOverlay;
    /// <summary>The plugin's visual tree, or null when nothing is attached. This — not
    /// <c>Window.Content</c> — is what the tier-0 fallback and the render census act on: the
    /// host chrome around it is never dropped, so counting it would bury the signal.</summary>
    internal System.Windows.FrameworkElement? PluginVisual => WidgetHost?.Content as System.Windows.FrameworkElement;

    public NativeWidgetWindow(ContainerViewModel vm)
    {
        InitializeComponent();
        ContainerViewModel = vm;
        _container = vm.Model;
        _widgetService = App.Services.GetRequiredService<INativeWidgetService>();
        _desktopManager = App.Services.GetRequiredService<DesktopManager>();

        // Manifest-only resolve here (fast, loads no code); the plugin itself loads async.
        var info = TryResolveInfo();
        ApplyManifest(info?.Manifest);
        Title = string.IsNullOrWhiteSpace(info?.Manifest.Name) ? (info?.Slug ?? "Widget") : info.Manifest.Name;

        Left = _container.Bounds.X;
        Top = _container.Bounds.Y;
        Width = _container.Bounds.Width > 0 ? _container.Bounds.Width : (info?.Manifest.Width ?? 300);
        Height = _container.Bounds.Height > 0 ? _container.Bounds.Height : (info?.Manifest.Height ?? 220);

        LoadNativeWidgetAsync();

        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;
        StateChanged += OnStateChanged;
        // Body-drag phases live on the WINDOW, not on the plugin visual: TitleDrag captures
        // the mouse here once the 4px threshold is crossed, so from that moment move/up are
        // delivered to this window and never reach the plugin.
        PreviewMouseMove += OnHostMouseMove;
        PreviewMouseLeftButtonUp += OnHostMouseUp;
        LostMouseCapture += OnHostLostMouseCapture;
        PreviewKeyDown += OnWidgetPreviewKeyDown;
        try { ApplicationThemeManager.Changed += OnAppThemeChanged; } catch { }
        Activated += (_, _) => { _isActive = true; UpdateChrome(); try { _chromeOverlay?.EnsureAboveOwner(); } catch { } };
        Deactivated += (_, _) => { _isActive = false; _isHover = false; UpdateChrome(); };
    }

    private NativeWidgetInfo? TryResolveInfo()
    {
        try { return _widgetService.TryGetWidget(_container.NativeWidgetName ?? ""); }
        catch { return null; }
    }

    private void LoadNativeWidgetAsync()
    {
        int generation = Interlocked.Increment(ref _loadGeneration);
        _ = LoadNativeWidgetCoreAsync(generation);
    }

    private async Task LoadNativeWidgetCoreAsync(int generation)
    {
        ShowPlaceholder("Loading…", error: false);
        var info = TryResolveInfo();
        if (Volatile.Read(ref _loadGeneration) != generation) return;
        if (info is null)
        {
            ShowPlaceholder($"Native widget '{_container.NativeWidgetName}' not found");
            return;
        }
        if (info.LoadError is not null)
        {
            ShowPlaceholder(info.LoadError);
            return;
        }
        _info = info;
        Title = string.IsNullOrWhiteSpace(info.Manifest.Name) ? info.Slug : info.Manifest.Name;
        ApplyManifest(info.Manifest);

        // Fail closed: untrusted user content never compiles or loads. App widgets are
        // implicitly trusted; user widgets are trusted once per content hash via the
        // gallery Place prompt.
        bool trusted = false;
        try { trusted = _widgetService.IsTrusted(info); } catch { }
        if (!trusted)
        {
            ShowPlaceholder($"Untrusted plugin '{info.Slug}'. Place it from the widget gallery to review and trust it.");
            return;
        }

        INativeWidget plugin;
        try
        {
            // Compile off the UI thread (can take seconds), instantiate on it (WPF
            // requires STA for visual construction — Task.Run would throw).
            string assemblyPath = await Task.Run(() => _widgetService.GetAssemblyPath(info));
            if (Volatile.Read(ref _loadGeneration) != generation) return;
            plugin = _widgetService.CreateInstance(assemblyPath, info);
        }
        catch (NativeWidgetLoadException ex) { ShowPlaceholder(ex.Reason); return; }
        catch (Exception ex) { ShowPlaceholder(ex.Message); return; }
        if (Volatile.Read(ref _loadGeneration) != generation)
        {
            try { plugin.Dispose(); } catch { }
            return;
        }
        AttachPlugin(plugin);
    }

    private void ShowPlaceholder(string text)
    {
        ShowPlaceholder(text, error: true);
    }

    private void ShowPlaceholder(string text, bool error)
    {
        try
        {
            WidgetHost.Content = new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12),
                Foreground = error
                    ? System.Windows.Media.Brushes.IndianRed
                    : System.Windows.Media.Brushes.Gray,
            };
        }
        catch { }
    }

    private void AttachPlugin(INativeWidget plugin)
    {
        DetachPlugin();
        _plugin = plugin;
        FrameworkElement visual;
        try
        {
            visual = plugin.Visual;
            if (visual is null) throw new InvalidOperationException("Plugin returned a null visual.");
        }
        catch (Exception ex)
        {
            ShowPlaceholder(ex.Message);
            try { plugin.Dispose(); } catch { }
            _plugin = null;
            return;
        }
        try
        {
            // Host-detected half of the hybrid interaction model (works with zero plugin code).
            visual.MouseEnter += OnVisualMouseEnter;
            visual.MouseLeave += OnVisualMouseLeave;
            visual.PreviewMouseLeftButtonUp += OnVisualClicked;
            visual.GotFocus += OnVisualFocused;
            visual.LostFocus += OnVisualLostFocus;
            // Plugin-raised half (covers HWND-hosted content the WPF tree cannot see).
            plugin.Entered += OnPluginEntered;
            plugin.Left += OnPluginLeft;
            plugin.Clicked += OnPluginClicked;
            plugin.Focused += OnPluginFocused;
            plugin.Unfocused += OnPluginUnfocused;
            WidgetHost.Content = visual;
        }
        catch (Exception ex)
        {
            ShowPlaceholder(ex.Message);
            try { plugin.Dispose(); } catch { }
            _plugin = null;
            return;
        }
// Settings load after the visual exists: declared defaults show first, stored values
        // apply through ValueChanged (widgets cache them there).
        try
        {
            if (plugin is Maktaby.WidgetSdk.IWidgetSettingsProvider provider && _info != null)
            {
                // Subscribe to the theme BEFORE loading. LoadInto assigns stored values
                // synchronously, so subscribing afterwards would miss the one assignment that
                // matters most — a persisted theme choice would silently never apply.
                foreach (var setting in provider.Settings)
                {
                    if (setting.Kind == Maktaby.WidgetSdk.WidgetSettingKind.Theme)
                    {
                        setting.ValueChanged += OnPluginThemeSettingChanged;
                        break;
                    }
                }
                ApplyAutoThemeDefault(provider);
                App.Services.GetRequiredService<INativeWidgetSettingsService>()
                    .LoadInto(_info, provider, _container.SettingsFileName);
                // Hook AFTER the load, so replaying the stored values does not schedule a
                // redundant write-back of the file we just read.
                HookSettingsAutosave(provider);
            }
        }
        catch { }
        // Theme resolves AFTER the stored values are in, otherwise the first paint always uses
        // defaults and ignores what the user chose.
        ApplyThemeToPlugin();
        // Drag affordance: with the title bar collapsed by default the widget body is the
        // drag surface, so the base control needs a way to move this window.
        InjectWindowMover(plugin);
        // Localization: load the widget's own langs/*.xlf against the active app language and
        // inject it, so {sdk:Loc …} targets resolve and the widget can re-translate live.
        InjectLocalization(plugin);
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            try { plugin.Suspend(); } catch { }
        }
    }

    /// <summary>When the manifest opts into <c>autoTheme</c>, "Auto" becomes the default choice
    /// instead of "Follow app": a widget that paints its own background has a better opinion
    /// about its own legibility than the app-wide theme does. Applied to the DECLARED default
    /// before stored values load, so an explicit user choice is never overwritten and Reset
    /// returns here.</summary>
    private void ApplyAutoThemeDefault(Maktaby.WidgetSdk.IWidgetSettingsProvider provider)
    {
        if (_info?.Manifest.AutoTheme != true) return;
        foreach (var setting in provider.Settings)
        {
            if (setting.Kind != Maktaby.WidgetSdk.WidgetSettingKind.Theme) continue;
            if (setting.GetString() == Maktaby.WidgetSdk.ThemeKeys.FollowApp)
            {
                try { setting.OverrideDefault(Maktaby.WidgetSdk.ThemeKeys.Auto); } catch { }
            }
            break;
        }
    }

    /// <summary>Attaches per-widget localization (the plugin's own langs/*.xlf resolved to the
    /// active app language) and re-injects on every host language switch so the widget
    /// re-translates live. Only <see cref="Maktaby.WidgetSdk.NativeWidgetControl"/> plugins
    /// expose the seam; a bare <see cref="INativeWidget"/> simply gets no localization.</summary>
    private void InjectLocalization(INativeWidget plugin)
    {
        if (_info is null) return;
        try
        {
            if (plugin is not Maktaby.WidgetSdk.NativeWidgetControl nc) return;
            nc.SetLocalization(BuildWidgetLocalization());
            // Re-resolve against the new language on a host language switch. The widget's own
            // LanguageChanged (subscribed inside SetLocalization) then re-translates its
            // {sdk:Loc …} targets and re-applies flow direction. Detached on window close.
            Localization.Loc.LanguageChanged += OnHostLanguageChanged;
        }
        catch { }
    }

    private Core.Services.WidgetLocalization? _widgetLoc;

    private Core.Services.WidgetLocalization BuildWidgetLocalization()
    {
        _widgetLoc = (Core.Services.WidgetLocalization)_widgetService.LoadLocalization(
            _info!,
            Localization.Loc.Current?.Code,
            Localization.Loc.CurrentFlowDirection == System.Windows.FlowDirection.RightToLeft);
        return _widgetLoc;
    }

    private void OnHostLanguageChanged()
    {
        try
        {
            if (_plugin is Maktaby.WidgetSdk.NativeWidgetControl nc && _widgetLoc is not null)
            {
                _widgetLoc.SetActive(
                    Localization.Loc.Current?.Code,
                    Localization.Loc.CurrentFlowDirection == System.Windows.FlowDirection.RightToLeft);
                // Re-point the control at the same instance so its LanguageChanged fires and
                // re-resolves targets (SetActive raises the event the control subscribed to).
                nc.SetLocalization(_widgetLoc);
            }
        }
        catch { }
    }

    /// <summary>Gives a <see cref="Maktaby.WidgetSdk.NativeWidgetControl"/> the ability to move
    /// this window from its own mouse handling. Drives the same <see cref="WindowDragController"/>
    /// the box windows use, so body-drag snaps to screen edges and to other containers, commits
    /// the new bounds to the model, and — unlike the native caption loop — cannot be turned
    /// into a double-click maximize. Refused while the container is locked, which is the same
    /// rule the title-bar drag honours.</summary>
    private void InjectWindowMover(INativeWidget plugin)
    {
        if (plugin is not Maktaby.WidgetSdk.NativeWidgetControl nc) return;
        try
        {
            nc.SetWindowMover(e =>
            {
                if (_container.IsLocked) return;
                try { Activate(); } catch { }
                try { _drag?.BeginTitleDrag(e); } catch { }
            });
        }
        catch { }
    }

    private void OnHostMouseMove(object? sender, MouseEventArgs e)
    {
        try { _drag?.TitleDrag(e); } catch { }
    }

    private void OnHostMouseUp(object? sender, MouseButtonEventArgs e)
    {
        try { _drag?.EndTitleDrag(e); } catch { }
    }

    /// <summary>Last-resort end for a drag that never sees its mouse-up. TitleDrag captures
    /// the mouse on THIS window, so after the threshold is crossed the move/up phases are
    /// delivered here rather than to the plugin visual — which is exactly why these handlers
    /// are on the window and not on the plugin. Losing capture (deactivation, another window
    /// taking the press) leaves the controller dragging forever otherwise.</summary>
    private void OnHostLostMouseCapture(object? sender, MouseEventArgs e)
    {
        try { _drag?.CancelDrag(); } catch { }
    }

    /// <summary>Pushes "the user is engaging with this widget" into the plugin so it can hide its
    /// controls until then. Idempotent, and safe before a plugin is attached.
    ///
    /// The chrome overlay is a SEPARATE window, so this deliberately follows THAT window's
    /// visibility rather than this window's activation state: dragging or resizing the widget
    /// deactivates it while the user is plainly interacting. The drag/resize terms are a
    /// backstop for the window between starting the gesture and the overlay reporting it.</summary>
    private void PushHostEngaged()
    {
        var plugin = _plugin;
        if (plugin is not Maktaby.WidgetSdk.NativeWidgetControl nc) return;
        bool engaged = HeaderIsShown()
                       || (_drag?.IsDragging ?? false)
                       || (_chromeOverlay?.IsDragging ?? false)
                       || (_chromeOverlay?.IsResizing ?? false);
        try { nc.SetHostEngaged(engaged); } catch { }
    }

    private void DetachPlugin()
    {
        // A dropped cache mode belongs to the visual that owned it. Forget the record with
        // the plugin so a later recovery never writes a CacheMode into a detached visual
        // (which would resurrect it and pin its collectible ALC).
        _softwareFallback.ForgetCaches();
        // Flush and unhook BEFORE the plugin goes away: the hooks hold this window, and a
        // pending change would otherwise be dropped on close.
        UnhookSettingsAutosave();
        var plugin = Interlocked.Exchange(ref _plugin, null);
        if (plugin is null) return;
        try
        {
            // Drop the mover first: it closes over this window, and a disposed plugin must
            // not be able to drag a window it is no longer attached to.
            if (plugin is Maktaby.WidgetSdk.NativeWidgetControl nc) nc.SetWindowMover(null);
        }
        catch { }
        try
        {
            FrameworkElement? visual = null;
            try { visual = plugin.Visual; } catch { }
            if (visual is not null)
            {
                visual.MouseEnter -= OnVisualMouseEnter;
                visual.MouseLeave -= OnVisualMouseLeave;
                visual.PreviewMouseLeftButtonUp -= OnVisualClicked;
                visual.GotFocus -= OnVisualFocused;
                visual.LostFocus -= OnVisualLostFocus;
            }
            plugin.Entered -= OnPluginEntered;
            plugin.Left -= OnPluginLeft;
            plugin.Clicked -= OnPluginClicked;
            plugin.Focused -= OnPluginFocused;
            plugin.Unfocused -= OnPluginUnfocused;
        }
        catch { }
        try { WidgetHost.Content = null; } catch { }
        try { plugin.Dispose(); } catch { }
    }

    private void ApplyManifest(NativeWidgetManifest? manifest)
    {
        bool resizable = manifest?.Resizable ?? true;
        if (_container.IsLocked) resizable = false;
        ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        if (_chromeOverlay is not null)
        {
            _chromeOverlay.ResizeMode = ResizeMode;
            // Opt-in only: the overlay stays up for its resize edges and selection border
            // either way, so this collapses the header rather than hiding the window.
            _chromeOverlay.ShowTitleBar = manifest?.ShowTitleBar == true;
        }
    }

    private void ApplyThemeToPlugin()
    {
        var plugin = _plugin;
        if (plugin is null || _info?.Manifest.SupportsTheme != true) return;
        try { plugin.ApplyTheme(ResolveTheme()); } catch { }
    }

    private string? ResolveTheme()
    {
        // The widget's own theme setting wins over everything. "" means follow the app. "auto" is
        // NOT short-circuited to a literal: the host resolves the app theme as usual and the
        // widget decides whether to override it from its own background. Pushing "auto"
        // verbatim would hand the widget no theme to fall back on, and a widget whose
        // background is itself theme-derived would then derive a theme from a card painted
        // with the previous theme — stuck dark, or stuck light, forever.
        string? key = null;
        try
        {
            if (_plugin is Maktaby.WidgetSdk.IWidgetSettingsProvider provider)
            {
                key = provider.Settings
                    .FirstOrDefault(s => s.Kind == Maktaby.WidgetSdk.WidgetSettingKind.Theme)?
                    .GetString();
            }
        }
        catch { }
        if (key == Maktaby.WidgetSdk.ThemeKeys.Light) return "light";
        if (key == Maktaby.WidgetSdk.ThemeKeys.Dark) return "dark";

        string? global = null;
        try { global = App.Services.GetRequiredService<ISettingsService>().UserSettings.DefaultWebWidgetsTheme?.Trim().ToLowerInvariant(); } catch { }
        if (global == "dark") return "dark";
        if (global == "light") return "light";
        try
        {
            var app = ApplicationThemeManager.GetAppTheme();
            if (app == ApplicationTheme.Dark) return "dark";
            if (app == ApplicationTheme.Light) return "light";
            return ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark ? "dark" : "light";
        }
        catch { return null; }
    }

    private void OnPluginThemeSettingChanged(object? sender, EventArgs e)
    {
        try { Dispatcher.BeginInvoke(ApplyThemeToPlugin); } catch { }
    }

    /// <summary>Persists every setting the widget changes by itself. A widget owns its own UI
    /// (the weather tab bar is the case that motivated this), so a click can change a value
    /// with no dialog in sight; the only writer used to be the Settings dialog, which meant the
    /// choice survived until the window was rebuilt and then reverted to whatever the file
    /// happened to say.</summary>
    private void HookSettingsAutosave(Maktaby.WidgetSdk.IWidgetSettingsProvider provider)
    {
        _pluginProvider = provider;
        foreach (var setting in provider.Settings)
        {
            EventHandler hook = (_, _) => ScheduleSettingsSave();
            setting.ValueChanged += hook;
            _settingsSaveHooks.Add(hook);
        }
    }

    /// <summary>Debounced: a text setting fires once per keystroke, and the widget may be
    /// writing several settings in one gesture (switching view also re-renders).</summary>
    private void ScheduleSettingsSave()
    {
        try
        {
            if (_settingsSaveTimer is null)
            {
                _settingsSaveTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(600),
                };
                _settingsSaveTimer.Tick += (_, _) =>
                {
                    _settingsSaveTimer.Stop();
                    SavePluginSettings();
                };
            }
            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }
        catch { }
    }

    private void SavePluginSettings()
    {
        try
        {
            if (_pluginProvider is null || _info is null) return;
            App.Services.GetRequiredService<INativeWidgetSettingsService>()
                .Save(_info, _pluginProvider, _container.SettingsFileName);
        }
        catch
        {
            // Best effort, exactly as the service itself documents: a failed write must never
            // take the widget down.
        }
    }

    /// <summary>Unhooks the autosave and flushes anything still pending. Called before the
    /// plugin is disposed so a change made moments before close is not lost.</summary>
    private void UnhookSettingsAutosave()
    {
        try
        {
            if (_settingsSaveTimer is not null && _settingsSaveTimer.IsEnabled)
            {
                _settingsSaveTimer.Stop();
                SavePluginSettings();
            }
        }
        catch { }
        try
        {
            if (_pluginProvider is not null)
            {
                foreach (var setting in _pluginProvider.Settings)
                    foreach (var hook in _settingsSaveHooks)
                        setting.ValueChanged -= hook;
            }
        }
        catch { }
        _settingsSaveHooks.Clear();
        _pluginProvider = null;
    }

    private void OnAppThemeChanged(ApplicationTheme current, System.Windows.Media.Color systemAccent)
    {
        if (_info?.Manifest.SupportsTheme != true) return;
        try { Dispatcher.BeginInvoke(ApplyThemeToPlugin); } catch { }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
    }
    bool _attached;
    private void Attach()
    {
        if (_attached) return;
        _layerHwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_layerHwnd);
        Win32Apis.RegisterBoxWindow(_layerHwnd);
        _layerHook = DesktopLayer.Attach(this, new DesktopLayer.Options
        {
            Kind = DesktopLayer.Kind.Widget,
            DesktopManager = _desktopManager,
            // Don't enforce the pin while the overlay drags — TitleDrag moves overlay+owner via
            // Left/Top with SWP_NOZORDER; the pin would see a pure z-order change and fight the move.
            KeepBelowSuppressed = () => _chromeOverlay != null && (_chromeOverlay.IsDragging || _chromeOverlay.IsResizing),
            ActiveChanged = active => { _isActive = active; UpdateChrome(); },
            // The overlay must stay directly above this window: showing/raising the owner
            // inserts it at the top and would otherwise bury the overlay behind the widget.
            KeepAbove = () =>
            {
                try { return _chromeOverlay?.Handle ?? IntPtr.Zero; }
                catch { return IntPtr.Zero; }
            },
        });
        EnsureDragController();
        _attached = true;
    }

    /// <summary>Body-drag controller, created once the handle exists (Attach runs on Loaded).
    /// <c>handleHitTest: false</c> on purpose: the resize edges come from the chrome overlay's
    /// own WM_NCHITTEST hook, and this controller must not claim the top band for a title drag
    /// that no longer exists. <c>getHeaderHeight</c> is 0 for the same reason.</summary>
    private void EnsureDragController()
    {
        if (_drag != null) return;
        try
        {
            var monitor = App.Services.GetRequiredService<Core.Interfaces.IMonitorService>();
            var dpi = App.Services.GetRequiredService<Core.Interfaces.IDpiService>();
            var snapping = App.Services.GetRequiredService<Core.Interfaces.IWindowSnappingService>();
            var positioning = App.Services.GetRequiredService<Core.Interfaces.IWindowPositioningService>();
            var containers = App.Services.GetRequiredService<Core.Interfaces.IContainerService>();
            var drag = new WindowDragController(
                this, monitor, dpi, snapping, positioning,
                r =>
                {
                    try
                    {
                        if (!_desktopManager.IsLayoutUpdateActive)
                        {
                            _container.Bounds = r;
                        }
                        Left = r.X;
                        Top = r.Y;
                        Width = r.Width;
                        Height = r.Height;
                    }
                    catch { }
                },
                others =>
                {
                    try
                    {
                        foreach (var c in containers.GetContainers())
                        {
                            if (c.Id != ContainerViewModel.Id && c.IsVisible) others.Add(c.Bounds);
                        }
                    }
                    catch { }
                },
                () => { try { App.Services.GetRequiredService<DesktopManager>().SaveAsyncFireAndForget(); } catch { } },
                () => 0,
                getIsLocked: () => _container.IsLocked,
                handleHitTest: false);
            drag.Attach();
            _drag = drag;
        }
        catch { }
    }

    private void Detach()
    {
        _attached = false;
        try { _drag?.CancelDrag(); } catch { }
        try { _drag?.Detach(); } catch { }
        _drag = null;
        PreviewMouseMove -= OnHostMouseMove;
        PreviewMouseLeftButtonUp -= OnHostMouseUp;
        LostMouseCapture -= OnHostLostMouseCapture;
        DesktopLayer.Detach(_hwndSource, _layerHook);
        _layerHook = null;
        _hwndSource = null;
    }

    private Win11ContextMenu? _activeWidgetMenu;

    public void ShowWidgetMenu(bool keyboardInvoked = false)
    {
        DismissActiveWidgetMenu();

        bool hasSettings = false;
        try { hasSettings = _plugin is Maktaby.WidgetSdk.IWidgetSettingsProvider p && p.Settings.Count > 0; } catch { }

        var host = new WidgetContextMenuHost
        {
            Change = ChangeWidget,
            ExtraItem = hasSettings
                ? new Win11MenuNode
                {
                    Header = Localization.Loc.Get("WidgetMenu.Settings"),
                    Symbol = SymbolRegular.Settings20,
                    Action = OpenWidgetSettings,
                }
                : null,
            Duplicate = DuplicateWidget,
            IsLocked = _container.IsLocked,
            Lock = ToggleWidgetLock,
            Hide = HideWidget,
            Delete = DeleteWidget,
        };

        var menu = new Win11ContextMenu();
        _activeWidgetMenu = menu;
        try
        {
            menu.SetContent(WidgetContextMenuBuilder.Build(host), null, () => WidgetMenuClosed(menu));
            menu.ShowAt(this, keyboardInvoked, useElementPlacement: keyboardInvoked);
        }
        catch
        {
            if (ReferenceEquals(_activeWidgetMenu, menu)) _activeWidgetMenu = null;
            try { menu.DismissForReplacement(); } catch { }
        }
    }

    private void DismissActiveWidgetMenu()
    {
        var previous = _activeWidgetMenu;
        if (previous is null) return;
        _activeWidgetMenu = null;
        try { previous.DismissForReplacement(); } catch { }
    }

    private void WidgetMenuClosed(Win11ContextMenu menu)
    {
        if (!ReferenceEquals(_activeWidgetMenu, menu)) return;
        _activeWidgetMenu = null;
        try { UpdateChrome(); } catch { }
        if (menu.SuppressOwnerFocusRestore) return;
        try
        {
            if (!IsLoaded || IsClosed) return;
            var fg = Win32Apis.GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                ActivateWidget();
            }
            else
            {
                _ = Win32Apis.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == (uint)Environment.ProcessId) ActivateWidget();
            }
        }
        catch { }
    }

    private void RootGrid_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        ShowWidgetMenu();
    }

    private void OnWidgetPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        if (key != Key.Apps && !(shift && key == Key.F10)) return;
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) return;
        e.Handled = true;
        ShowWidgetMenu(keyboardInvoked: true);
    }

    // ---- interaction: WPF-routed half ----
    private void OnVisualMouseEnter(object sender, MouseEventArgs e) => SetHovered(true);
    private void OnVisualMouseLeave(object sender, MouseEventArgs e) => SetHovered(false);
    private void OnVisualClicked(object sender, MouseButtonEventArgs e) => ActivateWidget();
    private void OnVisualFocused(object sender, RoutedEventArgs e) => UpdateChrome();
    private void OnVisualLostFocus(object sender, RoutedEventArgs e) => UpdateChrome();

    // ---- interaction: plugin-raised half ----
    private void OnPluginEntered(object? sender, EventArgs e) => SetHovered(true);
    private void OnPluginLeft(object? sender, EventArgs e)
    {
        // Same guard as the CSS window: ignore leaves while the cursor is physically
        // still inside (plugins can fire them moving between inner elements).
        try
        {
            Win32Apis.GetCursorPos(out var pt);
            if (_layerHwnd != IntPtr.Zero && Win32Apis.GetWindowRect(_layerHwnd, out var rect))
            {
                if (pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= rect.Bottom)
                    return;
            }
        }
        catch { }
        SetHovered(false);
    }
    private void OnPluginClicked(object? sender, EventArgs e) => ActivateWidget();
    private void OnPluginFocused(object? sender, EventArgs e) => UpdateChrome();
    private void OnPluginUnfocused(object? sender, EventArgs e) => UpdateChrome();

    private void SetHovered(bool hover)
    {
        if (_isHover == hover) return;
        _isHover = hover;
        UpdateChrome();
    }

    private void ActivateWidget()
    {
        try { Activate(); } catch { }
        try
        {
            if (_layerHwnd != IntPtr.Zero) Win32Apis.SetForegroundWindow(_layerHwnd);
        }
        catch { }
        _isActive = true;
        UpdateChrome();
    }

    public void SetHover(bool hover) { _isHover = hover; UpdateChrome(); }
    bool HeaderIsShown() => _chromeOverlay?.IsVisible == true;
    bool CanShowHeader()
    {
        bool show = (ShowChromeOnHover && _isHover) || _isActive || this.IsActive || this.IsFocused || (ShowChromeOnHover && IsMouseOver);
        return show;
    }
    public override void UpdateChrome()
    {
        EnsureChromeOverlay();
        // Plugins hide their controls when the user is not engaging. This runs LAST, after the
        // overlay has been shown or hidden, so it observes the chrome window's real state —
        // pushing it earlier read the PREVIOUS overlay visibility and left the widget's
        // controls visible after the chrome had gone. In the early-out paths below the
        // overlay is deliberately left as-is, so the previously pushed value still holds.
        try { FinishUpdateChrome(); } catch { }
    }

    private void FinishUpdateChrome()
    {
        if (_chromeOverlay!.IsDragging || _chromeOverlay.IsResizing) return;
        // Tier 0: the overlay is frozen hidden. Every early-out below must respect that —
        // otherwise the next hover/activation event re-shows it and we are back to
        // re-acquiring a render surface per widget while the driver is degraded.
        if (_softwareFallback.IsFrozen) return;
        // Keep chrome visible while user is interacting with it (mouse down gap before
        // WM_ENTERSIZEMOVE/WM_NCLBUTTONDOWN sets IsDragging).
        if (_chromeOverlay.IsVisible && System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) return;

        bool show = CanShowHeader();
        if (_chromeOverlay != null)
        {
            if (show)
            {
                _chromeOverlay.SyncFromOwner();
                _chromeOverlay.UpdateTitle(Title);
                if (!_chromeOverlay.IsVisible)
                {
                    if (_chromeOverlay.ResizeMode != ResizeMode) _chromeOverlay.ResizeMode = ResizeMode;
                    _chromeOverlay.Show();
                }
                EnsureOverlayAboveHost();
            }
            else if (_chromeOverlay.IsVisible)
            {
                _chromeOverlay.Hide();
            }
            else
            {
                // Keep a hidden overlay tracking the owner (a DPI transition remaps hidden
                // windows too). Invisible move, no model write — SyncFromOwner only aligns it.
                _chromeOverlay.SyncFromOwner();
            }
        }

        // Engagement follows the chrome window's visibility, now that it has been updated.
        // The drag/resize terms keep the widget's controls up for the whole gesture: a drag
        // deactivates this window, so activation state alone would hide them mid-move.
        PushHostEngaged();
    }

    private void EnsureChromeOverlay()
    {
        if (_chromeOverlay != null) return;
        _chromeOverlay = new WidgetChromeOverlay(this);
        _chromeOverlay.UpdateTitle(Title);
        _chromeOverlay.ResizeMode = ResizeMode;
        // Read the manifest here too: ApplyManifest runs before the overlay exists (it is
        // created lazily on the first UpdateChrome), so the flag would otherwise be missed.
        _chromeOverlay.ShowTitleBar = _info?.Manifest.ShowTitleBar == true;
        _chromeOverlay.Deactivated += _chromeOverlay_Deactivated;
    }

    private void _chromeOverlay_Deactivated(object? sender, EventArgs e)
    {
        if (!this.IsActive)
        {
            UpdateChrome();
        }
    }

    internal void EnsureOverlayAboveHost()
    {
        if (_chromeOverlay is null) return;
        var ohwnd = new WindowInteropHelper(_chromeOverlay).Handle;
        if (ohwnd == IntPtr.Zero) return;
        IntPtr ownerH = new WindowInteropHelper(this).Handle;
        if (ownerH == IntPtr.Zero) return;
        User32.SetWindowLongPtr(ohwnd, GWL_HWNDPARENT, ownerH);

        // The owner re-set above does NOT move anything in the z-order; force the overlay
        // directly above the owner so a show/raise that buried it cannot stick.
        try { _chromeOverlay.EnsureAboveOwner(); } catch { }
    }

    private void OpenWidgetSettings()
    {
        if (_plugin is not Maktaby.WidgetSdk.IWidgetSettingsProvider provider || provider.Settings.Count == 0) return;
        if (_info is null) return;
        try
        {
            var svc = App.Services.GetRequiredService<INativeWidgetSettingsService>();
            var w = new Views.AppWindows.WidgetSettingsWindow(_info, provider, svc, _container.SettingsFileName, _widgetLoc) { Owner = this };
            w.ShowDialog();
        }
        catch { }
    }

    private void ChangeWidget()
    {
        var w = new WidgetsListWindow(selectMode: true);
        if (w.ShowDialog() != true) return;
        // Cross-kind pick: a web widget replaces this native widget wholesale at the same bounds.
        if (w.SelectedNativeInfo is null && w.SelectedInfo is not null)
        {
            ReplaceWithWeb(w.SelectedInfo);
            return;
        }
        if (w.SelectedNativeInfo is not null)
        {
            var info = w.SelectedNativeInfo;
            _container.NativeWidgetName = info.Slug;
            Title = string.IsNullOrWhiteSpace(info.Manifest.Name) ? info.Slug : info.Manifest.Name;
            Left = _container.Bounds.X;
            Top = _container.Bounds.Y;
            Width = _container.Bounds.Width > 0 ? _container.Bounds.Width : info.Manifest.Width;
            Height = _container.Bounds.Height > 0 ? _container.Bounds.Height : info.Manifest.Height;
            try { App.Services.GetRequiredService<DesktopManager>().SaveAsyncFireAndForget(); } catch { }
            LoadNativeWidgetAsync();
            UpdateChrome();
        }
    }

    /// <summary>Replaces this native widget with a web one: the old container is removed
    /// (window closes via the collection change) and the web widget is created at the exact
    /// same bounds — creation auto-opens its window activated.</summary>
    private void ReplaceWithWeb(WebWidgetInfo info)
    {
        var bounds = _container.Bounds;
        var dm = App.Services.GetRequiredService<DesktopManager>();
        var main = App.Services.GetRequiredService<MainViewModel>();
        dm.RemoveContainer(_container.Id);
        main.CreateWebWidgetAt(info.Slug, info.Source, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        try { dm.SaveAsyncFireAndForget(); } catch { }
    }

    private void DuplicateWidget()
    {
        var main = App.Services.GetRequiredService<MainViewModel>();
        main.CreateNativeWidgetAt(
            _container.NativeWidgetName ?? "widget",
            _container.Bounds.X + 20, _container.Bounds.Y + 20,
            _container.Bounds.Width, _container.Bounds.Height);
        try { App.Services.GetRequiredService<DesktopManager>().SaveAsyncFireAndForget(); } catch { }
    }

    private void ToggleWidgetLock()
    {
        _container.IsLocked = !_container.IsLocked;
        ApplyManifest(_info?.Manifest);
        try { App.Services.GetRequiredService<DesktopManager>().SaveAsyncFireAndForget(); } catch { }
    }

    private async void HideWidget()
    {
        await ContainerHideHint.MaybeShowAsync(this);
        _desktopManager.HideContainer(_container.Id);
        _desktopManager.SaveAsyncFireAndForget();
    }

    private void DeleteWidget()
    {
        var dm = App.Services.GetRequiredService<DesktopManager>();
        dm.RemoveContainer(_container.Id);
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        var overlay = _chromeOverlay;
        _chromeOverlay = null;
        if (overlay != null)
        {
            try { overlay.Deactivated -= _chromeOverlay_Deactivated; } catch { }
            try { overlay.Owner = null; } catch { }
            try { overlay.Close(); } catch { }
        }
    }

    /// <summary>Detaches and disposes the plugin. Must run BEFORE <see cref="Window.Close"/>:
    /// mirrors the WebView2 shutdown ordering (control out of the visual tree first).
    /// Idempotent — also called from <see cref="OnClosed"/> as a fallback.</summary>
    public void PrepareForClose() => ShutdownPlugin();

    private void ShutdownPlugin()
    {
        Interlocked.Increment(ref _loadGeneration); // invalidate in-flight loads
        try { ApplicationThemeManager.Changed -= OnAppThemeChanged; } catch { }
        DetachPlugin();
    }

    protected override void OnClosed(EventArgs e)
    {
        DismissActiveWidgetMenu();
        PreviewKeyDown -= OnWidgetPreviewKeyDown;
        ShutdownPlugin();
        _chromeOverlay = null;
        try { Localization.Loc.LanguageChanged -= OnHostLanguageChanged; } catch { }
        if (_layerHwnd != IntPtr.Zero) try { Win32Apis.UnregisterBoxWindow(_layerHwnd); } catch { }
        try { Detach(); } catch { }
        try { base.OnClosed(e); } catch { }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded || IsClosing || IsClosed || this.IsBeingDetached()) return;
        if (!IsVisible) _plugin?.Suspend();
        else if (WindowState != WindowState.Minimized) _plugin?.Resume();
    }

    public override bool IsSuspended => Widget?.IsSuspended ?? true;

    public override void Suspend()
    {
        try { Widget?.Suspend(); } catch { }
    }

    public override void Resume()
    {
        try { Widget?.Resume(); } catch { }
    }

    /// <summary>
    /// Tier 0 releases the rendering resources the plugin's visual tree holds, and
    /// recovery hands them back. The reasoning lives in
    /// <see cref="Helpers.SoftwareRenderingFallback"/> — the short version: suspending a
    /// plugin only stops its timers and animations, leaving the visual tree live and still
    /// being GDI-rasterized at tier 0, and the chrome overlay re-acquires its render surface
    /// on every Show/Hide and every owner sync that a resume's DPI remap triggers.
    /// </summary>
    public override void OnRenderTierChanged(bool software)
    {
        if (IsClosing || IsClosed) return;
        try { _softwareFallback.Apply(PluginVisual, _chromeOverlay, software, UpdateChrome); }
        catch { }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded || IsClosing || IsClosed || this.IsBeingDetached()) return;
        if (WindowState == WindowState.Minimized) _plugin?.Suspend();
        else if (IsVisible) _plugin?.Resume();
    }
}
