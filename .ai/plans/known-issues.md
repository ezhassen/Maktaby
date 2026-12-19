---
status: reference
updated: 2026-12-19
read-when: "Checking unresolved known issues or picking up the desktop overlap bug"
---

# Known issues

Open issues reported against current `develop`. None is considered fixed until verified live.

## 1. App window opens behind Boxes after clicking the surface or a Box during launch

- **Status:** open; no working fix in the tree. All attempted z-order changes were reverted.
- **Symptom:** launch an app from any source (Maktaby Box, Start menu, taskbar, Explorer,
  Run, desktop shortcut, etc.), then click the desktop surface or a Box before the app window
  appears. When the app window appears it is behind/overlapped by the Boxes (sometimes sitting
  inside the Boxes' Z-order band, below some Boxes and above others).
- **Observed with:** MPC-HC and El Forsan (both native desktop apps). The app stays in the
  wrong Z-order; clicking the surface again does not reliably bring it forward.
- **Expected:** the launched app appears above all Boxes and remains above them after surface
  or Box clicks.
- **Scope:** all launch sources and all apps; only the timing before the app window is visible
  matters.
- **Areas involved:** desktop band ownership/pinning in `Win32APIs/Services/DesktopLayer.cs`,
  `Helpers/WindowDragController.cs`, `DesktopManager.cs` (`EnsureDesktopZOrder`,
  `RequestDesktopZOrderReassert`), and `Views/DesktopSurface.xaml.cs` (activation and input
  forwarding).
- **What was tried and reverted:** anchor-based `BandTopInsertAfter`,
  immediate surface-click re-pin, deferred double-click launches, global/per-launch WinEvent
  show/foreground watchers, and delayed re-pins. Synthetic tests passed, but the reported
  reproduction still failed live on the user's machine; `git` changes were restored.
- **Direction for next attempt:** use a different layering model rather than more hooks; review
  how other always-on-bottom/desktop-widget apps keep their windows below normal applications
  (ownership, `HWND_BOTTOM`, `WM_WINDOWPOSCHANGING`/`WM_WINDOWPOSCHANGED`, or reparenting).
