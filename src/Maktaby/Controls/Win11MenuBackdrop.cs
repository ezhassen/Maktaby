using System.Windows.Media;
using Maktaby.Core.Interfaces;
using Maktaby.Win32.NativeMethods;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Maktaby.Controls;

/// <summary>
/// Applies the app's chosen window backdrop to the Win11 context menu's popup window.
/// WPF ContextMenu popups use AllowsTransparency (WS_EX_LAYERED), where DWM's
/// DWMWA_SYSTEMBACKDROP_TYPE is ignored; non-layered hosts get the real system backdrop, while
/// layered popup windows use the closest working equivalent: SetWindowCompositionAttribute
/// acrylic blur-behind with a theme-matched tint plus a translucent WPF surface overlay.
/// </summary>
internal static class Win11MenuBackdrop
{
    // Surface overlay alpha over the acrylic blur/tint (kept high enough for readable text).
    private const byte SurfaceAlpha = 0xB3;
    // WCA accent tint alpha; combined with SurfaceAlpha leaves ~32% see-through blur.
    private const byte AccentTintAlpha = 0x33;

    public static WindowBackdropType GetConfiguredBackdrop()
    {
        try
        {
            var settings = App.Services?.GetService<ISettingsService>();
            return settings?.UserSettings.GetWindowBackdropType() ?? WindowBackdropType.Acrylic;
        }
        catch
        {
            return WindowBackdropType.Acrylic;
        }
    }

    public static bool IsBackdropActive(WindowBackdropType type)
    {
        if (type == WindowBackdropType.None)
        {
            return false;
        }

        try
        {
            return ApplicationThemeManager.GetAppTheme() != ApplicationTheme.HighContrast;
        }
        catch
        {
            return true;
        }
    }

    public static bool ApplyNative(IntPtr hwnd, WindowBackdropType type, Color baseSurfaceColor)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (!IsBackdropActive(type))
        {
            Win32Apis.TryClearWindowBackdrop(hwnd);
            return false;
        }

        // Non-layered windows can carry DWM's real system backdrop (Mica/Tabbed/Acrylic/Auto).
        if (!Win32Apis.IsWindowLayered(hwnd))
        {
            int systemType = type switch
            {
                WindowBackdropType.Auto => Maktaby.Native.Win32Constants.DWMSBT_AUTO,
                WindowBackdropType.Mica => Maktaby.Native.Win32Constants.DWMSBT_MAINWINDOW,
                WindowBackdropType.Acrylic => Maktaby.Native.Win32Constants.DWMSBT_TRANSIENTWINDOW,
                WindowBackdropType.Tabbed => Maktaby.Native.Win32Constants.DWMSBT_TABBEDWINDOW,
                _ => Maktaby.Native.Win32Constants.DWMSBT_NONE,
            };
            if (Win32Apis.TrySetSystemBackdrop(hwnd, systemType))
            {
                Win32Apis.TrySetWindowAccent(hwnd, Maktaby.Native.Win32Constants.ACCENT_DISABLED, 0);
                return true;
            }

            if (Win32Apis.TrySetLegacyMicaBackdrop(hwnd))
            {
                Win32Apis.TrySetWindowAccent(hwnd, Maktaby.Native.Win32Constants.ACCENT_DISABLED, 0);
                return true;
            }
        }

        // Layered WPF popup (or legacy OS): closest working equivalent is acrylic blur-behind.
        uint tint = ToAbgr(baseSurfaceColor, AccentTintAlpha);
        if (Win32Apis.TrySetWindowAcrylicBackdrop(hwnd, tint))
        {
            return true;
        }

        Win32Apis.TryClearWindowBackdrop(hwnd);
        return false;
    }

    public static void ClearNative(IntPtr hwnd) => Win32Apis.TryClearWindowBackdrop(hwnd);

    public static Brush CreateSurfaceBrush(Color baseSurfaceColor)
    {
        var color = Color.FromArgb(SurfaceAlpha, baseSurfaceColor.R, baseSurfaceColor.G, baseSurfaceColor.B);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static uint ToAbgr(Color color, byte alpha)
        => ((uint)alpha << 24) | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
}
