using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FindHistory.JumpList;

public enum JumpListSource
{
    Automatic,
    Custom
}

public sealed record DestListEntryInfo(
    int Index,
    int EntryNumber,
    string? Hostname,
    DateTimeOffset? LastModified,
    int PinStatus,
    float Score,
    int RecentRank,
    int AccessCount,
    Guid VolumeDroid,
    Guid FileDroid,
    string? Path,
    string? ParseError);

public sealed record JumpListEntry(
    JumpListSource Source,
    string ContainerName,
    int? DestListIndex,
    int? EntryNumber,
    string? CategoryName,
    int? CategoryType,
    string? Hostname,
    DateTimeOffset? LastModified,
    int? PinStatus,
    int? AccessCount,
    string? TargetPath,
    string? Name,
    string? RelativePath,
    string? WorkingDirectory,
    string? Arguments,
    string? EnvironmentTarget,
    long? FileSize,
    DateTimeOffset? LinkWriteTime,
    string? TargetSource,
    string? UriTarget,
    string? IdListPath,
    string? IdListKind,
    string? IdListError,
    string? ParseError)
{
    public float? Score { get; init; }
    public int? RecentRank { get; init; }
}

public sealed record JumpListFileResult(
    string FileName,
    JumpListSource Source,
    IReadOnlyList<JumpListEntry> Entries,
    IReadOnlyList<string> Errors)
{
    public int EntryCount => Entries.Count;

    /// <summary>
    /// Full path of the container file when it was read from disk. Null for in-memory fixtures.
    /// </summary>
    public string? FilePath { get; init; }

    public int? DestListEntryCount { get; init; }
    public int? LinkStreamCount { get; init; }
    public int? UnreferencedLinkStreams { get; init; }
    public string? ApplicationName { get; init; }
    public string? ApplicationSource { get; init; }
    public string? ApplicationDetail { get; init; }

    /// <summary>
    /// The 16 character hexadecimal AppID taken from the file name, if the file
    /// follows the standard &lt;AppID&gt;.destinations-ms naming convention.
    /// </summary>
    public string? AppId => AppIdHash.NormalizeOrNull(Path.GetFileNameWithoutExtension(FileName));
}

public sealed record JumpListScanResult(IReadOnlyList<JumpListFileResult> Files)
{
    public int EntryCount => Files.Sum(f => f.EntryCount);
    public int ErrorCount => Files.Sum(f => f.Errors.Count);
}

public static class AutomaticJumpListReader
{
    private const uint NoStream = 0xFFFFFFFF;

    public static JumpListFileResult Read(string path)
    {
        string fileName = Path.GetFileName(path);
        try
        {
            return Read(File.ReadAllBytes(path), fileName) with { FilePath = path };
        }
        catch (Exception ex)
        {
            return new JumpListFileResult(fileName, JumpListSource.Automatic, [], [ex.Message])
            {
                FilePath = path
            };
        }
    }

    public static JumpListFileResult Read(byte[] data, string fileName)
    {
        var errors = new List<string>();
        var entries = new List<JumpListEntry>();
        CompoundFile compound;
        try
        {
            compound = CompoundFile.Open(data);
        }
        catch (Exception ex)
        {
            return new JumpListFileResult(fileName, JumpListSource.Automatic, [], [ex.Message]);
        }

        byte[] destListBytes = [];
        bool hasDestList = compound.TryGetStream("DestList", out var rawDestList);
        if (hasDestList)
        {
            destListBytes = rawDestList;
        }

        var destEntries = ParseDestList(destListBytes, errors);
        var links = ParseNumberedStreams(compound, errors);
        if (!hasDestList && links.Count == 0 && errors.Count == 0)
        {
            return new JumpListFileResult(fileName, JumpListSource.Automatic, [], errors)
            {
                DestListEntryCount = 0,
                LinkStreamCount = 0,
                UnreferencedLinkStreams = 0
            };
        }
        if (!hasDestList)
        {
            errors.Add("DestList stream is missing.");
        }

        var referenced = new HashSet<int>();

        foreach (var destEntry in destEntries)
        {
            if (links.TryGetValue(destEntry.EntryNumber, out var link))
            {
                referenced.Add(destEntry.EntryNumber);
            }
            entries.Add(CreateEntry(destEntry, link, fileName));
        }

        foreach (var pair in links)
        {
            if (referenced.Contains(pair.Key))
            {
                continue;
            }
            entries.Add(new JumpListEntry(
                JumpListSource.Automatic,
                fileName,
                null,
                pair.Key,
                null,
                null,
                null,
                null,
                null,
                null,
                pair.Value.TargetPath,
                pair.Value.Name,
                pair.Value.RelativePath,
                pair.Value.WorkingDirectory,
                pair.Value.Arguments,
                pair.Value.EnvironmentTarget,
                pair.Value.FileSize,
                pair.Value.WriteTime,
                pair.Value.TargetSource,
                pair.Value.IdListUri,
                pair.Value.IdListPath,
                pair.Value.IdListKind,
                pair.Value.IdListError,
                null));
        }

        return new JumpListFileResult(fileName, JumpListSource.Automatic, entries, errors)
        {
            DestListEntryCount = destEntries.Count,
            LinkStreamCount = links.Count,
            UnreferencedLinkStreams = links.Keys.Count(key => !referenced.Contains(key))
        };
    }

    public static IReadOnlyList<DestListEntryInfo> ParseDestList(byte[] data, List<string>? errors = null)
    {
        errors ??= [];
        var entries = new List<DestListEntryInfo>();
        if (data.Length == 0)
        {
            return entries;
        }
        if (data.Length < 32)
        {
            errors.Add($"DestList is {data.Length} bytes, smaller than its 32 byte header.");
            return entries;
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint numberOfEntries = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int pathSizeOffset = version == 1 ? 112 : 128;
        int offset = 32;
        int index = 0;

        while (offset + pathSizeOffset + 2 <= data.Length)
        {
            int pathChars = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + pathSizeOffset));
            long pathEnd = (long)offset + pathSizeOffset + 2 + (long)pathChars * 2;
            if (pathEnd > data.Length)
            {
                errors.Add(
                    $"DestList entry {index} at 0x{offset:X} declares {pathChars} path characters but only {data.Length - offset} bytes remain.");
                break;
            }

            int stride = (int)(pathEnd - offset);
            if (version != 1)
            {
                if (pathEnd + 4 > data.Length)
                {
                    errors.Add($"DestList entry {index} at 0x{offset:X} is missing its property store size.");
                    break;
                }
                int propertyStoreSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)pathEnd));
                if (propertyStoreSize < 0 || pathEnd + 4 + propertyStoreSize > data.Length)
                {
                    errors.Add(
                        $"DestList entry {index} at 0x{offset:X} has an invalid property store size {propertyStoreSize}.");
                    break;
                }
                stride += 4 + propertyStoreSize;
            }

            if (stride <= 0)
            {
                errors.Add($"DestList entry {index} at 0x{offset:X} has a non-positive stride.");
                break;
            }

            string? path = null;
            if (pathChars > 0)
            {
                path = Encoding.Unicode.GetString(data, offset + pathSizeOffset + 2, pathChars * 2);
            }

            string? hostname = null;
            if (offset + 88 <= data.Length)
            {
                hostname = data[offset + 73] == 0
                    ? Encoding.Unicode.GetString(data, offset + 72, 16).Split('\0')[0]
                    : Encoding.ASCII.GetString(data, offset + 72, 16).Split('\0')[0];
            }

            int entryNumber = offset + 92 <= data.Length
                ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 88))
                : 0;
            float score = offset + 100 <= data.Length
                ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 96)))
                : 0;
            long fileTime = offset + 108 <= data.Length
                ? BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset + 100))
                : 0;
            int pinStatus = offset + 112 <= data.Length
                ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 108))
                : -1;
            // v2+ stores the recent rank at 112 and the access count at 116.
            // Offset 96 is the Explorer score float, not a count.
            int recentRank = version != 1 && offset + 116 <= data.Length
                ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 112))
                : 0;
            int accessCount = version != 1 && offset + 120 <= data.Length
                ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 116))
                : 0;

            Guid volumeDroid = offset + 24 <= data.Length
                ? new Guid(data.AsSpan(offset + 8, 16))
                : Guid.Empty;
            Guid fileDroid = offset + 40 <= data.Length
                ? new Guid(data.AsSpan(offset + 24, 16))
                : Guid.Empty;

            DateTimeOffset? lastModified = null;
            if (fileTime > 0)
            {
                try
                {
                    lastModified = DateTimeOffset.FromFileTime(fileTime);
                }
                catch (ArgumentOutOfRangeException)
                {
                    errors.Add($"DestList entry {index} has an out-of-range FILETIME.");
                }
            }

            entries.Add(new DestListEntryInfo(
                index,
                entryNumber,
                string.IsNullOrWhiteSpace(hostname) ? null : hostname,
                lastModified,
                pinStatus,
                score,
                recentRank,
                accessCount,
                volumeDroid,
                fileDroid,
                string.IsNullOrWhiteSpace(path) ? null : path,
                null));

            offset += stride;
            index++;
            if (version == 1 && index >= numberOfEntries)
            {
                break;
            }
        }

        if (entries.Count < numberOfEntries)
        {
            errors.Add(
                $"DestList header declares {numberOfEntries} entries but only {entries.Count} were parsed.");
        }

        return entries;
    }

    private static Dictionary<int, ShellLinkInfo> ParseNumberedStreams(
        CompoundFile compound,
        List<string> errors)
    {
        var links = new Dictionary<int, ShellLinkInfo>();
        foreach (string name in compound.StreamNames)
        {
            if (!IsHexadecimalNumber(name))
            {
                continue;
            }
            if (!int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int number))
            {
                errors.Add($"Stream name '{name}' is hexadecimal but too large.");
                continue;
            }
            if (!compound.TryGetStream(name, out var lnkBytes))
            {
                continue;
            }
            if (ShellLinkParser.TryParse(lnkBytes, out var info, out var error) && info is not null)
            {
                links[number] = info;
            }
            else
            {
                errors.Add($"Stream '{name}' is not a readable LNK: {error}");
            }
        }
        return links;
    }

    private static bool IsHexadecimalNumber(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }
        foreach (char c in value)
        {
            bool hex = c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!hex)
            {
                return false;
            }
        }
        return true;
    }

    private static JumpListEntry CreateEntry(
        DestListEntryInfo destEntry,
        ShellLinkInfo? link,
        string fileName)
    {
        return new JumpListEntry(
            JumpListSource.Automatic,
            fileName,
            destEntry.Index,
            destEntry.EntryNumber,
            null,
            null,
            destEntry.Hostname,
            destEntry.LastModified,
            destEntry.PinStatus,
            destEntry.AccessCount,
            link?.TargetPath,
            link?.Name,
            link?.RelativePath,
            link?.WorkingDirectory,
            link?.Arguments,
            link?.EnvironmentTarget,
            link?.FileSize,
            link?.WriteTime,
            link?.TargetSource,
            link?.IdListUri,
            link?.IdListPath,
            link?.IdListKind,
            link?.IdListError,
            link is null ? destEntry.ParseError : null)
        {
            Score = destEntry.Score,
            RecentRank = destEntry.RecentRank
        };
    }
}

public static class CustomJumpListReader
{
    private const uint FooterSignature = 0xBABFFBAB;

    public static JumpListFileResult Read(string path)
    {
        string fileName = Path.GetFileName(path);
        try
        {
            return Read(File.ReadAllBytes(path), fileName) with { FilePath = path };
        }
        catch (Exception ex)
        {
            return new JumpListFileResult(fileName, JumpListSource.Custom, [], [ex.Message])
            {
                FilePath = path
            };
        }
    }

    public static JumpListFileResult Read(byte[] data, string fileName)
    {
        var errors = new List<string>();
        var entries = new List<JumpListEntry>();
        if (data.Length < 12)
        {
            return new JumpListFileResult(
                fileName, JumpListSource.Custom, [], ["Custom destinations file is smaller than its 12 byte header."]);
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint categoryCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (version != 2)
        {
            return new JumpListFileResult(
                fileName, JumpListSource.Custom, [], [$"Unsupported custom destinations version {version}."]);
        }
        if (categoryCount > 10_000)
        {
            return new JumpListFileResult(
                fileName, JumpListSource.Custom, [], [$"Custom destinations declares {categoryCount} categories."]);
        }

        int offset = 12;
        for (uint categoryIndex = 0; categoryIndex < categoryCount; categoryIndex++)
        {
            if (offset + 4 > data.Length)
            {
                errors.Add($"Category {categoryIndex} header is truncated at 0x{offset:X}.");
                break;
            }

            uint categoryType = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            offset += 4;
            string? categoryName = null;
            uint entryCount = 0;

            if (categoryType == 0)
            {
                if (offset + 2 > data.Length)
                {
                    errors.Add($"Category {categoryIndex} name length is truncated at 0x{offset:X}.");
                    break;
                }
                ushort nameChars = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
                offset += 2;
                if (offset + nameChars * 2 > data.Length)
                {
                    errors.Add($"Category {categoryIndex} name is truncated at 0x{offset:X}.");
                    break;
                }
                if (nameChars > 0)
                {
                    categoryName = Encoding.Unicode.GetString(data, offset, nameChars * 2);
                }
                offset += nameChars * 2;
                if (offset + 4 > data.Length)
                {
                    errors.Add($"Category {categoryIndex} entry count is truncated at 0x{offset:X}.");
                    break;
                }
                entryCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
                offset += 4;
            }
            else if (categoryType == 1)
            {
                if (offset + 4 > data.Length)
                {
                    errors.Add($"Category {categoryIndex} identifier is truncated at 0x{offset:X}.");
                    break;
                }
                uint identifier = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
                offset += 4;
                categoryName = identifier switch
                {
                    1 => "<frequent>",
                    2 => "<recent>",
                    _ => $"<known:{identifier}>"
                };
            }
            else if (categoryType == 2)
            {
                if (offset + 4 > data.Length)
                {
                    errors.Add($"Category {categoryIndex} entry count is truncated at 0x{offset:X}.");
                    break;
                }
                entryCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
                offset += 4;
            }
            else
            {
                errors.Add($"Category {categoryIndex} has unsupported type {categoryType} at 0x{offset - 4:X}.");
                break;
            }

            if (entryCount > 1_000_000)
            {
                errors.Add($"Category {categoryIndex} declares {entryCount} entries.");
                break;
            }

            bool categoryFailed = false;
            for (uint entryIndex = 0; entryIndex < entryCount; entryIndex++)
            {
                if (offset + 16 > data.Length)
                {
                    errors.Add(
                        $"Custom category {categoryIndex} entry {entryIndex} CLSID is truncated at 0x{offset:X}.");
                    categoryFailed = true;
                    break;
                }

                if (!data.AsSpan(offset, 16).SequenceEqual(ShellLinkParser.LinkClsid))
                {
                    errors.Add(
                        $"Custom category {categoryIndex} entry {entryIndex} has a non-LNK CLSID at 0x{offset:X}.");
                    categoryFailed = true;
                    break;
                }
                offset += 16;

                if (!ShellLinkParser.TryParse(data.AsSpan(offset), out var link, out var error) || link is null)
                {
                    errors.Add(
                        $"Custom category {categoryIndex} entry {entryIndex} LNK at 0x{offset:X} is invalid: {error}");
                    categoryFailed = true;
                    break;
                }

                if (link.ConsumedLength <= 0 || offset + link.ConsumedLength > data.Length)
                {
                    errors.Add(
                        $"Custom category {categoryIndex} entry {entryIndex} consumed an invalid length {link.ConsumedLength}.");
                    categoryFailed = true;
                    break;
                }

                entries.Add(new JumpListEntry(
                    JumpListSource.Custom,
                    fileName,
                    null,
                    null,
                    categoryName,
                    (int)categoryType,
                    null,
                    null,
                    null,
                    null,
                    link.TargetPath,
                    link.Name,
                    link.RelativePath,
                    link.WorkingDirectory,
                    link.Arguments,
                    link.EnvironmentTarget,
                    link.FileSize,
                    link.WriteTime,
                    link.TargetSource,
                    link.IdListUri,
                    link.IdListPath,
                    link.IdListKind,
                    link.IdListError,
                    null));

                offset += link.ConsumedLength;
            }

            if (categoryFailed)
            {
                break;
            }

            if (offset + 4 > data.Length)
            {
                errors.Add($"Category {categoryIndex} footer is truncated at 0x{offset:X}.");
                break;
            }
            uint footer = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            offset += 4;
            if (footer != FooterSignature)
            {
                errors.Add(
                    $"Category {categoryIndex} footer at 0x{offset - 4:X} is 0x{footer:X8}, expected 0x{FooterSignature:X8}.");
                break;
            }
        }

        return new JumpListFileResult(fileName, JumpListSource.Custom, entries, errors);
    }
}

public static class JumpListScanner
{
    public static JumpListScanResult Scan(
        string root,
        int limitPerDirectory = 20,
        AppIdResolver? resolver = null,
        CancellationToken cancellationToken = default)
    {
        var targets = ResolveDirectories(root);
        var files = new List<JumpListFileResult>();

        foreach (var (directory, source) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string pattern = source == JumpListSource.Automatic
                ? "*.automaticDestinations-ms"
                : "*.customDestinations-ms";
            IEnumerable<string> paths = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(path =>
                {
                    try { return new FileInfo(path).Length; }
                    catch (IOException) { return 0L; }
                });

            if (limitPerDirectory > 0)
            {
                paths = paths.Take(limitPerDirectory);
            }

            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = source == JumpListSource.Automatic
                    ? AutomaticJumpListReader.Read(path)
                    : CustomJumpListReader.Read(path);
                files.Add(ApplyApplication(file, resolver));
            }
        }

        return new JumpListScanResult(files);
    }

    private static JumpListFileResult ApplyApplication(JumpListFileResult file, AppIdResolver? resolver)
    {
        if (resolver is null || file.AppId is null)
        {
            return file;
        }

        AppIdResolution resolution = resolver.Resolve(file.AppId);
        if (resolution.AppId is null)
        {
            return file;
        }

        return file with
        {
            ApplicationName = resolution.Name,
            ApplicationSource = resolution.Source,
            ApplicationDetail = resolution.Detail
        };
    }

    public static JumpListFileResult ReadFile(string path)
    {
        return Path.GetExtension(path).Equals(".customDestinations-ms", StringComparison.OrdinalIgnoreCase)
            ? CustomJumpListReader.Read(path)
            : AutomaticJumpListReader.Read(path);
    }

    private static List<(string Directory, JumpListSource Source)> ResolveDirectories(string root)
    {
        var targets = new List<(string, JumpListSource)>();
        string automatic = Path.Combine(root, "AutomaticDestinations");
        string custom = Path.Combine(root, "CustomDestinations");
        if (Directory.Exists(automatic))
        {
            targets.Add((automatic, JumpListSource.Automatic));
        }
        if (Directory.Exists(custom))
        {
            targets.Add((custom, JumpListSource.Custom));
        }

        if (targets.Count > 0)
        {
            return targets;
        }

        string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        if (name.Equals("AutomaticDestinations", StringComparison.OrdinalIgnoreCase))
        {
            targets.Add((root, JumpListSource.Automatic));
        }
        else if (name.Equals("CustomDestinations", StringComparison.OrdinalIgnoreCase))
        {
            targets.Add((root, JumpListSource.Custom));
        }
        else
        {
            throw new DirectoryNotFoundException(
                $"'{root}' does not contain AutomaticDestinations or CustomDestinations.");
        }

        return targets;
    }
}
