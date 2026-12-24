using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Core.Services;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Maktaby.Core.Services;

/// <summary>
/// Bridges the desktop Shell watcher to the box rule engine: when an item appears or disappears on the
/// desktop it is routed (by file type) into the target <see cref="Box"/> and the snapshot is persisted.
/// Only <see cref="BoxType.DesktopItems"/> boxes receive items. Works for both real files and virtual
/// shell items (the watcher resolves every change to a <see cref="BoxItem"/>). Also performs the
/// user-initiated rename/delete of tracked items, pausing the watcher so the app doesn't react to its
/// own mutation.
/// </summary>
public sealed class FileRuleCoordinator : IFileRuleCoordinator
{
    private readonly IShellWatcherService _watcher;
    private readonly IRuleService _rules;
    private readonly IBoxService _boxService;
    private readonly IDispatcher _dispatcher;
    private readonly IFileOperationService _fileOps;
    private readonly Action _save;

    /// <summary>
    /// How long a removed item's placement is remembered. An app update deletes and re-creates its
    /// shortcut within moments; the window only has to outlive that gap. Kept short on purpose: a
    /// same-named item that appears later is a new item and belongs to the rules.
    /// </summary>
    private static readonly long RestoreWindowMs = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;

    /// <summary>A box slot an item was removed from, kept briefly to undo a delete+create pair.</summary>
    private sealed record RemovedPlacement(BoxItem Item, Guid BoxId, int Index, long RemovedAt);

    private readonly List<RemovedPlacement> _recentlyRemoved = new();

    public FileRuleCoordinator(
        IShellWatcherService watcher,
        IRuleService rules,
        IBoxService boxService,
        IDispatcher dispatcher,
        IFileOperationService fileOps,
        Action save)
    {
        _watcher = watcher;
        _rules = rules;
        _boxService = boxService;
        _dispatcher = dispatcher;
        _fileOps = fileOps;
        _save = save;
    }

    public void Start()
    {
        _watcher.ItemCreated += OnItemCreated;
        _watcher.ItemDeleted += OnItemDeleted;
        _watcher.Start();
    }

    public void Stop()
    {
        _watcher.ItemCreated -= OnItemCreated;
        _watcher.ItemDeleted -= OnItemDeleted;
        _watcher.Stop();
    }

    private void OnItemCreated(BoxItem item) => _dispatcher.Invoke(() => HandleCreated(item));

    private void OnItemDeleted(BoxItem item) => _dispatcher.Invoke(() => HandleDeleted(item));

    private void HandleCreated(BoxItem item)
    {
        if (item is null || string.IsNullOrEmpty(item.Path))
        {
            return;
        }

        if (AlreadyTracked(item))
        {
            return;
        }

        // An app update replaces its shortcut by deleting and re-creating it. Put the fresh item back
        // in the slot its predecessor was removed from instead of routing it by rule (normally the
        // default box) - the user never moved it.
        if (RestoreRemovedPlacement(item))
        {
            return;
        }

        var targetId = _rules.MatchTargetBoxId(Path.GetFileName(item.Path));
        if (targetId is null)
        {
            return;
        }

        var box = _boxService.GetBox(targetId.Value);
        if (box is null || box.BoxType != BoxType.DesktopItems)
        {
            return;
        }

        box.Items.Add(item);
        _save();
    }

    private void HandleDeleted(BoxItem item)
    {
        //// A deletion that was not permanent changed the Recycle Bin's contents, and with them its
        //// icon. The shell's own bin notification covers external changes; this covers ours, which
        //// can arrive while the watcher is paused suppressing other notifications.
        NotifyRecycleBinTouched();

        if (item is null || string.IsNullOrEmpty(item.Path))
        {
            return;
        }

        // A delete is only real once the path is gone. An app update replaces its shortcut by
        // deleting and re-creating it, and the notifications can arrive out of order (create
        // first): if the path exists again, keep the tracked entry where it is.
        if (File.Exists(item.Path) || Directory.Exists(item.Path))
        {
            return;
        }

        PruneRemovedPlacements();

        bool changed = false;
        foreach (var box in _boxService.GetBoxes())
        {
            if (box.BoxType != BoxType.DesktopItems)
            {
                continue;
            }

            var existing = box.Items.FirstOrDefault(i => BoxItem.RefersToSame(i, item));
            if (existing != null)
            {
                // Remember the exact slot: when the item is re-created (shortcut replacement) it is
                // restored here rather than appended to whatever box the rules pick.
                _recentlyRemoved.Add(new RemovedPlacement(existing, box.Id, box.Items.IndexOf(existing), Environment.TickCount64));
                box.Items.Remove(existing);
                changed = true;
            }
        }

        if (changed)
        {
            _save();
        }
    }

    /// <summary>
    /// Tells the watcher the Recycle Bin's appearance may have changed, from this app's own
    /// deletions.
    /// </summary>
    /// <remarks>
    /// The observer for this signal is a view concern (an icon cache), so the coordinator only
    /// reports the fact and lets the watcher fan it out on the dispatcher it already owns. Wrapped
    /// because a missing watcher must not break deletion - the worst case is an icon that updates one
    /// action later.
    /// </remarks>
    private void NotifyRecycleBinTouched()
    {
        try
        {
            _dispatcher.Invoke(() => _watcher.NotifyRecycleBinUpdated());
        }
        catch
        {
            // Icon freshness is never worth failing a delete over.
        }
    }

    private void PruneRemovedPlacements()
    {
        long now = Environment.TickCount64;
        _recentlyRemoved.RemoveAll(p => now - p.RemovedAt > RestoreWindowMs);
    }

    /// <summary>
    /// Puts a just re-created item back where its predecessor was removed from.
    /// </summary>
    /// <remarks>
    /// Matches by shell identity first (same path or PIDL) and by display name after that, because a
    /// replaced shortcut can come back under a slightly different file name. On a match the tracked
    /// entry is re-inserted at its old index, adopting the new item's shell identity (a replaced
    /// shortcut has a new PIDL, and the icon resolves through it) while keeping its id and layout
    /// hints.
    /// </remarks>
    /// <returns>True when the item was restored and must not be routed by rule.</returns>
    private bool RestoreRemovedPlacement(BoxItem item)
    {
        PruneRemovedPlacements();

        RemovedPlacement? match = null;
        foreach (var placement in _recentlyRemoved)
        {
            bool same = BoxItem.RefersToSame(placement.Item, item) ||
                        (!string.IsNullOrEmpty(placement.Item.DisplayName) &&
                         string.Equals(placement.Item.DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase));
            if (same)
            {
                match = placement;
                break;
            }
        }

        if (match is null)
        {
            return false;
        }

        _recentlyRemoved.Remove(match);

        var box = _boxService.GetBox(match.BoxId);
        if (box is null || box.BoxType != BoxType.DesktopItems)
        {
            return false;
        }

        match.Item.Pidl = item.Pidl ?? match.Item.Pidl;
        if (!string.IsNullOrEmpty(item.DisplayName))
        {
            match.Item.DisplayName = item.DisplayName;
        }
        match.Item.ItemType = item.ItemType;

        box.Items.Insert(Math.Clamp(match.Index, 0, box.Items.Count), match.Item);
        _save();
        return true;
    }

    private bool AlreadyTracked(BoxItem item)
    {
        bool virtualItem = ShellItemFilter.IsVirtualShellItem(item);
        string virtualName = (item.DisplayName ?? string.Empty).Trim();

        foreach (var box in _boxService.GetBoxes())
        {
            foreach (var existing in box.Items)
            {
                if (BoxItem.RefersToSame(existing, item))
                {
                    return true;
                }

                // Virtual shell duplicates (e.g. two Control Panel CLSIDs) share a display name;
                // one tracked virtual item is enough so watcher events cannot add the twin.
                if (virtualItem &&
                    !string.IsNullOrEmpty(virtualName) &&
                    ShellItemFilter.IsVirtualShellItem(existing) &&
                    string.Equals((existing.DisplayName ?? string.Empty).Trim(), virtualName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public Task<bool> RenameItemAsync(BoxItem item, string newName)
    {
        if (item is null || string.IsNullOrWhiteSpace(newName))
        {
            return Task.FromResult(false);
        }

        _watcher.Pause();
        try
        {
            if (!string.IsNullOrEmpty(item.Path))
            {
                if (!_fileOps.Rename(item.Path, newName.Trim()))
                {
                    return Task.FromResult(false);
                }

                var dir = Path.GetDirectoryName(item.Path);
                if (dir is not null)
                {
                    item.Path = Path.Combine(dir, newName.Trim());
                }

                // Show the friendly (extension-less) name, matching how the item was first displayed.
                item.DisplayName = Path.GetFileNameWithoutExtension(item.Path);
            }
            else
            {
                item.DisplayName = newName.Trim();
            }
        }
        finally
        {
            _watcher.Resume();
        }

        _save();
        return Task.FromResult(true);
    }

    public async Task<bool> DeleteItemAsync(BoxItem item, bool permanent)
    {
        if (item is null)
        {
            return false;
        }

        // Virtual shell-namespace items (Control Panel, Recycle Bin, ...) have no filesystem
        // backing; sending "::{GUID}" to IFileOperation fails, so remove them from boxes only.
        if (!ShellItemFilter.IsVirtualShellItem(item) && !string.IsNullOrEmpty(item.Path))
        {
            _watcher.Pause();
            try
            {
                if (!await _fileOps.DeleteAsync([item.Path], permanent))
                {
                    return false;
                }
            }
            finally
            {
                _watcher.Resume();
            }
        }

        // Remove the (now-deleted) item from every DesktopItems box it was tracked in.
        foreach (var box in _boxService.GetBoxes())
        {
            if (box.BoxType != BoxType.DesktopItems)
            {
                continue;
            }

            var existing = box.Items.FirstOrDefault(i => BoxItem.RefersToSame(i, item));
            if (existing is not null)
            {
                box.Items.Remove(existing);
            }
        }

        _save();
        return true;
    }

    public async Task<bool> DeleteItemsAsync(IEnumerable<BoxItem> items, bool permanent)
    {
        if (!(items?.Any() == true))
        {
            return false;
        }

        var itemList = items.Where(i => i is not null).ToList();
        if (itemList.Count == 0)
        {
            return false;
        }

        // Only filesystem-backed items go to the shell delete; virtual shell items are box-only.
        var itemsPaths = itemList
            .Where(d => !ShellItemFilter.IsVirtualShellItem(d) && !string.IsNullOrEmpty(d.Path))
            .Select(d => d.Path)
            .ToList();
        if (itemsPaths.Any())
        {
            _watcher.Pause();
            try
            {
                if (!await _fileOps.DeleteAsync(itemsPaths, permanent))
                {
                    return false;
                }
            }
            finally
            {
                _watcher.Resume();
            }
        }

        foreach (var item in itemList)
        {
            // Remove the (now-deleted) item from every DesktopItems box it was tracked in.
            foreach (var box in _boxService.GetBoxes())
            {
                if (box.BoxType != BoxType.DesktopItems)
                {
                    continue;
                }

                var existing = box.Items.FirstOrDefault(i => BoxItem.RefersToSame(i, item));
                if (existing is not null)
                {
                    box.Items.Remove(existing);
                }
            }
        }

        _save();
        return true;
    }
}

