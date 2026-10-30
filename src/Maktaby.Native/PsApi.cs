using System.Runtime.InteropServices;

namespace Maktaby.Native;

public static partial class PsApi
{
    [LibraryImport("psapi.dll")]
    public static partial int EmptyWorkingSet(IntPtr hProcess);

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);
}
