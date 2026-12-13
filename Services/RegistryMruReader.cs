using System.Globalization;
using Microsoft.Win32;

namespace FindHistory.Services;

/// <summary>
/// Shared helpers for registry MRU keys that store numbered values and an MRUListEx
/// order array. Unreadable values are skipped instead of failing the whole key.
/// </summary>
internal static class RegistryMruReader
{
    public static Dictionary<string, byte[]> ReadByteValues(RegistryKey key, int maxValues)
    {
        var values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            var count = 0;
            foreach (var name in key.GetValueNames())
            {
                if (!IsValueName(name) || count++ >= maxValues)
                {
                    continue;
                }

                if (key.GetValue(name) is byte[] bytes && bytes.Length > 0)
                {
                    values[name] = bytes;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return values;
        }

        return values;
    }

    public static IReadOnlyList<string> GetOrder(
        RegistryKey key,
        IReadOnlyCollection<string> available)
    {
        var ordered = new List<string>(available.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (SafeGetValue(key, "MRUListEx") is byte[] mru)
        {
            for (var offset = 0; offset + 4 <= mru.Length; offset += 4)
            {
                var index = BitConverter.ToInt32(mru, offset);
                if (index == -1)
                {
                    break;
                }

                var name = index.ToString(CultureInfo.InvariantCulture);
                if (available.Contains(name) && seen.Add(name))
                {
                    ordered.Add(name);
                }
            }
        }

        foreach (var name in available.Where(name => !seen.Contains(name))
                     .OrderBy(ParseValueIndex))
        {
            ordered.Add(name);
        }

        return ordered;
    }

    public static object? SafeGetValue(RegistryKey key, string name)
    {
        try
        {
            return key.GetValue(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsValueName(string name) =>
        name.Length > 0 && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture,
            out var index) && index >= 0;

    private static long ParseValueIndex(string name) =>
        long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index : long.MaxValue;
}
