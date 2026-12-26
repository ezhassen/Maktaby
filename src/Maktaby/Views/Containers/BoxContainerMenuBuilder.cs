using Maktaby.Controls;
using Maktaby.Core.Models;
using Maktaby.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Maktaby.Views.Containers;

/// <summary>Snapshot of the container/box state and callbacks the box menu operates on.</summary>
internal sealed class BoxContainerMenuHost
{
    public bool IsLocked { get; init; }
    public RollDirection? RollDirection { get; init; }
    public BoxTitlePosition? TitlePosition { get; init; }
    public bool IsBoxContainer { get; init; }
    public bool HasActiveBox { get; init; }
    public bool IsDefaultBox { get; init; }
    public bool IsFolderPortal { get; init; }
    public FolderPortalViewMode FolderViewMode { get; init; }
    public int? OwnIconSize { get; init; }
    public int EffectiveIconSize { get; init; } = 32;

    public Action ToggleLock { get; init; } = () => { };
    public Action Hide { get; init; } = () => { };
    public Action Rename { get; init; } = () => { };
    public Action OpenSettings { get; init; } = () => { };
    public Action<BoxTitlePosition?> SetTitlePosition { get; init; } = _ => { };
    public Action AddTab { get; init; } = () => { };
    public Action AddFolderPortal { get; init; } = () => { };
    public Action RemoveTab { get; init; } = () => { };
    public Action<BoxType> SetBoxType { get; init; } = _ => { };
    public Action<FolderPortalViewMode> SetFolderView { get; init; } = _ => { };
    public Action<RollDirection?> SetRollDirection { get; init; } = _ => { };
    public Action<int?> SetIconSizePreset { get; init; } = _ => { };
    public Action<int> SetIconSizeValue { get; init; } = _ => { };
    public Func<Win11ContextMenu?> ActiveMenu { get; init; } = () => null;
    public Action Delete { get; init; } = () => { };
}

/// <summary>
/// Builds the BoxContainerWindow hamburger/title menu as Win11MenuNode rows at open time so all
/// checkmarks, dynamic labels/icons and conditional submenus reflect the live container state.
/// </summary>
internal static class BoxContainerMenuBuilder
{
    public static List<Win11MenuNode> Build(BoxContainerMenuHost host)
    {
        var nodes = new List<Win11MenuNode>();

        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuLock"),
            ToolTip = Loc.Get("Box.MenuLockTooltip"),
            Symbol = host.IsLocked ? SymbolRegular.LockClosed20 : SymbolRegular.LockOpen20,
            Checkable = true,
            Checked = host.IsLocked,
            Action = host.ToggleLock,
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuHide"),
            Symbol = SymbolRegular.EyeOff20,
            Action = host.Hide,
        });
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuRename"),
            ToolTip = Loc.Get("Box.MenuRenameTooltip"),
            Symbol = SymbolRegular.Edit24,
            Action = host.Rename,
        });

        nodes.Add(Win11MenuNodeHelpers.Separator());
        nodes.Add(Win11MenuNodeHelpers.CreateBoxSettingsNode(host.OpenSettings));

        var titlePosition = new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuTitlePosition"),
        };
        titlePosition.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuTitlePositionDefault"),
            Checkable = true,
            Checked = host.TitlePosition is null,
            Action = () => host.SetTitlePosition(null),
        });
        titlePosition.Children.Add(Win11MenuNodeHelpers.Separator());
        titlePosition.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuTitlePositionLeft"),
            Checkable = true,
            Checked = host.TitlePosition == BoxTitlePosition.Left,
            Action = () => host.SetTitlePosition(BoxTitlePosition.Left),
        });
        titlePosition.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuTitlePositionCenter"),
            Checkable = true,
            Checked = host.TitlePosition == BoxTitlePosition.Center,
            Action = () => host.SetTitlePosition(BoxTitlePosition.Center),
        });
        titlePosition.Children.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuTitlePositionRight"),
            Checkable = true,
            Checked = host.TitlePosition == BoxTitlePosition.Right,
            Action = () => host.SetTitlePosition(BoxTitlePosition.Right),
        });
        nodes.Add(titlePosition);

        nodes.Add(Win11MenuNodeHelpers.Separator());
        if (host.IsBoxContainer)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuAddTab"),
                Symbol = SymbolRegular.Box20,
                Action = host.AddTab,
            });
        }
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuAddFolderPortal"),
            Symbol = SymbolRegular.FolderAdd20,
            Action = host.AddFolderPortal,
        });
        if (host.IsBoxContainer && !host.IsDefaultBox)
        {
            nodes.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRemoveTab"),
                Symbol = SymbolRegular.Subtract20,
                Danger = true,
                Action = host.RemoveTab,
            });
        }

        nodes.Add(Win11MenuNodeHelpers.Separator());
        if (!host.IsDefaultBox)
        {
            var boxType = new Win11MenuNode { Header = Loc.Get("Box.MenuBoxType") };
            boxType.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuBoxTypeDesktop"),
                Symbol = SymbolRegular.Box20,
                Checkable = true,
                Checked = !host.IsFolderPortal,
                Action = () => host.SetBoxType(BoxType.DesktopItems),
            });
            boxType.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuBoxTypeFolder"),
                Symbol = SymbolRegular.FolderAdd20,
                Checkable = true,
                Checked = host.IsFolderPortal,
                Action = () => host.SetBoxType(BoxType.FolderPortal),
            });
            nodes.Add(boxType);
        }

        if (!host.HasActiveBox || host.IsFolderPortal)
        {
            var folderView = new Win11MenuNode { Header = Loc.Get("Box.MenuFolderView") };
            folderView.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuFolderViewIcons"),
                Checkable = true,
                Checked = host.FolderViewMode == FolderPortalViewMode.Icons,
                Action = () => host.SetFolderView(FolderPortalViewMode.Icons),
            });
            folderView.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuFolderViewDetails"),
                Checkable = true,
                Checked = host.FolderViewMode == FolderPortalViewMode.Details,
                Action = () => host.SetFolderView(FolderPortalViewMode.Details),
            });
            nodes.Add(folderView);
        }

        nodes.Add(Win11MenuNodeHelpers.Separator());
        if (host.IsBoxContainer)
        {
            var rollDir = new Win11MenuNode { Header = Loc.Get("Box.MenuRollDirection") };
            rollDir.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRollAuto"),
                Symbol = SymbolRegular.ArrowAutofitContent20,
                Checkable = true,
                Checked = host.RollDirection is null,
                Action = () => host.SetRollDirection(null),
            });
            rollDir.Children.Add(Win11MenuNodeHelpers.Separator());
            rollDir.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRollTop"),
                Symbol = SymbolRegular.PaddingTop20,
                Checkable = true,
                Checked = host.RollDirection == RollDirection.Top,
                Action = () => host.SetRollDirection(RollDirection.Top),
            });
            rollDir.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRollBottom"),
                Symbol = SymbolRegular.PaddingDown20,
                Checkable = true,
                Checked = host.RollDirection == RollDirection.Bottom,
                Action = () => host.SetRollDirection(RollDirection.Bottom),
            });
            rollDir.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRollLeft"),
                Symbol = SymbolRegular.PaddingLeft20,
                Checkable = true,
                Checked = host.RollDirection == RollDirection.Left,
                Action = () => host.SetRollDirection(RollDirection.Left),
            });
            rollDir.Children.Add(new Win11MenuNode
            {
                Header = Loc.Get("Box.MenuRollRight"),
                Symbol = SymbolRegular.PaddingRight20,
                Checkable = true,
                Checked = host.RollDirection == RollDirection.Right,
                Action = () => host.SetRollDirection(RollDirection.Right),
            });
            nodes.Add(rollDir);
        }

        nodes.Add(BuildIconSizeMenu(host));

        nodes.Add(Win11MenuNodeHelpers.Separator());
        nodes.Add(new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuDelete"),
            Symbol = SymbolRegular.Delete20,
            Danger = true,
            Action = host.Delete,
        });

        return nodes;
    }

    private static Win11MenuNode BuildIconSizeMenu(BoxContainerMenuHost host)
    {
        var autoNode = new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuIconSizeAuto"),
            Symbol = SymbolRegular.ResizeSmall20,
            Checkable = true,
            Checked = host.OwnIconSize is null,
            Action = () => host.SetIconSizePreset(null),
        };
        var smallNode = new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuIconSizeSmall"),
            Checkable = true,
            Checked = host.OwnIconSize == 24,
            Action = () => host.SetIconSizePreset(24),
        };
        var midNode = new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuIconSizeMid"),
            Checkable = true,
            Checked = host.OwnIconSize == 48,
            Action = () => host.SetIconSizePreset(48),
        };
        var largeNode = new Win11MenuNode
        {
            Header = Loc.Get("Box.MenuIconSizeLarge"),
            Checkable = true,
            Checked = host.OwnIconSize == 96,
            Action = () => host.SetIconSizePreset(96),
        };

        void SyncPresetChecks(int value)
        {
            // Explicit slider value: only null (Auto/default) owns the Auto check; presets reflect
            // the exact pixel size (same rule the old SyncIconSizeChecks used).
            autoNode.Checked = false;
            smallNode.Checked = value == 24;
            midNode.Checked = value == 48;
            largeNode.Checked = value == 96;
        }

        var sliderNode = new Win11MenuNode
        {
            CustomContent = () =>
            {
                var slider = new Slider
                {
                    Width = 132,
                    IsMoveToPointEnabled = true,
                    IsSnapToTickEnabled = true,
                    Minimum = 16,
                    Maximum = 128,
                    TickFrequency = 4,
                    Value = Math.Clamp(host.EffectiveIconSize, 16, 128),
                };
                var valueText = new TextBlock
                {
                    Width = 44,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Text = $"{(int)Math.Round(slider.Value)}px",
                };
                var pxLabel = new TextBlock
                {
                    Width = 30,
                    VerticalAlignment = VerticalAlignment.Center,
                    Text = "Px",
                };
                var panel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                panel.Children.Add(pxLabel);
                panel.Children.Add(slider);
                panel.Children.Add(valueText);

                var initialized = false;
                slider.ValueChanged += (_, e) =>
                {
                    valueText.Text = $"{(int)Math.Round(e.NewValue)}px";
                    if (!initialized) return;
                    int value = (int)Math.Round(e.NewValue);
                    host.SetIconSizeValue(value);
                    SyncPresetChecks(value);
                    host.ActiveMenu()?.RefreshNodeStates();
                };
                initialized = true;

                return new Border
                {
                    Height = 34,
                    Margin = new Thickness(4, 1, 4, 1),
                    Padding = new Thickness(8, 0, 8, 0),
                    Background = Brushes.Transparent,
                    Child = panel,
                };
            },
        };

        var iconSize = new Win11MenuNode { Header = Loc.Get("Box.MenuIconSize") };
        iconSize.Children.Add(autoNode);
        iconSize.Children.Add(Win11MenuNodeHelpers.Separator());
        iconSize.Children.Add(smallNode);
        iconSize.Children.Add(midNode);
        iconSize.Children.Add(largeNode);
        iconSize.Children.Add(Win11MenuNodeHelpers.Separator());
        iconSize.Children.Add(sliderNode);
        return iconSize;
    }
}
