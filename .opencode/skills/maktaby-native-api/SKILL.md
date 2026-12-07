---
name: Maktaby native API
description: Add or change a Win32, Shell or COM call in Maktaby.Native and expose it through Win32Apis without scattering P/Invoke.
---

# Maktaby native API

Paths are relative to the repository root.

1. Read `.ai/guides/add-native-api.md` and the relevant section of `.ai/architecture/overview.md`.
2. Declare it in `src/Maktaby.Native` only: `[LibraryImport]` on a `partial` type, exact export
   spelling (`EntryPoint = "…W"`), explicit `[MarshalAs(UnmanagedType.Bool)]` for every `bool`,
   structs/constants/delegates in their owning files.
3. If the generator cannot marshal it, add a `[NativeMarshalling]` marshaller in
   `NativeMarshallers.cs` (or a thin wrapper keeping the public shape) — never a `DllImport`.
4. Re-expose only what the UI uses in `Win32APIs/NativeMethods/Win32Apis.cs`; call it from
   `Win32APIs/Services`, converting to Core geometry types (`RectD`, `PointD`, `SizeD`) at the
   boundary. Mark callers `[SupportedOSPlatform("windows10.0.14393")]`.
5. Expose behavior through a Core interface and register it in `App.xaml.cs` (`ConfigureServices`).
6. Build: `dotnet build src/Maktaby/Maktaby.csproj` and keep it warning-free.
