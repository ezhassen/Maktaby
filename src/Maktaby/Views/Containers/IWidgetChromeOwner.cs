using Maktaby.ViewModels;
using System.Windows;

namespace Maktaby.Views.Containers;

/// <summary>What <see cref="WidgetChromeOverlay"/> needs from the window it frames.
/// Implemented by <see cref="WebWidgetWindow"/> and <see cref="NativeWidgetWindow"/> so the
/// overlay stays single-sourced: geometry/events flow through <see cref="Window"/>, widget
/// behavior through the rest.</summary>
public interface IWidgetChromeOwner
{
    Window Window { get; }
    ContainerViewModel ContainerViewModel { get; }
    void ShowWidgetMenu(bool keyboardInvoked = false);
    void SetHover(bool hover);
}
