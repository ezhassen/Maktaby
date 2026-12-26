using Maktaby.Controls;
using Maktaby.Localization;
using Wpf.Ui.Controls;

namespace Maktaby.Views.Containers;

internal sealed class WidgetContextMenuHost
{
    public Action Change { get; init; } = () => { };
    /// <summary>Native: Widget Settings… (only when the plugin exposes settings). Web: Edit (non-app widgets).</summary>
    public Win11MenuNode? ExtraItem { get; init; }
    public Action Duplicate { get; init; } = () => { };
    public bool IsLocked { get; init; }
    public Action Lock { get; init; } = () => { };
    public Action Hide { get; init; } = () => { };
    public Action Delete { get; init; } = () => { };
}

/// <summary>
/// Shared widget menu for <see cref="NativeWidgetWindow"/> and <see cref="WebWidgetWindow"/>.
/// Both windows expose the same Win11-style chrome; only the second entry (Widget Settings for
/// native plugins, Edit for web widgets) differs.
/// </summary>
internal static class WidgetContextMenuBuilder
{
    public static List<Win11MenuNode> Build(WidgetContextMenuHost host)
    {
        var nodes = new List<Win11MenuNode>
        {
            new()
            {
                Header = Loc.Get("WidgetMenu.ChangeWidget"),
                Symbol = SymbolRegular.ArrowSwap24,
                Action = host.Change,
            },
        };

        if (host.ExtraItem is not null)
        {
            nodes.Add(host.ExtraItem);
        }

        nodes.Add(new Win11MenuNode { IsSeparator = true });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("WidgetsList.Duplicate"),
            Symbol = SymbolRegular.Copy24,
            Action = host.Duplicate,
        });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuLock"),
            Checkable = true,
            Checked = host.IsLocked,
            Action = host.Lock,
        });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuHide"),
            Symbol = SymbolRegular.EyeOff24,
            Action = host.Hide,
        });

        nodes.Add(new Win11MenuNode { IsSeparator = true });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuDelete"),
            Symbol = SymbolRegular.Delete20,
            Danger = true,
            Action = host.Delete,
        });

        return nodes;
    }
}
