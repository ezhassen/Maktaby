using System.Runtime.InteropServices;
using System.Text;

namespace Maktaby.Native;

public static partial class Shell32
{
    /// <summary>
    /// Tells the shell which AppUserModelID this process owns. Without it, Windows 10/11
    /// attributes notifications to the shell itself and frequently drops them, so an update
    /// toast never appears.
    /// </summary>
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string? appID);

    [LibraryImport("shell32.dll")]
    public static partial int SHQueryUserNotificationState(out int state);

    // QUNS values
    public const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHGetFileInfo(
        string? pszPath,
        uint dwFileAttributes,
        ref SHFILEINFOW psfi,
        uint cbFileInfo,
        uint uFlags);

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW", SetLastError = true)]
    public static partial int SHGetFileInfoPidl(
        IntPtr pidl,
        uint dwFileAttributes,
        ref SHFILEINFOW psfi,
        uint cbFileInfo,
        uint uFlags);

    [LibraryImport("shell32.dll")]
    public static partial IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [LibraryImport("shell32.dll")]
    public static partial void ILFree(IntPtr pidl);

    [LibraryImport("shell32.dll")]
    public static partial int SHGetSpecialFolderLocation(IntPtr hwndOwner, int csidl, out IntPtr ppidl);

    /// <summary>Filesystem path for a PIDL, or a zero HRESULT with an empty buffer when the item has
    /// none - the Recycle Bin is the documented case, which is why shell items carry a PIDL.</summary>
    /// <remarks>The native call takes a <c>WCHAR[MAX_PATH]</c> buffer. The source generator has no
    /// <see cref="StringBuilder"/> marshalling, so this wrapper keeps the public shape: a pinned
    /// buffer is passed to the generated import and the result copied back.</remarks>
    public static int SHGetPathFromIDListW(IntPtr pidl, StringBuilder pszPath)
    {
        int capacity = Math.Max(pszPath.Capacity, MaxPath);
        var buffer = new char[capacity];
        int result = SHGetPathFromIDListWCore(pidl, buffer, capacity);
        if (result != 0)
        {
            NativeString.CopyTo(pszPath, buffer, capacity);
        }

        return result;
    }

    private const int MaxPath = 260;

    [LibraryImport("shell32.dll", EntryPoint = "SHGetPathFromIDListW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHGetPathFromIDListWCore(IntPtr pidl, [Out] char[] pszPath, int cchPath);

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteExW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SHObjectProperties(IntPtr hwnd, int shopObject, string pszObject, string? pszPage);

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW", SetLastError = true)]
    public static partial int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    [LibraryImport("shell32.dll", SetLastError = true)]
    public static partial int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    /// <remarks>Classic <c>[ComImport]</c> interfaces cannot be marshalled by the source generator,
    /// so the import returns a raw <c>void*</c> and the RCW is created here. <see cref="Marshal.GetObjectForIUnknown"/>
    /// takes its own reference, which is why the raw pointer is released immediately: the resulting
    /// runtime callable wrapper then owns exactly the reference the API handed back, as with DllImport.</remarks>
    public static int SHGetDesktopFolder(out IShellFolder ppshf)
    {
        int hr = SHGetDesktopFolderCore(out IntPtr ppv);
        ppshf = hr == 0 ? WrapComObject<IShellFolder>(ppv) : null!;
        return hr;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHGetDesktopFolder")]
    private static partial int SHGetDesktopFolderCore(out IntPtr ppshf);

    public static int SHCreateItemFromIDList(IntPtr pidl, in Guid riid, out IShellItem ppv)
    {
        int hr = SHCreateItemFromIDListCore(pidl, in riid, out IntPtr raw);
        ppv = hr == 0 ? WrapComObject<IShellItem>(raw) : null!;
        return hr;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHCreateItemFromIDList")]
    private static partial int SHCreateItemFromIDListCore(IntPtr pidl, in Guid riid, out IntPtr ppv);

    /// <summary>Empties the Recycle Bin (the shell shows its own confirmation/progress UI when
    /// flags are 0). Returns the HRESULT (S_OK = 0).</summary>
    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    /// <summary>Windows 11 documented "Open with" picker (replaces rundll32 OpenAs_RunDLL).</summary>
    [LibraryImport("shell32.dll", EntryPoint = "SHOpenWithDialog")]
    public static partial int SHOpenWithDialog(IntPtr hwndParent, ref OPENASINFO poainfo);

    public static int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        in Guid riid,
        out IShellItem ppv)
    {
        int hr = SHCreateItemFromParsingNameCore(pszPath, pbc, in riid, out IntPtr raw);
        ppv = hr == 0 ? WrapComObject<IShellItem>(raw) : null!;
        return hr;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingNameCore(
        string pszPath,
        IntPtr pbc,
        in Guid riid,
        out IntPtr ppv);

    /// <summary>Asks the shell for the image factory itself. Casting an <see cref="IShellItem"/> to
    /// another interface is not reliable - the shell's item for a parsing name does not always answer
    /// the QueryInterface - so the wanted interface is requested up front.</summary>
    public static int SHCreateItemFromParsingNameFactory(
        string pszPath,
        IntPtr pbc,
        in Guid riid,
        out IShellItemImageFactory ppv)
    {
        int hr = SHCreateItemFromParsingNameCore(pszPath, pbc, in riid, out IntPtr raw);
        ppv = hr == 0 ? WrapComObject<IShellItemImageFactory>(raw) : null!;
        return hr;
    }

    private static T WrapComObject<T>(IntPtr raw) where T : class
    {
        if (raw == IntPtr.Zero)
        {
            return null!;
        }

        var result = (T)Marshal.GetObjectForIUnknown(raw);
        Marshal.Release(raw);
        return result;
    }

    [LibraryImport("shell32.dll")]
    public static partial int SHGetIDListFromObject(IntPtr punk, out IntPtr ppidl);

    public static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    public static readonly Guid IID_IShellItemImageFactory = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
    public static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    public static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");

    // --- Shell change notifications (desktop watcher) ---

    [LibraryImport("shell32.dll")]
    public static partial uint SHChangeNotifyRegister(
        IntPtr hwnd,
        SHCNRF fSources,
        SHCNE fEvents,
        uint wMsg,
        int cEntries,
        ref SHChangeNotifyEntry pshcne);

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SHChangeNotifyDeregister(uint ulID);

    [LibraryImport("shell32.dll")]
    public static partial IntPtr SHChangeNotification_Lock(
        IntPtr hChange,
        uint dwProcessId,
        out IntPtr pppidl,
        out int lEvent);

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SHChangeNotification_Unlock(IntPtr hLock);
}
