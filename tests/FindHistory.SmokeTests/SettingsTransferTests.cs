using System.Text.Json;
using FindHistory.Models;
using FindHistory.Services;

internal static class SettingsTransferTests
{
    public static Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "settings-transfer");
        Directory.CreateDirectory(root);
        var sourcePath = Path.Combine(root, "source-settings.json");
        var source = new AppSettingsService(sourcePath);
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
                  service.RecentSearches.SequenceEqual(["monthly report"]),
                "Imported settings were not applied, persisted, or preserved the target database path.");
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
        Check(missing, "Missing settings file was not rejected.");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
