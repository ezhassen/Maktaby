using Maktaby.Core.Interfaces;
using Maktaby.WidgetSdk;
using Microsoft.Extensions.DependencyInjection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Maktaby.Views.HelpersViews;

/// <summary>
/// Hosts one native widget in a throwaway process (<c>--widget-preview</c>), never in the desktop
/// app itself. Resolves and compiles the widget on a background thread, instantiates it on the UI
/// thread (WPF requires STA), and disposes it on close. Load failures are written to
/// <c>.preview-error.txt</c> in the widget folder so the editor can report them after the process
/// exits.
/// </summary>
public sealed class NativeWidgetPreviewWindow : Window
{
    private readonly string _folder;
    private readonly string? _theme;
    private readonly NativeWidgetInfo _info;
    private readonly Border _host;
    private INativeWidget? _plugin;

    public NativeWidgetPreviewWindow(string folder, string? theme)
    {
        _folder = folder;
        _theme = theme;

        string slug = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var manifest = ReadManifest(folder, slug);
        _info = new NativeWidgetInfo(slug, NativeWidgetSource.User, folder, manifest, null, null);

        Title = string.IsNullOrWhiteSpace(manifest.Name) ? "Widget preview" : manifest.Name + " (preview)";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        _host = new Border
        {
            Width = Math.Max(40, manifest.Width),
            Height = Math.Max(40, manifest.Height),
        };
        Content = _host;

        try
        {
            ApplicationThemeManager.Apply(
                string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? ApplicationTheme.Light : ApplicationTheme.Dark);
        }
        catch { }

        Loaded += OnLoaded;
        // Window has no DispatcherUnhandledException of its own: the Dispatcher's event is the
        // same one Application exposes, scoped to this window's thread.
        Dispatcher.UnhandledException += (_, e) =>
        {
            // A widget exception must not kill the preview silently: show it and keep the window.
            WriteError(e.Exception.Message);
            ShowError(e.Exception.Message);
            e.Handled = true;
        };
    }

    private static NativeWidgetManifest ReadManifest(string folder, string slug)
    {
        try
        {
            string path = Path.Combine(folder, WidgetFolder.NativeManifestFileName);
            if (File.Exists(path))
            {
                return NativeWidgetManifest.TryParse(File.ReadAllText(path), slug, out _) ?? NativeWidgetManifest.DefaultFor(slug);
            }
        }
        catch { }
        return NativeWidgetManifest.DefaultFor(slug);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var service = App.Services.GetRequiredService<INativeWidgetService>();
            // Compile off the UI thread (can take seconds); instantiate on it.
            string assemblyPath = await Task.Run(() => service.GetAssemblyPath(_info));
            var plugin = service.CreateInstance(assemblyPath, _info);
            _plugin = plugin;

            if (_info.Manifest.SupportsTheme)
            {
                try { plugin.ApplyTheme(_theme); } catch { }
            }

            var visual = plugin.Visual;
            if (visual is null)
            {
                throw new InvalidOperationException("The widget returned a null visual.");
            }

            _host.Child = visual;
        }
        catch (Exception ex)
        {
            WriteError(ex.Message);
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _host.Child = new TextBlock
        {
            Text = message,
            Margin = new Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
        };
    }

    private void WriteError(string message)
    {
        try
        {
            File.WriteAllText(Path.Combine(_folder, ".preview-error.txt"), message);
        }
        catch { }
    }

    protected override void OnClosed(EventArgs e)
    {
        try { _plugin?.Dispose(); } catch { }
        _plugin = null;
        try { _host.Child = null; } catch { }
        base.OnClosed(e);
    }
}
