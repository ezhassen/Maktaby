using System.IO;
using Maktaby.Core.Models;

namespace Maktaby.Core.Services;

/// <summary>
/// Filters out shell/desktop items that should never be surfaced in a Box — currently the per-folder
/// <c>desktop.ini</c> configuration file — and classifies virtual shell-namespace items
/// (Control Panel, Recycle Bin, <c>::{GUID}</c> parsing paths with no filesystem backing).
/// </summary>
public static class ShellItemFilter
{
    public static bool IsExcluded(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        return string.Equals(Path.GetFileName(path), "desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the path is null/empty or is not a fully-qualified filesystem path. Shell namespace
    /// parsing names such as <c>::{GUID}</c>, <c>shell:...</c>, empty paths and serialized-only
    /// schemes like <c>desktop://</c> are virtual; normal drive and UNC paths are filesystem paths.
    /// </summary>
    public static bool IsVirtualShellPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        try
        {
            return !Path.IsPathFullyQualified(path);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// True when the item is a virtual shell-namespace item (classified by its Path only; a Pidl
    /// alone does not make a filesystem shortcut virtual because real shortcuts can carry one too).
    /// </summary>
    public static bool IsVirtualShellItem(BoxItem? item)
        => item is not null && IsVirtualShellPath(item.Path);
}
