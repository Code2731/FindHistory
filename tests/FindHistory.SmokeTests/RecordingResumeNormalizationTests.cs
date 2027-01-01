using System.Text.Json;
using FindHistory.Services;

internal static class RecordingResumeNormalizationTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "recording-resume-normalization");
        Directory.CreateDirectory(root);

        var futureCutoff = DateTimeOffset.UtcNow.AddYears(10);
        var settingsPath = Path.Combine(root, "future-resume-settings.json");
        await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(new
        {
            RecordingPaused = false,
            RecordingResumeAfterUtc = futureCutoff,
            Language = "en"
        }));
        var beforeLoad = DateTimeOffset.UtcNow;
        var loaded = new AppSettingsService(settingsPath);
        var afterLoad = DateTimeOffset.UtcNow;
        var loadedCutoff = loaded.GetRecordingConfiguration().ResumeAfterUtc;
        if (loadedCutoff is not { } normalizedCutoff)
        {
            throw new InvalidOperationException(
                "Future recording resume timestamp was cleared instead of clamped.");
        }
        Check(!loaded.RecoveredFromCorruptSettings &&
              loaded.Language == "en" &&
              normalizedCutoff >= beforeLoad && normalizedCutoff <= afterLoad &&
              normalizedCutoff < futureCutoff,
            "Future recording resume timestamp was not clamped to the current time on load.");

        var pastCutoff = DateTimeOffset.UtcNow.AddHours(-1);
        var pastSettingsPath = Path.Combine(root, "past-resume-settings.json");
        await File.WriteAllTextAsync(pastSettingsPath, JsonSerializer.Serialize(new
        {
            RecordingPaused = false,
            RecordingResumeAfterUtc = pastCutoff
        }));
        var pastLoaded = new AppSettingsService(pastSettingsPath);
        Check(pastLoaded.GetRecordingConfiguration().ResumeAfterUtc == pastCutoff,
            "A valid past recording resume timestamp was changed on load.");

        var importSettingsPath = Path.Combine(root, "import-settings.json");
        await File.WriteAllTextAsync(importSettingsPath, JsonSerializer.Serialize(new
        {
            RecordingResumeAfterUtc = futureCutoff,
            Language = "en"
        }));
        var importedSettingsPath = Path.Combine(root, "import-target-settings.json");
        var importTarget = new AppSettingsService(importedSettingsPath);
        var beforeImport = DateTimeOffset.UtcNow;
        importTarget.ImportSettings(importSettingsPath);
        var importedCutoff = importTarget.GetRecordingConfiguration().ResumeAfterUtc;
        Check(importTarget.Language == "en" &&
              importedCutoff is { } normalizedImportedCutoff &&
              normalizedImportedCutoff >= beforeImport &&
              normalizedImportedCutoff <= DateTimeOffset.UtcNow &&
              normalizedImportedCutoff < futureCutoff,
            "Future recording resume timestamp was not clamped when importing settings.");

        var recentDirectory = Path.Combine(root, "recent");
        Directory.CreateDirectory(recentDirectory);
        var shortcutPath = Path.Combine(recentDirectory, "after-future-cutoff.url");
        await File.WriteAllTextAsync(shortcutPath,
            "[InternetShortcut]\nURL=" + Path.Combine(root, "after-future-cutoff.txt") + "\n");
        File.SetLastWriteTimeUtc(shortcutPath, normalizedCutoff.UtcDateTime.AddSeconds(2));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        await using var monitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recentDirectory, log: null, settings: loaded,
            additionalSourceCollector: new FixedHistorySourceCollector([]));
        await monitor.StartAsync();
        Check((await database.SearchAsync("after-future-cutoff.txt", null)).Count == 1,
            "Normalized future resume timestamp still blocked new history collection.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
