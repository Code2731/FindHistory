using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class SelectionActionTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "selection-actions");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var settings = new AppSettingsService(Path.Combine(root, "settings.json"));
        settings.SetRecordingPaused(true);
        var logDirectory = Path.Combine(root, "logs");
        var log = new AppLogService(logDirectory);
        var targetPath = Path.Combine(root, "reports", "annual report.pdf");
        await using var database = new RecentDatabase(Path.Combine(root, "history.db"));
        await database.InitializeAsync();
        await database.UpsertAsync(new RecentItemCandidate(
            targetPath, "annual report.pdf", "PDF", "파일",
            Path.Combine(root, "annual.lnk"), DateTimeOffset.UtcNow, true));

        var copied = string.Empty;
        var failCopy = false;
        await using var monitor = new RecentItemsMonitor(
            database, new ShortcutResolver(), recent, log, settings);
        using var vm = new MainViewModel(
            database, monitor, new AutoStartService(), settings, log,
            copyToClipboard: text =>
            {
                if (failCopy) throw new InvalidOperationException("clipboard busy");
                copied = text;
            });
        await vm.InitializeAsync();
        await WaitUntilAsync(() => vm.Items.Count == 1, TimeSpan.FromSeconds(5));

        Check(!vm.HasSelectedItem && !vm.CopyPathCommand.CanExecute(null) &&
              !vm.CopyNameCommand.CanExecute(null) &&
              !vm.CheckExistenceCommand.CanExecute(null),
            "Selection actions were enabled without a selected item.");
        var selectionNotifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HasSelectedItem)) selectionNotifications++;
        };
        vm.SelectedItem = vm.Items.Single();
        Check(vm.HasSelectedItem && vm.CopyPathCommand.CanExecute(null) &&
              vm.CopyNameCommand.CanExecute(null) &&
              vm.CheckExistenceCommand.CanExecute(null) && selectionNotifications == 1,
            "Selection actions or selection state were not updated for a selected item.");
        vm.CopyPathCommand.Execute(null);
        Check(copied == targetPath &&
              vm.StatusText == "항목 경로를 클립보드에 복사했습니다.",
            "Selected item path was not copied or confirmed.");
        copied = string.Empty;
        vm.CopyNameCommand.Execute(null);
        Check(copied == "annual report.pdf" &&
              vm.StatusText == "항목 이름을 클립보드에 복사했습니다.",
            "Selected item name was not copied or confirmed.");
        copied = string.Empty;
        vm.CopyDatabasePath();
        Check(copied == database.DatabasePath &&
              vm.StatusText == "데이터베이스 경로를 클립보드에 복사했습니다.",
            "Database path was not copied or confirmed.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(vm.StatusText == "Database path copied to the clipboard.",
                "Copy database path confirmation was not localized.");
            copied = string.Empty;
            vm.CopyPathCommand.Execute(null);
            Check(copied == targetPath &&
                  vm.StatusText == "Copied the item path to the clipboard.",
                "Copy path confirmation was not localized.");
            copied = string.Empty;
            vm.CopyNameCommand.Execute(null);
            Check(copied == "annual report.pdf" &&
                  vm.StatusText == "Copied the item name to the clipboard.",
                "Copy name confirmation was not localized.");
            copied = string.Empty;
            vm.CopyDatabasePath();
            Check(copied == database.DatabasePath &&
                  vm.StatusText == "Database path copied to the clipboard.",
                "Database path copy confirmation was not localized.");
            vm.OpenCommand.Execute(null);
            Check(vm.StatusText == "The file was not found.",
                "Missing file status was not localized.");
            LocalizationManager.Instance.SetLanguage("ko");
            vm.OpenCommand.Execute(null);
            Check(vm.StatusText == "파일을 찾을 수 없습니다.",
                "Opening a missing file did not show the localized not-found status.");
            LocalizationManager.Instance.SetLanguage("en");
            failCopy = true;
            copied = string.Empty;
            vm.CopyPathCommand.Execute(null);
            Check(copied.Length == 0 &&
                  vm.StatusText == "Could not copy the path: clipboard busy",
                "Clipboard failure was not reported without changing the copied value.");
            var logText = string.Concat(Directory.GetFiles(logDirectory, "*.log")
                .Select(File.ReadAllText));
            Check(logText.Contains("Copying the selected item path failed.", StringComparison.Ordinal) &&
                  !logText.Contains(root, StringComparison.OrdinalIgnoreCase),
                "Clipboard failure log was missing or leaked a local path.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }

        await vm.CheckExistenceCommand.ExecuteAsync();
        Check(vm.StatusText == "파일 존재 상태가 변경되었습니다." &&
              (await database.SearchAsync("annual", null)).Single().Exists == false,
            "Immediate existence recheck did not update the stored file status.");
        await vm.CheckExistenceCommand.ExecuteAsync();
        Check(vm.StatusText == "파일 존재 상태가 그대로입니다.",
            "Immediate existence recheck did not report an unchanged status.");
        var excludedFolder = Path.Combine(root, "reports");
        Check(await vm.AddExcludedFolderAsync(excludedFolder) &&
              vm.ExcludedFolders.SequenceEqual([excludedFolder]),
            "Excluded folder was not added from the result action.");
        Check(!await vm.AddExcludedFolderAsync(excludedFolder + Path.DirectorySeparatorChar) &&
              vm.ExcludedFolders.Count == 1 &&
              vm.StatusText == "이미 제외된 폴더입니다.",
            "Duplicate excluded folder was saved or not reported.");

        vm.SearchText = "annual";
        Check(vm.ClearSearchCommand.CanExecute(null),
            "Clear search command was disabled while search text existed.");
        vm.ClearSearchCommand.Execute(null);
        Check(vm.SearchText.Length == 0 && !vm.ClearSearchCommand.CanExecute(null),
            "Escape clear-search command did not clear the query or update its state.");
        vm.SelectedItem = null;
        Check(!vm.HasSelectedItem && !vm.CopyPathCommand.CanExecute(null) &&
              !vm.CopyNameCommand.CanExecute(null),
            "Selection state did not clear after deselecting the result.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        while (!condition())
        {
            try
            {
                await Task.Delay(50, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Selected item did not load within the timeout.");
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
