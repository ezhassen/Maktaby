using Maktaby.Core.Interfaces;
using Maktaby.Helpers;
using Maktaby.Localization;
using Maktaby.Native;
using Maktaby.Win32.NativeMethods;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
using Wpf.Ui.Tray.Controls;

namespace Maktaby.Controls;

/// <summary>
/// System-tray icon implemented with WPF-UI's <see cref="NotifyIcon"/>. The control must live in a
/// visual tree (it is hosted by a hidden, always-on window created in <see cref="App"/>).
/// Right-click opens the app's custom Win11-style menu at the cursor; the icon's native
/// <see cref="NotifyIcon.Menu"/> path is disabled so no second classic context menu can appear.
/// </summary>
public partial class TrayIconUI
{
    public event EventHandler? NewBoxRequested;
    public event EventHandler? NewBoxFolderPortalRequested;
    public event EventHandler? NewWidgetRequested;
    public event EventHandler? ManageWidgetsRequested;
    public event EventHandler? ResetRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? AboutRequested;
    public event EventHandler? CheckForUpdatesRequested;
    /// <summary>Debug: run a NON-interactive check, which notifies instead of prompting.</summary>
    public event EventHandler? BackgroundUpdateCheckRequested;
    public event EventHandler<string?>? ThemeRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? ToggleHideAllRequested;
    public event EventHandler? DebugTreeRequested;
    public event EventHandler? MenuToggleDisableClick;
    public event EventHandler? LiveWallpaperToggleEnable;
    public event EventHandler? LiveWallpaperTogglePlayPause;
    public event EventHandler? LiveWallpaperChangeRequested;
    public event EventHandler? LiveWallpaperRemoveRequested;
    public event EventHandler? LiveWallpaperPerMonitorRequested;

    private Win11ContextMenu? _activeMenu;
    private bool _menuSuppressed;
    private bool _debugTreeChecked;

    public TrayIconUI()
    {
        InitializeComponent();
        Icon = LoadTrayIcon()!;
        AppTrayIcon.MenuOnRightClick = false;
        AppTrayIcon.Menu = null;
    }

    /// <summary>Suppresses or restores the tray context menu, for as long as a global loading
    /// dialog owns input (Exit included: quitting mid-task would abandon the loading pipeline).
    ///
    /// Suppression is checked before the custom menu is shown, so right-click simply does nothing
    /// while it is set (and an already-open menu is dismissed). Driven by
    /// <see cref="ILoadingDialogService.StateChanged"/> from <see cref="App"/>, which also
    /// re-applies it whenever the tray icon is rebuilt.</summary>
    public void SetMenuSuppressed(bool suppressed)
    {
        _menuSuppressed = suppressed;
        AppTrayIcon.MenuOnRightClick = false;
        // A click that landed just before the dialog appeared can still have the menu open.
        if (suppressed) CloseMenu();
    }

    /// <summary>Closes the open tray menu, if any (used on suppression and app exit).</summary>
    public void CloseMenu()
    {
        var menu = _activeMenu;
        if (menu is null) return;
        _activeMenu = null;
        try { menu.CloseMenu(); } catch { }
    }

    private void AppTrayIcon_OnLeftClick(NotifyIcon sender, RoutedEventArgs e)
    {
        // No left-click action (matches prior behaviour); the menu opens on right click.
    }

    private void AppTrayIcon_OnRightClick(NotifyIcon sender, RoutedEventArgs e)
    {
        if (_menuSuppressed) return;
        if (!Win32Apis.GetCursorPos(out var pt)) return;
        ShowMenuAt(new Point(pt.X, pt.Y));
    }

    private void ShowMenuAt(Point cursorPhysical)
    {
        DismissActiveMenu();

        var menu = new Win11ContextMenu();
        _activeMenu = menu;
        try
        {
            menu.SetContent(BuildMenuNodes(), null, () =>
            {
                if (ReferenceEquals(_activeMenu, menu)) _activeMenu = null;
            });
            menu.ShowAtScreenPoint(cursorPhysical, AppTrayIcon);
        }
        catch
        {
            if (ReferenceEquals(_activeMenu, menu)) _activeMenu = null;
            try { menu.DismissForReplacement(); } catch { }
        }
    }

    private void DismissActiveMenu()
    {
        var previous = _activeMenu;
        if (previous is null) return;
        _activeMenu = null;
        try { previous.DismissForReplacement(); } catch { }
    }

    private List<Win11MenuNode> BuildMenuNodes()
    {
        var nodes = new List<Win11MenuNode>();

        var dtMan = App.Services.GetRequiredService<DesktopManager>();
        var settingsService = App.Services.GetRequiredService<ISettingsService>();
        var user = settingsService.UserSettings;
        bool isDisabled = dtMan.IsDisabled;

        // The old menu disabled every top-level item while the app was disabled except this
        // allow-list: Toggle Disable, Exit, About, Live Wallpaper, Performance Monitor and Theme.
        bool enabledForNormal = !isDisabled;

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.NewBox"),
            Symbol = SymbolRegular.Box20,
            Enabled = enabledForNormal,
            Action = () => NewBoxRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.NewFolderPortal"),
            Symbol = SymbolRegular.FolderAdd20,
            Enabled = enabledForNormal,
            Action = () => NewBoxFolderPortalRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.NewWidget"),
            Symbol = SymbolRegular.PuzzlePiece20,
            Enabled = enabledForNormal,
            Action = () => NewWidgetRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.WidgetsGallery"),
            Symbol = SymbolRegular.ContentViewGallery20,
            Enabled = enabledForNormal,
            Action = () => ManageWidgetsRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode { IsSeparator = true });

        if (GlobalFeaturesSwitches.TrayIcon_ShowReset)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.Reset"),
                Symbol = SymbolRegular.ArrowReset20,
                Enabled = enabledForNormal,
                Action = () => ResetRequested?.Invoke(this, EventArgs.Empty),
            });
        }

        bool allHidden = dtMan.AllBoxesHidden;
        nodes.Add(new Win11MenuNode
        {
            Header = allHidden ? Loc.Get("Tray.ShowAllBoxes") : Loc.Get("Tray.HideAllBoxes"),
            Symbol = allHidden ? SymbolRegular.Eye20 : SymbolRegular.EyeOff20,
            ToolTip = Loc.Get("Tray.HideAllTooltip"),
            Enabled = enabledForNormal,
            Action = () => ToggleHideAllRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode { IsSeparator = true });

        nodes.Add(new Win11MenuNode
        {
            Header = isDisabled ? Loc.Get("Tray.EnableApp") : Loc.Get("Tray.DisableApp"),
            Symbol = isDisabled ? SymbolRegular.PlugConnected20 : SymbolRegular.PlugDisconnected20,
            Success = isDisabled,
            Danger = !isDisabled,
            Enabled = true,
            Action = () => MenuToggleDisableClick?.Invoke(this, EventArgs.Empty),
        });
        // Two separators in the original menu are kept so the entry order/layout matches.
        nodes.Add(new Win11MenuNode { IsSeparator = true });
        nodes.Add(new Win11MenuNode { IsSeparator = true });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.Settings"),
            Symbol = SymbolRegular.Settings20,
            Enabled = enabledForNormal,
            Action = () => SettingsRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.PerformanceMonitor"),
            Symbol = SymbolRegular.Bug20,
            ToolTip = Loc.Get("Tray.PerformanceMonitorTooltip"),
            Enabled = true,
            Action = OpenPerformanceMonitor,
        });

        nodes.Add(BuildLiveWallpaperMenu());
        nodes.Add(BuildThemeMenu(user));

        nodes.Add(new Win11MenuNode { IsSeparator = true });

        if (GlobalFeaturesSwitches.ShowDebugTree)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.DebugTree"),
                Symbol = SymbolRegular.Bug20,
                Checkable = true,
                Checked = _debugTreeChecked,
                Enabled = enabledForNormal,
                Action = () =>
                {
                    _debugTreeChecked = !_debugTreeChecked;
                    DebugTreeRequested?.Invoke(this, EventArgs.Empty);
                },
            });
        }

#if DEBUG
        if (GlobalFeaturesSwitches.TrayIcon_ShowTestButton)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.TestButton"),
                Symbol = SymbolRegular.Beaker20,
                ToolTip = Loc.Get("Tray.TestButtonTooltip"),
                Danger = true,
                Enabled = enabledForNormal,
                Action = () => Application.Current.Dispatcher.BeginInvoke(new Action(() => throw new Exception("Test Exception"))),
            });
        }

        if (GlobalFeaturesSwitches.SimulateUpdateAvailable)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.TestUpdateCheck"),
                Symbol = SymbolRegular.ArrowSync20,
                ToolTip = Loc.Get("Tray.TestUpdateCheckTooltip"),
                Danger = true,
                Enabled = enabledForNormal,
                Action = () => BackgroundUpdateCheckRequested?.Invoke(this, EventArgs.Empty),
            });
        }
#endif

        if (!AppBuildInfo.IsPortable)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.CheckForUpdates"),
                Symbol = SymbolRegular.ArrowSync20,
                ToolTip = Loc.Get("Tray.CheckForUpdatesTooltip"),
                Enabled = enabledForNormal,
                Action = () => CheckForUpdatesRequested?.Invoke(this, EventArgs.Empty),
            });
        }

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.About"),
            Symbol = SymbolRegular.Info20,
            Enabled = true,
            Action = () => AboutRequested?.Invoke(this, EventArgs.Empty),
        });
        nodes.Add(new Win11MenuNode { IsSeparator = true });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.Exit"),
            Symbol = SymbolRegular.ArrowExit20,
            Enabled = true,
            Action = () => ExitRequested?.Invoke(this, EventArgs.Empty),
        });

        return nodes;
    }

    private Win11MenuNode BuildLiveWallpaperMenu()
    {
        var liveWallpaper = App.Services.GetService<LiveWallpaperManager>();
        bool lwEnabled = liveWallpaper?.IsEnabled == true;
        bool hasWallpaper = liveWallpaper?.HasWallpaper == true && liveWallpaper?.IsEnabled == true;
        bool hasAnyWallpaper = liveWallpaper?.HasWallpaper == true;
        bool isPlaying = liveWallpaper?.IsPlaying == true;

        var enableNode = new Win11MenuNode
        {
            Header = Loc.Get("Tray.Enable"),
            Symbol = SymbolRegular.PlugConnected20,
            Checkable = true,
            Checked = lwEnabled,
            KeepOpen = true,
        };

        var playPauseNode = new Win11MenuNode
        {
            Header = isPlaying ? Loc.Get("Tray.Pause") : Loc.Get("Tray.Play"),
            Symbol = isPlaying ? SymbolRegular.Pause20 : SymbolRegular.Play20,
            Enabled = hasWallpaper,
            KeepOpen = true,
        };

        var changeNode = new Win11MenuNode
        {
            Header = Loc.Get("Tray.Change"),
            Symbol = SymbolRegular.FolderAdd20,
            Action = () => LiveWallpaperChangeRequested?.Invoke(this, EventArgs.Empty),
        };

        var removeNode = new Win11MenuNode
        {
            Header = Loc.Get("Tray.Remove"),
            Symbol = SymbolRegular.Delete20,
            Enabled = hasAnyWallpaper,
            Danger = true,
            KeepOpen = true,
        };

        void RefreshLiveWallpaperNodes()
        {
            var lw = App.Services.GetService<LiveWallpaperManager>();
            bool enabled = lw?.IsEnabled == true;
            bool hasWallpaperNow = lw?.HasWallpaper == true && enabled;
            bool playing = lw?.IsPlaying == true;
            enableNode.Checked = enabled;
            playPauseNode.Enabled = hasWallpaperNow;
            playPauseNode.Header = playing ? Loc.Get("Tray.Pause") : Loc.Get("Tray.Play");
            playPauseNode.Symbol = playing ? SymbolRegular.Pause20 : SymbolRegular.Play20;
            removeNode.Enabled = lw?.HasWallpaper == true;
            _activeMenu?.RefreshNodeStates();
        }

        enableNode.Action = () =>
        {
            LiveWallpaperToggleEnable?.Invoke(this, EventArgs.Empty);
            RefreshLiveWallpaperNodes();
        };
        playPauseNode.Action = () =>
        {
            LiveWallpaperTogglePlayPause?.Invoke(this, EventArgs.Empty);
            RefreshLiveWallpaperNodes();
        };
        removeNode.Action = () =>
        {
            LiveWallpaperRemoveRequested?.Invoke(this, EventArgs.Empty);
            RefreshLiveWallpaperNodes();
        };

        var liveWallpaperMenu = new Win11MenuNode
        {
            Header = Loc.Get("Tray.LiveWallpaper"),
            Symbol = SymbolRegular.ContentViewGallery20,
        };
        liveWallpaperMenu.Children.Add(enableNode);
        liveWallpaperMenu.Children.Add(playPauseNode);
        liveWallpaperMenu.Children.Add(new Win11MenuNode { IsSeparator = true });
        liveWallpaperMenu.Children.Add(changeNode);
        liveWallpaperMenu.Children.Add(removeNode);
        liveWallpaperMenu.Children.Add(new Win11MenuNode { IsSeparator = true });

        if (ShouldShowPerMonitorEntry(liveWallpaper))
        {
            liveWallpaperMenu.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Tray.LiveWallpaperPerMonitor"),
                Symbol = SymbolRegular.ContentViewGallery20,
                Action = () => LiveWallpaperPerMonitorRequested?.Invoke(this, EventArgs.Empty),
            });
        }

        return liveWallpaperMenu;
    }

    private static bool ShouldShowPerMonitorEntry(LiveWallpaperManager? liveWallpaper)
    {
        // Per-monitor entry only when more than one monitor is connected or there are
        // presaved per-monitor assignments. Failures keep the historical visible fallback.
        try
        {
            var monitorService = App.Services.GetService<IMonitorService>();
            int monitorCount = monitorService?.GetAllMonitors().Count ?? 0;
            bool hasPresaved = liveWallpaper is not null
                && App.Services.GetService<ISettingsService>()?.UserSettings.LiveWallpaperAssignments is { Count: > 0 };
            return monitorCount > 1 || hasPresaved;
        }
        catch
        {
            return true;
        }
    }

    private Win11MenuNode BuildThemeMenu(Settings.UserSettings user)
    {
        var themeMenu = new Win11MenuNode
        {
            Header = Loc.Get("Tray.Theme"),
            Symbol = SymbolRegular.PaintBrush20,
        };
        themeMenu.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.ThemeSystem"),
            Symbol = SymbolRegular.Desktop20,
            Checkable = true,
            Checked = user.SelectedTheme_IsSystem(),
            Action = () => ThemeRequested?.Invoke(this, null),
        });
        themeMenu.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.ThemeDark"),
            Symbol = SymbolRegular.WeatherMoon20,
            Checkable = true,
            Checked = user.SelectedTheme_IsDark(),
            Action = () => ThemeRequested?.Invoke(this, "dark"),
        });
        themeMenu.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Tray.ThemeLight"),
            Symbol = SymbolRegular.WeatherSunny20,
            Checkable = true,
            Checked = user.SelectedTheme_IsLight(),
            Action = () => ThemeRequested?.Invoke(this, "light"),
        });
        return themeMenu;
    }

    private void OpenPerformanceMonitor()
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            foreach (var w in Application.Current.Windows.OfType<Views.PerformanceMonitorWindow>())
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
                return;
            }
            new Views.PerformanceMonitorWindow().Show();
        });
    }

    /// <summary>Loads the app's own icon (largest embedded size) for the tray; falls back to the
    /// desktop folder glyph if the resource is unavailable.</summary>
    private static ImageSource? LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app.ico");
            var decoder = new IconBitmapDecoder(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelHeight).First();
        }
        catch
        {
            // Fall through to the legacy desktop-folder icon.
        }

        var path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var psfi = new SHFILEINFOW();
        uint cb = (uint)Marshal.SizeOf<SHFILEINFOW>();
        Win32Apis.SHGetFileInfo(path, 0, ref psfi, cb, SHGFI.Icon | SHGFI.LargeIcon | SHGFI.AddOverlays);
        if (psfi.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Imaging.CreateBitmapSourceFromHIcon(psfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            Win32Apis.DestroyIcon(psfi.hIcon);
        }
    }
}
