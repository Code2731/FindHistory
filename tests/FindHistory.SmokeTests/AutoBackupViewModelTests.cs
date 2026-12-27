using FindHistory.Localization;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class AutoBackupViewModelTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "auto-backup-vm");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var log = new AppLogService(Path.Combine(root, "logs"));
        var backupDirectory = Path.Combine(root, "auto-backups");
        var now = new DateTimeOffset(2026, 12, 25, 9, 30, 0, TimeSpan.FromHours(9));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        await using var autoBackup = new AutoBackupService(
            database, settings, log, backupDirectory, () => now);
        await using var monitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recent, log, settings);
        using var vm = new MainViewModel(
            database, monitor, new AutoStartService(), settings, log,
            autoBackup: autoBackup);

        Check(vm.AutoBackupStatusText == "자동 백업이 꺼져 있습니다.",
            "Disabled automatic backup status was not shown.");
        vm.AutoBackupRetention = 2;
        Check(vm.AutoBackupStatusText == "자동 백업이 꺼져 있습니다.",
            "Changing retention while disabled started a backup or changed status.");

        var statusEvents = 0;
        autoBackup.StatusChanged += (_, _) => statusEvents++;
        vm.AutoBackupEnabled = true;
        await WaitUntilAsync(() =>
            autoBackup.GetStatus().LastCheckSucceeded == true &&
            statusEvents >= 1 &&
            Directory.Exists(backupDirectory) &&
            Directory.GetFiles(backupDirectory, "*.fhbackup").Length == 1);
        var successTime = now.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        Check(statusEvents == 1 && autoBackup.GetStatus().BackupCount == 1 &&
              vm.AutoBackupStatusText == $"최근 자동 백업: {successTime} · 관리 백업 1개",
            "Enabling automatic backup did not check immediately or expose its status.");
        var report = await vm.BuildDiagnosticsReportAsync();
        Check(report.Contains("자동 백업: 사용", StringComparison.Ordinal) &&
              report.Contains($"최근 자동 백업: {now.ToLocalTime():yyyy-MM-dd HH:mm:ss}", StringComparison.Ordinal) &&
              report.Contains("관리 자동 백업 수: 1 개", StringComparison.Ordinal) &&
              report.Contains("마지막 자동 백업 확인: ", StringComparison.Ordinal),
            "Diagnostics report omitted automatic backup status.");
        Check(report.Contains("자동 백업 오류", StringComparison.Ordinal) == false,
            "Successful automatic backup report showed a failure row.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(vm.AutoBackupStatusText ==
                  $"Latest automatic backup: {successTime} · Managed backups: 1",
                "Automatic backup status was not localized.");

            now = now.AddDays(1);
            Directory.Move(backupDirectory, backupDirectory + "-moved");
            await File.WriteAllTextAsync(backupDirectory, "blocked");
            var failed = false;
            try
            {
                await autoBackup.CheckAsync();
            }
            catch (IOException)
            {
                failed = true;
            }
            Check(failed, "Automatic backup failure fixture did not fail.");
            var failureStatus = autoBackup.GetStatus();
            Check(statusEvents == 2 && failureStatus.BackupCount == 1 &&
                  failureStatus.LastCheckSucceeded == false &&
                  failureStatus.LastBackupUtc == now.AddDays(-1) &&
                  vm.AutoBackupStatusText.StartsWith("Last check failed: ", StringComparison.Ordinal) &&
                  vm.AutoBackupStatusText.Contains("Latest automatic backup: ", StringComparison.Ordinal) &&
                  vm.AutoBackupStatusText.Contains("Managed backups: 1", StringComparison.Ordinal),
                "Automatic backup failure status or retained backup details were incorrect.");
            var failureReport = await vm.BuildDiagnosticsReportAsync();
            Check(failureReport.Contains(
                      $"Last automatic backup error: {failureStatus.LastFailureType}", StringComparison.Ordinal) &&
                  failureReport.Contains("Automatic backup: Enabled", StringComparison.Ordinal) &&
                  failureReport.Contains("Managed automatic backups: 1", StringComparison.Ordinal),
                "Diagnostics report omitted automatic backup failure details.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Automatic backup check after enabling timed out.");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
