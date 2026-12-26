using System.IO;
using System.Windows;
using System.Windows.Controls;
using Maktaby.Controls;
using Maktaby.Helpers;
using Maktaby.Localization;
using Maktaby.Shell.Services;
using Maktaby.Win32.NativeMethods;

namespace Maktaby.Controls.ContainersControls;

/// <summary>View-agnostic snapshot of one selectable item for the shared Win11 context menu.</summary>
internal sealed class ItemMenuItem
{
    public string Path { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public bool IsVirtual { get; init; }
    public object? Tag { get; init; }
}

/// <summary>Host-specific operations the shared item menu invokes.</summary>
internal sealed class ItemContextMenuHost
{
    public Action<bool> CopySelected { get; init; } = _ => { };
    public Action<ItemMenuItem, FrameworkElement> Rename { get; init; } = (_, _) => { };
    public Action<IReadOnlyList<ItemMenuItem>> Delete { get; init; } = _ => { };
    public Action<IReadOnlyList<ItemMenuItem>> Open { get; init; } = _ => { };
    public Action<ItemMenuItem> Properties { get; init; } = _ => { };
    public Action<ItemMenuItem> ShowMoreOptions { get; init; } = _ => { };
}

/// <summary>
/// Builds the regular filesystem item menu shared by BoxControl and FolderPortalControl so both
/// surfaces expose the same Win11-style verbs, enablement rules and native fallbacks.
/// </summary>
internal static class ItemContextMenuBuilder
{
    private static readonly HashSet<string> AdminExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msc", ".bat", ".cmd", ".com",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".jfif", ".heic", ".heif",
    };

    public static List<Win11MenuNode> BuildRegularMenu(
        IReadOnlyList<ItemMenuItem> selectedItems,
        ItemMenuItem clickedItem,
        ItemContextMenuHost host,
        IntPtr hwnd,
        FrameworkElement? clickedElement)
    {
        var selected = selectedItems.Count > 0
            ? selectedItems.ToList()
            : new List<ItemMenuItem> { clickedItem };

        var nodes = new List<Win11MenuNode>();
        bool single = selected.Count == 1;
        var singleItem = single ? selected[0] : null;
        bool shareAvailable = singleItem is not null &&
            !singleItem.IsVirtual &&
            !singleItem.IsFolder &&
            !IsShortcutToFolder(singleItem.Path) &&
            ModernShareService.CanShare(singleItem.Path);
        string adminLaunchPath = string.Empty;
        bool hasAdminLaunch = singleItem is not null && TryGetAdminLaunchPath(singleItem, out adminLaunchPath);
        bool imageItem = singleItem is not null && IsImageItem(singleItem);

        var actions = new List<Win11ActionButton>
        {
            new()
            {
                Glyph = "\uE8C6",
                ToolTip = Loc.Get("Box.ItemMenu.Cut"),
                Action = () => host.CopySelected(true),
                Enabled = selected.Count > 0,
            },
            new()
            {
                Glyph = "\uE8C8",
                ToolTip = Loc.Get("Box.ItemMenu.Copy"),
                Action = () => host.CopySelected(false),
                Enabled = selected.Count > 0,
            },
            new()
            {
                Glyph = "\uE8AC",
                ToolTip = Loc.Get("Box.ItemMenu.Rename"),
                Action = () =>
                {
                    if (singleItem is not null && clickedElement is not null)
                    {
                        host.Rename(singleItem, clickedElement);
                    }
                },
                Enabled = single && singleItem is not null && clickedElement is not null,
            },
        };

        if (singleItem is not null && shareAvailable)
        {
            var shareItem = singleItem;
            actions.Add(new Win11ActionButton
            {
                Glyph = "\uE72D",
                ToolTip = Loc.Get("Box.ItemMenu.Share"),
                Action = () => ModernShareService.Show(hwnd, shareItem.Path, shareItem.DisplayName),
            });
        }

        actions.Add(new Win11ActionButton
        {
            Glyph = "\uE74D",
            ToolTip = Loc.Get("Box.ItemMenu.Delete"),
            Action = () => host.Delete(selected),
            Enabled = selected.Count > 0,
        });
        nodes.Add(new Win11MenuNode { Actions = actions });
        nodes.Add(new Win11MenuNode { IsSeparator = true });

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.ItemMenu.Open"),
            Glyph = GlyphForVerb("open", null),
            Bold = true,
            Enabled = selected.Count > 0,
            Action = () => host.Open(selected),
        });

        if (single && singleItem is not null && !singleItem.IsFolder)
        {
            var openWithItem = singleItem;
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.ItemMenu.OpenWith"),
                Glyph = GlyphForVerb("open with", null),
                DisposeResourcesBeforeAction = true,
                Action = () => Win32Apis.OpenWithDialog(hwnd, openWithItem.Path),
            });
        }

        if (single && hasAdminLaunch)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.ItemMenu.RunAsAdmin"),
                Glyph = "\uE7EF",
                DisposeResourcesBeforeAction = true,
                Action = () => ShellContextMenu.RunAsAdmin(adminLaunchPath),
            });
        }

        AddSeparatorIfNeeded(nodes);
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.ItemMenu.CopyAsPath"),
            Glyph = "\uE71B",
            Enabled = selected.Count > 0,
            Action = () => CopyPathsAsText(selected),
        });

        AddSeparatorIfNeeded(nodes);
        if (imageItem && singleItem is not null)
        {
            var imageTarget = singleItem;
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.ItemMenu.SetDesktopBackground"),
                Glyph = "\uE8B9",
                DisposeResourcesBeforeAction = true,
                // Direct SPI_SETDESKWALLPAPER: the imaging shell extension exposes a
                // setdesktopwallpaper verb but invoking it through IContextMenu crashes in our
                // probes; SystemParametersInfoW is the documented reliable path.
                Action = () => Win32Apis.SetDesktopWallpaper(imageTarget.Path),
            });
            AddSeparatorIfNeeded(nodes);
        }

        var propItem = selected[0];
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.ItemMenu.Properties"),
            Glyph = "\uE713",
            Action = () => host.Properties(propItem),
        });

        AddSeparatorIfNeeded(nodes);
        var moreTarget = clickedItem;
        nodes.Add(CreateShowMoreOptionsNode(() => host.ShowMoreOptions(moreTarget)));

        return nodes;
    }

    public static Win11MenuNode CreateShowMoreOptionsNode(Action showMore)
    {
        return new Win11MenuNode
        {
            Header = Loc.Get("Box.ItemMenu.ShowMoreOptions"),
            Glyph = "\uE712",
            IsFooter = true,
            DisposeResourcesBeforeAction = true,
            Action = () =>
            {
                showMore();
                WindowDragController.NoteMenuClosed();
            },
        };
    }

    public static void AddSeparatorIfNeeded(List<Win11MenuNode> nodes)
    {
        if (nodes.Count > 0 && !nodes[^1].IsSeparator)
        {
            nodes.Add(new Win11MenuNode { IsSeparator = true });
        }
    }

    public static string GlyphForVerb(string? verb, string? label)
    {
        string key = ((verb ?? string.Empty) + " " + (label ?? string.Empty)).ToLowerInvariant();
        if (key.Contains("runas") || key.Contains("administrator")) return "\uE7EF";
        if (key.Contains("open with")) return "\uE7AC";
        if (key.Contains("copy") && key.Contains("path")) return "\uE71B";
        if (key.Contains("link")) return "\uE71B";
        if (key.Contains("cut")) return "\uE8C6";
        if (key.Contains("copy")) return "\uE8C8";
        if (key.Contains("paste")) return "\uE77F";
        if (key.Contains("rename")) return "\uE8AC";
        if (key.Contains("share")) return "\uE72D";
        if (key.Contains("delete") || key.Contains("remove")) return "\uE74D";
        if (key.Contains("empty")) return "\uE74D";
        if (key.Contains("disconnect")) return "\uE8CD";
        if (key.Contains("map") || key.Contains("network")) return "\uE8CE";
        if (key.Contains("manage") || key.Contains("propert") || key.Contains("setting")) return "\uE713";
        if (key.Contains("pin")) return "\uE718";
        if (key.Contains("refresh")) return "\uE72C";
        if (key.Contains("print")) return "\uE749";
        if (key.Contains("send")) return "\uE724";
        if (key.Contains("edit")) return "\uE70F";
        if (key.Contains("open")) return "\uE8E5";
        return "\uE8B7";
    }

    private static bool IsShortcutToFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            !System.IO.Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var target = Win32Apis.ResolveShortcutTarget(path);
            return !string.IsNullOrWhiteSpace(target) && Directory.Exists(target);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetAdminLaunchPath(ItemMenuItem item, out string launchPath)
    {
        launchPath = item.Path ?? string.Empty;
        if (string.IsNullOrWhiteSpace(launchPath) || item.IsVirtual || item.IsFolder)
        {
            return false;
        }

        string ext = System.IO.Path.GetExtension(launchPath);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = Win32Apis.ResolveShortcutTarget(launchPath);
            if (string.IsNullOrWhiteSpace(target))
            {
                return false;
            }

            launchPath = target;
            ext = System.IO.Path.GetExtension(target);
        }

        return AdminExtensions.Contains(ext);
    }

    private static bool IsImageItem(ItemMenuItem item)
    {
        if (item.IsVirtual || item.IsFolder || string.IsNullOrWhiteSpace(item.Path))
        {
            return false;
        }

        return ImageExtensions.Contains(System.IO.Path.GetExtension(item.Path));
    }

    private static void CopyPathsAsText(IEnumerable<ItemMenuItem> items)
    {
        var quoted = items
            .Select(i => i.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => $"\"{p}\"")
            .ToList();
        if (quoted.Count == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, quoted));
        }
        catch
        {
            // Clipboard can be locked momentarily; ignore.
        }
    }
}
