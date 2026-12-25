using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Maktaby.Native;
using static Maktaby.Native.Win32Constants;
using Maktaby.Win32.NativeMethods;
using Wpf.Ui.Appearance;

namespace Maktaby.Shell.Services;

/// <summary>
/// Shows the real Windows shell context menu for a file/folder (or any shell item identified by its
/// PIDL). This is what you get when right-clicking an item on the normal desktop.
/// </summary>
internal static class ShellContextMenu
{
    public static void ShowForPath(IntPtr hwnd, string path)
    {
        if (Shell32.SHCreateItemFromParsingName(path, IntPtr.Zero, Shell32.IID_IShellItem, out IShellItem item) != 0 || item is null)
        {
            return;
        }

        try
        {
            ShowContextMenuForItem(hwnd, item);
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    public static void ShowForPidl(IntPtr hwnd, byte[] pidlBytes)
    {
        var handle = GCHandle.Alloc(pidlBytes, GCHandleType.Pinned);
        try
        {
            ShowContextMenuForRelativePidl(hwnd, handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }
    }

    // The PIDL persisted on a BoxItem is relative to the Desktop namespace folder. To obtain a fully
    // resolved IShellItem (and a context menu whose verbs — including a .lnk's "Open" — actually
    // execute) we must build an absolute PIDL by combining it with the Desktop folder's own PIDL.
    private static void ShowContextMenuForRelativePidl(IntPtr hwnd, IntPtr relativePidl)
    {
        if (Shell32.SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* CSIDL_DESKTOP */, out IntPtr deskPidl) != 0 || deskPidl == IntPtr.Zero)
        {
            return;
        }

        try
        {
            IntPtr absPidl = Shell32.ILCombine(deskPidl, relativePidl);
            if (absPidl == IntPtr.Zero)
            {
                return;
            }

            try
            {
                if (Shell32.SHCreateItemFromIDList(absPidl, Shell32.IID_IShellItem, out IShellItem item) != 0 || item is null)
                {
                    return;
                }

                try
                {
                    ShowContextMenuForItem(hwnd, item);
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            finally
            {
                Shell32.ILFree(absPidl);
            }
        }
        finally
        {
            Shell32.ILFree(deskPidl);
        }
    }

    private static void ShowContextMenuForItem(IntPtr hwnd, IShellItem item)
    {
        // Obtain the context menu via BindToHandler(BHID_SFUIObject) — exactly what Explorer does. This
        // resolves every item type correctly (crucially .lnk files, whose "Open" fails when the menu is
        // taken via the desktop folder's GetUIObjectOf with a relative PIDL).
        var bhId = BHID_SFUIObject;
        var iid = Shell32.IID_IContextMenu;
        if (item.BindToHandler(IntPtr.Zero, ref bhId, ref iid, out IntPtr ctxPtr) != 0 || ctxPtr == IntPtr.Zero)
        {
            return;
        }

        var ctx = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ctxPtr, typeof(IContextMenu));
        IContextMenu2? ctx2 = TryGetContextMenu2(ctxPtr);
        try
        {
            // Forward owner-draw / menu-setup messages to the shell so items such as "Run as
            // administrator" (shield icon) render correctly instead of corrupting state and crashing us.
            HwndSource? src = HwndSource.FromHwnd(hwnd);
            HwndSourceHook? hook = null;
            if (ctx2 is not null && src is not null)
            {
                hook = (h, msg, wParam, lParam, ref handled) =>
                {
                    if (msg is 0x0117 or 0x002C or 0x002B or 0x0120) // WM_INITMENUPOPUP, WM_MEASUREITEM, WM_DRAWITEM, WM_MENUCHAR
                    {
                        ctx2.HandleMenuMsg((uint)msg, wParam, lParam);
                        handled = true;
                    }

                    return IntPtr.Zero;
                };
                src.AddHook(hook);
            }

            try
            {
                var hMenu = User32.CreatePopupMenu();
                if (hMenu == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    const uint cmfExplore = 0x00000004; // CMF_EXPLORE
                    ctx.QueryContextMenu(hMenu, 0, 1, 0x7FFF, cmfExplore);

                    // Push dark menu rendering to match the app theme (Win32 HMENU is otherwise light
                    // even when the WPF app is dark). Native calls are best-effort and silently ignored
                    // on OS versions that don't support them.
                    bool isDark = IsAppDark();
                    bool pushed = Win32Apis.TryPushDarkMenuMode(hwnd, isDark);

                    // Anchor the menu at the real cursor position. GetCursorPos returns true physical
                    // screen pixels (what TrackPopupMenuEx expects); using WPF's PointToScreen with a
                    // manual DPI scale was landing the menu too far to the right.
                    User32.GetCursorPos(out POINT cursor);
                    int cmd;
                    try
                    {
                        cmd = User32.TrackPopupMenuEx(
                            hMenu,
                            TPM_RETURNCMD | TPM_RIGHTBUTTON,
                            cursor.X,
                            cursor.Y,
                            hwnd,
                            IntPtr.Zero);
                    }
                    finally
                    {
                        if (pushed)
                        {
                            Win32Apis.TryPopDarkMenuMode(hwnd);
                        }
                    }

                    if (cmd > 0)
                    {
                        uint offset = (uint)(cmd - 1);
                        string? verb = GetVerb(ctx, offset);

                        if (string.Equals(verb, "runas", StringComparison.OrdinalIgnoreCase))
                        {
                            // Elevation must go through ShellExecuteEx with the "runas" verb. Invoking it via
                            // IContextMenu.InvokeCommand with our layered, desktop-owned window as hwnd crashes
                            // the shell's UAC flow and takes down this process.
                            string? parseName = GetParsingName(item);
                            if (parseName is not null)
                            {
                                RunAsAdmin(parseName);
                            }
                        }
                        else
                        {
                            var pici = new CMINVOKECOMMANDINFO
                            {
                                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                                hwnd = hwnd,
                                nShow = 1,
                            };

                            IntPtr verbPtr = IntPtr.Zero;
                            if (!string.IsNullOrEmpty(verb))
                            {
                                // Invoke by canonical verb name (e.g. "open"). Passing the raw offset alone fails
                                // for some items such as .lnk files, whose "Open" only resolves via the verb.
                                verbPtr = Marshal.StringToHGlobalAnsi(verb);
                                pici.lpVerb = verbPtr;
                            }
                            else
                            {
                                pici.lpVerb = (IntPtr)offset;
                            }

                            try
                            {
                                ctx.InvokeCommand(ref pici);
                            }
                            catch
                            {
                                // Never let a shell invocation failure take down the app.
                            }
                            finally
                            {
                                if (verbPtr != IntPtr.Zero)
                                {
                                    Marshal.FreeHGlobal(verbPtr);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    User32.DestroyMenu(hMenu);
                }
            }
            finally
            {
                if (src is not null && hook is not null)
                {
                    src.RemoveHook(hook);
                }
            }
        }
        finally
        {
            if (ctx2 is not null)
            {
                Marshal.ReleaseComObject(ctx2);
            }

            Marshal.ReleaseComObject(ctx);
        }
    }

    private static IContextMenu2? TryGetContextMenu2(IntPtr ctxPtr)
    {
        var iid = new Guid("000214f4-0000-0000-c000-000000000046"); // IID_IContextMenu2
        if (Marshal.QueryInterface(ctxPtr, in iid, out IntPtr p) != 0 || p == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return (IContextMenu2)Marshal.GetTypedObjectForIUnknown(p, typeof(IContextMenu2));
        }
        finally
        {
            // Release the extra reference taken by QueryInterface; the RCW keeps its own.
            Marshal.Release(p);
        }
    }

    private static readonly Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");

    private const uint GCS_VERBW = 0x00000004; // GetCommandString: return the Unicode verb name

    private static string? GetParsingName(IShellItem item)
    {
        try
        {
            if (item.GetDisplayName(SHGDNF.FORPARSING, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    return Marshal.PtrToStringUni(ptr);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    internal static void RunAsAdmin(string path)
    {
        try
        {
            // Use the BCL launcher rather than a hand-rolled SHELLEXECUTEINFO: it sizes the structure
            // correctly and reliably triggers UAC for the "runas" verb.
            var psi = new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                Verb = "runas",
            };

            using (Process.Start(psi)) { }
        }
        catch
        {
            // User dismissed the UAC prompt or the launch failed — never take down the app.
        }
    }

    private static string? GetVerb(IContextMenu ctx, uint offset)
    {
        try
        {
            var sb = new StringBuilder(256);
            if (ctx.GetCommandString(offset, GCS_VERBW, IntPtr.Zero, sb, (uint)sb.Capacity) == 0)
            {
                return sb.ToString();
            }
        }
        catch
        {
            // ignore — fall back to invoking by offset
        }

        return null;
    }

    /// <summary>One entry read from a native HMENU produced by IContextMenu.QueryContextMenu.</summary>
    internal sealed class NativeMenuEntry
    {
        public string Text { get; init; } = string.Empty;
        public string? Verb { get; init; }
        public uint Offset { get; init; }
        public bool IsSeparator { get; init; }
        public bool Enabled { get; init; } = true;
        public bool Checked { get; init; }
        public bool IsDefault { get; init; }
        public NativeMenuEntry[] Children { get; init; } = Array.Empty<NativeMenuEntry>();

        public bool HasChildren => Children.Length > 0;
    }

    /// <summary>
    /// Snapshot of a real shell IContextMenu: keeps IContextMenu/HMENU/IShellItem alive so entries
    /// can be displayed in the Win11 WPF menu and invoked later through InvokeCommand. Dispose
    /// destroys the HMENU and releases every COM reference.
    /// </summary>
    internal sealed class NativeContextMenu : IDisposable
    {
        private readonly IContextMenu _ctx;
        private readonly IntPtr _hMenu;
        private readonly IShellItem? _item;
        private readonly string? _parseName;

        public IReadOnlyList<NativeMenuEntry> Entries { get; }
        public string? ParsingName => _parseName;

        internal NativeContextMenu(IContextMenu ctx, IntPtr hMenu, IShellItem? item, string? parseName, IReadOnlyList<NativeMenuEntry> entries)
        {
            _ctx = ctx;
            _hMenu = hMenu;
            _item = item;
            _parseName = parseName;
            Entries = entries;
        }

        public void Invoke(NativeMenuEntry entry, IntPtr hwnd)
        {
            if (entry is null || entry.IsSeparator || entry.HasChildren)
            {
                return;
            }

            if (string.Equals(entry.Verb, "runas", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(_parseName))
                {
                    RunAsAdmin(_parseName);
                }
                return;
            }

            var pici = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                hwnd = hwnd,
                nShow = 1,
            };

            IntPtr verbPtr = IntPtr.Zero;
            if (!string.IsNullOrEmpty(entry.Verb))
            {
                verbPtr = Marshal.StringToHGlobalAnsi(entry.Verb);
                pici.lpVerb = verbPtr;
            }
            else
            {
                pici.lpVerb = (IntPtr)entry.Offset;
            }

            try
            {
                _ctx.InvokeCommand(ref pici);
            }
            catch
            {
                // Never let a shell invocation failure take down the app.
            }
            finally
            {
                if (verbPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(verbPtr);
                }
            }
        }

        public void Dispose()
        {
            try { User32.DestroyMenu(_hMenu); } catch { }
            try { Marshal.ReleaseComObject(_ctx); } catch { }
            if (_item is not null)
            {
                try { Marshal.ReleaseComObject(_item); } catch { }
            }
        }
    }

    private static IShellItem? CreateShellItem(string? path, string? pidlBase64)
    {
        if (!string.IsNullOrEmpty(pidlBase64))
        {
            try
            {
                var pidlBytes = Convert.FromBase64String(pidlBase64);
                var handle = GCHandle.Alloc(pidlBytes, GCHandleType.Pinned);
                try
                {
                    if (Shell32.SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* CSIDL_DESKTOP */, out IntPtr deskPidl) != 0 || deskPidl == IntPtr.Zero)
                    {
                        return null;
                    }

                    try
                    {
                        IntPtr absPidl = Shell32.ILCombine(deskPidl, handle.AddrOfPinnedObject());
                        if (absPidl == IntPtr.Zero)
                        {
                            return null;
                        }

                        try
                        {
                            if (Shell32.SHCreateItemFromIDList(absPidl, Shell32.IID_IShellItem, out IShellItem item) == 0 && item is not null)
                            {
                                return item;
                            }
                        }
                        finally
                        {
                            Shell32.ILFree(absPidl);
                        }
                    }
                    finally
                    {
                        Shell32.ILFree(deskPidl);
                    }
                }
                finally
                {
                    handle.Free();
                }
            }
            catch
            {
                return null;
            }

            return null;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                if (Shell32.SHCreateItemFromParsingName(path, IntPtr.Zero, Shell32.IID_IShellItem, out IShellItem item) == 0 && item is not null)
                {
                    return item;
                }
            }
            catch { }
        }

        return null;
    }

    /// <summary>
    /// Builds a native context-menu snapshot for a filesystem or virtual shell item (path or
    /// desktop-relative PIDL). Returns null when the shell cannot create a menu.
    /// </summary>
    internal static NativeContextMenu? CreateContextMenu(string? path, string? pidlBase64)
    {
        var item = CreateShellItem(path, pidlBase64);
        if (item is null)
        {
            return null;
        }

        IContextMenu? ctx = null;
        IntPtr hMenu = IntPtr.Zero;
        try
        {
            var bhId = BHID_SFUIObject;
            var iid = Shell32.IID_IContextMenu;
            if (item.BindToHandler(IntPtr.Zero, ref bhId, ref iid, out IntPtr ctxPtr) != 0 || ctxPtr == IntPtr.Zero)
            {
                Marshal.ReleaseComObject(item);
                return null;
            }

            ctx = (IContextMenu)Marshal.GetTypedObjectForIUnknown(ctxPtr, typeof(IContextMenu));
            hMenu = User32.CreatePopupMenu();
            if (hMenu == IntPtr.Zero)
            {
                Marshal.ReleaseComObject(ctx);
                Marshal.ReleaseComObject(item);
                return null;
            }

            const uint cmfExplore = 0x00000004;
            int hr = ctx.QueryContextMenu(hMenu, 0, 1, 0x7FFF, cmfExplore);
            if (hr < 0)
            {
                User32.DestroyMenu(hMenu);
                Marshal.ReleaseComObject(ctx);
                Marshal.ReleaseComObject(item);
                return null;
            }

            var entries = ReadMenuEntries(hMenu, ctx);
            var parseName = GetParsingName(item);
            return new NativeContextMenu(ctx, hMenu, item, parseName, entries);
        }
        catch
        {
            if (hMenu != IntPtr.Zero)
            {
                try { User32.DestroyMenu(hMenu); } catch { }
            }
            if (ctx is not null)
            {
                try { Marshal.ReleaseComObject(ctx); } catch { }
            }
            try { Marshal.ReleaseComObject(item); } catch { }
            return null;
        }
    }

    private static List<NativeMenuEntry> ReadMenuEntries(IntPtr hMenu, IContextMenu ctx)
    {
        var list = new List<NativeMenuEntry>();
        int count = User32.GetMenuItemCount(hMenu);
        if (count <= 0)
        {
            return list;
        }

        for (int pos = 0; pos < count; pos++)
        {
            uint state = User32.GetMenuState(hMenu, (uint)pos, MF_BYPOSITION);
            if ((state & MF_SEPARATOR) != 0)
            {
                list.Add(new NativeMenuEntry { IsSeparator = true });
                continue;
            }

            string text = User32.GetMenuString(hMenu, (uint)pos, MF_BYPOSITION).Replace("&", string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            IntPtr subMenu = User32.GetSubMenu(hMenu, pos);
            bool enabled = (state & (MF_GRAYED | MF_DISABLED)) == 0;
            bool isChecked = (state & MF_CHECKED) != 0;

            if (subMenu != IntPtr.Zero)
            {
                var children = ReadMenuEntries(subMenu, ctx);
                if (children.Count == 0)
                {
                    continue;
                }

                list.Add(new NativeMenuEntry
                {
                    Text = text,
                    Enabled = enabled,
                    Checked = isChecked,
                    Children = children.ToArray(),
                });
            }
            else
            {
                uint id = User32.GetMenuItemID(hMenu, pos);
                uint offset = id >= 1 ? id - 1 : 0;
                string? verb = GetVerb(ctx, offset);
                list.Add(new NativeMenuEntry
                {
                    Text = text,
                    Enabled = enabled,
                    Checked = isChecked,
                    Offset = offset,
                    Verb = verb,
                    IsDefault = string.Equals(verb, "open", StringComparison.OrdinalIgnoreCase) && list.Count == 0,
                });
            }
        }

        // Remove leading/trailing/consecutive separators.
        var cleaned = new List<NativeMenuEntry>(list.Count);
        foreach (var entry in list)
        {
            if (entry.IsSeparator && (cleaned.Count == 0 || cleaned[cleaned.Count - 1].IsSeparator))
            {
                continue;
            }
            cleaned.Add(entry);
        }
        while (cleaned.Count > 0 && cleaned[cleaned.Count - 1].IsSeparator)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
        }

        return cleaned;
    }

    internal static HashSet<string> GetAvailableVerbs(string? path, string? pidlBase64, params string[] wanted)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var snapshot = CreateContextMenu(path, pidlBase64);
        if (snapshot is null)
        {
            return found;
        }

        foreach (string verb in wanted)
        {
            if (FindVerbEntry(snapshot.Entries, new[] { verb }) is not null)
            {
                found.Add(verb);
            }
        }

        return found;
    }

    internal static bool HasVerb(string? path, string? pidlBase64, params string[] verbs)
    {
        using var snapshot = CreateContextMenu(path, pidlBase64);
        if (snapshot is null)
        {
            return false;
        }

        return FindVerbEntry(snapshot.Entries, verbs) is not null;
    }

    internal static bool TryInvokeVerb(string? path, string? pidlBase64, IntPtr hwnd, params string[] verbs)
    {
        using var snapshot = CreateContextMenu(path, pidlBase64);
        if (snapshot is null)
        {
            return false;
        }

        var entry = FindVerbEntry(snapshot.Entries, verbs);
        if (entry is null)
        {
            return false;
        }

        snapshot.Invoke(entry, hwnd);
        return true;
    }

    private static NativeMenuEntry? FindVerbEntry(IEnumerable<NativeMenuEntry> entries, string[] verbs)
    {
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                continue;
            }

            if (entry.HasChildren)
            {
                var nested = FindVerbEntry(entry.Children, verbs);
                if (nested is not null)
                {
                    return nested;
                }
                continue;
            }

            foreach (string wanted in verbs)
            {
                if (string.Equals(entry.Verb, wanted, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Text, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        return null;
    }

    private static bool IsAppDark()
    {
        try
        {
            var appTheme = ApplicationThemeManager.GetAppTheme();
            if (appTheme == ApplicationTheme.Dark) return true;
            if (appTheme == ApplicationTheme.Light) return false;
            // System / Unknown — fall back to OS theme; Wpf.Ui already applied system theme to windows.
            return ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark;
        }
        catch
        {
            // Fallback: inspect app resources (BoxBackground is dark in dark theme) or assume system light.
            try
            {
                if (Application.Current?.Resources["BoxBackground"] is System.Windows.Media.SolidColorBrush b)
                {
                    // Dark header #2D2D30 vs light #F3F3F3; luminance check.
                    double lum = 0.2126 * b.Color.R + 0.7152 * b.Color.G + 0.0722 * b.Color.B;
                    return lum < 128;
                }
            }
            catch { }
            return false;
        }
    }
}
