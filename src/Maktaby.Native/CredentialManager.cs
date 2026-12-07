using System.Runtime.InteropServices;
using System.Text;

namespace Maktaby.Native;

/// <summary>
/// Thin managed wrapper over the Windows Credential Manager: secrets live in the user's credential
/// vault, never in the app's JSON settings. Values are stored as UTF-8 blobs.
/// </summary>
/// <remarks>
/// Generic credentials are per-user and survive restarts. <see cref="Write"/> and
/// <see cref="Delete"/> return false on failure (the caller decides whether that matters); a
/// missing entry is not an error for <see cref="Delete"/> or <see cref="Read"/>.
/// </remarks>
public static class CredentialManager
{
    public static string? Read(string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            return null;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!Advapi32.CredReadW(targetName, Win32Constants.CRED_TYPE_GENERIC, 0, out buffer) || buffer == IntPtr.Zero)
            {
                return null;
            }

            var credential = Marshal.PtrToStructure<CREDENTIAL>(buffer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return string.Empty;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Advapi32.CredFree(buffer);
            }
        }
    }

    public static bool Write(string targetName, string secret, string userName = "Maktaby")
    {
        if (string.IsNullOrEmpty(targetName))
        {
            return false;
        }

        IntPtr target = IntPtr.Zero;
        IntPtr user = IntPtr.Zero;
        IntPtr blob = IntPtr.Zero;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(secret ?? string.Empty);
            target = Marshal.StringToCoTaskMemUni(targetName);
            user = Marshal.StringToCoTaskMemUni(userName);
            blob = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
            if (bytes.Length > 0)
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
            }

            var credential = new CREDENTIAL
            {
                Type = Win32Constants.CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = user,
                CredentialBlob = blob,
                CredentialBlobSize = (uint)bytes.Length,
                Persist = Win32Constants.CRED_PERSIST_LOCAL_MACHINE,
            };

            return Advapi32.CredWriteW(ref credential, 0);
        }
        finally
        {
            if (blob != IntPtr.Zero) Marshal.FreeHGlobal(blob);
            if (user != IntPtr.Zero) Marshal.FreeCoTaskMem(user);
            if (target != IntPtr.Zero) Marshal.FreeCoTaskMem(target);
        }
    }

    public static bool Delete(string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            return false;
        }

        if (Advapi32.CredDeleteW(targetName, Win32Constants.CRED_TYPE_GENERIC, 0))
        {
            return true;
        }

        // Already absent: the desired state holds.
        return Marshal.GetLastWin32Error() == Win32Constants.ERROR_NOT_FOUND;
    }
}
