using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;
using Maktaby.Settings;
using Maktaby.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maktaby.Views.AppWindows;

/// <summary>
/// Per-box appearance editor opened from the box context menu. Controls display EFFECTIVE values
/// (own overrides merged over the inherited-from parent chain), while edits write only this box's
/// own nullable overrides ("Default"/Reset clears the field back to inherited/default). The
/// "Inherited from style" section leads: selecting Default clears the parent link, selecting a
/// source box applies Share or Copy as a live preview, and Reset style clears own overrides while
/// keeping the parent link. Nothing persists until Save; Cancel / Esc / closing reverts every
/// BoxContainer's own style and parent link to the snapshot taken on open.
/// </summary>
public partial class BoxSettingsWindow : AppFluentWindow
{
    private readonly ContainerViewModel _vm;
    private readonly MainViewModel _host;
    private readonly Action _save;

    private readonly double _defaultTransparency;
    private readonly double _defaultBlur;
    private readonly double _defaultDim;

    private sealed record BoxStyleSnapshot(ContainerViewModel Container, BoxStyleSettings? Style, Guid? SharedStyleWith);

    private sealed class StyleSourceOption
    {
        public ContainerViewModel? Container { get; init; }
        public string DisplayText { get; init; } = string.Empty;
    }

    private readonly List<BoxStyleSnapshot> _snapshot = new();
    private BoxStyleSettings _ownStyle = new();
    private BoxStyleSettings? _inheritedStyle;

    private bool _loading = true;
    private bool _previewUpdatePending;
    private bool _saved;
    private bool _closed;
    private bool _syncingStyleLink;

    public BoxSettingsWindow(ContainerViewModel vm, MainViewModel host, Action save)
    {
        _vm = vm;
        _host = host;
        _save = save;

        InitializeComponent();

        var settings = App.Services.GetRequiredService<ISettingsService>().UserSettings;
        _defaultTransparency = settings.DefaultBoxTransparencyValue;
        _defaultBlur = Math.Clamp(settings.DefaultBoxBlurRadius, 0, 64);
        _defaultDim = Math.Clamp(settings.DefaultBoxBackdropDim, 0, 1);

        Localization.Loc.ApplyTo(this);
        Localization.Loc.LanguageChanged += OnLanguageChanged;
        Closed += OnWindowClosed;

        TitleBar.ShowMaximize = false;
        TitleBar.ShowMinimize = false;
        UpdateWindowTitle();

        // Snapshot every BoxContainer's own style/link before any preview mutation.
        foreach (var container in _host.Containers.Where(c => c.Type == DesktopItemContainerType.BoxContainer))
        {
            _snapshot.Add(new BoxStyleSnapshot(container, container.Model.Style?.Clone(), container.Model.SharedStyleWith));
        }

        _ownStyle = _vm.Model.Style?.Clone() ?? new BoxStyleSettings();

        _loading = true;
        try
        {
            LoadFromEffectiveStyle();
            LoadShareSection();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateWindowTitle()
    {
        if (string.IsNullOrWhiteSpace(_vm.Title))
        {
            Title = Localization.Loc.Get("BoxSettings.Title");
            return;
        }

        Title = Localization.Loc.Get("BoxSettings.WindowTitle", _vm.Title);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _closed = true;
        Localization.Loc.LanguageChanged -= OnLanguageChanged;
        if (!_saved)
        {
            RevertSnapshot();
        }
    }

    private void RevertSnapshot()
    {
        foreach (var entry in _snapshot)
        {
            entry.Container.Model.Style = entry.Style?.Clone();
            entry.Container.Model.SharedStyleWith = entry.SharedStyleWith;
        }

        try
        {
            App.ApplyBoxAppearance();
        }
        catch
        {
            // Best effort: closing the dialog must never throw while reverting the preview.
        }
    }

    private void OnLanguageChanged()
    {
        try
        {
            UpdateWindowTitle();
            UpdateSliderTexts();
            LoadShareSection();
            RefreshShareStatus();
        }
        catch { }
    }

    // --- Live preview ---

    private void RequestLivePreview()
    {
        if (_loading || _closed || _previewUpdatePending)
        {
            return;
        }

        _previewUpdatePending = true;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _previewUpdatePending = false;
                if (_closed || _loading)
                {
                    return;
                }

                ApplyLivePreviewNow();
            }), DispatcherPriority.Background);
        }
        catch
        {
            _previewUpdatePending = false;
        }
    }

    private void ApplyLivePreviewNow()
    {
        try
        {
            _host.SetStyleFor(_vm, _ownStyle.Clone());
            App.ApplyBoxAppearance();
        }
        catch (Exception ex)
        {
            Logging.Log.Warning(ex, "Applying live box settings preview failed");
        }
    }

    /// <summary>Writes the own-style snapshot to the model, optionally reloads effective controls, then repaints.</summary>
    private void ApplyOwnStyleImmediately(bool reloadControls)
    {
        _host.SetStyleFor(_vm, _ownStyle.Clone());
        if (reloadControls)
        {
            LoadFromEffectiveStyle();
        }
        App.ApplyBoxAppearance();
    }

    // --- Load controls from effective style ---

    private void LoadFromEffectiveStyle()
    {
        bool previousLoading = _loading;
        _loading = true;
        try
        {
            var effective = _host.GetEffectiveStyle(_vm);
            _inheritedStyle = _host.GetInheritedStyle(_vm);

            SelectTag(TitlePositionCombo, effective?.TitlePosition switch
            {
                BoxTitlePosition.Left => "Left",
                BoxTitlePosition.Center => "Center",
                BoxTitlePosition.Right => "Right",
                _ => "Default",
            });
            SelectTag(ThemeCombo, effective?.Theme?.Trim().ToLowerInvariant() switch
            {
                "dark" => "Dark",
                "light" => "Light",
                _ => "Default",
            });

            BackColorBox.Text = effective?.BackColor ?? string.Empty;
            ForeColorBox.Text = effective?.ForeColor ?? string.Empty;
            BorderColorBox.Text = effective?.BorderColor ?? string.Empty;
            TitleBarBackColorBox.Text = effective?.TitleBarBackColor ?? string.Empty;
            TitleBarForeColorBox.Text = effective?.TitleBarForeColor ?? string.Empty;
            BorderThicknessBox.Text = effective?.BorderThickness is double thickness
                ? thickness.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;

            SelectTag(TitleBarSameCombo, effective?.TitleBarColorsSameAsBox switch
            {
                true => "Yes",
                false => "No",
                _ => "Default",
            });

            TransparencySlider.Value = Math.Clamp(effective?.Transparency ?? _defaultTransparency, 0, 1);
            BlurSlider.Value = Math.Clamp(effective?.BlurRadius ?? _defaultBlur, 0, 64);
            DimSlider.Value = Math.Clamp(effective?.BackdropDim ?? _defaultDim, 0, 1);
            BackgroundImageBox.Text = effective?.BackgroundImage ?? string.Empty;

            UpdateSliderTexts();
        }
        finally
        {
            _loading = previousLoading;
        }
    }

    private static string? EmptyToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static double? ParseNullableDouble(string? text)
    {
        var value = EmptyToNull(text);
        if (value is null)
        {
            return null;
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) ||
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            return parsed;
        }

        return null;
    }

    private static void SelectTag(ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox combo)
        => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Default";

    // --- Field change handlers: update only that field of the own style ---

    private void Field_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _closed)
        {
            return;
        }

        if (ReferenceEquals(sender, TitlePositionCombo))
        {
            _ownStyle.TitlePosition = SelectedTag(TitlePositionCombo) switch
            {
                "Left" => BoxTitlePosition.Left,
                "Center" => BoxTitlePosition.Center,
                "Right" => BoxTitlePosition.Right,
                _ => null,
            };
        }
        else if (ReferenceEquals(sender, ThemeCombo))
        {
            _ownStyle.Theme = SelectedTag(ThemeCombo) switch
            {
                "Dark" => "dark",
                "Light" => "light",
                _ => null,
            };
        }
        else if (ReferenceEquals(sender, TitleBarSameCombo))
        {
            _ownStyle.TitleBarColorsSameAsBox = SelectedTag(TitleBarSameCombo) switch
            {
                "Yes" => true,
                "No" => false,
                _ => null,
            };
        }
        else
        {
            return;
        }

        RequestLivePreview();
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _closed || sender is not System.Windows.Controls.TextBox box)
        {
            return;
        }

        if (ReferenceEquals(box, BackColorBox))
        {
            _ownStyle.BackColor = EmptyToNull(box.Text);
        }
        else if (ReferenceEquals(box, ForeColorBox))
        {
            _ownStyle.ForeColor = EmptyToNull(box.Text);
        }
        else if (ReferenceEquals(box, BorderColorBox))
        {
            _ownStyle.BorderColor = EmptyToNull(box.Text);
        }
        else if (ReferenceEquals(box, TitleBarBackColorBox))
        {
            _ownStyle.TitleBarBackColor = EmptyToNull(box.Text);
        }
        else if (ReferenceEquals(box, TitleBarForeColorBox))
        {
            _ownStyle.TitleBarForeColor = EmptyToNull(box.Text);
        }
        else if (ReferenceEquals(box, BorderThicknessBox))
        {
            _ownStyle.BorderThickness = ParseNullableDouble(box.Text) is double thickness
                ? Math.Clamp(thickness, 0, 20)
                : null;
        }
        else if (ReferenceEquals(box, BackgroundImageBox))
        {
            _ownStyle.BackgroundImage = EmptyToNull(box.Text);
        }
        else
        {
            return;
        }

        RequestLivePreview();
    }

    // --- Sliders ---

    private void OptionalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        if (ReferenceEquals(sender, TransparencySlider))
        {
            _ownStyle.Transparency = Math.Clamp(TransparencySlider.Value, 0, 1);
        }
        else if (ReferenceEquals(sender, BlurSlider))
        {
            _ownStyle.BlurRadius = Math.Clamp(BlurSlider.Value, 0, 64);
        }
        else if (ReferenceEquals(sender, DimSlider))
        {
            _ownStyle.BackdropDim = Math.Clamp(DimSlider.Value, 0, 1);
        }
        else
        {
            return;
        }

        UpdateSliderTexts();
        RequestLivePreview();
    }

    private void UpdateSliderTexts()
    {
        if (TransparencyValueText is null || BlurValueText is null || DimValueText is null)
        {
            return;
        }

        TransparencyValueText.Text = FormatOptional(
            TransparencySlider.Value, "0.00",
            _ownStyle.Transparency is not null,
            _inheritedStyle?.Transparency is not null);
        BlurValueText.Text = FormatOptional(
            BlurSlider.Value, "0",
            _ownStyle.BlurRadius is not null,
            _inheritedStyle?.BlurRadius is not null);
        DimValueText.Text = FormatOptional(
            DimSlider.Value, "0.00",
            _ownStyle.BackdropDim is not null,
            _inheritedStyle?.BackdropDim is not null);
    }

    private static string FormatOptional(double value, string format, bool ownValue, bool inheritedValue)
    {
        string text = value.ToString(format, CultureInfo.CurrentCulture);
        if (ownValue)
        {
            return text;
        }

        string suffix = inheritedValue
            ? Localization.Loc.Get("BoxSettings.Inherited")
            : Localization.Loc.Get("BoxSettings.Default");
        return text + " (" + suffix + ")";
    }

    // --- Field resets ---

    private void ResetField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string field)
        {
            return;
        }

        switch (field)
        {
            case "TitlePosition":
                _ownStyle.TitlePosition = null;
                break;
            case "Theme":
                _ownStyle.Theme = null;
                break;
            case "BackColor":
                _ownStyle.BackColor = null;
                break;
            case "ForeColor":
                _ownStyle.ForeColor = null;
                break;
            case "BorderColor":
                _ownStyle.BorderColor = null;
                break;
            case "TitleBarBackColor":
                _ownStyle.TitleBarBackColor = null;
                break;
            case "TitleBarForeColor":
                _ownStyle.TitleBarForeColor = null;
                break;
            case "BorderThickness":
                _ownStyle.BorderThickness = null;
                break;
            case "TitleBarSameAsBox":
                _ownStyle.TitleBarColorsSameAsBox = null;
                break;
            case "Transparency":
                _ownStyle.Transparency = null;
                break;
            case "BlurRadius":
                _ownStyle.BlurRadius = null;
                break;
            case "BackdropDim":
                _ownStyle.BackdropDim = null;
                break;
            case "BackgroundImage":
                _ownStyle.BackgroundImage = null;
                break;
            default:
                return;
        }

        // Model already has the cleared own field before controls reload from the effective style
        // (so an inherited/parent value shows immediately).
        ApplyOwnStyleImmediately(reloadControls: true);
    }

    private void ResetOwnOverrides()
    {
        _ownStyle = new BoxStyleSettings();
        ApplyOwnStyleImmediately(reloadControls: true);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e) => ResetOwnOverrides();

    private void ResetStyle_Click(object sender, RoutedEventArgs e) => ResetOwnOverrides();

    // --- Colors / background image pickers ---

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not FrameworkElement fe || fe.Tag is not string targetName)
            {
                return;
            }
            if (FindName(targetName) is not System.Windows.Controls.TextBox box)
            {
                return;
            }

            var initial = TryParseHex(box.Text) ?? System.Windows.Media.Color.FromRgb(0x80, 0x80, 0x80);
            var dialog = new Views.Dialogs.ColorPickerDialog(this, initial);
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var color = dialog.SelectedColor;
            box.Text = color.A == 255
                ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
                : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }
        catch { }
    }

    private static System.Windows.Media.Color? TryParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }
        try
        {
            return (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex.Trim());
        }
        catch
        {
            return null;
        }
    }

    private void BackgroundImageBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Localization.Loc.Get("BoxSettings.BackgroundImage"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
            Multiselect = false,
        };
        if (dlg.ShowDialog() == true)
        {
            BackgroundImageBox.Text = dlg.FileName;
        }
    }

    private void BackgroundImageClear_Click(object sender, RoutedEventArgs e)
        => BackgroundImageBox.Text = string.Empty;

    // --- Inherited from style ---

    private void LoadShareSection()
    {
        bool previousSync = _syncingStyleLink;
        _syncingStyleLink = true;
        try
        {
            var previousOption = StyleSourceCombo.SelectedItem as StyleSourceOption;

            // Default (null parent) is always the first item; then every other BoxContainer except
            // this one and its descendants (which would create a cycle).
            var options = new List<StyleSourceOption>
            {
                new()
                {
                    Container = null,
                    DisplayText = Localization.Loc.Get("BoxSettings.Default"),
                },
            };
            foreach (var container in _host.Containers)
            {
                if (container.Type != DesktopItemContainerType.BoxContainer ||
                    ReferenceEquals(container, _vm) ||
                    _host.IsInAncestorChain(_vm, container))
                {
                    continue;
                }

                options.Add(new StyleSourceOption
                {
                    Container = container,
                    DisplayText = container.Title,
                });
            }

            StyleSourceCombo.ItemsSource = options;

            int selectedIndex = 0;
            if (previousOption is not null)
            {
                if (previousOption.Container is { } previousContainer)
                {
                    int found = options.FindIndex(o => o.Container?.Id == previousContainer.Id);
                    if (found >= 0)
                    {
                        selectedIndex = found;
                    }
                }
            }
            else if (_vm.Model.SharedStyleWith is Guid parentId)
            {
                int found = options.FindIndex(o => o.Container?.Id == parentId);
                if (found >= 0)
                {
                    selectedIndex = found;
                }
            }

            StyleSourceCombo.SelectedIndex = selectedIndex;
            RefreshShareStatus();
        }
        finally
        {
            _syncingStyleLink = previousSync;
        }
    }

    private void RefreshShareStatus()
    {
        if (ShareStatusText is null)
        {
            return;
        }

        var parent = _host.GetInheritedFrom(_vm);
        ShareStatusText.Text = parent is not null
            ? Localization.Loc.Get("BoxSettings.SharedWith", parent.Title)
            : Localization.Loc.Get("BoxSettings.ShareStatusIndependent");
    }

    private void StyleSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _syncingStyleLink || _closed)
        {
            return;
        }

        ApplySelectedStyleSource();
    }

    private void StyleMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingStyleLink || _closed)
        {
            return;
        }

        ApplySelectedStyleSource();
    }

    /// <summary>
    /// Applies the selected inherited-from option (Default clears the parent; a source box sets
    /// Share parent or Copy independent clone) as a live preview (never saves).
    /// </summary>
    private void ApplySelectedStyleSource()
    {
        if (_closed || _syncingStyleLink || StyleSourceCombo.SelectedItem is not StyleSourceOption option)
        {
            return;
        }

        bool previousLoading = _loading;
        bool previousSync = _syncingStyleLink;
        _loading = true;
        _syncingStyleLink = true;
        try
        {
            var source = option.Container;
            if (source is null)
            {
                // Default: clear the parent link, keep this box's own overrides.
                _host.SetStyleFor(_vm, _ownStyle.Clone());
                _host.ClearInheritance(_vm);
            }
            else if (ShareModeRadio.IsChecked == true)
            {
                // Share: parent points at the source; this box keeps its own overrides.
                _host.SetStyleFor(_vm, _ownStyle.Clone());
                _host.ShareStyleWith(_vm, source);
            }
            else
            {
                // Copy: independent deep copy of the source's effective style, no parent.
                _host.CopyStyleFrom(_vm, source);
            }

            _ownStyle = _vm.Model.Style?.Clone() ?? new BoxStyleSettings();
            LoadFromEffectiveStyle();
            LoadShareSection();
            App.ApplyBoxAppearance();
        }
        catch (Exception ex)
        {
            Logging.Log.Warning(ex, "Applying box style inheritance change failed");
        }
        finally
        {
            _loading = previousLoading;
            _syncingStyleLink = previousSync;
        }
    }

    // --- Footer ---

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Persist only this box's own overrides; never materialize inherited values.
            _host.SetStyleFor(_vm, _ownStyle.Clone());
            App.ApplyBoxAppearance();
            _save();
        }
        catch (Exception ex)
        {
            Logging.Log.Warning(ex, "Saving box settings failed");
        }

        _saved = true;
        _closed = true;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
