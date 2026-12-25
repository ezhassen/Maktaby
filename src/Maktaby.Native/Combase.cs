using System.Runtime.InteropServices;

namespace Maktaby.Native;

/// <summary>Windows Runtime activation/string helpers from combase.dll (used by the desktop
/// Share UI interop through IDataTransferManagerInterop).</summary>
public static partial class Combase
{
    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [LibraryImport("combase.dll")]
    public static partial int WindowsDeleteString(IntPtr hstring);

    [LibraryImport("combase.dll")]
    public static partial int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
