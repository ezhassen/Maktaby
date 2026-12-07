using System.Runtime.InteropServices;

namespace Maktaby.Native;

/// <summary>Credential Manager (user-scoped secret storage).</summary>
public static partial class Advapi32
{
    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredWriteW(ref CREDENTIAL credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredDeleteW(string targetName, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    public static partial void CredFree(IntPtr buffer);
}
