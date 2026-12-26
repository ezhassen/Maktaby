using Maktaby.Core.Interfaces;
using Maktaby.Win32.NativeMethods;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Maktaby.Controls;

/// <summary>
/// Resolves the app's WindowBackdropType setting for the Win11 item-menu host and verifies the
/// DWM readback. The menu is hosted in a real non-layered <see cref="FluentWindow"/> so
/// WPF-UI's <see cref="WindowBackdrop"/> applies the actual system backdrop (Mica / Acrylic /
/// Tabbed / Auto) on its HWND, matching the app's FluentWindows.
/// </summary>
internal static class Win11MenuBackdrop
{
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

    public static bool IsBackdropApplied(WindowBackdropType requested, int dwmBackdrop)
    {
        if (!IsBackdropActive(requested))
        {
            return false;
        }

        return requested switch
        {
            WindowBackdropType.Auto => dwmBackdrop == 0,
            WindowBackdropType.Mica => dwmBackdrop == 2,
            WindowBackdropType.Acrylic => dwmBackdrop == 3,
            WindowBackdropType.Tabbed => dwmBackdrop == 4,
            _ => false,
        };
    }

    public static void ClearNative(IntPtr hwnd) => Win32Apis.TryClearWindowBackdrop(hwnd);
}
