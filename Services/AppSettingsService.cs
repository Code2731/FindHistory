using System.Text.Json;
using System.Text.Json.Serialization;
using FindHistory.Localization;
using FindHistory.Models;

namespace FindHistory.Services;

public sealed class AppSettingsService
{
    public const int MaxSavedSearches = 30;
    public const int MaxSavedSearchNameLength = 64;
    public const int MaxRecentSearches = 10;
    public const int MaxRecentSearchLength = 512;
    public const int DefaultAutoRetentionDays = 365;
    public const int MaxAutoRetentionDays = 3650;
    public const int MaxAutoRetentionItems = 10_000_000;
    public const long MaxSettingsFileBytes = 1024 * 1024;
    public const int MaxCorruptSettingsBackups = 5;
    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;
    private volatile AppSettings _settings;

    public AppSettingsService(string? settingsPath = null)
    {
        _settingsPath = settingsPath ?? AppPaths.SettingsPath;
        _settings = Load();
    }

    public string DatabasePath => string.IsNullOrWhiteSpace(_settings.DatabasePath)
        ? AppPaths.DefaultDatabasePath
        : Path.GetFullPath(Environment.ExpandEnvironmentVariables(_settings.DatabasePath));
    public string SettingsDirectory =>
        Path.GetDirectoryName(Path.GetFullPath(_settingsPath)) ?? Path.GetFullPath(_settingsPath);

    public bool RecoveredFromCorruptSettings { get; private set; }
    public string? RecoveredSettingsBackupPath { get; private set; }
    public string Language => _settings.Language;
    public string Theme => _settings.Theme;

    public bool FolderGroupingEnabled => _settings.FolderGroupingEnabled;
    public bool ProjectGroupingEnabled => _settings.ProjectGroupingEnabled;
    public bool ApplicationGroupingEnabled => _settings.ApplicationGroupingEnabled;
    public IReadOnlyList<ProjectDefinition> Projects => _settings.Projects.ToArray();

    public void SetProjectGrouping(bool enabled)
    {
        var updated = _settings with
        {
            ProjectGroupingEnabled = enabled,
            FolderGroupingEnabled = enabled ? false : _settings.FolderGroupingEnabled,
            ApplicationGroupingEnabled = enabled ? false : _settings.ApplicationGroupingEnabled
        };
        Save(updated);
        _settings = updated;
    }

    public void SetApplicationGrouping(bool enabled)
    {
        var updated = _settings with
        {
            ApplicationGroupingEnabled = enabled,
            FolderGroupingEnabled = enabled ? false : _settings.FolderGroupingEnabled,
            ProjectGroupingEnabled = enabled ? false : _settings.ProjectGroupingEnabled
        };
        Save(updated);
        _settings = updated;
    }

    public void SaveProject(ProjectDefinition project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var projects = _settings.Projects.ToList();
        var index = projects.FindIndex(existing => existing.Id == project.Id);
        if (index < 0) projects.Add(project);
        else projects[index] = project;
        var updated = _settings with { Projects = NormalizeProjects(projects) };
        Save(updated);
        _settings = updated;
    }

    public void RemoveProject(Guid id)
    {
        var updated = _settings with { Projects = _settings.Projects.Where(project => project.Id != id).ToArray() };
        Save(updated);
        _settings = updated;
    }

    private static ProjectDefinition[] NormalizeProjects(IEnumerable<ProjectDefinition> projects)
    {
        var result = new List<ProjectDefinition>();
        foreach (var project in projects)
        {
            if (project is null || project.Id == Guid.Empty || string.IsNullOrWhiteSpace(project.Name) ||
                project.Name.Trim().Length > 64)
                throw new ArgumentException(LocalizationManager.Instance.Translate(
                    "프로젝트 이름은 1~64자여야 합니다. 프로젝트 ID도 필요합니다."));
            var normalized = project with
            {
                Name = project.Name.Trim(), Folder = ExcludedFolderPathRules.Normalize([project.Folder]).Single()
            };
            if (result.Any(existing => existing.Id == normalized.Id ||
                    string.Equals(existing.Name, normalized.Name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(existing.Folder, normalized.Folder, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(LocalizationManager.Instance.Translate(
                    "프로젝트 이름과 기준 폴더는 중복될 수 없습니다."));
            result.Add(normalized);
            if (result.Count > 30) throw new ArgumentException(
                LocalizationManager.Instance.Translate("프로젝트는 최대 30개까지 설정할 수 있습니다."));
        }
        return result.ToArray();
    }
    public bool RecordingPaused => _settings.RecordingPaused;
    public IReadOnlyList<string> ExcludedFolders => _settings.ExcludedFolders.ToArray();

    public RecordingConfiguration GetRecordingConfiguration()
    {
        var settings = _settings;
        return new RecordingConfiguration(settings.RecordingPaused, settings.ExcludedFolders.ToArray(),
            NormalizeRecordingResumeAfterUtc(settings.RecordingResumeAfterUtc));
    }

    private static DateTimeOffset? NormalizeRecordingResumeAfterUtc(DateTimeOffset? resumeAfterUtc)
    {
        if (resumeAfterUtc is not { } cutoff)
        {
            return null;
        }
        var now = DateTimeOffset.UtcNow;
        return cutoff > now ? now : cutoff;
    }

    public void SetRecordingPaused(bool paused)
    {
        var updatedSettings = _settings with
        {
            RecordingPaused = paused,
            RecordingResumeAfterUtc = _settings.RecordingPaused && !paused
                ? DateTimeOffset.UtcNow : _settings.RecordingResumeAfterUtc
        };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public void SetExcludedFolders(IEnumerable<string> folders)
    {
        var updatedSettings = _settings with { ExcludedFolders = ExcludedFolderPathRules.Normalize(folders) };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public void SetFolderGrouping(bool enabled)
    {
        var updatedSettings = _settings with
        {
            FolderGroupingEnabled = enabled,
            ProjectGroupingEnabled = enabled ? false : _settings.ProjectGroupingEnabled,
            ApplicationGroupingEnabled = enabled ? false : _settings.ApplicationGroupingEnabled
        };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public bool AutoBackupEnabled => _settings.AutoBackupEnabled;
    public int AutoBackupRetention => Math.Clamp(_settings.AutoBackupRetention, 1, 30);

    public (bool Enabled, int Retention) GetAutoBackupSettings()
    {
        var settings = _settings;
        return (settings.AutoBackupEnabled, Math.Clamp(settings.AutoBackupRetention, 1, 30));
    }

    public void SetAutoBackup(bool enabled, int retention)
    {
        if (retention is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(retention));
        var updatedSettings = _settings with
        {
            AutoBackupEnabled = enabled,
            AutoBackupRetention = retention
        };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public bool AutoRetentionEnabled => GetAutoRetentionSettings().Enabled;
    public int AutoRetentionDays => NormalizeAutoRetentionDays(_settings.AutoRetentionDays);
    public int AutoRetentionMaxItems => NormalizeAutoRetentionItems(_settings.AutoRetentionMaxItems);

    public (bool Enabled, int Days, int MaxItems) GetAutoRetentionSettings()
    {
        var settings = _settings;
        var days = NormalizeAutoRetentionDays(settings.AutoRetentionDays);
        var maxItems = NormalizeAutoRetentionItems(settings.AutoRetentionMaxItems);
        return (settings.AutoRetentionEnabled && (days > 0 || maxItems > 0), days, maxItems);
    }

    public void SetAutoRetention(bool enabled, int days, int maxItems)
    {
        if (days is < 0 or > MaxAutoRetentionDays)
            throw new ArgumentOutOfRangeException(nameof(days));
        if (maxItems is < 0 or > MaxAutoRetentionItems)
            throw new ArgumentOutOfRangeException(nameof(maxItems));
        if (enabled && days == 0 && maxItems == 0)
            throw new ArgumentException(LocalizationManager.Instance.Translate(
                "자동 보존을 사용하려면 보존 기간 또는 최대 항목 수 중 하나를 선택해야 합니다."));
        var updatedSettings = _settings with
        {
            AutoRetentionEnabled = enabled,
            AutoRetentionDays = days,
            AutoRetentionMaxItems = maxItems
        };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    private static int NormalizeAutoRetentionDays(int value) =>
        Math.Clamp(value, 0, MaxAutoRetentionDays);

    private static int NormalizeAutoRetentionItems(int value) =>
        Math.Clamp(value, 0, MaxAutoRetentionItems);

    public void SetLanguage(string language)
    {
        var normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ko";
        var updatedSettings = _settings with { Language = normalized };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public void SetTheme(string theme)
    {
        var normalized = ThemeManager.Normalize(theme);
        var updatedSettings = _settings with { Theme = normalized };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public void SetDatabasePath(string databasePath)
    {
        var fullPath = Path.GetFullPath(databasePath);
        var updatedSettings = _settings with { DatabasePath = fullPath };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public void ExportSettings(string destinationPath)
    {
        var json = JsonSerializer.Serialize(_settings with { DatabasePath = null }, SettingsJsonOptions);
        WriteAtomically(Path.GetFullPath(destinationPath), json);
    }

    public void ImportSettings(string sourcePath)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                LocalizationManager.Instance.Translate("설정 파일을 찾을 수 없습니다."), fullPath);
        }
        var imported = LoadSettingsFile(fullPath);
        var updated = imported with { DatabasePath = _settings.DatabasePath };
        Save(updated);
        _settings = updated;
    }

    public IReadOnlyList<SavedSearch> SavedSearches => _settings.SavedSearches;

    public IReadOnlyList<string> RecentSearches => _settings.RecentSearches.ToArray();

    public WindowPlacement? GetWindowPlacement()
    {
        var settings = _settings;
        if (settings.WindowLeft is not { } left ||
            settings.WindowTop is not { } top ||
            settings.WindowWidth is not { } width ||
            settings.WindowHeight is not { } height ||
            !double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0 || height <= 0)
        {
            return null;
        }
        return new WindowPlacement(left, top, width, height, settings.WindowMaximized);
    }

    public void SetWindowPlacement(WindowPlacement placement)
    {
        if (!double.IsFinite(placement.Left) || !double.IsFinite(placement.Top) ||
            !double.IsFinite(placement.Width) || !double.IsFinite(placement.Height) ||
            placement.Width <= 0 || placement.Height <= 0)
        {
            return;
        }
        var settings = _settings;
        if (settings.WindowLeft == placement.Left && settings.WindowTop == placement.Top &&
            settings.WindowWidth == placement.Width && settings.WindowHeight == placement.Height &&
            settings.WindowMaximized == placement.Maximized)
        {
            return;
        }
        var updatedSettings = settings with
        {
            WindowLeft = placement.Left,
            WindowTop = placement.Top,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMaximized = placement.Maximized
        };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    public bool AddRecentSearch(string? query)
    {
        var normalized = NormalizeRecentSearch(query);
        if (normalized is null)
        {
            return false;
        }
        var recent = new List<string> { normalized };
        recent.AddRange(_settings.RecentSearches.Where(existing =>
            !string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)));
        if (recent.Count > MaxRecentSearches)
        {
            recent.RemoveRange(MaxRecentSearches, recent.Count - MaxRecentSearches);
        }
        if (recent.SequenceEqual(_settings.RecentSearches, StringComparer.Ordinal))
        {
            return false;
        }
        var updatedSettings = _settings with { RecentSearches = recent.ToArray() };
        Save(updatedSettings);
        _settings = updatedSettings;
        return true;
    }

    public bool RemoveRecentSearch(string? query)
    {
        var normalized = NormalizeRecentSearch(query);
        if (normalized is null)
        {
            return false;
        }
        var recent = _settings.RecentSearches;
        var index = Array.FindIndex(recent, existing =>
            string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }
        var updatedSettings = _settings with
        {
            RecentSearches = recent.Where((_, itemIndex) => itemIndex != index).ToArray()
        };
        Save(updatedSettings);
        _settings = updatedSettings;
        return true;
    }

    public bool ClearRecentSearches()
    {
        if (_settings.RecentSearches.Length == 0)
        {
            return false;
        }
        var updatedSettings = _settings with { RecentSearches = [] };
        Save(updatedSettings);
        _settings = updatedSettings;
        return true;
    }

    private static string? NormalizeRecentSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }
        var normalized = string.Join(' ',
            query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length == 0 || normalized.Length > MaxRecentSearchLength)
        {
            return null;
        }
        return normalized;
    }

    private static string[] NormalizeRecentSearches(IEnumerable<string>? queries)
    {
        var result = new List<string>();
        if (queries is null)
        {
            return [];
        }
        foreach (var query in queries)
        {
            var normalized = NormalizeRecentSearch(query);
            if (normalized is null ||
                result.Any(existing => string.Equals(existing, normalized,
                    StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            result.Add(normalized);
            if (result.Count >= MaxRecentSearches)
            {
                break;
            }
        }
        return result.ToArray();
    }

    private static List<SavedSearch> NormalizeSavedSearches(IEnumerable<SavedSearch?>? searches)
    {
        var result = new List<SavedSearch>();
        if (searches is null)
        {
            return result;
        }
        foreach (var search in searches)
        {
            if (search is null || search.Id == Guid.Empty)
            {
                continue;
            }
            var name = search.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxSavedSearchNameLength)
            {
                continue;
            }
            if (result.Any(existing => existing.Id == search.Id ||
                    string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var specificDate = search.IsSpecificDate &&
                               search.SpecificDate is { } date &&
                               HistoryDateRangeFactory.IsSafeCalendarDate(date)
                ? date.Date
                : (DateTime?)null;
            var calendarDayCount = search.IsSpecificDate
                ? null
                : NormalizeSavedSearchCalendarDayCount(search.CalendarDayCount);
            result.Add(search with
            {
                Name = name,
                SearchText = search.SearchText ?? string.Empty,
                Extension = search.Extension ?? string.Empty,
                Folder = NormalizeSavedSearchFolder(search.Folder),
                CalendarDayCount = calendarDayCount,
                SpecificDate = specificDate,
                ApplicationName = search.NoApplication
                    ? string.Empty
                    : search.ApplicationName ?? string.Empty
            });
            if (result.Count >= MaxSavedSearches)
            {
                break;
            }
        }
        return result;
    }

    private static string? NormalizeDatabasePathForLoad(string? databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            return null;
        }
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(databasePath.Trim());
            if (expanded.IndexOf('\0') >= 0)
            {
                return null;
            }
            var fullPath = Path.GetFullPath(expanded);
            return fullPath.IndexOf('\0') >= 0 ? null : fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                       PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static int? NormalizeSavedSearchCalendarDayCount(int? calendarDayCount) =>
        calendarDayCount is 1 or 7 or 30 or 365 ? calendarDayCount : null;

    private static string NormalizeSavedSearchFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return string.Empty;
        }
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(folder.Trim());
            if (!Path.IsPathFullyQualified(expanded))
            {
                return string.Empty;
            }
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                       PathTooLongException or System.Security.SecurityException)
        {
            return string.Empty;
        }
    }

    private static string[] NormalizeExcludedFoldersForLoad(IEnumerable<string?>? folders)
    {
        var result = new List<string>();
        if (folders is null)
        {
            return [];
        }
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }
            try
            {
                var normalized = ExcludedFolderPathRules.Normalize([folder])[0];
                if (result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
                result.Add(normalized);
                if (result.Count >= 50)
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                           PathTooLongException)
            {
            }
        }
        return result.ToArray();
    }

    private static ProjectDefinition[] NormalizeProjectsForLoad(
        IEnumerable<ProjectDefinition?>? projects)
    {
        var result = new List<ProjectDefinition>();
        if (projects is null)
        {
            return [];
        }
        foreach (var project in projects)
        {
            if (project is null || project.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(project.Name))
            {
                continue;
            }
            var name = project.Name.Trim();
            if (name.Length > 64 || string.IsNullOrWhiteSpace(project.Folder))
            {
                continue;
            }
            string folder;
            try
            {
                folder = ExcludedFolderPathRules.Normalize([project.Folder])[0];
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or
                                           PathTooLongException)
            {
                continue;
            }
            if (result.Any(existing => existing.Id == project.Id ||
                    string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(existing.Folder, folder, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            result.Add(project with { Name = name, Folder = folder });
            if (result.Count >= 30)
            {
                break;
            }
        }
        return result.ToArray();
    }

    private static string ValidateSavedSearchName(SavedSearch savedSearch)
    {
        ArgumentNullException.ThrowIfNull(savedSearch);
        var name = savedSearch.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("저장 검색 이름을 입력해야 합니다."), nameof(savedSearch));
        }
        if (name.Length > MaxSavedSearchNameLength)
        {
            throw new ArgumentException(LocalizationManager.Instance.Format(
                "저장 검색 이름은 {0}자 이하여야 합니다.",
                "Saved search names can have up to {0} characters.",
                MaxSavedSearchNameLength), nameof(savedSearch));
        }
        return name;
    }

    public bool AddSavedSearch(SavedSearch savedSearch)
    {
        var name = ValidateSavedSearchName(savedSearch);

        var searches = _settings.SavedSearches.ToList();
        if (searches.Any(existing => string.Equals(existing.Name?.Trim(), name,
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                LocalizationManager.Instance.Translate("같은 이름의 저장 검색이 이미 있습니다."),
                nameof(savedSearch));
        }
        if (searches.Count >= MaxSavedSearches)
        {
            return false;
        }

        searches.Add(savedSearch with { Name = name });
        var updatedSettings = _settings with { SavedSearches = searches };
        Save(updatedSettings);
        _settings = updatedSettings;
        return true;
    }

    public SavedSearch? UpdateSavedSearchByName(SavedSearch savedSearch)
    {
        var name = ValidateSavedSearchName(savedSearch);
        var searches = _settings.SavedSearches.ToList();
        var index = searches.FindIndex(existing =>
            string.Equals(existing.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return null;
        }

        var updated = savedSearch with { Id = searches[index].Id, Name = name };
        searches[index] = updated;
        var updatedSettings = _settings with { SavedSearches = searches };
        Save(updatedSettings);
        _settings = updatedSettings;
        return updated;
    }

    public void RemoveSavedSearch(Guid id)
    {
        var searches = _settings.SavedSearches.Where(search => search.Id != id).ToList();
        if (searches.Count == _settings.SavedSearches.Count)
        {
            return;
        }

        var updatedSettings = _settings with { SavedSearches = searches };
        Save(updatedSettings);
        _settings = updatedSettings;
    }

    private AppSettings Load()
    {
        try
        {
            return LoadSettingsFile(_settingsPath);
        }
        catch (FileNotFoundException)
        {
            return new AppSettings(null);
        }
        catch (DirectoryNotFoundException)
        {
            return new AppSettings(null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            return RecoverCorruptSettings();
        }
    }

    private AppSettings RecoverCorruptSettings()
    {
        RecoveredSettingsBackupPath = TryPreserveCorruptSettingsFile();
        RecoveredFromCorruptSettings = true;
        return new AppSettings(null);
    }

    private string? TryPreserveCorruptSettingsFile()
    {
        try
        {
            var directory = Path.GetDirectoryName(_settingsPath);
            var fileName = Path.GetFileName(_settingsPath);
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
            {
                return null;
            }

            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff",
                System.Globalization.CultureInfo.InvariantCulture);
            var candidate = Path.Combine(directory, $"{fileName}.corrupt-{timestamp}");
            for (var suffix = 1; File.Exists(candidate); suffix++)
            {
                candidate = Path.Combine(directory, $"{fileName}.corrupt-{timestamp}-{suffix:D3}");
            }
            File.Move(_settingsPath, candidate);
            PruneCorruptSettingsBackups(directory, fileName);
            return candidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static void PruneCorruptSettingsBackups(string directory, string fileName)
    {
        try
        {
            var prefix = $"{fileName}.corrupt-";
            var backups = Directory.EnumerateFiles(directory, prefix + "*")
                .Where(path =>
                    string.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray();
            foreach (var backup in backups.Skip(MaxCorruptSettingsBackups))
            {
                try
                {
                    File.Delete(backup);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       NotSupportedException or ArgumentException)
        {
        }
    }

    private static AppSettings LoadSettingsFile(string path)
    {
        var fileInfo = new FileInfo(path);
        if (fileInfo.Exists && fileInfo.Length > MaxSettingsFileBytes)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("설정 파일이 너무 큽니다."));
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var settings = JsonSerializer.Deserialize<AppSettings>(stream, SettingsJsonOptions)
                       ?? throw new InvalidDataException(
                           LocalizationManager.Instance.Translate("설정 파일이 비어 있거나 유효하지 않습니다."));
        try
        {
            var projectGrouping = settings.ProjectGroupingEnabled;
            var folderGrouping = !projectGrouping && settings.FolderGroupingEnabled;
            var applicationGrouping = !projectGrouping && !folderGrouping &&
                                      settings.ApplicationGroupingEnabled;
            var autoRetentionDays = NormalizeAutoRetentionDays(settings.AutoRetentionDays);
            var autoRetentionMaxItems = NormalizeAutoRetentionItems(settings.AutoRetentionMaxItems);
            return settings with
            {
                DatabasePath = NormalizeDatabasePathForLoad(settings.DatabasePath),
                SavedSearches = NormalizeSavedSearches(settings.SavedSearches),
                RecentSearches = NormalizeRecentSearches(settings.RecentSearches),
                ExcludedFolders = NormalizeExcludedFoldersForLoad(settings.ExcludedFolders),
                Projects = NormalizeProjectsForLoad(settings.Projects),
                ProjectGroupingEnabled = projectGrouping,
                FolderGroupingEnabled = folderGrouping,
                ApplicationGroupingEnabled = applicationGrouping,
                Language = string.Equals(settings.Language, "en", StringComparison.OrdinalIgnoreCase)
                    ? "en"
                    : "ko",
                Theme = ThemeManager.Normalize(settings.Theme),
                RecordingResumeAfterUtc =
                    NormalizeRecordingResumeAfterUtc(settings.RecordingResumeAfterUtc),
                AutoBackupRetention = Math.Clamp(settings.AutoBackupRetention, 1, 30),
                AutoRetentionEnabled = settings.AutoRetentionEnabled &&
                                        (autoRetentionDays > 0 || autoRetentionMaxItems > 0),
                AutoRetentionDays = autoRetentionDays,
                AutoRetentionMaxItems = autoRetentionMaxItems
            };
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("설정 파일이 비어 있거나 유효하지 않습니다."), ex);
        }
    }

    private void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, SettingsJsonOptions);
        WriteAtomically(Path.GetFullPath(_settingsPath), json);
    }

    private static void WriteAtomically(string fullPath, string content)
    {
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var temporaryPath = fullPath + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of the temporary settings file.
            }
            throw;
        }
    }

    private sealed record AppSettings(string? DatabasePath)
    {
        public List<SavedSearch> SavedSearches { get; init; } = [];
        public string[] RecentSearches { get; init; } = [];
        public string Language { get; init; } = "ko";
        public string Theme { get; init; } = ThemeManager.Dark;
        public bool AutoBackupEnabled { get; init; }
        public int AutoBackupRetention { get; init; } = 7;
        public bool AutoRetentionEnabled { get; init; }
        public int AutoRetentionDays { get; init; }
        public int AutoRetentionMaxItems { get; init; }
        public bool FolderGroupingEnabled { get; init; }
        public bool ProjectGroupingEnabled { get; init; }
        public bool ApplicationGroupingEnabled { get; init; }
        public ProjectDefinition[] Projects { get; init; } = [];
        public bool RecordingPaused { get; init; }
        public DateTimeOffset? RecordingResumeAfterUtc { get; init; }
        public string[] ExcludedFolders { get; init; } = [];
        public double? WindowLeft { get; init; }
        public double? WindowTop { get; init; }
        public double? WindowWidth { get; init; }
        public double? WindowHeight { get; init; }
        public bool WindowMaximized { get; init; }
    }
}
