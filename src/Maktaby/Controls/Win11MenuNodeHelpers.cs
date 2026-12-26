using Maktaby.Core.Interfaces;
using Maktaby.Localization;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace Maktaby.Controls;

/// <summary>
/// Shared Win11 menu row builders reused by the box, folder-portal, desktop and tray menus so
/// common entries keep identical labels, icons, shortcuts and enablement rules.
/// </summary>
internal static class Win11MenuNodeHelpers
{
    public static Win11MenuNode Separator() => new() { IsSeparator = true };

    public static bool CanPasteIntoBoxItems()
    {
        try
        {
            var clipboard = App.Services?.GetService<IBoxItemClipboard>();
            return clipboard is not null &&
                   (clipboard.Get() is { HasItems: true } || clipboard.GetFileDrop() is { HasFiles: true });
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Paste entry for Box and FolderPortal empty space (enabled from the live clipboard).</summary>
    public static Win11MenuNode CreatePasteItemsNode(Action paste) => new()
    {
        Header = Loc.Get("Box.PasteItems"),
        Symbol = SymbolRegular.Clipboard20,
        Shortcut = "Ctrl+V",
        Enabled = CanPasteIntoBoxItems(),
        Action = paste,
    };

    /// <summary>Per-box settings entry shared by the container menu (and available to future hosts).</summary>
    public static Win11MenuNode CreateBoxSettingsNode(Action openSettings) => new()
    {
        Header = Loc.Get("Box.MenuBoxSettings"),
        Symbol = SymbolRegular.Settings24,
        ToolTip = Loc.Get("Box.MenuBoxSettingsTooltip"),
        Action = openSettings,
    };
}
