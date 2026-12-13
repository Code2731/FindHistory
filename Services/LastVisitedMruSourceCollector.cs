using System.Text;
using FindHistory.JumpList;
using FindHistory.Models;
using Microsoft.Win32;

namespace FindHistory.Services;

/// <summary>
/// Reads the per-application LastVisitedPidlMRU artifact at
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\LastVisitedPidlMRU.
/// Each value pairs an executable name with the last folder visited by that application's
/// file dialog. No per-item timestamp exists, so the key write time is an estimated
/// observation and no individual open event is recorded.
/// </summary>
public sealed class LastVisitedMruSourceCollector : IHistorySourceCollector
{
    public const string DefaultRegistryPath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\LastVisitedPidlMRU";

    private const int MaxValues = 4096;
    private const int MaxItems = 20000;
    private const int MaxExecutableNameLength = 260;
    private const string RegistryPrefix = @"HKCU\";

    private readonly string _registryPath;
    private readonly Func<string, bool?> _existenceProbe;
    private readonly Func<byte[], string?> _pidlResolver;
    private readonly Func<RegistryKey, DateTimeOffset?> _lastWriteTimeProbe;

    public LastVisitedMruSourceCollector()
        : this(
            DefaultRegistryPath,
            FileExistenceProbe.Check,
            ResolvePidl,
            RegistryKeyTimestamp.TryGetLastWriteTime)
    {
    }

    public LastVisitedMruSourceCollector(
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

        if (_lastWriteTimeProbe(root) is not { } observedAt)
        {
            return [];
        }

        var values = RegistryMruReader.ReadByteValues(root, MaxValues);
        if (values.Count == 0)
        {
            return [];
        }

        var candidates = new Dictionary<string, RecentItemCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var valueName in RegistryMruReader.GetOrder(root, values.Keys))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!values.TryGetValue(valueName, out var bytes) ||
                !TrySplitValue(bytes, out var executableName, out var pidlOffset))
            {
                continue;
            }

            var rawPath = SafeResolvePidl(bytes[pidlOffset..]);
            if (!TryNormalizeFolderPath(rawPath, out var targetPath, out var displayName))
            {
                continue;
            }

            // The first occurrence in MRU order is the most recent application for a folder.
            if (candidates.ContainsKey(targetPath))
            {
                continue;
            }

            candidates[targetPath] = CreateCandidate(
                targetPath, displayName, executableName, observedAt);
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
        string displayName,
        string executableName,
        DateTimeOffset observedAt)
    {
        var applicationName = Path.GetFileNameWithoutExtension(executableName);
        if (string.IsNullOrWhiteSpace(applicationName))
        {
            applicationName = executableName;
        }

        return new RecentItemCandidate(
            targetPath,
            displayName,
            string.Empty,
            "폴더",
            $"{RegistryPrefix}{_registryPath}",
            observedAt,
            _existenceProbe(targetPath) != false,
            CollectionSource.LastVisited,
            RecordConfidence.Estimated,
            ApplicationName: applicationName,
            ApplicationSource: "executable",
            EstimatedAccessCount: 1,
            RecordsOpenEvent: false);
    }

    private static bool TrySplitValue(
        byte[] bytes,
        out string executableName,
        out int pidlOffset)
    {
        executableName = string.Empty;
        pidlOffset = 0;
        if (bytes.Length < 4)
        {
            return false;
        }

        var terminator = -1;
        for (var offset = 0; offset + 1 < bytes.Length; offset += 2)
        {
            if (bytes[offset] == 0 && bytes[offset + 1] == 0)
            {
                terminator = offset;
                break;
            }
        }

        // A value is an executable name followed by a null terminator and a PIDL.
        if (terminator <= 0 || terminator + 2 >= bytes.Length)
        {
            return false;
        }

        var name = Encoding.Unicode.GetString(bytes, 0, terminator).Trim();
        if (name.Length == 0 || name.Length > MaxExecutableNameLength ||
            name.Any(char.IsControl))
        {
            return false;
        }

        executableName = name;
        pidlOffset = terminator + 2;
        return true;
    }

    private static bool TryNormalizeFolderPath(
        string? rawPath,
        out string targetPath,
        out string displayName)
    {
        targetPath = string.Empty;
        displayName = string.Empty;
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

            var path = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (path.Length == 0)
            {
                return false;
            }

            var name = Path.GetFileName(path);
            targetPath = path;
            displayName = string.IsNullOrWhiteSpace(name) ? path : name;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                       PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private string? SafeResolvePidl(byte[] bytes)
    {
        try
        {
            return _pidlResolver(bytes);
        }
        catch (Exception)
        {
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

    private static string? ResolvePidl(byte[] bytes) =>
        ShellPidlPathResolver.TryGetPath(bytes, out var path) ? path : null;
}
