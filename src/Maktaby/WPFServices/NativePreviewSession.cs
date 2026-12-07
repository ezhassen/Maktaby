using Maktaby.Win32.NativeMethods;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Maktaby.WPFServices;

/// <summary>
/// Runs a native widget preview in a separate Maktaby process (<c>--widget-preview &lt;folder&gt;</c>)
/// instead of inside the desktop app. A plugin that hangs, crashes the CLR or eats memory can then
/// only take down the throwaway process, and the parent can always kill it.
/// </summary>
/// <remarks>
/// The child is a second instance of the same executable, started deliberately before the
/// single-instance guard, and it never touches desktop state or the snapshot (its
/// <c>App.OnExit</c> returns early). The widget's own runtime exceptions are reported by the child
/// window and, for failures during load, in a <c>.preview-error.txt</c> file next to the draft.
/// </remarks>
public sealed class NativePreviewSession : IDisposable
{
    private readonly string _draftFolder;
    private Process? _process;

    public NativePreviewSession(string draftFolder) => _draftFolder = draftFolder;

    /// <summary>Raised (on the UI dispatcher) when the preview process ends, with the error it
    /// left behind, if any.</summary>
    public event Action<string?>? Exited;

    public bool IsRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>Starts (or restarts) the preview process for the draft.</summary>
    public void Start(string? theme)
    {
        Stop();

        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            throw new InvalidOperationException("Cannot locate the application executable.");
        }

        try { File.Delete(Path.Combine(_draftFolder, ".preview-error.txt")); } catch { }

        var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--widget-preview");
        startInfo.ArgumentList.Add(_draftFolder);
        if (!string.IsNullOrWhiteSpace(theme))
        {
            startInfo.ArgumentList.Add("--widget-preview-theme");
            startInfo.ArgumentList.Add(theme);
        }

        var process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("The preview process could not be started.");
        }

        process.EnableRaisingEvents = true;
        process.Exited += OnProcessExited;
        _process = process;
    }

    public void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null)
        {
            return;
        }

        try { process.Exited -= OnProcessExited; } catch { }
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch { }
        try { process.Dispose(); } catch { }
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        string? error = null;
        try
        {
            string path = Path.Combine(_draftFolder, ".preview-error.txt");
            if (File.Exists(path)) error = File.ReadAllText(path);
        }
        catch { }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            Exited?.Invoke(error);
            return;
        }

        try { dispatcher.BeginInvoke(new Action(() => Exited?.Invoke(error))); } catch { }
    }

    /// <summary>PNG of the child window, captured with PrintWindow (works cross-process).
    /// Null while it is not running or has no window yet.</summary>
    public byte[]? CapturePng()
    {
        try
        {
            var process = _process;
            if (process is null || process.HasExited)
            {
                return null;
            }

            process.Refresh();
            IntPtr hwnd = process.MainWindowHandle;
            if (hwnd == IntPtr.Zero || !Win32Apis.GetWindowRect(hwnd, out var rect))
            {
                return null;
            }

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            IntPtr windowDc = Win32Apis.GetDC(hwnd);
            if (windowDc == IntPtr.Zero)
            {
                return null;
            }

            IntPtr memoryDc = Win32Apis.CreateCompatibleDC(windowDc);
            IntPtr bitmap = Win32Apis.CreateCompatibleBitmap(windowDc, width, height);
            try
            {
                IntPtr old = Win32Apis.SelectObject(memoryDc, bitmap);
                bool painted;
                try { painted = Win32Apis.PrintWindow(hwnd, memoryDc); }
                finally { Win32Apis.SelectObject(memoryDc, old); }

                if (!painted)
                {
                    return null;
                }

                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                return stream.ToArray();
            }
            finally
            {
                Win32Apis.DeleteObject(bitmap);
                Win32Apis.DeleteDC(memoryDc);
                Win32Apis.ReleaseDC(hwnd, windowDc);
            }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => Stop();
}
