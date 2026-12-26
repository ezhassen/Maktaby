using Maktaby.Controls;
using Maktaby.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;
using Wpf.Ui.Controls;

namespace Maktaby.Views
{
    public partial class PerformanceMonitorWindow : AppWindows.AppFluentWindow
    {
        private readonly PerformanceMonitorViewModel _vm;
        private Win11ContextMenu? _activeGridMenu;

        public PerformanceMonitorWindow()
        {
            InitializeComponent();
            Localization.Loc.ApplyTo(this);
            _vm = new PerformanceMonitorViewModel();
            DataContext = _vm;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            SyncWindowsRow();
            Closed += (_, _) =>
            {
                try { _vm.PropertyChanged -= OnViewModelPropertyChanged; } catch { }
                _vm.Dispose();
            };
        }

        /// <summary>Keeps the Windows section's grid row behaving in both states, with the
        /// footer pinned to the window bottom in both: star-sized with a floor while expanded
        /// (fills leftover space, grid scrolls internally; spacer stays Auto/zero), Auto with
        /// no floor while collapsed (sections below snap up under the header; the spacer row
        /// takes the star and absorbs the leftover space above the footer).</summary>
        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            try
            {
                if (e.PropertyName == nameof(PerformanceMonitorViewModel.IsWindowsExpanded))
                    SyncWindowsRow();
            }
            catch { }
        }

        private void SyncWindowsRow()
        {
            try
            {
                if (_vm.IsWindowsExpanded)
                {
                    WindowsRow.Height = new GridLength(1, GridUnitType.Star);
                    WindowsRow.MinHeight = 140;
                    BottomSpacerRow.Height = GridLength.Auto;
                }
                else
                {
                    WindowsRow.Height = GridLength.Auto;
                    WindowsRow.MinHeight = 0;
                    BottomSpacerRow.Height = new GridLength(1, GridUnitType.Star);
                }
            }
            catch { }
        }

        //// Grids are replaced (not overlaid) by the Disabled placeholders: local Visibility
        //// values here, so the grids keep their implicit theme styling (a local Style would
        //// replace it — WPF-UI defines no keyed DataGrid style to base on).
        //private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        //{
        //    try
        //    {
        //        if (e.PropertyName == nameof(PerformanceMonitorViewModel.IsAppDisabled))
        //        {
        //            WindowsGrid.Visibility = _vm.IsAppDisabled ? Visibility.Collapsed : Visibility.Visible;
        //        }
        //        else if (e.PropertyName == nameof(PerformanceMonitorViewModel.IsLiveWallpaperDisabled))
        //        {
        //            LiveWallpaperGrid.Visibility = _vm.IsLiveWallpaperDisabled ? Visibility.Collapsed : Visibility.Visible;
        //        }
        //    }
        //    catch { }
        //}

        private void WindowsGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject src)
            {
                var row = FindVisualParent<System.Windows.Controls.DataGridRow>(src);
                if (row != null && !row.IsSelected)
                {
                    row.IsSelected = true;
                    // Ensure DataGrid's SelectedItem is updated
                    var grid = (System.Windows.Controls.DataGrid)sender;
                    grid.SelectedItem = row.Item;
                }
            }
        }

        private static T? FindVisualParent<T>(DependencyObject? obj) where T : DependencyObject
        {
            while (obj != null)
            {
                if (obj is T t) return t;
                obj = System.Windows.Media.VisualTreeHelper.GetParent(obj);
            }
            return null;
        }

        private void WindowsGrid_MouseRightButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.Handled) return;
            e.Handled = true;
            ShowGridMenu(keyboardInvoked: false, target: WindowsGrid);
        }

        private void WindowsGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            System.Windows.Input.Key key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            bool shift = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == System.Windows.Input.ModifierKeys.Shift;
            if (key != System.Windows.Input.Key.Apps && !(shift && key == System.Windows.Input.Key.F10)) return;
            e.Handled = true;
            FrameworkElement target = WindowsGrid;
            try
            {
                if (WindowsGrid.ItemContainerGenerator.ContainerFromItem(WindowsGrid.SelectedItem) is System.Windows.Controls.DataGridRow row)
                    target = row;
            }
            catch { }
            ShowGridMenu(keyboardInvoked: true, target: target);
        }

        private void ShowGridMenu(bool keyboardInvoked, FrameworkElement target)
        {
            DismissActiveGridMenu();
            var nodes = new List<Win11MenuNode>
            {
                new()
                {
                    Header = Localization.Loc.Get("Perf.Hide"),
                    Action = HideSelected,
                },
                new()
                {
                    Header = Localization.Loc.Get("Perf.Show"),
                    Action = ShowSelected,
                },
                new Win11MenuNode { IsSeparator = true },
                new()
                {
                    Header = Localization.Loc.Get("Perf.Suspend"),
                    Action = SuspendSelected,
                },
                new()
                {
                    Header = Localization.Loc.Get("Perf.Resume"),
                    Action = ResumeSelected,
                },
            };
            var menu = new Win11ContextMenu();
            _activeGridMenu = menu;
            try
            {
                menu.SetContent(nodes, null, () =>
                {
                    if (ReferenceEquals(_activeGridMenu, menu)) _activeGridMenu = null;
                });
                menu.ShowAt(target, keyboardInvoked, useElementPlacement: keyboardInvoked);
            }
            catch
            {
                if (ReferenceEquals(_activeGridMenu, menu)) _activeGridMenu = null;
                try { menu.DismissForReplacement(); } catch { }
            }
        }

        private void DismissActiveGridMenu()
        {
            var previous = _activeGridMenu;
            if (previous is null) return;
            _activeGridMenu = null;
            try { previous.DismissForReplacement(); } catch { }
        }

        private void HideSelected()
        {
            var selected = WindowsGrid.SelectedItems.Cast<ViewModels.PerformanceItem>().ToList();
            if (selected.Count == 0 && WindowsGrid.SelectedItem is ViewModels.PerformanceItem single) selected.Add(single);
            foreach (var item in selected)
            {
                try { item.WindowRef?.Hide(); } catch { }
            }
            _vm.Refresh();
        }

        private void ShowSelected()
        {
            var selected = WindowsGrid.SelectedItems.Cast<ViewModels.PerformanceItem>().ToList();
            if (selected.Count == 0 && WindowsGrid.SelectedItem is ViewModels.PerformanceItem single) selected.Add(single);
            foreach (var item in selected)
            {
                try
                {
                    if (item.WindowRef != null)
                    {
                        if (item.WindowRef.WindowState == WindowState.Minimized) item.WindowRef.WindowState = WindowState.Normal;
                        item.WindowRef.Show();
                        //item.WindowRef.Activate();
                    }
                }
                catch { }
            }
            _vm.Refresh();
        }

        private void SuspendSelected()
        {
            var selected = WindowsGrid.SelectedItems.Cast<ViewModels.PerformanceItem>().ToList();
            if (selected.Count == 0 && WindowsGrid.SelectedItem is ViewModels.PerformanceItem single) selected.Add(single);
            foreach (var item in selected)
            {
                try
                {
                    if (item.WindowRef is Views.Containers.WebWidgetWindow cww)
                    {
                        var field = typeof(Views.Containers.WebWidgetWindow).GetField("_widgetControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (field?.GetValue(cww) is Controls.ContainersControls.WebWidgetControl ctrl) ctrl.Suspend();
                    }
                    else if (item.WindowRef is Views.Containers.NativeWidgetWindow nww)
                    {
                        try { nww.Widget?.Suspend(); } catch { }
                    }
                }
                catch { }
            }
            _vm.Refresh();
        }

        private void ResumeSelected()
        {
            var selected = WindowsGrid.SelectedItems.Cast<ViewModels.PerformanceItem>().ToList();
            if (selected.Count == 0 && WindowsGrid.SelectedItem is ViewModels.PerformanceItem single) selected.Add(single);
            foreach (var item in selected)
            {
                try
                {
                    if (item.WindowRef is Views.Containers.WebWidgetWindow cww)
                    {
                        var field = typeof(Views.Containers.WebWidgetWindow).GetField("_widgetControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (field?.GetValue(cww) is Controls.ContainersControls.WebWidgetControl ctrl) ctrl.Resume();
                    }
                    else if (item.WindowRef is Views.Containers.NativeWidgetWindow nww)
                    {
                        try { nww.Widget?.Resume(); } catch { }
                    }
                }
                catch { }
            }
            _vm.Refresh();
        }

        private async void WallpaperSuspend_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var lw = App.Services?.GetService<LiveWallpaperManager>();
                if (lw != null) await lw.SetPlayingAsync(false);
            }
            catch { }
            _vm.Refresh();
        }

        private async void WallpaperResume_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var lw = App.Services?.GetService<LiveWallpaperManager>();
                if (lw != null) await lw.SetPlayingAsync(true);
            }
            catch { }
            _vm.Refresh();
        }

        private void SuspendIdle_Click(object sender, RoutedEventArgs e)
        {
            foreach (var win in Application.Current.Windows.OfType<Views.Containers.WebWidgetWindow>())
            {
                try
                {
                    var field = typeof(Views.Containers.WebWidgetWindow).GetField("_widgetControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field?.GetValue(win) is Controls.ContainersControls.WebWidgetControl ctrl) ctrl.Suspend();
                }
                catch { }
            }
            foreach (var win in Application.Current.Windows.OfType<Views.Containers.NativeWidgetWindow>())
            {
                try { win.Widget?.Suspend(); } catch { }
            }
            _vm.Refresh();
        }

        private void ResumeAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var win in Application.Current.Windows.OfType<Views.Containers.WebWidgetWindow>())
            {
                try
                {
                    var field = typeof(Views.Containers.WebWidgetWindow).GetField("_widgetControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field?.GetValue(win) is Controls.ContainersControls.WebWidgetControl ctrl) ctrl.Resume();
                }
                catch { }
            }
            foreach (var win in Application.Current.Windows.OfType<Views.Containers.NativeWidgetWindow>())
            {
                try { win.Widget?.Resume(); } catch { }
            }
            _vm.Refresh();
        }

        protected override void OnClosed(EventArgs e)
        {
            DismissActiveGridMenu();
            _vm.Dispose();
            base.OnClosed(e);
        }
    }
}
