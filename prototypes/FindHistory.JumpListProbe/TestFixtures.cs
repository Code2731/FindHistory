using System.Buffers.Binary;
using System.Text;
using FindHistory.JumpList;

namespace FindHistory.JumpListProbe;

internal sealed record CustomCategory(
    uint Type,
    string? Name,
    uint? Identifier,
    IReadOnlyList<byte[]> Links);

internal static class TestFixtures
{
    public const int DestListEntryNumber = 0x50A3;
    public const string DestListStreamName = "50a3";
    public const string SampleHostname = "testhost";
    public const string SampleBasePath = "C:\\Temp\\";
    public const string SampleSuffix = "sample.txt";
    public const string SampleTargetPath = SampleBasePath + SampleSuffix;
    public static readonly DateTimeOffset SampleWriteTime =
        new(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
    public const uint SampleFileSize = 1234;
    public const string IdListFilePath = "C:\\Users\\Screenshots\\shot.png";
    public const string IdListUri = "ms-test:fixture?item=1";

    public static byte[] BuildRootItem(Guid? identifier = null)
    {
        var item = new byte[20];
        BinaryPrimitives.WriteUInt16LittleEndian(item, (ushort)item.Length);
        item[2] = 0x1F;
        item[3] = 0x50; // My Computer sort index
        (identifier ?? new Guid("20D04FE0-3AEA-1069-A2D8-08002B30309D")).TryWriteBytes(item.AsSpan(4));
        return item;
    }

    public static byte[] BuildVolumeItem(string name = "C:\\")
    {
        var item = new byte[25];
        BinaryPrimitives.WriteUInt16LittleEndian(item, (ushort)item.Length);
        item[2] = 0x2F; // Volume item with a name.
        byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        nameBytes.AsSpan(0, Math.Min(nameBytes.Length, 20)).CopyTo(item.AsSpan(3));
        return item;
    }

    public static byte[] BuildFileEntryItem(string shortName, string longName)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0); // Size placeholder.
        writer.Write((byte)0x31);
        writer.Write((byte)0);
        writer.Write(0u); // File size.
        writer.Write(0u); // FAT modification time.
        writer.Write((ushort)0x20); // FILE_ATTRIBUTE_ARCHIVE.

        byte[] primary = Encoding.Latin1.GetBytes(shortName);
        writer.Write(primary);
        writer.Write((byte)0);
        if (((14 + primary.Length + 1) & 1) != 0)
        {
            writer.Write((byte)0);
        }

        byte[] longBytes = Encoding.Unicode.GetBytes(longName);
        const int longNameOffset = 46;
        writer.Write((ushort)(longNameOffset + longBytes.Length + 4));
        writer.Write((ushort)9); // Windows 8.1 / 10 extension version.
        writer.Write(0xBEEF0004u);
        writer.Write(0u); // Creation FAT time.
        writer.Write(0u); // Access FAT time.
        writer.Write((ushort)longNameOffset);
        writer.Write((ushort)0);
        writer.Write(0ul); // NTFS file reference.
        writer.Write(0ul);
        writer.Write((ushort)0); // Localized name offset.
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(longBytes);
        writer.Write((ushort)0); // Long name terminator.
        writer.Write((ushort)0); // First extension block offset.
        writer.Flush();

        byte[] result = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
        return result;
    }

    public static byte[] BuildUriItem(string uri)
    {
        byte[] uriBytes = Encoding.Unicode.GetBytes(uri);
        int size = 8 + uriBytes.Length + 2;
        var item = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(item, (ushort)size);
        item[2] = 0x61;
        item[3] = 0x80; // Unicode URI string.
        uriBytes.CopyTo(item.AsSpan(8));
        return item;
    }

    public static byte[] BuildIdList(params byte[][] items)
    {
        using var stream = new MemoryStream();
        foreach (byte[] item in items)
        {
            stream.Write(item);
        }
        stream.Write(new byte[2]);
        return stream.ToArray();
    }

    public static byte[] BuildLnkWithIdListOnly(byte[] idList)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x4Cu);
        writer.Write(ShellLinkParser.LinkClsid);
        writer.Write(0x1u | 0x80u); // HasLinkTargetIDList + IsUnicode.
        writer.Write(0x20u); // FILE_ATTRIBUTE_ARCHIVE.
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(0u);
        writer.Write(0);
        writer.Write(1);
        writer.Write((ushort)0);
        writer.Write(new byte[10]);
        writer.Write((ushort)idList.Length);
        writer.Write(idList);
        writer.Write(0u); // Extra data terminal block.
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] BuildLnk()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        const uint flags = 0x2 | 0x4 | 0x8 | 0x20 | 0x80; // LinkInfo, Name, RelativePath, Arguments, Unicode
        byte[] basePath = Encoding.Latin1.GetBytes(SampleBasePath);
        byte[] suffix = Encoding.Latin1.GetBytes(SampleSuffix);
        const int linkInfoHeaderSize = 0x1C;
        int localBasePathOffset = linkInfoHeaderSize;
        int commonPathSuffixOffset = localBasePathOffset + basePath.Length + 1;
        int linkInfoSize = commonPathSuffixOffset + suffix.Length + 1;

        writer.Write(0x4Cu);
        writer.Write(ShellLinkParser.LinkClsid);
        writer.Write(flags);
        writer.Write(0x20u); // FILE_ATTRIBUTE_ARCHIVE
        writer.Write(0L); // creation time
        writer.Write(0L); // access time
        writer.Write(SampleWriteTime.ToFileTime());
        writer.Write(SampleFileSize);
        writer.Write(0); // icon index
        writer.Write(1); // SW_SHOWNORMAL
        writer.Write((ushort)0); // hot key
        writer.Write(new byte[10]); // reserved

        writer.Write(linkInfoSize);
        writer.Write(linkInfoHeaderSize);
        writer.Write(0x1u); // VolumeIDAndLocalBasePath
        writer.Write(0); // volume id offset
        writer.Write(localBasePathOffset);
        writer.Write(0); // common network relative link offset
        writer.Write(commonPathSuffixOffset);
        writer.Write(basePath);
        writer.Write((byte)0);
        writer.Write(suffix);
        writer.Write((byte)0);

        WriteUnicodeString(writer, "Sample");
        WriteUnicodeString(writer, SampleSuffix);
        WriteUnicodeString(writer, "--test");

        writer.Write(0); // extra data terminal block
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] BuildDestListV2(
        int entryNumber = DestListEntryNumber,
        string hostname = SampleHostname,
        string path = SampleTargetPath,
        DateTimeOffset? lastModified = null,
        int pinStatus = -1,
        float score = 1.5f,
        int accessCount = 3,
        int recentRank = 0,
        uint version = 6)
    {
        DateTimeOffset modified = lastModified ?? SampleWriteTime;
        byte[] pathBytes = Encoding.Unicode.GetBytes(path);
        int pathChars = pathBytes.Length / 2;
        int pathSizeOffset = 128;
        int entryLength = pathSizeOffset + 2 + pathBytes.Length + 4;

        var result = new byte[32 + entryLength];
        var span = result.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], pinStatus >= 0 ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)entryNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 0);

        var entry = span[32..];
        BinaryPrimitives.WriteInt64LittleEndian(entry, 0);
        // Four zero GUIDs occupy entry[8..72].
        WriteAscii(entry[72..88], hostname);
        BinaryPrimitives.WriteInt32LittleEndian(entry[88..], entryNumber);
        BinaryPrimitives.WriteInt32LittleEndian(entry[92..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(entry[96..], BitConverter.SingleToInt32Bits(score));
        BinaryPrimitives.WriteInt64LittleEndian(entry[100..], modified.ToFileTime());
        BinaryPrimitives.WriteInt32LittleEndian(entry[108..], pinStatus);
        BinaryPrimitives.WriteInt32LittleEndian(entry[112..], recentRank);
        BinaryPrimitives.WriteInt32LittleEndian(entry[116..], accessCount);
        BinaryPrimitives.WriteInt64LittleEndian(entry[120..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[pathSizeOffset..], (ushort)pathChars);
        pathBytes.CopyTo(entry[(pathSizeOffset + 2)..]);
        BinaryPrimitives.WriteInt32LittleEndian(entry[(pathSizeOffset + 2 + pathBytes.Length)..], 0);
        return result;
    }

    public static byte[] BuildDestListV1(
        int entryNumber = DestListEntryNumber,
        string hostname = SampleHostname,
        string path = SampleTargetPath,
        DateTimeOffset? lastModified = null,
        int pinStatus = -1,
        float score = 1.5f)
    {
        DateTimeOffset modified = lastModified ?? SampleWriteTime;
        byte[] pathBytes = Encoding.Unicode.GetBytes(path);
        int pathChars = pathBytes.Length / 2;
        const int pathSizeOffset = 112;
        int entryLength = pathSizeOffset + 2 + pathBytes.Length;

        var result = new byte[32 + entryLength];
        var span = result.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], pinStatus >= 0 ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)entryNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 0);

        var entry = span[32..];
        BinaryPrimitives.WriteInt64LittleEndian(entry, 0);
        WriteAscii(entry[72..88], hostname);
        BinaryPrimitives.WriteInt32LittleEndian(entry[88..], entryNumber);
        BinaryPrimitives.WriteInt32LittleEndian(entry[92..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(entry[96..], BitConverter.SingleToInt32Bits(score));
        BinaryPrimitives.WriteInt64LittleEndian(entry[100..], modified.ToFileTime());
        BinaryPrimitives.WriteInt32LittleEndian(entry[108..], pinStatus);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[pathSizeOffset..], (ushort)pathChars);
        pathBytes.CopyTo(entry[(pathSizeOffset + 2)..]);
        return result;
    }

    public static byte[] BuildAutomaticFile(byte[] destList, byte[] lnk, string streamName = DestListStreamName)
    {
        return BuildCompoundFile(
        [
            ("DestList", destList),
            (streamName, lnk)
        ]);
    }

    public static byte[] BuildCompoundFile(IReadOnlyList<(string Name, byte[] Data)> streams)
    {
        const int sectorSize = 512;
        const int miniSectorSize = 64;
        const uint endOfChain = 0xFFFFFFFE;
        const uint freeSector = 0xFFFFFFFF;
        const uint fatSector = 0xFFFFFFFD;
        const uint noStream = 0xFFFFFFFF;

        var miniFat = new uint[128];
        Array.Fill(miniFat, freeSector);
        var streamStarts = new int[streams.Count];
        var streamSizes = new int[streams.Count];
        int usedMiniSectors = 0;

        for (int i = 0; i < streams.Count; i++)
        {
            byte[] data = streams[i].Data;
            if (data.Length >= 4096)
            {
                throw new InvalidOperationException("Fixture streams must be smaller than the mini stream cutoff.");
            }
            int sectors = Math.Max(1, (data.Length + miniSectorSize - 1) / miniSectorSize);
            streamStarts[i] = usedMiniSectors;
            streamSizes[i] = data.Length;
            for (int j = 0; j < sectors; j++)
            {
                miniFat[usedMiniSectors + j] = j == sectors - 1
                    ? endOfChain
                    : (uint)(usedMiniSectors + j + 1);
            }
            usedMiniSectors += sectors;
        }

        byte[] miniStream = new byte[usedMiniSectors * miniSectorSize];
        for (int i = 0; i < streams.Count; i++)
        {
            streams[i].Data.CopyTo(miniStream, streamStarts[i] * miniSectorSize);
        }

        int miniStreamSectors = Math.Max(1, (miniStream.Length + sectorSize - 1) / sectorSize);
        int totalSectors = 3 + miniStreamSectors;
        var fat = new uint[128];
        Array.Fill(fat, freeSector);
        fat[0] = fatSector;
        fat[1] = endOfChain;
        fat[2] = endOfChain;
        for (int i = 0; i < miniStreamSectors; i++)
        {
            int sector = 3 + i;
            fat[sector] = i == miniStreamSectors - 1 ? endOfChain : (uint)(sector + 1);
        }

        byte[] directory = new byte[sectorSize];
        int directoryIndex = 0;
        WriteDirectoryEntry(
            directory.AsSpan(directoryIndex * 128, 128),
            "Root Entry",
            objectType: 5,
            startSector: 3,
            size: (ulong)miniStream.Length,
            child: 1);
        directoryIndex = 1;

        for (int i = 0; i < streams.Count; i++)
        {
            WriteDirectoryEntry(
                directory.AsSpan(directoryIndex * 128, 128),
                streams[i].Name,
                objectType: 2,
                startSector: (uint)streamStarts[i],
                size: (ulong)streamSizes[i],
                left: noStream,
                right: i + 1 < streams.Count ? (uint)(directoryIndex + 1) : noStream,
                child: noStream);
            directoryIndex++;
        }

        var file = new byte[(totalSectors + 1) * sectorSize];
        var header = file.AsSpan(0, sectorSize);
        byte[] signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        signature.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[24..], 0x003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header[26..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header[30..], 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], 6);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[44..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[48..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[52..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[56..], 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(header[60..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[64..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[68..], endOfChain);
        BinaryPrimitives.WriteUInt32LittleEndian(header[72..], 0);
        for (int i = 0; i < 109; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header[(76 + i * 4)..], i == 0 ? 0u : freeSector);
        }

        WriteUInt32Array(file.AsSpan(sectorSize, sectorSize), fat);
        directory.CopyTo(file, 2 * sectorSize);
        WriteUInt32Array(file.AsSpan(3 * sectorSize, sectorSize), miniFat);
        miniStream.CopyTo(file, 4 * sectorSize);
        return file;
    }

    public static byte[] BuildCustomFile(IReadOnlyList<CustomCategory> categories)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(2u);
        writer.Write((uint)categories.Count);
        writer.Write(0u);

        foreach (var category in categories)
        {
            writer.Write(category.Type);
            switch (category.Type)
            {
                case 0:
                    byte[] nameBytes = Encoding.Unicode.GetBytes(category.Name ?? string.Empty);
                    writer.Write((ushort)(nameBytes.Length / 2));
                    writer.Write(nameBytes);
                    writer.Write((uint)category.Links.Count);
                    break;
                case 1:
                    writer.Write(category.Identifier ?? 2u);
                    break;
                case 2:
                    writer.Write((uint)category.Links.Count);
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported fixture category type {category.Type}.");
            }

            foreach (byte[] link in category.Links)
            {
                writer.Write(ShellLinkParser.LinkClsid);
                writer.Write(link);
            }

            writer.Write(0xBABFFBABu);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteUnicodeString(BinaryWriter writer, string value)
    {
        writer.Write((ushort)value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
    }

    private static void WriteAscii(Span<byte> destination, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        int count = Math.Min(bytes.Length, destination.Length);
        bytes.AsSpan(0, count).CopyTo(destination);
    }

    private static void WriteUInt32Array(Span<byte> destination, uint[] values)
    {
        for (int i = 0; i < values.Length && (i + 1) * 4 <= destination.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[(i * 4)..], values[i]);
        }
    }

    private static void WriteDirectoryEntry(
        Span<byte> entry,
        string name,
        byte objectType,
        uint startSector,
        ulong size,
        uint left = 0xFFFFFFFF,
        uint right = 0xFFFFFFFF,
        uint child = 0xFFFFFFFF)
    {
        byte[] nameBytes = Encoding.Unicode.GetBytes(name);
        nameBytes.CopyTo(entry);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)(nameBytes.Length + 2));
        entry[66] = objectType;
        entry[67] = 1; // black
        BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], left);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], right);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], child);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], startSector);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[120..], size);
    }
}