using System.Runtime.InteropServices;
using System.Text;

namespace Maktaby.Native;

/// <summary>Shared user32 P/Invoke. Hand-rolled LibraryImport only — the single canonical home for
/// every user32 call used by Maktaby, Maktaby.LiveWallpaper and Maktaby.Shared.</summary>
public static partial class User32
{
    // Window class / lifecycle
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static partial ushort RegisterClassExWCore(ref WNDCLASSEX_Native wc);

    /// <remarks><see cref="WNDCLASSEX"/> carries a delegate, which a stateless struct marshaller
    /// cannot round-trip, so the conversion is done here: function pointer plus CoTaskMem copies of
    /// the class/menu names, freed right after the call. The caller must keep the delegate alive
    /// for as long as the class exists — Windows stores the raw pointer.</remarks>
    public static ushort RegisterClassExW(ref WNDCLASSEX wc) => RegisterClassExCore(ref wc);

    public static ushort RegisterClassEx(ref WNDCLASSEX wc) => RegisterClassExCore(ref wc);

    private static ushort RegisterClassExCore(ref WNDCLASSEX wc)
    {
        var native = new WNDCLASSEX_Native
        {
            Size = wc.Size,
            Style = wc.Style,
            WndProc = wc.WndProc is null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(wc.WndProc),
            ClsExtra = wc.ClsExtra,
            WndExtra = wc.WndExtra,
            Instance = wc.Instance,
            Icon = wc.Icon,
            Cursor = wc.Cursor,
            Background = wc.Background,
            MenuName = NativeString.Alloc(wc.MenuName),
            ClassName = NativeString.Alloc(wc.ClassName),
            IconSm = wc.IconSm,
        };

        try
        {
            return RegisterClassExWCore(ref native);
        }
        finally
        {
            NativeString.Free(native.MenuName);
            NativeString.Free(native.ClassName);
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr CreateWindowEx(
        uint dwExStyle,
        string? lpClassName,
        string? lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [LibraryImport("user32.dll")]
    public static partial IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    public static partial IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyWindow(IntPtr hwnd);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterClass(string className, IntPtr instance);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(IntPtr hwnd, int cmdShow);

    // Message loop
    [LibraryImport("user32.dll")]
    public static partial int GetMessageW(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TranslateMessage(ref MSG msg);

    [LibraryImport("user32.dll")]
    public static partial IntPtr DispatchMessageW(ref MSG msg);

    [LibraryImport("user32.dll")]
    public static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostThreadMessageW(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    public static partial IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW", SetLastError = true)]
    public static partial IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW", SetLastError = true)]
    public static partial int SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, ref LVHITTESTINFO lParam);

    [LibraryImport("user32.dll")]
    public static partial IntPtr SendMessageTimeoutW(
        IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMs, out IntPtr result);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    public static partial IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    /// <summary>Fire-and-forget for cross-process targets — never blocks on a hung window.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SendNotifyMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Window DPI — logged on attach; DPI scaling is where wallpaper layers usually break.</summary>
    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessageW(string message);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessage(string lpString);

    // Window discovery / hierarchy
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr FindWindowW(string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr FindWindow(string? className, string? windowName);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetDesktopWindow();

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetShellWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial IntPtr SetParent(IntPtr child, IntPtr newParent);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetParent(IntPtr hwnd);

    // Per-thread DPI awareness. MonitorTracker pins these around enumeration.
    [LibraryImport("user32.dll")]
    public static partial IntPtr GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    public static partial IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    // Pseudo-handles (valid on any thread): UNAWARE=-1, SYSTEM_AWARE=-2, PER_MONITOR=-3, V2=-4.
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE = new(-3);
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetWindow(IntPtr hwnd, uint cmd);

    /// <summary>Window class name into a caller buffer. The source generator cannot marshal
    /// <see cref="StringBuilder"/>, so the buffer is pinned and copied back by hand; the public
    /// shape (and the classic "length excluding NUL, 0 on failure" result) is unchanged.</summary>
    public static int GetClassNameW(IntPtr hwnd, StringBuilder buffer, int maxCount)
    {
        var chars = new char[Math.Max(maxCount, 1)];
        int length = GetClassNameWCore(hwnd, chars, maxCount);
        NativeString.CopyTo(buffer, chars, length);
        return length;
    }

    public static int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount) =>
        GetClassNameW(hWnd, lpClassName, nMaxCount);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameWCore(IntPtr hwnd, [Out] char[] buffer, int maxCount);

    public static int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount)
    {
        var chars = new char[Math.Max(nMaxCount, 1)];
        int length = GetWindowTextCore(hWnd, chars, nMaxCount);
        NativeString.CopyTo(lpString, chars, length);
        return length;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextCore(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsZoomed(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    public static partial IntPtr SetActiveWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    public static partial IntPtr WindowFromPoint(POINT pt);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetCursorPos(int X, int Y);

    [LibraryImport("user32.dll")]
    public static partial int GetDoubleClickTime();

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    public static partial short GetAsyncKeyState(int vKey);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DragDetect(IntPtr hWnd, POINT pt);

    // Styles / position
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr newLong);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    public static partial int GetWindowLong(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW")]
    public static partial int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "GetClassLongW")]
    public static partial int GetClassLong(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetClassLongW")]
    public static partial int SetClassLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetClientRect(IntPtr hwnd, out RECT rect);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int MapWindowPoints(IntPtr from, IntPtr to, ref RECT rect, uint pointCount);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr dstDc, ref POINT dst, ref SIZE size,
        IntPtr srcDc, ref POINT src, uint colorKey, ref BLENDFUNCTION blend, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    // Painting helpers
    [LibraryImport("user32.dll")]
    public static partial IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetDC(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(IntPtr hwnd, IntPtr dc);

    /// <summary>Asks the window to draw itself into <paramref name="hdc"/>; with
    /// <c>PW_RENDERFULLCONTENT</c> this also captures DirectX/WPF-composed content.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    // Monitors
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX info);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfoEx(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO monitorInfo);

    [LibraryImport("user32.dll")]
    public static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    public static partial IntPtr MonitorFromPoint(POINT pt, uint flags);

    [LibraryImport("user32.dll")]
    public static partial IntPtr MonitorFromRect(in RECT rect, uint flags);

    // WinEvent hooks
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr module, WinEventProc callback,
        uint processId, uint threadId, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWinEvent(IntPtr hook);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWindowsHookEx(IntPtr hhk);

    // Low-level hooks (declared manually: strongly-typed wrappers fight the raw
    // IntPtr-based callback signature we need).
    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    public static partial IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [LibraryImport("user32.dll")]
    public static partial IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    // Timers
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint elapseMs, IntPtr callback);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool KillTimer(IntPtr hwnd, UIntPtr id);

    // Menus (tray + context menus)
    [LibraryImport("user32.dll")]
    public static partial IntPtr CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AppendMenuW(IntPtr menu, uint flags, UIntPtr idOrSubmenu, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyMenu(IntPtr menu);

    [LibraryImport("user32.dll")]
    public static partial int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpmParams);

    [LibraryImport("user32.dll")]
    public static partial int GetMenuItemCount(IntPtr hMenu);

    [LibraryImport("user32.dll")]
    public static partial uint GetMenuItemID(IntPtr hMenu, int nPos);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetSubMenu(IntPtr hMenu, int nPos);

    [LibraryImport("user32.dll")]
    public static partial uint GetMenuState(IntPtr hMenu, uint uId, uint uFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMenuStringW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GetMenuStringW(IntPtr hMenu, uint uIDItem, [Out] char[] lpString, int cchMax, uint uFlags);

    /// <summary>Managed wrapper around <see cref="GetMenuStringW"/> returning the item label.</summary>
    public static string GetMenuString(IntPtr hMenu, uint uIDItem, uint uFlags)
    {
        var buffer = new char[512];
        int len = GetMenuStringW(hMenu, uIDItem, buffer, buffer.Length, uFlags);
        return len > 0 ? new string(buffer, 0, Math.Min(len, buffer.Length)) : string.Empty;
    }

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    public static partial IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [LibraryImport("user32.dll")]
    public static partial IntPtr SetCursor(IntPtr hCursor);

    [LibraryImport("user32.dll")]
    public static partial IntPtr SetCapture(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    // Keyboard injection
    [LibraryImport("user32.dll")]
    public static partial void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    // Misc
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SystemParametersInfoW(uint action, uint uiParam, IntPtr pvParam, uint winIni);

    /// <summary><c>SystemParametersInfoW</c> with a writable string buffer (used by the
    /// wallpaper-path query). The pinned buffer must be <paramref name="uiParam"/> characters —
    /// that is the size the API is told it may write.</summary>
    public static bool SystemParametersInfoW(uint action, uint uiParam, StringBuilder pvParam, uint winIni)
    {
        int capacity = (int)uiParam;
        var buffer = new char[Math.Max(capacity, 1)];
        bool result = SystemParametersInfoWBuffer(action, uiParam, buffer, winIni);
        if (result)
        {
            NativeString.CopyTo(pvParam, buffer, capacity);
        }

        return result;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoWBuffer(uint action, uint uiParam, [Out] char[] pvParam, uint winIni);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr LoadCursorW(IntPtr instance, IntPtr cursorName);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(IntPtr hIcon);

    // Power-setting notifications (RegisterPowerSettingNotification).
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSettingGuid, int flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterPowerSettingNotification(IntPtr handle);

    /// <summary>GDI (0) / USER (1) handle count for a process. The 10k-per-process GDI
    /// quota makes this the handle-leak counterpart to private bytes: climbing GDI with
    /// flat managed heap names an HBITMAP/HICON/DC leak; flat GDI with climbing private
    /// bytes points at driver mappings or pools instead.</summary>
    [LibraryImport("user32.dll")]
    public static partial uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    /// <summary>
    /// Translates a virtual key into characters for the ACTIVE keyboard layout.
    /// </summary>
    /// <remarks>
    /// Needed for type-ahead navigation. <c>KeyInterop.KeyToChar</c> is a fixed table for the
    /// unshifted A-Z/0-9 keys and returns the Latin letter whatever the user has selected - so on
    /// an Arabic or German layout it would search for the wrong initial. This is what the keyboard
    /// layout actually produces, which is also how dead keys and IME composition are honoured.
    /// <para>
    /// <paramref name="keyboardState"/> must be a 256-byte buffer from
    /// <see cref="GetKeyboardState"/>, not null: the call reads the whole modifier/shift state.
    /// A return of 0 means no translation (a modifier-only or dead key), and a negative return
    /// means the layout changed - both are "no character", never an error to surface.
    /// </para>
    /// </remarks>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int ToUnicodeEx(
        uint virtualKey,
        uint scanCode,
        [In] byte[] keyboardState,
        [Out] char[] buffer,
        int bufferLength,
        uint flags,
        IntPtr keyboardLayout);

    /// <summary>Keyboard layout for the calling thread, the <c>hkl</c> that <see cref="ToUnicodeEx"/> expects.</summary>
    [LibraryImport("user32.dll")]
    public static partial IntPtr GetKeyboardLayout(uint threadId);

    /// <summary>Current keyboard state, 256 bytes: shift/caps/numlock plus the pressed keys.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetKeyboardState([Out] byte[] keyboardState);

    /// <summary>Undocumented but stable user32 composition hook used for acrylic/blur-backdrop
    /// tints on layered/windowed surfaces (see <see cref="WindowCompositionAttribData"/> /
    /// <see cref="AccentPolicy"/> in Maktaby.Native).</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttribData data);
}
