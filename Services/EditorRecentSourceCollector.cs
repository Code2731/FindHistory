using System.Text;
using System.Text.Json;
using FindHistory.Models;
using Microsoft.Data.Sqlite;

namespace FindHistory.Services;

public sealed record EditorRecentProduct(string DatabasePath, string ApplicationName);

/// <summary>
/// Reads the recently opened file and folder list that VS Code and its compatible
/// editors keep in state.vscdb. Entries carry no per-item timestamp, so the newest
/// state database timestamp is an estimated observation and no open event is recorded.
/// The monitor watches existing state directories so a running editor is rescanned after
/// the database or its write-ahead log changes.
/// </summary>
public sealed class EditorRecentSourceCollector : IHistorySourceCollector
{
    private const int MaxProducts = 8;
    private const int MaxEntriesPerProduct = 1000;
    private const int MaxItems = 5000;
    private const string RecentListKey = "history.recentlyOpenedPathsList";
    private const string ApplicationSource = "editor";

    private readonly IReadOnlyList<EditorRecentProduct> _products;
    private readonly Func<string, bool?> _existenceProbe;
    private readonly Func<string, DateTimeOffset?> _observedAtProbe;

    public EditorRecentSourceCollector()
        : this(DefaultProducts(), FileExistenceProbe.Check, ProbeObservedAt)
    {
    }

    public EditorRecentSourceCollector(
        IReadOnlyList<EditorRecentProduct> products,
        Func<string, bool?> existenceProbe,
        Func<string, DateTimeOffset?> observedAtProbe)
    {
        _products = products;
        _existenceProbe = existenceProbe;
        _observedAtProbe = observedAtProbe;
    }

    public IReadOnlyList<RecentItemCandidate> Collect(CancellationToken cancellationToken = default)
    {
        var observations = new List<ProductObservation>();
        foreach (var product in _products.Take(MaxProducts))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(product.DatabasePath))
            {
                continue;
            }

            var observedAt = _observedAtProbe(product.DatabasePath);
            if (observedAt is null)
            {
                // Without an artifact timestamp the entry would invent recency.
                continue;
            }

            var entries = TryReadEntries(product.DatabasePath, cancellationToken);
            if (entries is { Count: > 0 })
            {
                observations.Add(new ProductObservation(product, observedAt.Value, entries));
            }
        }

        // The editor whose state was written last represents paths shared by several editors.
        var candidates = new Dictionary<string, RecentItemCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var observation in observations
                     .OrderByDescending(item => item.ObservedAt)
                     .ThenBy(item => item.Product.ApplicationName, StringComparer.Ordinal))
        {
            foreach (var entry in observation.Entries)
            {
                if (candidates.ContainsKey(entry.TargetPath))
                {
                    continue;
                }

                candidates[entry.TargetPath] = CreateCandidate(
                    entry, observation.Product, observation.ObservedAt);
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
        EditorEntry entry,
        EditorRecentProduct product,
        DateTimeOffset observedAt)
    {
        var extension = entry.IsFolder
            ? string.Empty
            : Path.GetExtension(entry.TargetPath).TrimStart('.').ToUpperInvariant();
        return new RecentItemCandidate(
            entry.TargetPath,
            entry.DisplayName,
            extension,
            entry.IsFolder ? "폴더" : "파일",
            product.DatabasePath,
            observedAt,
            _existenceProbe(entry.TargetPath) != false,
            CollectionSource.Editor,
            RecordConfidence.Estimated,
            ApplicationName: product.ApplicationName,
            ApplicationSource: ApplicationSource,
            EstimatedAccessCount: 1,
            RecordsOpenEvent: false);
    }

    private static IReadOnlyList<EditorEntry>? TryReadEntries(
        string databasePath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 2
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM ItemTable WHERE key = $key LIMIT 1;";
            command.Parameters.AddWithValue("$key", RecentListKey);
            var value = command.ExecuteScalar();
            var json = value switch
            {
                string text => text,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            using var document = JsonDocument.Parse(json);
            if (!TryGetEntries(document.RootElement, out var entriesElement))
            {
                return [];
            }

            var entries = new List<EditorEntry>();
            foreach (var element in entriesElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Count >= MaxEntriesPerProduct)
                {
                    break;
                }

                if (element.ValueKind != JsonValueKind.Object ||
                    EntryHasRemoteAuthority(element))
                {
                    continue;
                }

                if (!TryGetEntryLocation(element, out var rawPath, out var isFolder) ||
                    !TryNormalizePath(rawPath, isFolder, out var targetPath, out var displayName))
                {
                    continue;
                }

                entries.Add(new EditorEntry(targetPath, displayName, isFolder));
            }

            return entries;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException or JsonException or
                                       ArgumentException or InvalidOperationException)
        {
            // A locked, damaged, or unsupported editor database must not hide other sources.
            return null;
        }
    }

    private static bool TryGetEntries(JsonElement root, out JsonElement entries)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("entries", out entries) &&
            entries.ValueKind == JsonValueKind.Array)
        {
            return true;
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            entries = root;
            return true;
        }

        entries = default;
        return false;
    }

    private static bool EntryHasRemoteAuthority(JsonElement element) =>
        element.TryGetProperty("remoteAuthority", out var remote) &&
        remote.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(remote.GetString());

    private static bool TryGetEntryLocation(
        JsonElement element,
        out string rawPath,
        out bool isFolder)
    {
        rawPath = string.Empty;
        isFolder = false;

        if (element.TryGetProperty("folderUri", out var folder) &&
            folder.ValueKind == JsonValueKind.String)
        {
            rawPath = folder.GetString() ?? string.Empty;
            isFolder = true;
            return rawPath.Length > 0;
        }

        if (element.TryGetProperty("fileUri", out var file) &&
            file.ValueKind == JsonValueKind.String)
        {
            rawPath = file.GetString() ?? string.Empty;
            return rawPath.Length > 0;
        }

        // A saved workspace entry stores its .code-workspace path in configPath.
        if (element.TryGetProperty("workspace", out var workspace) &&
            workspace.ValueKind == JsonValueKind.Object &&
            workspace.TryGetProperty("configPath", out var config) &&
            config.ValueKind == JsonValueKind.String)
        {
            rawPath = config.GetString() ?? string.Empty;
            return rawPath.Length > 0;
        }

        return false;
    }

    private static bool TryNormalizePath(
        string rawPath,
        bool isFolder,
        out string targetPath,
        out string displayName)
    {
        targetPath = string.Empty;
        displayName = string.Empty;
        string path;
        var looksLikeDrivePath = rawPath.Length >= 2 && char.IsAsciiLetter(rawPath[0]) && rawPath[1] == ':';
        if (looksLikeDrivePath || rawPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Uri.TryCreate treats "C:\..." as the "c" scheme, so keep native paths literal.
            path = rawPath;
        }
        else if (Uri.TryCreate(rawPath, UriKind.Absolute, out var uri))
        {
            if (!string.Equals(uri.Scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            path = uri.LocalPath;
            // Editors encode file URIs as file:///c%3A/..., which .NET exposes as /c:/...
            if (path.Length >= 3 && (path[0] == '/' || path[0] == '\\') &&
                char.IsAsciiLetter(path[1]) && path[2] == ':')
            {
                path = path[1..];
                if (char.IsAsciiLetterLower(path[0]))
                {
                    path = char.ToUpperInvariant(path[0]) + path[1..];
                }
            }
        }
        else
        {
            path = rawPath;
        }

        if (string.IsNullOrWhiteSpace(path) ||
            path.StartsWith("::", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var normalized = isFolder
                ? fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : fullPath;
            if (normalized.Length == 0)
            {
                return false;
            }

            var name = Path.GetFileName(normalized);
            targetPath = normalized;
            displayName = string.IsNullOrWhiteSpace(name) ? normalized : name;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                       PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static DateTimeOffset? ProbeObservedAt(string databasePath)
    {
        try
        {
            if (!File.Exists(databasePath))
            {
                return null;
            }

            // In WAL mode the main database file can lag behind state writes.
            var latest = File.GetLastWriteTimeUtc(databasePath);
            var writeAheadLog = databasePath + "-wal";
            if (File.Exists(writeAheadLog))
            {
                var walTime = File.GetLastWriteTimeUtc(writeAheadLog);
                if (walTime > latest)
                {
                    latest = walTime;
                }
            }

            return latest <= DateTime.MinValue
                ? null
                : new DateTimeOffset(latest, TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException)
        {
            return null;
        }
    }

    public static IReadOnlyList<EditorRecentProduct> DefaultProducts()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return
        [
            new(Path.Combine(appData, "Code", "User", "globalStorage", "state.vscdb"),
                "Visual Studio Code"),
            new(Path.Combine(appData, "Code - Insiders", "User", "globalStorage", "state.vscdb"),
                "Visual Studio Code Insiders"),
            new(Path.Combine(appData, "Cursor", "User", "globalStorage", "state.vscdb"),
                "Cursor"),
            new(Path.Combine(appData, "VSCodium", "User", "globalStorage", "state.vscdb"),
                "VSCodium")
        ];
    }

    private sealed record EditorEntry(string TargetPath, string DisplayName, bool IsFolder);

    private sealed record ProductObservation(
        EditorRecentProduct Product,
        DateTimeOffset ObservedAt,
        IReadOnlyList<EditorEntry> Entries);
}
