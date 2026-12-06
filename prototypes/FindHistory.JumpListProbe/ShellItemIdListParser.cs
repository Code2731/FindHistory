using System.Buffers.Binary;
using System.Text;

namespace FindHistory.JumpListProbe;

public sealed record ShellItemInfo(
    int Index,
    int Size,
    byte Type,
    string Kind,
    string? Value);

public sealed record ShellItemIdListInfo(
    IReadOnlyList<ShellItemInfo> Items,
    string? Path,
    string? Uri,
    string Kind,
    bool IsPathAbsolute,
    string? ParseError);

public static class ShellItemIdListParser
{
    private const uint FileEntryExtensionSignature = 0xBEEF0004;
    private const uint ControlPanelCategorySignature = 0x39DE2184;

    private static readonly Guid MyComputer = new("20D04FE0-3AEA-1069-A2D8-08002B30309D");
    private static readonly Guid UsersFiles = new("59031A47-3F72-44A7-89C5-5595FE6B30EE");
    private static readonly Guid UserProfile = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
    private static readonly Guid Documents = new("450D8FBA-AD25-11D0-98A8-0800361B1103");
    private static readonly Guid RecycleBin = new("645FF040-5081-101B-9F08-00AA002F954E");
    private static readonly Guid QuickAccess = new("679F85CB-0220-4080-B29B-5540CC05AAB6");
    private static readonly Guid Libraries = new("031E4825-7B94-4DC3-B131-E946B44C8DD5");

    public static ShellItemIdListInfo Parse(ReadOnlySpan<byte> data)
    {
        var items = new List<ShellItemInfo>();
        var pathParts = new List<string>();
        string? volumeRoot = null;
        string? network = null;
        string? uri = null;
        string? parseError = null;
        int offset = 0;
        int index = 0;

        while (offset + 2 <= data.Length)
        {
            ushort size = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            if (size == 0)
            {
                break;
            }
            if (size < 2 || offset + size > data.Length)
            {
                parseError = $"Shell item {index} at 0x{offset:X} declares {size} bytes with {data.Length - offset} remaining.";
                break;
            }
            if (index >= 4096)
            {
                parseError = "Shell item list has too many entries.";
                break;
            }

            var item = data.Slice(offset, size);
            byte type = item[2];
            string kind;
            string? value = null;

            if (type == 0x1F)
            {
                kind = "root";
                if (item.Length >= 20)
                {
                    value = DescribeRoot(new Guid(item.Slice(4, 16)));
                }
            }
            else if ((type & 0x70) == 0x20)
            {
                kind = "volume";
                if ((type & 0x01) != 0 && item.Length > 3)
                {
                    value = ReadNullTerminatedAnsi(item[3..Math.Min(item.Length, 23)]);
                    if (value.Length > 0)
                    {
                        volumeRoot = value.EndsWith('\\') ? value : value + "\\";
                    }
                }
                else if (item.Length >= 20)
                {
                    value = new Guid(item.Slice(4, 16)).ToString("B");
                }
            }
            else if ((type & 0x70) == 0x30)
            {
                kind = "file";
                value = ParseFileEntryName(item, out string? nameError);
                if (value is not null)
                {
                    pathParts.Add(value);
                }
                else if (nameError is not null)
                {
                    parseError ??= nameError;
                }
            }
            else if ((type & 0x70) == 0x40)
            {
                kind = "network";
                if (item.Length > 5)
                {
                    value = ReadNullTerminatedAnsi(item[5..]);
                    if (value.Length > 0)
                    {
                        network = value;
                    }
                }
            }
            else if (type == 0x61)
            {
                kind = "uri";
                value = ParseUri(item);
                if (value is not null)
                {
                    uri = value;
                }
            }
            else if (type == 0x71)
            {
                kind = "control-panel";
                if (item.Length >= 30)
                {
                    value = new Guid(item.Slice(14, 16)).ToString("B");
                }
            }
            else if (type == 0x01 && item.Length >= 12
                && BinaryPrimitives.ReadUInt32LittleEndian(item[4..]) == ControlPanelCategorySignature)
            {
                kind = "control-panel-category";
                value = BinaryPrimitives.ReadUInt32LittleEndian(item[8..]).ToString();
            }
            else
            {
                kind = "unknown";
                value = $"0x{type:X2}";
            }

            items.Add(new ShellItemInfo(index, size, type, kind, value));
            offset += size;
            index++;
        }

        string? path = null;
        string resultKind;
        if (uri is not null)
        {
            resultKind = "uri";
        }
        else if (network is not null)
        {
            resultKind = "network";
            path = network;
        }
        else if (pathParts.Count > 0)
        {
            resultKind = "file";
            path = (volumeRoot ?? string.Empty) + string.Join('\\', pathParts);
        }
        else if (volumeRoot is not null)
        {
            resultKind = "volume";
            path = volumeRoot;
        }
        else if (items.Count > 0)
        {
            resultKind = "shell";
            path = items[0].Value;
        }
        else
        {
            resultKind = "empty";
        }

        return new ShellItemIdListInfo(
            items,
            path,
            uri,
            resultKind,
            path is not null && IsAbsolutePath(path),
            parseError);
    }

    private static bool IsAbsolutePath(string path)
    {
        if (path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] is '\\' or '/')
        {
            return true;
        }
        return path.StartsWith(@"\\", StringComparison.Ordinal);
    }

    private static string DescribeRoot(Guid identifier)
    {
        if (identifier == MyComputer) return "This PC";
        if (identifier == UsersFiles) return "Users";
        if (identifier == UserProfile) return "User profile";
        if (identifier == Documents) return "Documents";
        if (identifier == RecycleBin) return "Recycle Bin";
        if (identifier == QuickAccess) return "Quick Access";
        if (identifier == Libraries) return "Libraries";
        return identifier.ToString("B");
    }

    private static string? ParseFileEntryName(ReadOnlySpan<byte> item, out string? error)
    {
        error = null;
        if (item.Length < 15)
        {
            return null;
        }

        byte type = item[2];
        bool unicode = (type & 0x04) != 0;
        int offset = 14;
        string? primary;
        if (unicode)
        {
            int end = offset;
            while (end + 1 < item.Length && !(item[end] == 0 && item[end + 1] == 0))
            {
                end += 2;
            }
            if (end + 1 >= item.Length)
            {
                error = "File entry primary name is truncated.";
                return null;
            }
            primary = Encoding.Unicode.GetString(item.Slice(offset, end - offset));
            offset = end + 2;
        }
        else
        {
            int end = item[offset..].IndexOf((byte)0);
            if (end < 0)
            {
                error = "File entry primary name is unterminated.";
                return null;
            }
            primary = TextEncodings.Ansi.GetString(item.Slice(offset, end));
            offset += end + 1;
        }

        if ((offset & 1) != 0)
        {
            offset++;
        }
        if (offset + 2 > item.Length)
        {
            return primary;
        }

        ushort extensionSize = BinaryPrimitives.ReadUInt16LittleEndian(item[offset..]);
        if (extensionSize < 2 || offset + extensionSize > item.Length)
        {
            return primary;
        }

        var extension = item.Slice(offset, extensionSize);
        if (extensionSize >= 18
            && BinaryPrimitives.ReadUInt32LittleEndian(extension[4..]) == FileEntryExtensionSignature)
        {
            ushort longNameOffset = BinaryPrimitives.ReadUInt16LittleEndian(extension[16..]);
            if (longNameOffset >= 18 && longNameOffset < extension.Length - 1)
            {
                string longName = ReadNullTerminatedUnicode(extension[longNameOffset..]);
                if (longName.Length > 0)
                {
                    return longName;
                }
            }
        }

        return primary;
    }

    private static string? ParseUri(ReadOnlySpan<byte> item)
    {
        if (item.Length <= 8)
        {
            return null;
        }

        bool unicode = (item[3] & 0x80) != 0;
        string candidate = unicode
            ? ReadNullTerminatedUnicode(item[8..])
            : ReadNullTerminatedAnsi(item[8..]);
        if (LooksLikeUri(candidate))
        {
            return candidate;
        }

        foreach (string value in EnumerateStrings(item[8..].ToArray(), unicode))
        {
            if (LooksLikeUri(value))
            {
                return value;
            }
        }
        return null;
    }

    private static IEnumerable<string> EnumerateStrings(byte[] data, bool preferUnicode)
    {
        for (int start = 0; start + 4 <= data.Length; start++)
        {
            if (preferUnicode && start + 2 <= data.Length)
            {
                string value = ReadNullTerminatedUnicode(data.AsSpan(start));
                if (value.Length >= 3)
                {
                    yield return value;
                }
            }
            string ansi = ReadNullTerminatedAnsi(data.AsSpan(start));
            if (ansi.Length >= 3)
            {
                yield return ansi;
            }
        }
    }

    private static bool LooksLikeUri(string value)
    {
        int colon = value.IndexOf(':');
        if (colon <= 0 || colon > 64 || value.Length > 8192)
        {
            return false;
        }
        if (!char.IsAsciiLetter(value[0]))
        {
            return false;
        }
        for (int i = 1; i < colon; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }
        return true;
    }

    private static string ReadNullTerminatedAnsi(ReadOnlySpan<byte> data)
    {
        int length = data.IndexOf((byte)0);
        if (length < 0) length = data.Length;
        return TextEncodings.Ansi.GetString(data[..length]);
    }

    private static string ReadNullTerminatedUnicode(ReadOnlySpan<byte> data)
    {
        int length = 0;
        while (length + 1 < data.Length)
        {
            if (data[length] == 0 && data[length + 1] == 0) break;
            length += 2;
        }
        return Encoding.Unicode.GetString(data[..length]);
    }
}