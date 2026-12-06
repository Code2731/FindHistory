using System.Buffers.Binary;
using System.Text;

namespace FindHistory.JumpListProbe;

public sealed record ShellLinkInfo(
    string? TargetPath,
    string? RelativePath,
    string? Name,
    string? WorkingDirectory,
    string? Arguments,
    string? EnvironmentTarget,
    string? IdListPath,
    string? IdListUri,
    string? IdListKind,
    string? IdListError,
    uint FileAttributes,
    long FileSize,
    DateTimeOffset? WriteTime,
    uint Flags,
    int ConsumedLength,
    string TargetSource)
{
    public bool HasIdList => (Flags & 0x1) != 0;
    public bool HasLinkInfo => (Flags & 0x2) != 0;
}

public static class ShellLinkParser
{
    public static readonly byte[] LinkClsid =
    [
        0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00,
        0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46
    ];
    private const int HeaderLength = 0x4C;

    public static bool TryParse(ReadOnlySpan<byte> data, out ShellLinkInfo? info, out string? error)
    {
        info = null;
        error = null;
        try
        {
            info = Parse(data);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static ShellLinkInfo Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderLength) throw new InvalidDataException("LNK is smaller than its header.");
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (headerSize != HeaderLength)
            throw new InvalidDataException($"Unexpected LNK header size {headerSize}.");
        if (!data.Slice(4, LinkClsid.Length).SequenceEqual(LinkClsid))
            throw new InvalidDataException("LNK CLSID is missing.");

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
        uint fileAttributes = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
        long writeFileTime = BinaryPrimitives.ReadInt64LittleEndian(data[44..]);
        uint fileSize = BinaryPrimitives.ReadUInt32LittleEndian(data[52..]);
        int offset = HeaderLength;

        ShellItemIdListInfo? idList = null;
        if ((flags & 0x1) != 0)
        {
            if (offset + 2 > data.Length) throw new InvalidDataException("LNK ID list size is missing.");
            ushort idListSize = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            offset += 2;
            if (offset + idListSize > data.Length)
                throw new InvalidDataException("LNK ID list is truncated.");
            if (idListSize > 0)
            {
                idList = ShellItemIdListParser.Parse(data.Slice(offset, idListSize));
            }
            offset += idListSize;
        }

        string? linkInfoPath = null;
        if ((flags & 0x2) != 0)
        {
            if (offset + 4 > data.Length) throw new InvalidDataException("LNK LinkInfo size is missing.");
            uint linkInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            if (linkInfoSize < 0x1C || linkInfoSize > int.MaxValue || offset + linkInfoSize > data.Length)
                throw new InvalidDataException("LNK LinkInfo is invalid.");
            linkInfoPath = ParseLinkInfo(data.Slice(offset, (int)linkInfoSize));
            offset += (int)linkInfoSize;
        }

        bool unicode = (flags & 0x80) != 0;
        string? name = null;
        string? relativePath = null;
        string? workingDirectory = null;
        string? arguments = null;
        string? iconLocation = null;
        if ((flags & 0x4) != 0) name = ReadString(data, ref offset, unicode);
        if ((flags & 0x8) != 0) relativePath = ReadString(data, ref offset, unicode);
        if ((flags & 0x10) != 0) workingDirectory = ReadString(data, ref offset, unicode);
        if ((flags & 0x20) != 0) arguments = ReadString(data, ref offset, unicode);
        if ((flags & 0x40) != 0) iconLocation = ReadString(data, ref offset, unicode);

        string? environmentTarget = null;
        int extraGuard = 0;
        while (offset + 4 <= data.Length)
        {
            uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            if (blockSize == 0)
            {
                offset += 4;
                break;
            }
            if (blockSize < 8 || blockSize > int.MaxValue || offset + blockSize > data.Length)
                throw new InvalidDataException("LNK extra data block is invalid.");
            uint signature = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (signature == 0xA0000001 && blockSize >= 0x314)
            {
                string ansi = ReadNullTerminatedAnsi(data.Slice(offset + 8, 260));
                string wide = ReadNullTerminatedUnicode(data.Slice(offset + 8 + 260, 520));
                if (wide.Length > 0) environmentTarget = wide;
                else if (ansi.Length > 0) environmentTarget = ansi;
            }
            offset += (int)blockSize;
            if (++extraGuard > 1024)
                throw new InvalidDataException("LNK has too many extra data blocks.");
        }

        string? target = linkInfoPath;
        string targetSource;
        if (!string.IsNullOrWhiteSpace(target))
        {
            targetSource = "linkinfo";
        }
        else if (idList is { IsPathAbsolute: true } && !string.IsNullOrWhiteSpace(idList.Path))
        {
            target = idList.Path;
            targetSource = "idlist";
        }
        else if (!string.IsNullOrWhiteSpace(environmentTarget))
        {
            target = Environment.ExpandEnvironmentVariables(environmentTarget);
            targetSource = "environment";
        }
        else if (idList?.Uri is not null)
        {
            targetSource = "idlist-uri";
        }
        else if (!string.IsNullOrWhiteSpace(idList?.Path))
        {
            targetSource = "idlist-relative";
        }
        else
        {
            targetSource = idList is not null ? "idlist-unresolved" : "none";
        }

        DateTimeOffset? writeTime = null;
        if (writeFileTime > 0)
        {
            try { writeTime = DateTimeOffset.FromFileTime(writeFileTime); }
            catch (ArgumentOutOfRangeException) { }
        }

        return new ShellLinkInfo(
            string.IsNullOrWhiteSpace(target) ? null : target,
            string.IsNullOrWhiteSpace(relativePath) ? null : relativePath,
            string.IsNullOrWhiteSpace(name) ? null : name,
            string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory,
            string.IsNullOrWhiteSpace(arguments) ? null : arguments,
            string.IsNullOrWhiteSpace(environmentTarget) ? null : environmentTarget,
            string.IsNullOrWhiteSpace(idList?.Path) ? null : idList.Path,
            string.IsNullOrWhiteSpace(idList?.Uri) ? null : idList.Uri,
            idList?.Kind,
            idList?.ParseError,
            fileAttributes,
            fileSize,
            writeTime,
            flags,
            offset,
            targetSource);
    }
    private static string? ParseLinkInfo(ReadOnlySpan<byte> linkInfo)
    {
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[4..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[8..]);
        uint localBasePathOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[16..]);
        uint commonPathSuffixOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[24..]);

        string? localBasePath = null;
        if ((flags & 0x1) != 0 && localBasePathOffset != 0 && localBasePathOffset < linkInfo.Length)
            localBasePath = ReadNullTerminatedAnsi(linkInfo[(int)localBasePathOffset..]);

        string? suffix = null;
        if (commonPathSuffixOffset != 0 && commonPathSuffixOffset < linkInfo.Length)
            suffix = ReadNullTerminatedAnsi(linkInfo[(int)commonPathSuffixOffset..]);

        if (headerSize >= 0x24 && linkInfo.Length >= 0x24)
        {
            uint localBasePathUnicodeOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[28..]);
            uint commonPathSuffixUnicodeOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[32..]);
            if ((flags & 0x1) != 0 && localBasePathUnicodeOffset != 0
                && localBasePathUnicodeOffset < linkInfo.Length)
            {
                string value = ReadNullTerminatedUnicode(linkInfo[(int)localBasePathUnicodeOffset..]);
                if (value.Length > 0) localBasePath = value;
            }
            if (commonPathSuffixUnicodeOffset != 0 && commonPathSuffixUnicodeOffset < linkInfo.Length)
            {
                string value = ReadNullTerminatedUnicode(linkInfo[(int)commonPathSuffixUnicodeOffset..]);
                if (value.Length > 0) suffix = value;
            }
        }

        if (string.IsNullOrEmpty(localBasePath)) return null;
        return string.IsNullOrEmpty(suffix) ? localBasePath : localBasePath + suffix;
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int offset, bool unicode)
    {
        if (offset + 2 > data.Length) throw new InvalidDataException("LNK string count is missing.");
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        offset += 2;
        int byteCount = unicode ? count * 2 : count;
        if (offset + byteCount > data.Length) throw new InvalidDataException("LNK string is truncated.");
        string value = unicode
            ? Encoding.Unicode.GetString(data.Slice(offset, byteCount))
            : TextEncodings.Ansi.GetString(data.Slice(offset, byteCount));
        offset += byteCount;
        return value;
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
