---
name: Maktaby native widgets
description: Work on native widget plugins, the WidgetSdk contract, the widget compile cache or the widget prebuild without breaking the plugin ABI.
---

# Maktaby native widgets

Paths are relative to the repository root.

1. Read `.ai/architecture/native-widgets.md` and, for authoring, `docs/native-widgets.md`.
2. Contracts go in `src/Maktaby.WidgetSdk` (BCL + WPF only, no host references). Host logic stays
   in `src/Maktaby` (`Core/Services/NativeWidgetService`, `Views/Containers/NativeWidgetWindow`).
3. The compile cache keys on plugin sources + the WidgetSdk `ModuleVersionId`, never its assembly
   version; do not "optimize" that key.
4. The compiler is one implementation: `src/Maktaby.Shared/NativeWidgetCompiler`, shared by the
   runtime and `src/Maktaby.WidgetPrebuild`. Never fork it.
5. App-provided widgets are prebuilt by `Maktaby.csproj` (`PrebuildNativeWidgets`); do not invoke
   the prebuilder by hand, and keep built-in widget sources compiling.
6. Widgets can opt into settings (`DefineSetting`) and theming; keep `NativeClock` as the reference.
7. Verify: `dotnet build src/Maktaby/Maktaby.csproj` (which runs the prebuild), then launch the app
   and place the widget you touched.
