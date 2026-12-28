using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class AutoRetentionStatusTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "auto-retention-status");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var log = new AppLogService(Path.Combine(root, "logs"));
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(9));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        await database.UpsertManyAsync(
        [
            new RecentItemCandidate(
                Path.Combine(root, "old.txt"), "old.txt", "TXT", "파일",
                Path.Combine(root, "old.lnk"), new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), true),
            new RecentItemCandidate(
                Path.Combine(root, "recent.txt"), "recent.txt", "TXT", "파일",
                Path.Combine(root, "recent.lnk"), now, true)
        ]);
        await using var retention = new AutoRetentionService(
            database, settings, log, () => now);
        await using var monitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recent, log, settings);
        using var vm = new MainViewModel(
            database, monitor, new AutoStartService(), settings, log, retention);

        Check(vm.AutoRetentionStatusText == "자동 보존이 꺼져 있습니다.",
            "Disabled automatic retention status was not shown.");
        vm.AutoRetentionDays = 30;
        Check(vm.AutoRetentionStatusText == "자동 보존이 꺼져 있습니다.",
            "Changing retention days while disabled started a cleanup.");

        var statusEvents = 0;
        retention.StatusChanged += (_, _) => statusEvents++;
        vm.AutoRetentionEnabled = true;
        await WaitUntilAsync(() =>
            retention.GetStatus().LastCheckSucceeded == true &&
            statusEvents >= 1);
        var status = retention.GetStatus();
        Check(status.Enabled && status.Days == 30 && status.LastDeletedItems == 1 &&
              status.LastDeletedEvents == 1 && status.LastCheckUtc == now &&
              vm.AutoRetentionStatusText.StartsWith("마지막 정리: ", StringComparison.Ordinal) &&
              vm.AutoRetentionStatusText.Contains("항목 1개", StringComparison.Ordinal) &&
              (await database.SearchAsync("old.txt", null)).Count == 0 &&
              (await database.SearchAsync("recent.txt", null)).Count == 1,
            "Enabling automatic retention did not run immediately or expose its cleanup status.");
        var report = await vm.BuildDiagnosticsReportAsync();
        Check(report.Contains("자동 보존: 사용", StringComparison.Ordinal) &&
              report.Contains("마지막 자동 보존 확인: ", StringComparison.Ordinal) &&
              report.Contains("마지막 자동 보존 삭제: 항목 1개 · 이벤트 1개", StringComparison.Ordinal) &&
              !report.Contains("마지막 자동 보존 오류", StringComparison.Ordinal),
            "Diagnostics report omitted automatic retention status.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(vm.AutoRetentionStatusText.StartsWith("Last cleanup: ", StringComparison.Ordinal) &&
                  vm.AutoRetentionStatusText.Contains("1 items and 1 events removed",
                      StringComparison.Ordinal),
                "Automatic retention status was not localized.");
            var englishReport = await vm.BuildDiagnosticsReportAsync();
            Check(englishReport.Contains("Automatic retention: Enabled", StringComparison.Ordinal) &&
                  englishReport.Contains("Last automatic retention removal: 1 items · 1 events",
                      StringComparison.Ordinal),
                "Localized diagnostics report omitted automatic retention details.");

            await database.DisposeAsync();
            var failed = false;
            try
            {
                await retention.CheckAsync();
            }
            catch (Exception)
            {
                failed = true;
            }
            Check(failed, "Automatic retention failure fixture did not fail.");
            var failureStatus = retention.GetStatus();
            Check(statusEvents == 2 && failureStatus.LastCheckSucceeded == false &&
                  !string.IsNullOrWhiteSpace(failureStatus.LastFailureType) &&
                  failureStatus.LastDeletedItems == 1 &&
                  vm.AutoRetentionStatusText.StartsWith("Last check failed: ", StringComparison.Ordinal),
                "Automatic retention failure status was not recorded or retained prior cleanup details.");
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
                throw new TimeoutException("Automatic retention check after enabling timed out.");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
