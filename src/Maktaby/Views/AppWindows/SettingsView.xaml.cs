using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Helpers;
using Maktaby.Localization;
using Maktaby.Shared.Interfaces;
using Maktaby.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Maktaby.Views;

/// <summary>
/// Modal-less settings editor opened from the tray menu. Edits are applied/saved only when
/// "Save" is clicked; "Cancel" discards. Hosted in a <see cref="FluentWindow"/> so it follows
/// the WPF-UI application theme. The left vertical list navigates a single scrollable column of
/// sections (Appearance / Boxes / General / Snapshot).
/// </summary>
public partial class SettingsView : AppWindows.AppFluentWindow
{
    public SettingsView(SettingsViewModel? vm)
    {
        InitializeComponent();
        DataContext = vm;

        //populate _sectionNames from CategoryList ListBoxItems instead of hardcoding it (making adding new or re-ordaring easy).
        //SectionPreview is pinned above the scroll viewer, so it is not a scroll-spy target.
        _sectionNames = new List<string>();
        foreach (var item in CategoryList.Items)
        {
            if (item is System.Windows.Controls.ListBoxItem listBoxItem)
            {
                if (listBoxItem.Tag is string sn && sn != "SectionPreview")
                {
                    _sectionNames.Add(sn);
                }
            }
            //if (item is System.Windows.Controls.ListBoxItem listBoxItem && listBoxItem.Tag is string sn) _sectionNames.Add(sn);
        }
        if (AppBuildInfo.IsPortable)
        {
            SectionUpdates.Visibility = Visibility.Collapsed;
            listBoxItem_SectionUpdates.Visibility = Visibility.Collapsed;
        }

        ApplyDesktopBackground();
        BuildPreviewItems();

        // Content root flow direction (LTR/RTL) from the active language, re-applied on
        // every language switch. Root child only — the Window follows Windows.
        Localization.Loc.ApplyTo(this);

        // Keep the preview in sync with every edit (the VM raises PropertyChanged per field).
        // Slider drags fire dozens per second: coalesce to one update per dispatcher pass.
        if (vm != null) vm.PropertyChanged += (_, _) => RequestPreviewUpdate();
        UpdatePreview();

        Closed += (_, _) =>
        {
            (DataContext as IDisposable)?.Dispose();
        };
    }

    /// <summary>Parameterless for the VS/Blend designer: a real VM over faked services with
    /// sample containers. Falls back to an empty shell (never a red error screen) if faking fails.</summary>
    public SettingsView() : this(AppWindows.DesignTimeData.SampleSettings)
    {
        // Visible signal when the factory returned null: "no data" becomes diagnosable
        // instead of a mystery (see Debug output for the captured exception).
        if (DataContext is null) Title += " (no design data)";
    }

    private bool _previewUpdatePending;

    private void RequestPreviewUpdate()
    {
        if (_previewUpdatePending) return;
        _previewUpdatePending = true;
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                _previewUpdatePending = false;
                if (!IsLoaded) return; // closed while coalescing: nothing to repaint
                UpdatePreview();
            }, DispatcherPriority.Background);
        }
        catch
        {
            _previewUpdatePending = false;
        }
    }

    // The global dialog service renders WPF-UI content dialogs on this host.
    public ContentDialogHost DialogHost => RootContentDialogHost;

    private IDialogService? _dialogs;
    private IDialogService Dialogs => _dialogs ??= App.Services.GetRequiredService<IDialogService>();

    private readonly List<string> _sectionNames;// =        { "SectionPreview", "SectionAppearance", "SectionBoxes", "SectionWebWidgets", "SectionContainers", "SectionLiveWallpaper", "SectionUpdates", "SectionGeneral", "SectionSnapshot" };

    // Clicking a tab scrolls its section to the top of the viewport and plays a brief orange focus border.
    private void CategoryList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null || item.Tag is not string name)
        {
            return;
        }

        if (name == "SectionPreview")
        {
            // The preview is pinned above the scroll viewer: flash it in place, never scroll to it.
            if (FindName(name) is Control pinnedPreview)
            {
                FlashSection(pinnedPreview);
            }
            return;
        }

        if (FindName(name) is Control section)
        {
            ScrollSectionToTop(section);
            FlashSection(section);
        }
    }

    // Brings a section's top to the very top of the scroll viewport (BringIntoView only ensures
    // visibility, so it does nothing when the section is already partly on screen).
    private void ScrollSectionToTop(FrameworkElement section)
    {
        if (ContentScroll.Content is not FrameworkElement content)
        {
            section.BringIntoView();
            return;
        }

        var topInContent = section.TransformToVisual(content).Transform(new Point(0, 0)).Y;
        ContentScroll.ScrollToVerticalOffset(topInContent);//+ ContentScroll.Padding.Top (no padding)
    }

    // Scroll-spy: keep the active tab in sync with whatever section is at the top of the viewport.
    private void ContentScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // When scrolled to the very bottom the last section can never reach the top band, so force-select it.
        if (ContentScroll.ScrollableHeight > 1 &&
            ContentScroll.VerticalOffset >= ContentScroll.ScrollableHeight - 1)
        {
            SetActiveTag(_sectionNames[^1]);
            return;
        }

        string? active = null;
        double bestTop = double.NegativeInfinity;

        foreach (var name in _sectionNames)
        {
            if (FindName(name) is not FrameworkElement section)
            {
                continue;
            }

            var top = section.TransformToVisual(ContentScroll).Transform(new Point(0, 0)).Y;
            if (top <= 40 && top > bestTop)
            {
                bestTop = top;
                active = name;
            }
        }

        if (active is null)
        {
            active = _sectionNames[0];
        }

        if (active is not null)
        {
            SetActiveTag(active);
        }
    }

    private void SetActiveTag(string name)
    {
        foreach (ListBoxItem item in CategoryList.Items)
        {
            if (item.Tag is string t && t == name && !item.IsSelected)
            {
                item.IsSelected = true;
                return;
            }
        }
    }

    // Sizes the bottom spacer so the last section can always scroll all the way to the top of the
    // viewport (otherwise there isn't enough content below it to reach the top band).
    private void ContentScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSpacerHeight();

    private void UpdateSpacerHeight()
    {
        if (BottomSpacer is null || ContentScroll.ViewportHeight <= 0)
        {
            return;
        }

        if (FindName(_sectionNames[^1]) is not FrameworkElement last)
        {
            return;
        }

        if (ContentScroll.Content is not FrameworkElement content)
        {
            return;
        }

        var lastTop = last.TransformToVisual(content).Transform(new Point(0, 0)).Y;
        var contentWithoutSpacer = lastTop + last.ActualHeight + last.Margin.Bottom;
        var needed = lastTop + ContentScroll.Padding.Top + ContentScroll.ViewportHeight;
        BottomSpacer.Height = Math.Max(0, needed - contentWithoutSpacer);
    }

    // Per-section state for the focus flash, so a repeat click can cancel the previous animation.
    private readonly Dictionary<Control, (Brush OrigBorder, Thickness OrigThickness, DropShadowEffect Glow)> _flashes = new();

    // Plays a glowing orange focus halo around the section that fades out over time. A glow (rather than
    // a solid border fade) reads well in both light and dark themes; a hard orange border looks muddy as
    // it fades over a dark background.
    private void FlashSection(Control section)
    {
        // Cancel any in-progress flash on this section so rapid clicks restart cleanly.
        if (_flashes.TryGetValue(section, out var prev))
        {
            prev.Glow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
            section.Effect = null;
            section.BorderBrush = prev.OrigBorder;
            section.BorderThickness = prev.OrigThickness;
            _flashes.Remove(section);
        }

        var origBorder = section.BorderBrush;
        var origThickness = section.BorderThickness;

        var glow = new DropShadowEffect
        {
            Color = Colors.Orange,
            ShadowDepth = 0,
            BlurRadius = 18,
            Opacity = 1
        };
        section.Effect = glow;

        var anim = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromSeconds(0.5)));
        anim.Completed += (_, _) =>
        {
            if (_flashes.TryGetValue(section, out var cur) && cur.Glow == glow)
            {
                section.Effect = null;
                section.BorderBrush = cur.OrigBorder;
                section.BorderThickness = cur.OrigThickness;
                _flashes.Remove(section);
            }
        };

        _flashes[section] = (origBorder, origThickness, glow);
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, anim);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? obj) where T : DependencyObject
    {
        while (obj is not null)
        {
            if (obj is T t)
            {
                return t;
            }

            obj = VisualTreeHelper.GetParent(obj);
        }

        return null;
    }

    private void UpdatePreview()
    {
        if (DataContext is not SettingsViewModel vm)
        {
            return;
        }

        var palette = BoxAppearance.Resolve(vm.ToUserSettings());

        PreviewBox.Background = palette.Back;
        PreviewBox.BorderBrush = palette.Border;
        PreviewBox.BorderThickness = palette.Thickness;
        PreviewHeader.Background = palette.HeaderBack;
        PreviewTitle.Foreground = palette.HeaderFore;

        // Background image + blur/dim, mirroring BoxContainerWindow.ApplyBackgroundLayer.
        var backgroundImage = BoxBackgroundImageCache.Get(palette.BackgroundImage);
        if (backgroundImage is null && palette.BlurRadius > 0)
        {
            Color fill = (palette.Back as SolidColorBrush)?.Color ?? Colors.Black;
            Color fore = (palette.Fore as SolidColorBrush)?.Color ?? Colors.White;
            backgroundImage = BoxSyntheticBackdrop.Get(fill, fore);
        }

        if (backgroundImage is null)
        {
            PreviewBackgroundImage.Source = null;
            PreviewBackgroundImage.Effect = null;
            PreviewBackgroundImage.Margin = new Thickness(0);
            PreviewBackgroundImage.Opacity = 1;
        }
        else
        {
            PreviewBackgroundImage.Source = backgroundImage;
            PreviewBackgroundImage.Opacity = palette.Back.Opacity;
            if (palette.BlurRadius > 0)
            {
                double radius = palette.BlurRadius;
                PreviewBackgroundImage.Effect = new BlurEffect
                {
                    Radius = radius,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance,
                };
                double overscan = 4 + radius * 2;
                PreviewBackgroundImage.Margin = new Thickness(-overscan);
            }
            else
            {
                PreviewBackgroundImage.Effect = null;
                PreviewBackgroundImage.Margin = new Thickness(0);
            }
        }

        PreviewDimLayer.Background = Brushes.Black;
        PreviewDimLayer.Opacity = palette.BackdropDim;
        PreviewDimLayer.Visibility = palette.BackdropDim > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (PreviewBackgroundLayer is not null)
        {
            double width = PreviewBox.ActualWidth > 0 ? PreviewBox.ActualWidth : PreviewBox.Width;
            double height = PreviewBox.ActualHeight > 0 ? PreviewBox.ActualHeight : PreviewBox.Height;
            if (width > 0 && height > 0)
            {
                PreviewBackgroundLayer.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 8, 8);
            }
        }

        PreviewTitle.TextAlignment = palette.TitlePosition switch
        {
            BoxTitlePosition.Left => TextAlignment.Left,
            BoxTitlePosition.Right => TextAlignment.Right,
            _ => TextAlignment.Center,
        };
        PreviewTitle.HorizontalAlignment = palette.TitlePosition switch
        {
            BoxTitlePosition.Left => HorizontalAlignment.Left,
            BoxTitlePosition.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };

        // Tiles follow the resolved icon size (explicit value, or the live desktop size on Auto).
        double iconSize = ResolvedPreviewIconSize();

        // Re-apply resolved colors AND geometry to every dynamically-built preview item (real icons
        // keep their own bitmap; only the fallback rectangles/label text are tinted to match theme).
        foreach (var child in PreviewBody.Children.OfType<StackPanel>())
        {
            // Same chrome offset the real tiles use (68 = 32 + 36 at baseline).
            child.Width = iconSize + 36;

            foreach (var img in child.Children.OfType<System.Windows.Controls.Image>())
            {
                img.Width = iconSize;
                img.Height = iconSize;
            }

            foreach (var tb in child.Children.OfType<System.Windows.Controls.TextBlock>())
            {
                tb.Foreground = palette.Fore;
                tb.MaxWidth = iconSize + 28;
            }

            foreach (var rc in child.Children.OfType<System.Windows.Shapes.Rectangle>())
            {
                rc.Width = iconSize;
                rc.Height = iconSize;
                rc.Fill = palette.Fore;
            }
        }
    }

    /// <summary>Resolved preview icon size: explicit DefaultBoxIconSize, else the live desktop size
    /// from the watcher, else 32.</summary>
    private double ResolvedPreviewIconSize()
    {
        int? v = (DataContext as SettingsViewModel)?.DefaultBoxIconSize;

        if (v is null)
        {
            try
            {
                v = App.Services?.GetService<Maktaby.Core.Interfaces.IDesktopIconSizeService>()?.Current;
            }
            catch
            {
                // Services not ready (design-time): fall back below.
            }
        }

        return Math.Clamp(v ?? 32, 16, 128);
    }

    // Paints the area behind the preview box with the user's actual desktop background (wallpaper
    // image, or the solid desktop color) so the mock box looks like it sits on the real desktop.
    private void ApplyDesktopBackground()
    {
        var brush = GetDesktopBackgroundBrush();
        if (brush is not null)
        {
            PreviewDesktop.Background = brush;
        }
    }

    private static Brush? GetDesktopBackgroundBrush()
    {
        try
        {
            using var desk = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var wallpaper = desk?.GetValue("Wallpaper") as string;
            if (!string.IsNullOrEmpty(wallpaper) && File.Exists(wallpaper))
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = new Uri(wallpaper);
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                return new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            }

            using var colors = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            var bg = colors?.GetValue("Background") as string;
            if (!string.IsNullOrEmpty(bg))
            {
                var parts = bg.Split(' ');
                if (parts.Length == 3 &&
                    byte.TryParse(parts[0], out var r) &&
                    byte.TryParse(parts[1], out var g) &&
                    byte.TryParse(parts[2], out var b))
                {
                    return new SolidColorBrush(Color.FromRgb(r, g, b));
                }
            }
        }
        catch
        {
            // Best-effort: fall back to the default (unset) background if the registry read fails.
        }

        return null;
    }

    // Builds the preview's item row. When a real box container is open its actual items (icons + names)
    // are mirrored for realistic visuals; otherwise a few placeholder tiles are shown.
    private void BuildPreviewItems()
    {
        PreviewBody.Children.Clear();
        double iconSize = ResolvedPreviewIconSize();

        var mainVm = App.Services?.GetService<MainViewModel>();
        BoxViewModel? source = null;
        if (mainVm is not null)
        {
            foreach (var container in mainVm.Containers)
            {
                if (container.Type == DesktopItemContainerType.BoxContainer &&
                    container.ActiveBox?.Items is { Count: > 0 })
                {
                    source = container.ActiveBox;
                    break;
                }
            }
        }

        if (source is not null)
        {
            foreach (var item in source.Items.Take(8))
            {
                PreviewBody.Children.Add(MakePreviewItem(item, item.DisplayName, iconSize));
            }
        }

        if (PreviewBody.Children.Count == 0)
        {
            for (int i = 0; i < 3; i++)
            {
                PreviewBody.Children.Add(MakePreviewItem(null, "Item", iconSize));
            }
        }
    }

    private static UIElement MakePreviewItem(BoxItemViewModel? item, string name, double iconSize)
    {
        var sp = new StackPanel { Width = iconSize + 36, Margin = new Thickness(4) };

        if (item is not null)
        {
            // Bind to Icon so the image updates once the (asynchronously loaded) icon arrives.
            var img = new System.Windows.Controls.Image
            {
                Width = iconSize,
                Height = iconSize,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            img.SetBinding(System.Windows.Controls.Image.SourceProperty, new Binding(nameof(BoxItemViewModel.Icon)) { Source = item });
            sp.Children.Add(img);
        }
        else
        {
            sp.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Width = iconSize,
                Height = iconSize,
                RadiusX = 4,
                RadiusY = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Fill = Brushes.Gray
            });
        }

        sp.Children.Add(new System.Windows.Controls.TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 11,
            Text = name,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = iconSize + 28
        });

        return sp;
    }

    private void BackgroundImageBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var dlg = new OpenFileDialog
        {
            Title = Localization.Loc.Get("Section.Settings.DefaultBoxBackgroundImage"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
            Multiselect = false,
        };
        if (dlg.ShowDialog() == true)
        {
            vm.DefaultBoxBackgroundImage = dlg.FileName;
        }
    }

    private void BackgroundImageClear_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.DefaultBoxBackgroundImage = null;
        }
    }

    private void PreviewBox_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PreviewBackgroundLayer is null || e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
        {
            return;
        }

        PreviewBackgroundLayer.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 8, 8);
    }

    private void ColorPicker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string propName) return;
        if (DataContext is not SettingsViewModel vm) return;
        var prop = typeof(SettingsViewModel).GetProperty(propName);
        if (prop == null || !prop.CanWrite) return;
        var currentHex = prop.GetValue(vm) as string;
        var initial = TryParseHex(currentHex) ?? Colors.Transparent;

        var dialog = new Views.Dialogs.ColorPickerDialog(this, initial);
        var result = dialog.ShowDialog();
        if (result == true)
        {
            var c = dialog.SelectedColor;
            string hex = c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
            prop.SetValue(vm, hex);
        }
    }

    private static Color? TryParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex.Trim());
            return c;
        }
        catch { return null; }
    }

    // Space on a focused containers-grid row toggles its Visible checkbox. The keyboard
    // focus sits on the DataGridCell (not inside the CheckBox), so Space would otherwise
    // do nothing — handle it on the tunnel and toggle exactly once.
    private void ContainersGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        var grid = (System.Windows.Controls.DataGrid)sender;
        var rows = grid.SelectedItems.Cast<ContainerVisibilityRow>().ToList();
        if (rows.Count == 0 && grid.SelectedItem is ContainerVisibilityRow selected) rows.Add(selected);
        if (rows.Count == 0 && grid.CurrentItem is ContainerVisibilityRow current) rows.Add(current);
        if (rows.Count == 0) return;
        foreach (var row in rows) row.IsVisible = !row.IsVisible;
        e.Handled = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.Save();
        }

        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>"Check now" runs an INTERACTIVE check, so the user gets an answer even when
    /// nothing is found. Settings changes are saved first, so the check uses the channel
    /// currently selected in the panel rather than the persisted one.</summary>
    private void CheckForUpdatesNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is SettingsViewModel vm) { vm.Save(); }

            Application.Current.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await App.Services.GetRequiredService<WPFServices.UpdateManager>()
                        .CheckAsync(interactive: true);
                }
                catch (Exception ex)
                {
                    Logging.Log.Warning(ex, "Update check from Settings failed");
                }
            });
        }
        catch (Exception ex)
        {
            Logging.Log.Warning(ex, "Could not start an update check from Settings");
        }
    }

    private void ViewLogs_Click(object sender, RoutedEventArgs e)
    {
        // Modeless + single instance: keep Settings open while browsing logs.
        foreach (var w in Application.Current.Windows.OfType<Views.LogViewerWindow>())
        {
            w.Activate();
            return;
        }
        new Views.LogViewerWindow().Show();
    }

    /// <summary>Saves the AI API key into the Windows Credential Manager - never into settings.</summary>
    private void SaveAiKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var key = AiKeyPasswordBox.Password?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                AiKeyStatus.Text = "Type a key first.";
                return;
            }

            bool saved = App.Services.GetRequiredService<IAiKeyStore>().Write(key);
            AiKeyPasswordBox.Clear();
            AiKeyStatus.Text = saved ? "Key saved." : "Could not save the key.";
        }
        catch (Exception ex)
        {
            AiKeyStatus.Text = "Could not save the key: " + ex.Message;
        }
    }

    private void ClearAiKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool cleared = App.Services.GetRequiredService<IAiKeyStore>().Delete();
            AiKeyStatus.Text = cleared ? "Key cleared." : "Could not clear the key.";
        }
        catch (Exception ex)
        {
            AiKeyStatus.Text = "Could not clear the key: " + ex.Message;
        }
    }

    #region Snapshot actions

    private static DesktopManager? Manager => App.Services?.GetRequiredService<DesktopManager>();
    private static ILoadingDialogService Loading => App.Services.GetRequiredService<ILoadingDialogService>();

    private Task ShowMessageAsync(string content, string title)
        => Dialogs.ShowMessageAsync(content, new DialogOptions { Title = title });

    private Task<bool> ShowConfirmAsync(string content, string title, string? confirmText = null, ControlAppearance primaryButtonAppearance = ControlAppearance.Info)
        => Dialogs.ShowConfirmAsync(content, new DialogOptions
        {
            Title = title,
            PrimaryButtonText = confirmText ?? Localization.Loc.Get("Dialog.Yes"),
            PrimaryButtonAppearance = primaryButtonAppearance
        });

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = Localization.Loc.Get("Section.Settings.BackupTitle"),
            Filter = "Maktaby bundle (*.dbe1)|*.dbe1",
            FileName = "Maktaby.backup.dbe1",
            DefaultExt = ".dbe1"
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        var manager = Manager;
        if (manager is null)
        {
            return;
        }

        try
        {
            await manager.BackupAsync(dlg.FileName);
            await ShowMessageAsync(Localization.Loc.Get("Settings.BackupCreated"), Localization.Loc.Get("Section.Settings.BackupTitle"));
        }
        catch (Exception ex)
        {
            ex.Log_Error();
            await ShowMessageAsync(Localization.Loc.Get("Settings.BackupFailed", ex.Message), Localization.Loc.Get("Section.Settings.BackupTitle"));
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Localization.Loc.Get("Section.Settings.RestoreTitle"),
            Filter = "Maktaby bundle (*.dbe1)|*.dbe1|JSON snapshot (*.json)|*.json|All files (*.*)|*.*",
            Multiselect = false
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        var manager = Manager;
        if (manager is null)
        {
            return;
        }

        try
        {
            // A restore tears down and rebuilds every box and widget, so run it behind the
            // global loading dialog — it blocks input for the whole rebuild, which is exactly
            // what this operation needs. pausePlayback: false keeps live wallpapers playing:
            // the restore only re-creates the Box windows, and pausing the desktop underneath
            // for a settings action is an unrequested side effect.
            await Loading.ShowAsync(
                async report =>
                {
                    report(Localization.Loc.Get("Settings.Restoring"));
                    await manager.RestoreAsync(dlg.FileName);
                    return null;
                },
                pausePlayback: false);
            await ShowMessageAsync(Localization.Loc.Get("Settings.RestoreCompleted"), Localization.Loc.Get("Section.Settings.RestoreTitle"));
        }
        catch (Exception ex)
        {
            ex.Log_Error();
            await ShowMessageAsync(Localization.Loc.Get("Settings.RestoreFailed", ex.Message), Localization.Loc.Get("Section.Settings.RestoreTitle"));
        }
    }

    private async void ResetSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmAsync(
            Localization.Loc.Get("Settings.ConfirmReset"),
            Localization.Loc.Get("Settings.ConfirmResetTitle"),
            Localization.Loc.Get("Tray.Reset"), primaryButtonAppearance: ControlAppearance.Danger))
        {
            return;
        }

        var manager = Manager;
        if (manager is null)
        {
            return;
        }

        try
        {
            await manager.ResetAsync();
            await ShowMessageAsync(Localization.Loc.Get("Settings.SnapshotReset"), Localization.Loc.Get("Tray.Reset"));
        }
        catch (Exception ex)
        {
            ex.Log_Error();
            await ShowMessageAsync(Localization.Loc.Get("Settings.ResetFailed", ex.Message), Localization.Loc.Get("Tray.Reset"));
        }
    }

    #endregion
}
