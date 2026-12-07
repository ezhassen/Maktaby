---
status: guide
updated: 2026-12-07
read-when: "Adding or changing a Win32, Shell or COM call, a native struct/constant, or a marshaller"
---

# Adding a new native API

1. Declare it by hand in the shared `Maktaby.Native` project (`User32`/`Kernel32`/`Shell32`/… by
   owning DLL; structs in `NativeTypes.cs`, constants in `Win32Constants.cs`, callbacks in
   `NativeDelegates.cs`, desktop-layer core in `Desktop/DesktopLayerHostBase.cs`). Use
   `[LibraryImport]` on a `partial` type, plain `IntPtr` handles, and `Maktaby.Native` geometry
   types (`RECT`, `POINT`, `SIZE`). `Maktaby.Native` takes no dependencies except Serilog (layer
   lifecycle logging only).

   Marshalling the generator cannot express is handled, in order of preference, by a
   `[NativeMarshalling]` marshaller in `NativeMarshallers.cs` (non-blittable structs:
   `WNDCLASSEX`, `MONITORINFOEX`, `OPENFILENAME`, `SHFILEINFO`, `SHELLEXECUTEINFO`,
   `SHFILEOPSTRUCT`, `PAINTSTRUCT`, `PROCESSENTRY32W`) or by a thin wrapper that pins a `char[]`
   and keeps the public `StringBuilder` shape (`GetClassName`, `GetWindowText`,
   `SHGetPathFromIDListW`, `SystemParametersInfoW`). Keep these in mind:

   - The generated code is **exact-spelling**: name the real export (`EntryPoint = "…W"`), because
     `[LibraryImport]` does not append A/W like `DllImport` with `CharSet` did. When both `X` and
     `XW` exist, the old `DllImport(CharSet = Unicode)` called `XW`, so map it to `XW`.
   - Every `bool` needs an explicit `[MarshalAs(UnmanagedType.Bool)]` (`[return: …]` for returns);
     the generator refuses unannotated `bool`.
   - COM interface out-params (`out IShellItem`) are unsupported: return `IntPtr` from the import
     and wrap it with `Marshal.GetObjectForIUnknown` + `Marshal.Release` (see `WrapComObject` in
     `Shell32.cs`).
   - Re-running the checks: the migration was verified by reflecting over the generated imports and
     resolving every entry point, comparing `Marshal.SizeOf` against each marshaller's native
     mirror, and calling the marshalled APIs live. Do the same for new interop.
2. The thin, named wrapper `Win32APIs/NativeMethods/Win32Apis.cs` re-exposes exactly the APIs the
   UI uses, so every native call in the codebase goes through `Win32Apis` and never P/Invoke
   directly. The engine calls `Maktaby.Native` directly.
3. Use `Win32Apis` from a class in `Win32APIs/Services`, converting to/from Core geometry types
   (`RectD`, `PointD`, `SizeD`). Do NOT take native addresses or use `void*` handles.
4. Win32APIs service classes that call these APIs are marked
   `[SupportedOSPlatform("windows10.0.14393")]` so platform-API analyzers (CA1416) stay quiet; keep
   that attribute in sync when you add newer-API usage. The project suppresses CA1416 globally (it
   is a Windows-only app), but the attribute is still good documentation.
5. Expose behavior through a Core interface; inject the implementation in `App.xaml.cs`.
6. Reference `Maktaby.Native` from the consuming `.csproj` (`Maktaby`, `Maktaby.LiveWallpaper` and
   `Maktaby.Shared` already do).

## Related

- Hard rule and project layout: [`../architecture/overview.md`](../architecture/overview.md)
- Desktop-band glue: [`../architecture/desktop-and-boxes.md`](../architecture/desktop-and-boxes.md)
