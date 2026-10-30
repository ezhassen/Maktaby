using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;

namespace Maktaby.Native;

/// <summary>Helpers shared by the struct marshallers below. Every pointer produced here is
/// CoTaskMem so <see cref="Free"/> is always the matching deallocator.</summary>
internal static unsafe class NativeString
{
    public static IntPtr Alloc(string? value) =>
        value is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(value);

    public static string? Read(IntPtr value) =>
        value == IntPtr.Zero ? null : Marshal.PtrToStringUni(value);

    public static void Free(IntPtr value)
    {
        if (value != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(value);
        }
    }

    /// <summary>Writes a managed string into an inline fixed buffer, NUL-terminated and truncated
    /// to the buffer like <c>ByValTStr</c> marshalling. A null string leaves the buffer zeroed.</summary>
    public static void CopyToBuffer(string? value, char* destination, int capacity)
    {
        if (value is null)
        {
            return;
        }

        int count = Math.Min(value.Length, capacity - 1);
        value.AsSpan(0, count).CopyTo(new Span<char>(destination, capacity));
    }

    /// <summary>Reads an inline fixed buffer back as a string, stopping at the first NUL like
    /// <c>ByValTStr</c> marshalling.</summary>
    public static string ReadBuffer(char* source, int capacity)
    {
        var buffer = new ReadOnlySpan<char>(source, capacity);
        int length = buffer.IndexOf('\0');
        return length < 0 ? new string(buffer) : new string(buffer[..length]);
    }

    /// <summary>Replaces a <see cref="StringBuilder"/>'s contents with a buffer filled by a
    /// native call, stopping at the first NUL — what the classic <c>StringBuilder</c> marshaller
    /// did. Used by the hand-written wrappers for the APIs that take a writable string buffer.</summary>
    public static void CopyTo(StringBuilder target, char[] source, int length)
    {
        int available = Math.Clamp(length, 0, source.Length);
        int nul = Array.IndexOf(source, '\0', 0, Math.Max(available, 1));
        if (nul >= 0)
        {
            available = nul;
        }

        target.Clear();
        if (available > 0)
        {
            target.Append(source, 0, available);
        }
    }
}

/// <summary>Marshaller for <see cref="PROCESSENTRY32W"/>: the exe name is an inline
/// <c>WCHAR[260]</c> (<c>ByValTStr</c>), which the source generator cannot express.</summary>
[CustomMarshaller(typeof(PROCESSENTRY32W), MarshalMode.Default, typeof(PROCESSENTRY32WMarshaller))]
internal static unsafe class PROCESSENTRY32WMarshaller
{
    internal unsafe struct Native
    {
        public uint Size;
        public uint Usage;
        public uint ProcessID;
        public IntPtr DefaultHeapID;
        public uint ModuleID;
        public uint Threads;
        public uint ParentProcessID;
        public int PriClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    public static Native ConvertToUnmanaged(PROCESSENTRY32W managed)
    {
        Native native = default;
        native.Size = managed.Size;
        native.Usage = managed.Usage;
        native.ProcessID = managed.ProcessID;
        native.DefaultHeapID = managed.DefaultHeapID;
        native.ModuleID = managed.ModuleID;
        native.Threads = managed.Threads;
        native.ParentProcessID = managed.ParentProcessID;
        native.PriClassBase = managed.PriClassBase;
        native.Flags = managed.Flags;
        NativeString.CopyToBuffer(managed.ExeFile, native.ExeFile, 260);
        return native;
    }

    public static PROCESSENTRY32W ConvertToManaged(Native native)
    {
        PROCESSENTRY32W managed = default;
        managed.Size = native.Size;
        managed.Usage = native.Usage;
        managed.ProcessID = native.ProcessID;
        managed.DefaultHeapID = native.DefaultHeapID;
        managed.ModuleID = native.ModuleID;
        managed.Threads = native.Threads;
        managed.ParentProcessID = native.ParentProcessID;
        managed.PriClassBase = native.PriClassBase;
        managed.Flags = native.Flags;
        managed.ExeFile = NativeString.ReadBuffer(native.ExeFile, 260);
        return managed;
    }

    public static void Free(Native native) { }
}

/// <summary>Marshaller for <see cref="MONITORINFOEX"/>: <c>WCHAR[32]</c> device name.</summary>
[CustomMarshaller(typeof(MONITORINFOEX), MarshalMode.Default, typeof(MONITORINFOEXMarshaller))]
internal static unsafe class MONITORINFOEXMarshaller
{
    internal unsafe struct Native
    {
        public uint Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
        public fixed char Device[32];
    }

    public static Native ConvertToUnmanaged(MONITORINFOEX managed)
    {
        Native native = default;
        native.Size = managed.Size;
        native.Monitor = managed.Monitor;
        native.Work = managed.Work;
        native.Flags = managed.Flags;
        NativeString.CopyToBuffer(managed.Device, native.Device, 32);
        return native;
    }

    public static MONITORINFOEX ConvertToManaged(Native native)
    {
        MONITORINFOEX managed = default;
        managed.Size = native.Size;
        managed.Monitor = native.Monitor;
        managed.Work = native.Work;
        managed.Flags = native.Flags;
        managed.Device = NativeString.ReadBuffer(native.Device, 32);
        return managed;
    }

    public static void Free(Native native) { }
}

/// <summary>Marshaller for <see cref="SHFILEINFOW"/>: two inline <c>WCHAR</c> buffers.</summary>
[CustomMarshaller(typeof(SHFILEINFOW), MarshalMode.Default, typeof(SHFILEINFOWMarshaller))]
internal static unsafe class SHFILEINFOWMarshaller
{
    internal unsafe struct Native
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        public fixed char szDisplayName[260];
        public fixed char szTypeName[80];
    }

    public static Native ConvertToUnmanaged(SHFILEINFOW managed)
    {
        Native native = default;
        native.hIcon = managed.hIcon;
        native.iIcon = managed.iIcon;
        native.dwAttributes = managed.dwAttributes;
        NativeString.CopyToBuffer(managed.szDisplayName, native.szDisplayName, 260);
        NativeString.CopyToBuffer(managed.szTypeName, native.szTypeName, 80);
        return native;
    }

    public static SHFILEINFOW ConvertToManaged(Native native)
    {
        SHFILEINFOW managed = default;
        managed.hIcon = native.hIcon;
        managed.iIcon = native.iIcon;
        managed.dwAttributes = native.dwAttributes;
        managed.szDisplayName = NativeString.ReadBuffer(native.szDisplayName, 260);
        managed.szTypeName = NativeString.ReadBuffer(native.szTypeName, 80);
        return managed;
    }

    public static void Free(Native native) { }
}

/// <summary>Marshaller for <see cref="PAINTSTRUCT"/>: <c>BOOL</c> flags and an inline
/// <c>BYTE[32]</c> reserved block.</summary>
[CustomMarshaller(typeof(PAINTSTRUCT), MarshalMode.Default, typeof(PAINTSTRUCTMarshaller))]
internal static unsafe class PAINTSTRUCTMarshaller
{
    internal unsafe struct Native
    {
        public IntPtr Hdc;
        public int Erase;
        public RECT Paint;
        public int Restore;
        public int IncUpdate;
        public fixed byte Reserved[32];
    }

    public static Native ConvertToUnmanaged(PAINTSTRUCT managed)
    {
        Native native = default;
        native.Hdc = managed.Hdc;
        native.Erase = managed.Erase ? 1 : 0;
        native.Paint = managed.Paint;
        native.Restore = managed.Restore ? 1 : 0;
        native.IncUpdate = managed.IncUpdate ? 1 : 0;
        if (managed.Reserved is { } reserved)
        {
            reserved.AsSpan(0, Math.Min(reserved.Length, 32)).CopyTo(new Span<byte>(native.Reserved, 32));
        }

        return native;
    }

    public static PAINTSTRUCT ConvertToManaged(Native native)
    {
        PAINTSTRUCT managed = default;
        managed.Hdc = native.Hdc;
        managed.Erase = native.Erase != 0;
        managed.Paint = native.Paint;
        managed.Restore = native.Restore != 0;
        managed.IncUpdate = native.IncUpdate != 0;
        managed.Reserved = new Span<byte>(native.Reserved, 32).ToArray();
        return managed;
    }

    public static void Free(Native native) { }
}

/// <summary>Marshaller for <see cref="OPENFILENAME"/>: seven <c>LPWSTR</c> fields. Inputs are
/// copied out and freed; the caller-owned <c>File</c> buffer is passed through untouched.</summary>
[CustomMarshaller(typeof(OPENFILENAME), MarshalMode.Default, typeof(OPENFILENAMEMarshaller))]
internal static unsafe class OPENFILENAMEMarshaller
{
    internal unsafe struct Native
    {
        public uint StructSize;
        public IntPtr HwndOwner;
        public IntPtr Instance;
        public IntPtr Filter;
        public IntPtr CustomFilter;
        public uint MaxCustFilter;
        public uint FilterIndex;
        public IntPtr File;
        public uint MaxFile;
        public IntPtr FileTitle;
        public uint MaxFileTitle;
        public IntPtr InitialDir;
        public IntPtr Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        public IntPtr DefExt;
        public IntPtr CustData;
        public IntPtr Hook;
        public IntPtr TemplateName;
        public IntPtr Reserved0;
        public uint Reserved1;
        public uint FlagsEx;
    }

    public static Native ConvertToUnmanaged(OPENFILENAME managed)
    {
        Native native = default;
        native.StructSize = managed.StructSize;
        native.HwndOwner = managed.HwndOwner;
        native.Instance = managed.Instance;
        native.Filter = NativeString.Alloc(managed.Filter);
        native.CustomFilter = NativeString.Alloc(managed.CustomFilter);
        native.MaxCustFilter = managed.MaxCustFilter;
        native.FilterIndex = managed.FilterIndex;
        native.File = managed.File;
        native.MaxFile = managed.MaxFile;
        native.FileTitle = NativeString.Alloc(managed.FileTitle);
        native.MaxFileTitle = managed.MaxFileTitle;
        native.InitialDir = NativeString.Alloc(managed.InitialDir);
        native.Title = NativeString.Alloc(managed.Title);
        native.Flags = managed.Flags;
        native.FileOffset = managed.FileOffset;
        native.FileExtension = managed.FileExtension;
        native.DefExt = NativeString.Alloc(managed.DefExt);
        native.CustData = managed.CustData;
        native.Hook = managed.Hook;
        native.TemplateName = NativeString.Alloc(managed.TemplateName);
        native.Reserved0 = managed.Reserved0;
        native.Reserved1 = managed.Reserved1;
        native.FlagsEx = managed.FlagsEx;
        return native;
    }

    public static OPENFILENAME ConvertToManaged(Native native)
    {
        OPENFILENAME managed = default;
        managed.StructSize = native.StructSize;
        managed.HwndOwner = native.HwndOwner;
        managed.Instance = native.Instance;
        managed.Filter = NativeString.Read(native.Filter);
        managed.CustomFilter = NativeString.Read(native.CustomFilter);
        managed.MaxCustFilter = native.MaxCustFilter;
        managed.FilterIndex = native.FilterIndex;
        managed.File = native.File;
        managed.MaxFile = native.MaxFile;
        managed.FileTitle = NativeString.Read(native.FileTitle);
        managed.MaxFileTitle = native.MaxFileTitle;
        managed.InitialDir = NativeString.Read(native.InitialDir);
        managed.Title = NativeString.Read(native.Title);
        managed.Flags = native.Flags;
        managed.FileOffset = native.FileOffset;
        managed.FileExtension = native.FileExtension;
        managed.DefExt = NativeString.Read(native.DefExt);
        managed.CustData = native.CustData;
        managed.Hook = native.Hook;
        managed.TemplateName = NativeString.Read(native.TemplateName);
        managed.Reserved0 = native.Reserved0;
        managed.Reserved1 = native.Reserved1;
        managed.FlagsEx = native.FlagsEx;
        return managed;
    }

    public static void Free(Native native)
    {
        NativeString.Free(native.Filter);
        NativeString.Free(native.CustomFilter);
        NativeString.Free(native.FileTitle);
        NativeString.Free(native.InitialDir);
        NativeString.Free(native.Title);
        NativeString.Free(native.DefExt);
        NativeString.Free(native.TemplateName);
    }
}

/// <summary>Marshaller for <see cref="SHELLEXECUTEINFO"/>: five <c>LPWSTR</c> fields.</summary>
[CustomMarshaller(typeof(SHELLEXECUTEINFO), MarshalMode.Default, typeof(SHELLEXECUTEINFOMarshaller))]
internal static unsafe class SHELLEXECUTEINFOMarshaller
{
    internal unsafe struct Native
    {
        public int cbSize;
        public SEE_MASK fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpFile;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public IntPtr lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIconOrMonitor;
        public IntPtr hProcess;
    }

    public static Native ConvertToUnmanaged(SHELLEXECUTEINFO managed)
    {
        Native native = default;
        native.cbSize = managed.cbSize;
        native.fMask = managed.fMask;
        native.hwnd = managed.hwnd;
        native.lpVerb = NativeString.Alloc(managed.lpVerb);
        native.lpFile = NativeString.Alloc(managed.lpFile);
        native.lpParameters = NativeString.Alloc(managed.lpParameters);
        native.lpDirectory = NativeString.Alloc(managed.lpDirectory);
        native.nShow = managed.nShow;
        native.hInstApp = managed.hInstApp;
        native.lpIDList = managed.lpIDList;
        native.lpClass = NativeString.Alloc(managed.lpClass);
        native.hkeyClass = managed.hkeyClass;
        native.dwHotKey = managed.dwHotKey;
        native.hIconOrMonitor = managed.hIconOrMonitor;
        native.hProcess = managed.hProcess;
        return native;
    }

    public static SHELLEXECUTEINFO ConvertToManaged(Native native)
    {
        SHELLEXECUTEINFO managed = default;
        managed.cbSize = native.cbSize;
        managed.fMask = native.fMask;
        managed.hwnd = native.hwnd;
        managed.lpVerb = NativeString.Read(native.lpVerb);
        managed.lpFile = NativeString.Read(native.lpFile);
        managed.lpParameters = NativeString.Read(native.lpParameters);
        managed.lpDirectory = NativeString.Read(native.lpDirectory);
        managed.nShow = native.nShow;
        managed.hInstApp = native.hInstApp;
        managed.lpIDList = native.lpIDList;
        managed.lpClass = NativeString.Read(native.lpClass);
        managed.hkeyClass = native.hkeyClass;
        managed.dwHotKey = native.dwHotKey;
        managed.hIconOrMonitor = native.hIconOrMonitor;
        managed.hProcess = native.hProcess;
        return managed;
    }

    public static void Free(Native native)
    {
        NativeString.Free(native.lpVerb);
        NativeString.Free(native.lpFile);
        NativeString.Free(native.lpParameters);
        NativeString.Free(native.lpDirectory);
        NativeString.Free(native.lpClass);
    }
}

/// <summary>Marshaller for <see cref="SHFILEOPSTRUCT"/>: three <c>LPWSTR</c> fields. The double
/// NUL terminator callers embed in <c>pFrom</c> is preserved by the copy.</summary>
[CustomMarshaller(typeof(SHFILEOPSTRUCT), MarshalMode.Default, typeof(SHFILEOPSTRUCTMarshaller))]
internal static unsafe class SHFILEOPSTRUCTMarshaller
{
    internal unsafe struct Native
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public uint fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    public static Native ConvertToUnmanaged(SHFILEOPSTRUCT managed)
    {
        Native native = default;
        native.hwnd = managed.hwnd;
        native.wFunc = managed.wFunc;
        native.pFrom = NativeString.Alloc(managed.pFrom);
        native.pTo = NativeString.Alloc(managed.pTo);
        native.fFlags = managed.fFlags;
        native.fAnyOperationsAborted = managed.fAnyOperationsAborted;
        native.hNameMappings = managed.hNameMappings;
        native.lpszProgressTitle = NativeString.Alloc(managed.lpszProgressTitle);
        return native;
    }

    public static SHFILEOPSTRUCT ConvertToManaged(Native native)
    {
        SHFILEOPSTRUCT managed = default;
        managed.hwnd = native.hwnd;
        managed.wFunc = native.wFunc;
        managed.pFrom = NativeString.Read(native.pFrom);
        managed.pTo = NativeString.Read(native.pTo);
        managed.fFlags = native.fFlags;
        managed.fAnyOperationsAborted = native.fAnyOperationsAborted;
        managed.hNameMappings = native.hNameMappings;
        managed.lpszProgressTitle = NativeString.Read(native.lpszProgressTitle);
        return managed;
    }

    public static void Free(Native native)
    {
        NativeString.Free(native.pFrom);
        NativeString.Free(native.pTo);
        NativeString.Free(native.lpszProgressTitle);
    }
}

/// <summary>Blittable mirror of <see cref="WNDCLASSEX"/> for <c>RegisterClassEx</c>. The struct
/// carries a delegate, which a stateless struct marshaller cannot round-trip, so the conversion
/// lives in <see cref="User32"/> instead.</summary>
internal unsafe struct WNDCLASSEX_Native
{
    public uint Size;
    public uint Style;
    public IntPtr WndProc;
    public int ClsExtra;
    public int WndExtra;
    public IntPtr Instance;
    public IntPtr Icon;
    public IntPtr Cursor;
    public IntPtr Background;
    public IntPtr MenuName;
    public IntPtr ClassName;
    public IntPtr IconSm;
}
