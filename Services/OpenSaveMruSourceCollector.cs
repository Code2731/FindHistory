using FindHistory.JumpList;
using FindHistory.Models;
using Microsoft.Win32;

namespace FindHistory.Services;

/// <summary>
/// Reads the per-extension Open/Save dialog MRU at
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\OpenSavePidlMRU.
/// The artifact stores shell item ID lists and no per-item timestamps, so each entry is
/// recorded as one estimated observation stamped with the extension bucket's last write
/// time. Entries that resolve to the same path are merged and the newest bucket wins.
/// </summary>
public sealed class OpenSaveMruSourceCollector : IHistorySourceCollector
{
    public const string DefaultRegistryPath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\OpenSavePidlMRU";

    private const int MaxBuckets = 512;
    private const int MaxValuesPerBucket = 4096;
    private const int MaxItems = 20000;
    private const string RegistryPrefix = @"HKCU\";

    private readonly string _registryPath;
    private readonly Func<string, bool?> _existenceProbe;
    private readonly Func<byte[], string?> _pidlResolver;
    private readonly Func<RegistryKey, DateTimeOffset?> _lastWriteTimeProbe;

    public OpenSaveMruSourceCollector()
        : this(
            DefaultRegistryPath,
            FileExistenceProbe.Check,
            ResolvePidl,
            RegistryKeyTimestamp.TryGetLastWriteTime)
    {
    }

    public OpenSaveMruSourceCollector(
        string registryPath,
        Func<string, bool?> existenceProbe,
        Func<byte[], string?> pidlResolver,
        Func<RegistryKey, DateTimeOffset?> lastWriteTimeProbe)
    {
        _registryPath = registryPath;
        _existenceProbe = existenceProbe;
        _pidlResolver = pidlResolver;
        _lastWriteTimeProbe = lastWriteTimeProbe;
    }

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        using var root = OpenRoot();
        if (root is null)
        {
            return [];
        }

        string[] bucketNames;
        try
        {
            bucketNames = root.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return [];
        }

        // Sorting keeps duplicate paths deterministic when buckets share a timestamp.
        Array.Sort(bucketNames, StringComparer.OrdinalIgnoreCase);
        var candidates = new Dictionary<string, RecentItemCandidate>(StringComparer.OrdinalIgnoreCase);
        var bucketCount = 0;
        foreach (var bucketName in bucketNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bucketCount++ >= MaxBuckets)
            {
                break;
            }

            using var bucket = OpenBucket(root, bucketName);
            if (bucket is null)
            {
                continue;
            }

            if (_lastWriteTimeProbe(bucket) is not { } observedAt)
            {
                // Without a bucket timestamp the observation would invent recency.
                continue;
            }

            var values = RegistryMruReader.ReadByteValues(bucket, MaxValuesPerBucket);
            if (values.Count == 0)
            {
                continue;
            }

            foreach (var valueName in RegistryMruReader.GetOrder(bucket, values.Keys))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!values.TryGetValue(valueName, out var bytes))
                {
                    continue;
                }

                var rawPath = SafeResolvePidl(bytes);
                if (!TryNormalizePath(rawPath, out var targetPath))
                {
                    continue;
                }

                var candidate = CreateCandidate(targetPath, bucketName, observedAt);
                if (!candidates.TryGetValue(targetPath, out var current) ||
                    candidate.LinkWriteTime > current.LinkWriteTime)
                {
                    candidates[targetPath] = candidate;
                }

                if (candidates.Count >= MaxItems)
                {
                    break;
                }
            }

            if (candidates.Count >= MaxItems)
            {
                break;
            }
        }

        return candidates.Values
            .OrderBy(item => item.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private RecentItemCandidate CreateCandidate(
        string targetPath,
        string bucketName,
        DateTimeOffset observedAt)
    {
        var extension = Path.GetExtension(targetPath).TrimStart('.');
        return new RecentItemCandidate(
            targetPath,
            GetDisplayName(targetPath),
            extension.ToUpperInvariant(),
            "파일",
            $"{RegistryPrefix}{_registryPath}\\{bucketName}",
            observedAt,
            _existenceProbe(targetPath) != false,
            CollectionSource.OpenSave,
            RecordConfidence.Estimated,
            EstimatedAccessCount: 1,
            RecordsOpenEvent: false);
    }

    private string? SafeResolvePidl(byte[] bytes)
    {
        try
        {
            return _pidlResolver(bytes);
        }
        catch (Exception)
        {
            // A malformed value must not stop the remaining buckets.
            return null;
        }
    }

    private RegistryKey? OpenRoot()
    {
        try
        {
            return Registry.CurrentUser.OpenSubKey(_registryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return null;
        }
    }

    private static RegistryKey? OpenBucket(RegistryKey root, string name)
    {
        try
        {
            return root.OpenSubKey(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool TryNormalizePath(string? rawPath, out string targetPath)
    {
        targetPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var value = rawPath.Trim().Trim('"').TrimEnd('\0');
        if (value.Length == 0 ||
            value.StartsWith("::", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(value))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(value);
            var root = Path.GetPathRoot(fullPath);
            if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0)
            {
                return false;
            }

            // An extensionless directory is not a file opened from a dialog.
            if (!Path.HasExtension(trimmed) && Directory.Exists(trimmed))
            {
                return false;
            }

            targetPath = trimmed;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                       PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static string GetDisplayName(string targetPath)
    {
        var name = Path.GetFileName(targetPath);
        return string.IsNullOrWhiteSpace(name) ? targetPath : name;
    }

    private static string? ResolvePidl(byte[] bytes) =>
        ShellPidlPathResolver.TryGetPath(bytes, out var path) ? path : null;
}
