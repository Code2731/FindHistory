using FindHistory.JumpList;
using FindHistory.Models;

namespace FindHistory.Services;

/// <summary>
/// Reads AutomaticDestinations and CustomDestinations and turns file targets into
/// estimated Jump List observations. HTTP(S) URI targets are stored separately under
/// the URI source. Application protocols, shell-namespace, relative, and application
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
    private readonly Lazy<AppIdResolver> _resolver;

    public JumpListSourceCollector(string recentFolder)
        : this(recentFolder, FileExistenceProbe.Check)
    {
    }

    internal JumpListSourceCollector(
        string recentFolder,
        Func<string, bool?> existenceProbe,
        bool useLocalIndex = true)
    {
        _root = recentFolder;
        _existenceProbe = existenceProbe;
        _resolver = new Lazy<AppIdResolver>(
            () => new AppIdResolver(useLocalIndex ? BuildLocalIndex() : null),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        if (!HasJumpListFiles())
        {
            return [];
        }

        JumpListScanResult scan;
        try
        {
            scan = JumpListScanner.Scan(_root, 0, _resolver.Value, cancellationToken);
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

        var files = CollectFrom(scan, _existenceProbe, cancellationToken);
        var uris = CollectUriFrom(scan, cancellationToken);
        return uris.Count == 0 ? files : [.. files, .. uris];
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
                var accessCount = Math.Max(1, entry.AccessCount ?? 1);
                var candidate = new RecentItemCandidate(
                    targetPath,
                    GetDisplayName(targetPath, isDirectory),
                    isDirectory ? string.Empty : Path.GetExtension(targetPath).TrimStart('.').ToUpperInvariant(),
                    isDirectory ? "폴더" : "파일",
                    file.FilePath ?? file.FileName,
                    timestamp.Value,
                    probe(targetPath) != false,
                    CollectionSource.JumpList,
                    RecordConfidence.Estimated,
                    file.AppId,
                    file.ApplicationName,
                    file.ApplicationSource,
                    accessCount);

                MergeCandidate(candidates, targetPath, candidate);
            }
        }

        return candidates.Values
            .OrderBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Collects HTTP(S) URI targets from the same parsed scan into the separate URI
    /// source. Application protocol handlers, file URIs, credentials, and entries
    /// without an observation time are excluded.
    /// </summary>
    public static IReadOnlyList<RecentItemCandidate> CollectUriFrom(
        JumpListScanResult scan,
        CancellationToken cancellationToken = default)
    {
        var candidates = new Dictionary<string, RecentItemCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in scan.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in file.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(entry.UriTarget) ||
                    !WebUriRules.TryNormalize(entry.UriTarget, out var uri, out var targetPath))
                {
                    continue;
                }

                var timestamp = entry.LastModified ?? entry.LinkWriteTime;
                if (timestamp is null)
                {
                    continue;
                }

                var accessCount = Math.Max(1, entry.AccessCount ?? 1);
                var candidate = new RecentItemCandidate(
                    targetPath,
                    WebUriRules.GetDisplayName(uri),
                    string.Empty,
                    "웹",
                    file.FilePath ?? file.FileName,
                    timestamp.Value,
                    true,
                    CollectionSource.Uri,
                    RecordConfidence.Estimated,
                    file.AppId,
                    file.ApplicationName,
                    file.ApplicationSource,
                    accessCount,
                    RecordsOpenEvent: false);
                MergeCandidate(candidates, targetPath, candidate);
            }
        }

        return candidates.Values
            .OrderBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void MergeCandidate(
        Dictionary<string, RecentItemCandidate> candidates,
        string targetPath,
        RecentItemCandidate candidate)
    {
        if (!candidates.TryGetValue(targetPath, out var current))
        {
            candidates[targetPath] = candidate;
            return;
        }

        var maxAccessCount = Math.Max(
            candidate.EstimatedAccessCount ?? 0,
            current.EstimatedAccessCount ?? 0);
        if (candidate.LinkWriteTime > current.LinkWriteTime)
        {
            candidates[targetPath] = candidate with
            {
                EstimatedAccessCount = maxAccessCount
            };
        }
        else if (maxAccessCount > (current.EstimatedAccessCount ?? 0))
        {
            candidates[targetPath] = current with
            {
                EstimatedAccessCount = maxAccessCount
            };
        }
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

    private bool HasJumpListFiles()
    {
        try
        {
            if (HasFiles(Path.Combine(_root, "AutomaticDestinations"), "*.automaticDestinations-ms") ||
                HasFiles(Path.Combine(_root, "CustomDestinations"), "*.customDestinations-ms"))
            {
                return true;
            }

            var trimmed = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            if (name.Equals("AutomaticDestinations", StringComparison.OrdinalIgnoreCase))
            {
                return HasFiles(_root, "*.automaticDestinations-ms");
            }
            if (name.Equals("CustomDestinations", StringComparison.OrdinalIgnoreCase))
            {
                return HasFiles(_root, "*.customDestinations-ms");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An unreadable source is treated as empty; the scan path records the error.
        }

        return false;
    }

    private static bool HasFiles(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        using var enumerator = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
            .GetEnumerator();
        return enumerator.MoveNext();
    }

    private static LocalAppIdIndex? BuildLocalIndex()
    {
        try
        {
            // Names and executable filenames stay in memory. The index is built once per process.
            return LocalAppIdIndex.Build();
        }
        catch (Exception)
        {
            // App identification is optional; collection continues with the bundled catalog.
            return null;
        }
    }

    private static string GetDisplayName(string targetPath, bool isDirectory)
    {
        var name = Path.GetFileName(targetPath);
        return string.IsNullOrWhiteSpace(name) ? targetPath : name;
    }
}
