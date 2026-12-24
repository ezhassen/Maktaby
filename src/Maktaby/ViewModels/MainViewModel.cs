using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Localization;
using Maktaby.ViewModels;
using Maktaby.WPFServices;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;

namespace Maktaby.ViewModels;

/// <summary>
/// Application-level view-model. Holds the collection of desktop <see cref="ContainerViewModel"/>s and
/// the "New Box" / "New Box Container" commands. The persistence / Explorer-icon orchestration lives
/// in <see cref="DesktopManager"/>; this view-model only models the containers the user sees.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IContainerService _containers;
    private readonly IBoxService _boxService;
    private readonly IconImageService _icons;
    private readonly IFileRuleCoordinator _coordinator;

    public MainViewModel(IContainerService containers, IBoxService boxService, IconImageService icons, IFileRuleCoordinator coordinator)
    {
        _containers = containers;
        _boxService = boxService;
        _icons = icons;
        _coordinator = coordinator;
        CreateBoxCommand = new RelayCommand(_ => CreateBox());
        CreateBoxContainerCommand = new RelayCommand(_ => CreateBoxContainer());
    }

    public ObservableCollection<ContainerViewModel> Containers { get; } = new();

    public ICommand CreateBoxCommand { get; }

    public ICommand CreateBoxContainerCommand { get; }

    public void LoadFromContainers(System.Collections.Generic.IEnumerable<DesktopItemContainer> containers)
    {
        Containers.Clear();
        foreach (var container in containers)
        {
            Containers.Add(new ContainerViewModel(container, _icons, _boxService));
        }
    }

    /// <summary>
    /// Constructs the <see cref="ContainerViewModel"/> tree (including every <see cref="BoxItemViewModel"/>
    /// and its async icon-load kick-off) without adding anything to <see cref="Containers"/>. Safe to call
    /// on a background thread so the caller can keep the UI responsive, then add the built VMs on the UI
    /// thread.
    /// </summary>
    public System.Collections.Generic.List<ContainerViewModel> BuildContainerViewModels(
        System.Collections.Generic.IEnumerable<DesktopItemContainer> containers)
    {
        var list = new System.Collections.Generic.List<ContainerViewModel>();
        foreach (var container in containers)
        {
            list.Add(new ContainerViewModel(container, _icons, _boxService));
        }

        return list;
    }

    /// <summary>Creates a BoxContainer with a single box (no tab strip).</summary>
    public ContainerViewModel CreateBox(double left = 60, double top = 60)
    {
        var offset = Containers.Count * 24;
        return CreateBoxAt(left + offset, top + offset);
    }

    /// <summary>Creates a BoxContainer (single box) at an exact position (used when dropping onto empty desktop).</summary>
    public ContainerViewModel CreateBoxAt(double left, double top)
    {
        return CreateBoxAt(left, top, 240, 200);
    }

    /// <summary>Creates a single-box container of an explicit size (right-drag marquee creation).</summary>
    public ContainerViewModel CreateBoxAt(double left, double top, double width, double height)
    {
        var box = _boxService.CreateBox("New Box", left, top, width, height);
        return RegisterContainer(new BoxContainer { Boxes = { box }, SelectedIndex = 0 }, left, top, width, height);
    }

    /// <summary>Creates a single-box FolderPortal container at an explicit position (marquee on empty desktop).</summary>
    public ContainerViewModel CreateFolderPortalAt(double left, double top, double width = 240, double height = 200, string? folderPath = null)
    {
        var box = _boxService.CreateBox("Folder Portal", left, top, width, height);
        box.BoxType = BoxType.FolderPortal;
        box.FolderPath = folderPath;
        box.FolderPortalViewMode = FolderPortalViewMode.Details;
        box.FolderSortBy = FolderSortMode.Name;
        box.FolderSortAscending = true;
        // Name will be synced to folder name on first FolderPath set via BoxViewModel; keep generic until then
        return RegisterContainer(new BoxContainer { Boxes = { box }, SelectedIndex = 0 }, left, top, width, height);
    }

    /// <summary>Creates a BoxContainer pre-seeded with two tabs (so the tab strip is visible).</summary>
    public ContainerViewModel CreateBoxContainerAt(double left, double top)
    {
        var tab1 = _boxService.CreateBox("Tab 1", left, top, 240, 200);
        var tab2 = _boxService.CreateBox("Tab 2", left, top, 240, 200);
        return RegisterContainer(new BoxContainer { Boxes = { tab1, tab2 }, SelectedIndex = 0 }, left, top);
    }

    public ContainerViewModel CreateBoxContainer(double left = 60, double top = 60)
    {
        var offset = Containers.Count * 24;
        return CreateBoxContainerAt(left + offset, top + offset);
    }

    private ContainerViewModel RegisterContainer(BoxContainer boxContainer, double left, double top, double width = 240, double height = 200, BoxStyleSettings? style = null)
    {
        var container = _containers.CreateContainer(DesktopItemContainerType.BoxContainer, left, top, width, height, childContainer: boxContainer);
        if (style is not null)
        {
            container.Style = style;
        }
        var vm = MakeVm(container);
        Containers.Add(vm);
        return vm;
    }

    public ContainerViewModel CreateWebWidget(string slug, WebWidgetSource source, double left = 60, double top = 60, double width = 300, double height = 220)
    {
        var offset = Containers.Count * 24;
        return CreateWebWidgetAt(slug, source, left + offset, top + offset, width, height);
    }

    public ContainerViewModel CreateWebWidgetAt(string slug, WebWidgetSource source, double left, double top, double width = 300, double height = 220)
    {
        var container = _containers.CreateWebWidgetContainer(left, top, width, height, slug, source);
        var vm = MakeVm(container);
        Containers.Add(vm);
        return vm;
    }

    public ContainerViewModel CreateNativeWidget(string slug, double left = 60, double top = 60, double width = 300, double height = 220)
    {
        var offset = Containers.Count * 24;
        return CreateNativeWidgetAt(slug, left + offset, top + offset, width, height);
    }

    public ContainerViewModel CreateNativeWidgetAt(string slug, double left, double top, double width = 300, double height = 220)
    {
        var container = _containers.CreateNativeWidgetContainer(left, top, width, height, slug);
        var vm = MakeVm(container);
        Containers.Add(vm);
        return vm;
    }

    private ContainerViewModel MakeVm(DesktopItemContainer container) =>
        new(container, _icons, _boxService);

    /// <summary>Removes a container from both the UI collection and the backing store.
    /// DesktopItems boxes are preserved by moving their items into the default box; FolderPortal
    /// and other types are discarded with the container. The default-box container itself is
    /// never removed via this path (BoxContainerWindow blocks it), so the target always exists.
    /// Any containers whose shared style points at this one are detached first and materialized
    /// with a copy of the effective style so they keep their look.</summary>
    public void RemoveContainer(ContainerViewModel vm)
    {
        DetachStyleDependents(vm);

        if (vm.BoxContainerVm != null)
        {
            foreach (var box in vm.BoxContainerVm.Tabs.Select(t => t.Model).ToList())
            {
                if (box.IsDefault || box.BoxType != BoxType.DesktopItems || box.Items.Count == 0)
                {
                    continue;
                }

                MoveDesktopItemsToDefault(box);
            }

            // Teardown: unregister the models from routing and detach the tab VMs from them.
            // Without this the process-wide box registry pins every deleted container's VMs
            // (via Items.CollectionChanged) forever.
            foreach (var tab in vm.BoxContainerVm.Tabs.ToList())
            {
                try { _boxService.RemoveBox(tab.Model.Id); } catch { }
                try { tab.Dispose(); } catch { }
            }
            try { vm.Dispose(); } catch { }
        }

        _containers.RemoveContainer(vm.Id);
        Containers.Remove(vm);
    }

    // --- Per-box style inheritance (own overrides + optional parent chain) ---

    private ContainerViewModel? FindBoxContainer(Guid id)
        => Containers.FirstOrDefault(c => c.Id == id && c.Type == DesktopItemContainerType.BoxContainer);

    /// <summary>
    /// Direct inherited-from parent (null when unset or dangling/cycle). SharedStyleWith points to
    /// one ancestor container; the effective style is merged down that chain.
    /// </summary>
    public ContainerViewModel? GetInheritedFrom(ContainerViewModel container)
    {
        if (container.Model.SharedStyleWith is not Guid link || link == container.Id)
        {
            return null;
        }

        var parent = FindBoxContainer(link);
        if (parent is null)
        {
            return null;
        }

        // Corrupt snapshots can contain cycles; treat a link back into this container's own
        // descendant chain as no parent so callers (and status labels) stay sane.
        return IsInAncestorChain(container, parent) ? null : parent;
    }

    /// <summary>True when <paramref name="ancestor"/> appears in <paramref name="descendant"/>'s parent chain (safe against cycles/dangling).</summary>
    public bool IsInAncestorChain(ContainerViewModel ancestor, ContainerViewModel descendant)
    {
        var targetId = ancestor.Id;
        var visited = new HashSet<Guid>();
        var current = descendant;
        while (current is not null && visited.Add(current.Id))
        {
            if (current.Model.SharedStyleWith is not Guid link || link == current.Id)
            {
                return false;
            }
            if (link == targetId)
            {
                return true;
            }

            current = FindBoxContainer(link);
        }

        return false;
    }

    private List<BoxStyleSettings?> GetStyleChainRootToLeaf(ContainerViewModel container)
    {
        var leafToRoot = new List<BoxStyleSettings?>();
        var visited = new HashSet<Guid>();
        var current = container;
        while (current is not null && visited.Add(current.Id))
        {
            leafToRoot.Add(current.Model.Style);
            current = current.Model.SharedStyleWith is Guid link && link != current.Id
                ? FindBoxContainer(link)
                : null;
        }

        leafToRoot.Reverse();
        return leafToRoot;
    }

    /// <summary>
    /// Merged effective style (root ancestor first, child non-null values override parent values,
    /// null/whitespace inherits; null = all app defaults). Always a fresh clone-safe instance.
    /// </summary>
    public BoxStyleSettings? GetEffectiveStyle(ContainerViewModel container)
        => BoxStyleSettings.Merge(GetStyleChainRootToLeaf(container));

    /// <summary>Effective style from the inherited-from parent only (excludes this container's own overrides), or null when no parent.</summary>
    public BoxStyleSettings? GetInheritedStyle(ContainerViewModel container)
    {
        var parent = GetInheritedFrom(container);
        return parent is null ? null : GetEffectiveStyle(parent);
    }

    /// <summary>Replaces this container's own override style only. Empty styles are stored as null; parents are never touched.</summary>
    public void SetStyleFor(ContainerViewModel container, BoxStyleSettings? style)
    {
        container.Model.Style = style is null || style.IsEmpty ? null : style.Clone();
    }

    /// <summary>Points <paramref name="target"/> at <paramref name="source"/> as its inherited-from parent; target's own overrides are kept.</summary>
    public void ShareStyleWith(ContainerViewModel target, ContainerViewModel source)
    {
        if (ReferenceEquals(target, source))
        {
            return;
        }

        // Reject a link that would close a cycle: source's ancestor chain must not contain target.
        if (IsInAncestorChain(target, source))
        {
            return;
        }

        target.Model.SharedStyleWith = source.Id;
    }

    /// <summary>Selecting "Default": clears the inherited-from parent (keeps this container's own overrides).</summary>
    public void ClearInheritance(ContainerViewModel container)
        => container.Model.SharedStyleWith = null;

    /// <summary>Makes <paramref name="target"/> independent and gives it a deep copy of <paramref name="source"/>'s effective style.</summary>
    public void CopyStyleFrom(ContainerViewModel target, ContainerViewModel source)
    {
        if (ReferenceEquals(target, source))
        {
            return;
        }

        var effective = GetEffectiveStyle(source);
        target.Model.Style = effective?.Clone();
        target.Model.SharedStyleWith = null;
    }

    /// <summary>Repaints every open box window (App.ApplyBoxAppearance resolves each one's effective chain).</summary>
    public void RepaintStyleGroup(ContainerViewModel container)
    {
        try
        {
            if (System.Windows.Application.Current is not null)
            {
                App.ApplyBoxAppearance();
            }
        }
        catch
        {
            // Best effort: a repaint failure must never break style edits.
        }
    }

    /// <summary>
    /// Detaches every container whose ancestor chain contains <paramref name="removed"/> BEFORE it is
    /// deleted: each dependent gets a clone of its merged effective style as its own style and loses
    /// the parent link, so it keeps looking the same independently.
    /// </summary>
    private void DetachStyleDependents(ContainerViewModel removed)
    {
        if (Containers.Count <= 1)
        {
            return;
        }

        // Compute every dependent's effective style BEFORE mutating any container.
        var dependents = new List<(ContainerViewModel Container, BoxStyleSettings? Effective)>();
        foreach (var other in Containers.ToList())
        {
            if (ReferenceEquals(other, removed) || other.Model.SharedStyleWith is null)
            {
                continue;
            }

            if (IsInAncestorChain(removed, other))
            {
                dependents.Add((other, GetEffectiveStyle(other)));
            }
        }

        foreach (var (other, effective) in dependents)
        {
            other.Model.Style = effective?.Clone();
            other.Model.SharedStyleWith = null;
        }
    }

    private void MoveDesktopItemsToDefault(Box doomed)
    {
        var defaultBox = _boxService.GetBoxes().FirstOrDefault(b => b.IsDefault);
        if (defaultBox is null || defaultBox.Id == doomed.Id)
        {
            return;
        }

        foreach (var item in doomed.Items.ToList())
        {
            defaultBox.Items.Add(item);
        }
    }

    /// <summary>Finds the box (across all containers and tabs) that contains the given item.</summary>
    public BoxViewModel? FindBoxContaining(BoxItemViewModel item)
    {
        foreach (var container in Containers)
        {
            if (container.BoxContainerVm != null)
            {
                foreach (var tab in container.BoxContainerVm.Tabs)
                {
                    if (tab.Items.Contains(item))
                    {
                        return tab;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the box (across all containers and tabs) that holds an item matching
    /// <paramref name="transfer"/>'s identity, and the model behind it.
    /// </summary>
    /// <remarks>
    /// By identity rather than by reference: the clipboard holds a projection of the item, not the
    /// live <see cref="BoxItem"/>. Box-item paste needs this to know which box an item came from -
    /// to ignore a cut into that same box, and to drop the source reference of a shell item,
    /// which has no file deletion for the watcher to report.
    /// </remarks>
    public (BoxViewModel? Box, BoxItem? Item)? FindBoxWithItem(BoxItemTransfer transfer)
    {
        foreach (var container in Containers)
        {
            if (container.BoxContainerVm is null) { continue; }

            foreach (var tab in container.BoxContainerVm.Tabs)
            {
                foreach (var vm in tab.Items)
                {
                    if (transfer.Matches(vm.Model))
                    {
                        return (tab, vm.Model);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Moves a single box from <paramref name="source"/> into <paramref name="target"/>.</summary>
    public void MoveBoxToContainer(Box box, ContainerViewModel source, ContainerViewModel target, int index = -1)
    {
        if (source == target || source.BoxContainerVm == null || target.BoxContainerVm == null)
        {
            return;
        }

        var sourceTabs = source.BoxContainerVm.Tabs;
        int idx = sourceTabs.IndexOf(sourceTabs.FirstOrDefault(t => t.Model == box)!);
        if (idx < 0)
        {
            return;
        }

        source.BoxContainerVm.RemoveTab(idx, allowDefault: true);
        target.BoxContainerVm.InsertBox(box, index);

        // Make the moved box the active tab in its new container. Insertion shifts existing indices,
        // so the selected box may change even when the numeric index is unchanged — SelectIndex always
        // notifies (the plain setter would early-return and leave the old tab highlighted).
        var tvm = target.BoxContainerVm;
        int active = index >= 0 && index < tvm.Tabs.Count ? index : tvm.Tabs.Count - 1;
        tvm.SelectIndex(active);

        if (source.BoxContainerVm.Tabs.Count == 0)
        {
            RemoveContainer(source);
        }
    }

    /// <summary>Moves a box out of <paramref name="source"/> and into a brand-new container created at the drop point.</summary>
    public void MoveBoxToNewContainer(Box box, ContainerViewModel? source, double left, double top)
    {
        if (source == null || source.BoxContainerVm == null)
        {
            return;
        }

        var sourceVm = source.BoxContainerVm;
        var sourceTabs = sourceVm.Tabs;
        int idx = sourceTabs.IndexOf(sourceTabs.FirstOrDefault(t => t.Model == box)!);
        if (idx < 0)
        {
            return;
        }

        // Capture the source's effective style (custom or shared) before any source container
        // teardown; the new container starts as an independent deep copy of the same look.
        var inheritedStyle = GetEffectiveStyle(source)?.Clone();

        sourceVm.RemoveTab(idx, allowDefault: true);

        var childContainer = new BoxContainer { Boxes = { box }, SelectedIndex = 0 };
        var container = _containers.CreateContainer(DesktopItemContainerType.BoxContainer, left, top, 240, 200, childContainer: childContainer);
        container.Style = inheritedStyle;
        container.SharedStyleWith = null;
        var vm = new ContainerViewModel(container, _icons, _boxService);
        Containers.Add(vm);

        if (sourceVm.Tabs.Count == 0)
        {
            RemoveContainer(source);
        }
    }

    /// <summary>Merges every box from <paramref name="source"/> into <paramref name="target"/>, then removes the source.</summary>
    public void MergeContainers(ContainerViewModel source, ContainerViewModel target)
    {
        if (source == target || source.BoxContainerVm == null || target.BoxContainerVm == null)
        {
            return;
        }

        var models = source.BoxContainerVm.Tabs.Select(t => t.Model).ToList();
        foreach (var model in models)
        {
            var sourceTabs = source.BoxContainerVm.Tabs;
            int idx = sourceTabs.IndexOf(sourceTabs.First(t => t.Model == model));
            if (idx >= 0)
            {
                source.BoxContainerVm.RemoveTab(idx, allowDefault: true);
            }

            target.BoxContainerVm.InsertBox(model);
        }

        RemoveContainer(source);
    }

    /// <summary>Merges every box from <paramref name="source"/> into <paramref name="target"/>, then removes
    /// the source, but keeps a temporary undo on the target that recreates the source container with the
    /// moved boxes. The undo expires after <paramref name="timeout"/>.</summary>
    public void MergeContainersWithUndo(ContainerViewModel source, ContainerViewModel target, TimeSpan? timeout = null, string? undoText = null)
    {
        if (source == target || source.BoxContainerVm == null || target.BoxContainerVm == null)
        {
            return;
        }

        timeout ??= TimeSpan.FromSeconds(10);
        undoText ??= $"{Loc.Get("Box.UndoMerge")} '{source.Title}'";
        undoText += "\r\nCtrl+Z";

        var movedModels = source.BoxContainerVm.Tabs.Select(t => t.Model).ToList();
        int sourceSelectedIndex = source.BoxContainerVm.SelectedIndex;
        int targetSelectedIndex = target.BoxContainerVm.SelectedIndex;
        var sourceStyle = GetEffectiveStyle(source)?.Clone();
        foreach (var model in movedModels.ToList())
        {
            var sourceTabs = source.BoxContainerVm.Tabs;
            int idx = sourceTabs.IndexOf(sourceTabs.First(t => t.Model == model));
            if (idx >= 0)
            {
                source.BoxContainerVm.RemoveTab(idx, allowDefault: true);
            }

            target.BoxContainerVm.InsertBox(model);
        }

        if (movedModels.Count > 0)
        {
            var idx = target.BoxContainerVm.Tabs.IndexOf(target.BoxContainerVm.Tabs.FirstOrDefault(t => t.Model == movedModels[0])!);
            if (idx >= 0) target.BoxContainerVm.SelectedIndex = idx;
        }

        var sourceBounds = source.DragStartBounds ?? source.Bounds;

        target.SetUndoMerge(() =>
        {
            // Move the merged boxes back out of the target.
            foreach (var model in movedModels.ToList())
            {
                var targetTabs = target.BoxContainerVm.Tabs;
                int idx = targetTabs.IndexOf(targetTabs.FirstOrDefault(t => t.Model == model)!);
                if (idx >= 0)
                {
                    target.BoxContainerVm.RemoveTab(idx, allowDefault: true);
                }
            }

            // Recreate the source container at its original bounds and re-insert the boxes.
            var newVm = RegisterContainer(new BoxContainer(), sourceBounds.X, sourceBounds.Y, sourceBounds.Width, sourceBounds.Height, sourceStyle?.Clone());
            foreach (var model in movedModels)
            {
                newVm.BoxContainerVm?.InsertBox(model);
            }
            if (newVm.BoxContainerVm != null && newVm.BoxContainerVm.Tabs.Count > 0)
            {
                newVm.BoxContainerVm.SelectedIndex = Math.Clamp(sourceSelectedIndex, 0, newVm.BoxContainerVm.Tabs.Count - 1);
            }
            if (target.BoxContainerVm != null && target.BoxContainerVm.Tabs.Count > 0)
            {
                target.BoxContainerVm.SelectedIndex = Math.Clamp(targetSelectedIndex, 0, target.BoxContainerVm.Tabs.Count - 1);
            }

            // The newly created window subscribes to SelectedIndexChanged during its Loaded event,
            // which is dispatched asynchronously after Show(); re-apply the body once it is ready.
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (System.Windows.Window w in System.Windows.Application.Current.Windows)
                {
                    if (w is Views.Containers.BoxContainerWindow bw)
                    {
                        if (bw.DataContext == newVm) bw.UpdateBody();
                        if (bw.DataContext == target) bw.UpdateBody();
                    }
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }, undoText, timeout.Value);

        RemoveContainer(source);
    }

    /// <summary>Renames a tracked item. Updates the view-model (display name + icon) on success.</summary>
    public async Task<bool> RenameItem(BoxItemViewModel vm, string newName)
    {
        if (vm is null)
        {
            return false;
        }

        bool ok = await _coordinator.RenameItemAsync(vm.Model, newName);
        if (ok)
        {
            vm.DisplayName = vm.Model.DisplayName;
            vm.ReloadIcon();
        }

        return ok;
    }

    /// <summary>Deletes a tracked item (Recycle Bin unless <paramref name="permanent"/>). The view-model is
    /// removed from its box by the coordinator's model update.</summary>
    public Task<bool> DeleteItem(BoxItemViewModel vm, bool permanent)
    {
        if (vm is null)
        {
            return Task.FromResult(false);
        }

        return _coordinator.DeleteItemAsync(vm.Model, permanent);
    }

    /// <summary>Deletes a tracked item (Recycle Bin unless <paramref name="permanent"/>). The view-model is
    /// removed from its box by the coordinator's model update.</summary>
    public Task<bool> DeleteItems(IEnumerable<BoxItemViewModel> vms, bool permanent)
    {
        if (!(vms?.Any() == true))
        {
            return Task.FromResult(false);
        }

        return _coordinator.DeleteItemsAsync(vms.Select(d => d.Model).ToList(), permanent);
    }
}
