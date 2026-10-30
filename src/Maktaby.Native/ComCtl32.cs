using System.Runtime.InteropServices;

namespace Maktaby.Native;

public static partial class ComCtl32
{
    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ImageList_GetIconSize(IntPtr himl, ref int cx, ref int cy);
}
