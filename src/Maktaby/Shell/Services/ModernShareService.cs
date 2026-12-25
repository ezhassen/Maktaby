using System.IO;
using System.Runtime.InteropServices;
using Maktaby.Native;
using Maktaby.Win32.NativeMethods;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace Maktaby.Shell.Services;

/// <summary>
/// Desktop Windows Share UI: uses the documented IDataTransferManagerInterop.GetForWindow /
/// ShowShareUIForWindow path with the WinRT DataTransferManager DataRequested event to populate
/// the DataPackage (StorageFile / StorageFolder). This replaces the classic shell menu's
/// "Windows.ModernShare" verb, which is an IExplorerCommand and not reliably invokable through
/// IContextMenu.InvokeCommand / ShellExecuteEx.
/// </summary>
internal static class ModernShareService
{
    private static DataTransferManager? _subscribedManager;
    private static TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? _subscribedHandler;

    private static void UnsubscribeActive()
    {
        var manager = _subscribedManager;
        var handler = _subscribedHandler;
        _subscribedManager = null;
        _subscribedHandler = null;
        if (manager is null || handler is null)
        {
            return;
        }

        try { manager.DataRequested -= handler; } catch { }
    }

    public static bool CanShare(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            // Share is for a single existing filesystem file only. Folders are not shareable
            // through the desktop Share UI, and a .lnk whose target is a folder is treated as
            // a folder too.
            if (!File.Exists(path))
            {
                return false;
            }

            if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var target = Win32Apis.ResolveShortcutTarget(path);
                if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
                {
                    return false;
                }
            }

            return DataTransferManager.IsSupported();
        }
        catch
        {
            return false;
        }
    }

    public static bool Show(IntPtr hwnd, string path, string? title)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        bool isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path))
        {
            return false;
        }

        IDataTransferManagerInterop? interop = null;
        bool subscribedThisCall = false;
        try
        {
            if (!DataTransferManager.IsSupported())
            {
                return false;
            }

            interop = Win32Apis.TryGetDataTransferManagerInterop();
            if (interop is null)
            {
                return false;
            }

            Guid iid = new("a5caee9b-8708-49d1-8d36-67d25a8da00c"); // IID_IDataTransferManager
            if (interop.GetForWindow(hwnd, ref iid, out IntPtr dtmPtr) < 0 || dtmPtr == IntPtr.Zero)
            {
                return false;
            }

            var manager = DataTransferManager.FromAbi(dtmPtr);

            // GetForWindow returns the window's cached DataTransferManager. Its DataRequested
            // event is multicast, so a handler from an earlier Share call would still run on the
            // next ShowShareUIForWindow and populate the DataPackage with the old item (or race
            // with the new one). Remove the previous handler before subscribing the current item's
            // handler so every Share call shares exactly the item passed here.
            UnsubscribeActive();

            string sharedPath = path;
            string sharedTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title!;
            bool sharedIsFolder = isFolder;

            TypedEventHandler<DataTransferManager, DataRequestedEventArgs> handler = async (_, args) =>
            {
                var deferral = args.Request.GetDeferral();
                try
                {
                    var data = args.Request.Data;
                    data.Properties.Title = sharedTitle;
                    if (sharedIsFolder)
                    {
                        var folder = await StorageFolder.GetFolderFromPathAsync(sharedPath);
                        data.SetStorageItems(new List<IStorageItem> { folder });
                    }
                    else
                    {
                        var file = await StorageFile.GetFileFromPathAsync(sharedPath);
                        data.SetStorageItems(new List<IStorageItem> { file });
                    }
                }
                catch
                {
                    // A failed data population must never take down the app; the share UI just
                    // receives no payload.
                }
                finally
                {
                    deferral.Complete();
                }
            };

            manager.DataRequested += handler;
            _subscribedManager = manager;
            _subscribedHandler = handler;
            subscribedThisCall = true;

            if (interop.ShowShareUIForWindow(hwnd) >= 0)
            {
                return true;
            }
        }
        catch
        {
            // Fall through to clean up the subscription and report failure.
        }
        finally
        {
            if (interop is not null)
            {
                try { Marshal.ReleaseComObject(interop); } catch { }
            }
        }

        if (subscribedThisCall)
        {
            UnsubscribeActive();
        }

        return false;
    }
}
