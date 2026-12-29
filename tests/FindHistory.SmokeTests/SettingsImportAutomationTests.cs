using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class SettingsImportAutomationTests
{
    public static async Task RunAsync(string testRoot)
    {
        var previousLanguage = LocalizationManager.Instance.Language;
        var previousTheme = ThemeManager.CurrentTheme;
        var root = Path.Combine(testRoot, "settings-import-automation");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        try
        {
            var settings = new AppSettingsService(Path.Combine(root, "target-settings.json"));
            settings.SetRecordingPaused(true);
            var log = new AppLogService(Path.Combine(root, "logs"));
            var backupDirectory = Path.Combine(root, "backups");
            var backupNow = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.FromHours(9));
            var retentionNow = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(9));
            await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
            await database.InitializeAsync();
            await database.UpsertManyAsync(
            [
                new RecentItemCandidate(
                    Path.Combine(root, "old.txt"), "old.txt", "TXT", "파일",
                    Path.Combine(root, "old.lnk"), new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), true),
                new RecentItemCandidate(
                    Path.Combine(root, "recent.txt"), "recent.txt", "TXT", "파일",
                    Path.Combine(root, "recent.lnk"), retentionNow, true)
            ]);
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

            var source = new AppSettingsService(Path.Combine(root, "source-settings.json"));
            source.SetAutoBackup(true, 2);
            source.SetAutoRetention(true, 30, 0);
            var exportPath = Path.Combine(root, "settings.fhsettings");
            source.ExportSettings(exportPath);

            Check(!vm.AutoBackupEnabled && !vm.AutoRetentionEnabled,
                "Target settings fixture unexpectedly enabled automation.");
            Check(await vm.ImportSettingsAsync(exportPath) &&
                  vm.AutoBackupEnabled && vm.AutoRetentionEnabled,
                "Automatic backup or retention settings were not imported.");
            await WaitUntilAsync(() =>
                autoBackup.GetStatus().LastCheckSucceeded == true &&
                autoRetention.GetStatus().LastCheckSucceeded == true &&
                Directory.Exists(backupDirectory) &&
                Directory.GetFiles(backupDirectory, "*.fhbackup").Length == 1);
            Check(await database.SearchAsync("old.txt", null) is { Count: 0 } &&
                  await database.SearchAsync("recent.txt", null) is { Count: 1 } &&
                  autoBackup.GetStatus().BackupCount == 1 &&
                  autoRetention.GetStatus().LastDeletedItems == 1 &&
                  vm.AutoBackupStatusText.StartsWith("최근 자동 백업: ", StringComparison.Ordinal) &&
                  vm.AutoRetentionStatusText.StartsWith("마지막 정리: ", StringComparison.Ordinal),
                "Imported automation settings did not run immediate backup and retention checks.");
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
                throw new TimeoutException("Imported automation checks did not finish in time.");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
