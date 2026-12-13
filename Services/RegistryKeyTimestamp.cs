using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FindHistory.Services;

/// <summary>
/// Reads the last-write time Windows maintains for a registry key. The value is used
/// as an approximate observation time for artifacts that store no per-item timestamp.
/// </summary>
internal static class RegistryKeyTimestamp
{
    public static DateTimeOffset? TryGetLastWriteTime(RegistryKey key)
    {
        try
        {
            var result = RegQueryInfoKeyW(
                key.Handle.DangerousGetHandle(), null, IntPtr.Zero, IntPtr.Zero,
                out _, out _, out _, out _, out _, out _, out _, out var fileTime);
            if (result != 0)
            {
                return null;
            }

            var ticks = ((long)fileTime.HighDateTime << 32) | fileTime.LowDateTime;
            return ticks <= 0 ? null : new DateTimeOffset(DateTime.FromFileTimeUtc(ticks));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException or ObjectDisposedException or
                                       DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(
        IntPtr hKey,
        char[]? lpClass,
        IntPtr lpcchClass,
        IntPtr lpReserved,
        out int lpcSubKeys,
        out int lpcbMaxSubKeyLen,
        out int lpcbMaxClassLen,
        out int lpcValues,
        out int lpcbMaxValueNameLen,
        out int lpcbMaxValueLen,
        out int lpcbSecurityDescriptor,
        out FileTime lpftLastWriteTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }
}
