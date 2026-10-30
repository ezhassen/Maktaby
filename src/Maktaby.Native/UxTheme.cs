using System.Runtime.InteropServices;

namespace Maktaby.Native;

public static partial class UxTheme
{
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetWindowTheme(IntPtr hwnd, string? pszSubAppName, string? pszSubIdList);

    /// <summary>Undocumented ordinal 135 — the preferred-app-mode switch used by WPF-UI.</summary>
    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    public static partial int SetPreferredAppMode(int preferredAppMode);

    /// <summary>Undocumented ordinal 136, companion to <see cref="SetPreferredAppMode"/>.</summary>
    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    public static partial int FlushMenuThemes();
}
