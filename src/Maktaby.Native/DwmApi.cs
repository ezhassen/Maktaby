using System.Runtime.InteropServices;

namespace Maktaby.Native;

public static partial class DwmApi
{
    /// <summary>HRESULT return; <c>[LibraryImport]</c> always preserves the signature.</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out int pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
