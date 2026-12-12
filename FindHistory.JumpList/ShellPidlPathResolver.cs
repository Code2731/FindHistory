using System.Runtime.InteropServices;

namespace FindHistory.JumpList;

/// <summary>
/// Resolves a serialized shell item ID list to a filesystem path without touching the
/// network. The list is passed to the shell, which resolves relative ID lists against
/// the desktop namespace.
/// </summary>
public static class ShellPidlPathResolver
{
    private const int MaxPathLength = 32768;

    public static bool TryGetPath(byte[] pidl, out string? path)
    {
        path = null;
        if (pidl.Length == 0)
        {
            return false;
        }

        var buffer = new IntPtr();
        try
        {
            buffer = Marshal.AllocHGlobal(pidl.Length + 2);
            Marshal.Copy(pidl, 0, buffer, pidl.Length);
            Marshal.WriteInt16(buffer, pidl.Length, 0);

            var characters = new char[MaxPathLength];
            if (!SHGetPathFromIDListW(buffer, characters))
            {
                return false;
            }

            var length = Array.IndexOf(characters, '\0');
            if (length <= 0)
            {
                return false;
            }

            path = new string(characters, 0, length);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
                                       MarshalDirectiveException or ArgumentException)
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SHGetPathFromIDListW(IntPtr pidl, [Out] char[] pszPath);
}
