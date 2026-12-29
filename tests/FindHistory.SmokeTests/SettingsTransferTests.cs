using System.Text.Json;
using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class SettingsTransferTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "settings-transfer");
        Directory.CreateDirectory(root);
        var sourcePath = Path.Combine(root, "source-settings.json");
        var source = new AppSettingsService(sourcePath);
        Check(source.SettingsDirectory == root,
            "Settings directory was not derived from the settings file path.");
        source.SetDatabasePath(Path.Combine(root, "source.db"));
        source.SetLanguage("en");
        source.SetTheme("light");
        source.SetRecordingPaused(true);
        source.SetAutoBackup(true, 5);
        source.SetAutoRetention(true, 30, 100);
        source.AddSavedSearch(new SavedSearch(Guid.NewGuid(), "Monthly PDFs", "report", "pdf",
            true, root, 30, null, false, CollectionSource.OpenSave, "Sample App", false));
        source.SaveProject(new ProjectDefinition(Guid.NewGuid(), "Sample Project", root));
        source.AddRecentSearch("monthly report");
        source.SetProjectGrouping(true);
        source.SetWindowPlacement(new WindowPlacement(120, 80, 1100, 700, true));

        var exportPath = Path.Combine(root, "exported.fhsettings");
        source.ExportSettings(exportPath);
        var exportedJson = File.ReadAllText(exportPath);
        Check(!exportedJson.Contains("source.db", StringComparison.OrdinalIgnoreCase) &&
              exportedJson.Contains("\"DatabasePath\": null", StringComparison.Ordinal),
            "Exported settings leaked the database path or omitted null DatabasePath.");

        var targetPath = Path.Combine(root, "target-settings.json");
        var targetDatabase = Path.Combine(root, "target.db");
        var target = new AppSettingsService(targetPath);
        target.SetDatabasePath(targetDatabase);
        target.ImportSettings(exportPath);
        var reloaded = new AppSettingsService(targetPath);
        foreach (var service in new[] { target, reloaded })
        {
            Check(service.DatabasePath == targetDatabase &&
                  service.Language == "en" && service.Theme == "light" &&
                  service.RecordingPaused && service.AutoBackupEnabled &&
                  service.GetAutoBackupSettings().Retention == 5 &&
                  service.AutoRetentionEnabled &&
                  service.GetAutoRetentionSettings().Days == 30 &&
                  service.GetAutoRetentionSettings().MaxItems == 100 &&
                  service.ProjectGroupingEnabled &&
                  service.SavedSearches.Count == 1 &&
                  service.SavedSearches[0].Name == "Monthly PDFs" &&
                  service.Projects.Count == 1 &&
                  service.Projects[0].Name == "Sample Project" &&
                  service.RecentSearches.SequenceEqual(["monthly report"]) &&
                  service.GetWindowPlacement() ==
                  new WindowPlacement(120, 80, 1100, 700, true),
                "Imported settings were not applied, persisted, or preserved the target database path.");
        }

        var previousLanguage = LocalizationManager.Instance.Language;
        var previousTheme = ThemeManager.CurrentTheme;
        try
        {
            var vmRoot = Path.Combine(root, "vm");
            var vmSettings = new AppSettingsService(Path.Combine(vmRoot, "settings.json"));
            var vmDatabasePath = Path.Combine(vmRoot, "history.db");
            var vmRecent = Path.Combine(vmRoot, "recent");
            Directory.CreateDirectory(vmRecent);
            await using var database = new RecentDatabase(vmDatabasePath);
            await database.InitializeAsync();
            var vmLog = new AppLogService(Path.Combine(vmRoot, "logs"));
            await using var monitor = new RecentItemsMonitor(database, new ShortcutResolver(), vmRecent, vmLog, vmSettings);
            using var vm = new MainViewModel(database, monitor, new AutoStartService(), vmSettings, vmLog);
            var importedPlacements = new List<WindowPlacement>();
            vm.WindowPlacementImported += (_, _) => importedPlacements.Add(vm.ImportedWindowPlacement!);
            await vm.InitializeAsync();
            Check(vm.SelectedLanguage == "ko" && vm.SelectedTheme == "dark" &&
                  !vm.IsRecordingPaused && vm.SavedSearches.Count == 0,
                "Target screen model did not start with its initial settings.");
            Check(await vm.ImportSettingsAsync(exportPath),
                "Settings import command failed.");
            var expectedImportedPlacement = new WindowPlacement(120, 80, 1100, 700, true);
            Check(vm.ImportedWindowPlacement == expectedImportedPlacement &&
                  importedPlacements.SequenceEqual([expectedImportedPlacement]),
                "Imported window placement was not exposed for live application.");
            Check(vm.SelectedLanguage == "en" && vm.SelectedTheme == "light" &&
                  LocalizationManager.Instance.Language == "en" &&
                  ThemeManager.CurrentTheme == "light" &&
                  vm.SavedSearches.Count == 1 && vm.SavedSearches[0].Name == "Monthly PDFs" &&
                  vm.Projects.Count == 1 && vm.Projects[0].Name == "Sample Project" &&
                  vm.ProjectGroupingEnabled && !vm.FolderGroupingEnabled &&
                  !vm.ApplicationGroupingEnabled &&
                  vm.AutoBackupEnabled && vm.AutoBackupRetention == 5 &&
                  vm.AutoRetentionEnabled && vm.AutoRetentionDays == 30 &&
                  vm.AutoRetentionMaxItems == 100 &&
                  vm.IsRecordingPaused && monitor.IsRecordingPaused &&
                  vm.SearchSuggestions.SequenceEqual(["monthly report"]) &&
                  database.DatabasePath == vmDatabasePath &&
                  vm.StatusText == "Settings imported and applied.",
                "Imported settings were not applied live to the screen model or monitor.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
            ThemeManager.Apply(previousTheme);
        }

        var invalidPath = Path.Combine(root, "invalid-settings.json");
        File.WriteAllText(invalidPath, "{ not valid json");
        var invalid = false;
        try
        {
            target.ImportSettings(invalidPath);
        }
        catch (JsonException)
        {
            invalid = true;
        }
        Check(invalid && target.Language == "en" && target.DatabasePath == targetDatabase,
            "Invalid settings import did not throw or changed existing settings.");
        var missing = false;
        try
        {
            target.ImportSettings(Path.Combine(root, "missing-settings.json"));
        }
        catch (FileNotFoundException)
        {
            missing = true;
        }
        var oversizedPath = Path.Combine(root, "oversized-settings.json");
        await File.WriteAllTextAsync(oversizedPath,
            new string(' ', checked((int)AppSettingsService.MaxSettingsFileBytes) + 1));
        var previousOversizedLanguage = LocalizationManager.Instance.Language;
        string? oversizedError = null;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            target.ImportSettings(oversizedPath);
        }
        catch (InvalidDataException ex)
        {
            oversizedError = ex.Message;
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousOversizedLanguage);
        }
        Check(oversizedError == "The settings file is too large." &&
              target.Language == "en" && target.DatabasePath == targetDatabase,
            "Oversized settings import was not rejected with a localized error.");
        Check(missing, "Missing settings file was not rejected.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
