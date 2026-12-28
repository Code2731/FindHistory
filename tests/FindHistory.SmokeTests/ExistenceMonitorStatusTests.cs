using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class ExistenceMonitorStatusTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "existence-monitor-status");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var log = new AppLogService(Path.Combine(root, "logs"));
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        await database.UpsertAsync(new RecentItemCandidate(
            Path.Combine(root, "missing.txt"), "missing.txt", "TXT", "파일",
            Path.Combine(root, "missing.lnk"), DateTimeOffset.UtcNow, true));

        var historyEvents = 0;
        await using var monitor = new FileExistenceMonitor(database, log);
        monitor.HistoryChanged += (_, _) => Interlocked.Increment(ref historyEvents);
        Check(!monitor.GetStatus().Started && monitor.GetStatus().LastCheckSucceeded is null,
            "Existence monitor status was not empty before start.");
        monitor.Start();
        await WaitUntilAsync(() =>
            monitor.GetStatus().LastCheckSucceeded == true &&
            Volatile.Read(ref historyEvents) >= 1);
        var status = monitor.GetStatus();
        Check(status.Started && status.LastCheckedItems == 1 && status.LastChangedItems == 1 &&
              status.LastFailureType is null && status.LastCheckUtc is not null &&
              (await database.SearchAsync("missing.txt", null)).Single().Exists == false,
            "Existence monitor did not record or apply its first batch.");

        await using var recentItemsMonitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recent, log, settings);
        using var vm = new MainViewModel(
            database, recentItemsMonitor, new AutoStartService(), settings, log,
            existenceMonitor: monitor);
        var report = await vm.BuildDiagnosticsReportAsync();
        Check(report.Contains("[파일 존재 상태]", StringComparison.Ordinal) &&
              report.Contains("마지막 확인 항목 수: 1", StringComparison.Ordinal) &&
              report.Contains("마지막 변경 항목 수: 1", StringComparison.Ordinal) &&
              report.Contains("마지막 오류: 없음", StringComparison.Ordinal),
            "Korean diagnostics report omitted file availability status.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            var englishReport = await vm.BuildDiagnosticsReportAsync();
            Check(englishReport.Contains("[File availability]", StringComparison.Ordinal) &&
                  englishReport.Contains("Last checked item count: 1", StringComparison.Ordinal) &&
                  englishReport.Contains("Last changed item count: 1", StringComparison.Ordinal) &&
                  englishReport.Contains("Last error: None", StringComparison.Ordinal),
                "English diagnostics report omitted file availability status.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }

        var failureDatabase = new RecentDatabase(Path.Combine(root, "failure.db"));
        await failureDatabase.InitializeAsync();
        await failureDatabase.DisposeAsync();
        await using var failureMonitor = new FileExistenceMonitor(failureDatabase, log);
        failureMonitor.Start();
        await WaitUntilAsync(() => failureMonitor.GetStatus().LastCheckSucceeded == false);
        var failureStatus = failureMonitor.GetStatus();
        Check(!string.IsNullOrWhiteSpace(failureStatus.LastFailureType) &&
              failureStatus.LastChangedItems == 0,
            "Existence monitor failure status was not recorded.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Existence monitor status update timed out.");
            }
            await Task.Delay(20);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
