using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class DatabaseChangeAutomationTests
{
    public static async Task RunAsync(string testRoot)
    {
        var previousLanguage = LocalizationManager.Instance.Language;
        var previousTheme = ThemeManager.CurrentTheme;
        var root = Path.Combine(testRoot, "database-change-automation");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        try
        {
            var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
            settings.SetRecordingPaused(true);
            var firstDatabasePath = Path.Combine(root, "first.db");
            var secondDatabasePath = Path.Combine(root, "second.db");
            settings.SetDatabasePath(firstDatabasePath);
            settings.SetAutoBackup(true, 2);
            settings.SetAutoRetention(true, 30, 0);
            var backupDirectory = Path.Combine(root, "backups");
            var backupNow = new DateTimeOffset(2026, 12, 30, 11, 0, 0, TimeSpan.FromHours(9));
            var retentionNow = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.FromHours(9));
            var log = new AppLogService(Path.Combine(root, "logs"));
            await using var database = new RecentDatabase(firstDatabasePath);
            await database.InitializeAsync();
            await using (var secondDatabase = new RecentDatabase(secondDatabasePath))
            {
                await secondDatabase.InitializeAsync();
                await secondDatabase.UpsertManyAsync(
                [
                    new RecentItemCandidate(
                        Path.Combine(root, "old.txt"), "old.txt", "TXT", "파일",
                        Path.Combine(root, "old.lnk"),
                        new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), true),
                    new RecentItemCandidate(
                        Path.Combine(root, "recent.txt"), "recent.txt", "TXT", "파일",
                        Path.Combine(root, "recent.lnk"), retentionNow, true)
                ]);
            }
            await using var autoBackup = new AutoBackupService(
                database, settings, log, backupDirectory, () => backupNow);
            await using var autoRetention = new AutoRetentionService(
                database, settings, log, () => retentionNow);
            await using var monitor = new RecentItemsMonitor(
                database, new ShortcutResolver(), recent, log, settings);
            using var vm = new MainViewModel(
                database, monitor, new AutoStartService(), settings, log, autoRetention,
                autoBackup: autoBackup);
            await vm.InitializeAsync();

            Check(await vm.UseDatabaseAsync(secondDatabasePath),
                "Database switch failed.");
            await WaitUntilAsync(() =>
                autoBackup.GetStatus().LastCheckSucceeded == true &&
                autoRetention.GetStatus().LastCheckSucceeded == true &&
                Directory.Exists(backupDirectory) &&
                Directory.GetFiles(backupDirectory, "*.fhbackup").Length == 1);
            Check(settings.DatabasePath.Equals(secondDatabasePath, StringComparison.OrdinalIgnoreCase) &&
                  await database.SearchAsync("old.txt", null) is { Count: 0 } &&
                  await database.SearchAsync("recent.txt", null) is { Count: 1 } &&
                  autoBackup.GetStatus().BackupCount == 1 &&
                  autoRetention.GetStatus().LastDeletedItems == 1,
                "Switching databases did not run immediate backup and retention checks on the new database.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
            ThemeManager.Apply(previousTheme);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Database-change automation checks did not finish in time.");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
