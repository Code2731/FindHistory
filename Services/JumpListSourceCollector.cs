using FindHistory.JumpList;
using FindHistory.Models;

namespace FindHistory.Services;

/// <summary>
/// Reads AutomaticDestinations and CustomDestinations and turns file targets into
/// estimated Jump List observations. URI, shell-namespace, relative, and application
/// targets are deliberately excluded from file history.
/// </summary>
public sealed class JumpListSourceCollector : IHistorySourceCollector
{
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".msi", ".cpl", ".scr", ".sys", ".drv", ".ocx"
    };

    private readonly string _root;
    private readonly Func<string, bool?> _existenceProbe;

    public JumpListSourceCollector(string recentFolder)
        : this(recentFolder, FileExistenceProbe.Check)
    {
    }

    internal JumpListSourceCollector(string recentFolder, Func<string, bool?> existenceProbe)
    {
        _root = recentFolder;
        _existenceProbe = existenceProbe;
    }

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        JumpListScanResult scan;
        try
        {
            scan = JumpListScanner.Scan(_root, 0, null, cancellationToken);
        }
        catch (DirectoryNotFoundException)
        {
            // The Recent folder exists on this machine but has no Jump List directories.
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }

        return CollectFrom(scan, _existenceProbe, cancellationToken);
    }

    /// <summary>
    /// Applies the storage rules to an already parsed scan. Entries are deduplicated
    /// by absolute file path and the newest observation wins.
    /// </summary>
    public static IReadOnlyList<RecentItemCandidate> CollectFrom(
        JumpListScanResult scan,
        Func<string, bool?>? existenceProbe = null,
        CancellationToken cancellationToken = default)
    {
        var probe = existenceProbe ?? FileExistenceProbe.Check;
        var candidates = new Dictionary<string, RecentItemCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in scan.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in file.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryGetFileTarget(entry, out var targetPath) || IsProgramTarget(targetPath))
                {
                    continue;
                }

                var timestamp = entry.LastModified ?? entry.LinkWriteTime;
                if (timestamp is null)
                {
                    continue;
                }

                var isDirectory = !Path.HasExtension(targetPath) && Directory.Exists(targetPath);
                var candidate = new RecentItemCandidate(
                    targetPath,
                    GetDisplayName(targetPath, isDirectory),
                    isDirectory ? string.Empty : Path.GetExtension(targetPath).TrimStart('.').ToUpperInvariant(),
                    isDirectory ? "폴더" : "파일",
                    file.FilePath ?? file.FileName,
                    timestamp.Value,
                    probe(targetPath) != false,
                    CollectionSource.JumpList,
                    RecordConfidence.Estimated);

                if (!candidates.TryGetValue(targetPath, out var current) ||
                    candidate.LinkWriteTime > current.LinkWriteTime)
                {
                    candidates[targetPath] = candidate;
                }
            }
        }

        return candidates.Values
            .OrderBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool TryGetFileTarget(JumpListEntry entry, out string targetPath)
    {
        targetPath = string.Empty;
        if (entry.UriTarget is not null ||
            string.Equals(entry.TargetSource, "idlist-uri", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.TargetSource, "idlist-relative", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.TargetSource, "none", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.IdListKind, "uri", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = entry.TargetPath ?? entry.EnvironmentTarget;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"').TrimEnd('\0'));
        if (value.Length == 0 ||
            !Path.IsPathFullyQualified(value) ||
            value.StartsWith("::", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(value);
            var root = Path.GetPathRoot(fullPath);
            var trimmedPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            targetPath = trimmedPath.Length == 0 ? root ?? fullPath : trimmedPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or
                                       System.Security.SecurityException)
        {
            return false;
        }

        return targetPath.Length > 0;
    }

    private static bool IsProgramTarget(string targetPath)
    {
        var extension = Path.GetExtension(targetPath);
        return extension.Length > 0 && ProgramExtensions.Contains(extension);
    }

    private static string GetDisplayName(string targetPath, bool isDirectory)
    {
        var name = Path.GetFileName(targetPath);
        return string.IsNullOrWhiteSpace(name) ? targetPath : name;
    }
}
