using FindHistory.Localization;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class CorruptSettingsRecoveryTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "corrupt-settings");
        Directory.CreateDirectory(root);
        var settingsPath = Path.Combine(root, "settings.json");
        const string corruptContent = "{ \"Language\": \"en\", broken";
        await File.WriteAllTextAsync(settingsPath, corruptContent);

        var recovered = new AppSettingsService(settingsPath);
        var firstBackup = recovered.RecoveredSettingsBackupPath;
        Check(recovered.RecoveredFromCorruptSettings &&
              !string.IsNullOrEmpty(firstBackup) && File.Exists(firstBackup) &&
              string.Equals(Path.GetDirectoryName(firstBackup), root, StringComparison.OrdinalIgnoreCase) &&
              Path.GetFileName(firstBackup).StartsWith("settings.json.corrupt-", StringComparison.Ordinal) &&
              File.ReadAllText(firstBackup) == corruptContent,
            "Corrupt settings were not preserved to a unique local backup.");
        Check(!File.Exists(settingsPath),
            "Corrupt settings file remained in place after being preserved.");
        Check(recovered.Language == "ko" && recovered.Theme == "dark" &&
              recovered.SavedSearches.Count == 0 && !recovered.RecordingPaused,
            "Corrupt settings did not fall back to defaults.");

        await File.WriteAllTextAsync(settingsPath, "not json at all");
        var second = new AppSettingsService(settingsPath);
        Check(second.RecoveredFromCorruptSettings &&
              second.RecoveredSettingsBackupPath is not null &&
              second.RecoveredSettingsBackupPath != firstBackup &&
              File.Exists(firstBackup) &&
              File.Exists(second.RecoveredSettingsBackupPath) &&
              File.ReadAllText(second.RecoveredSettingsBackupPath) == "not json at all",
            "Repeated corruption overwrote or lost an earlier backup.");

        recovered.SetLanguage("en");
        var normal = new AppSettingsService(settingsPath);
        Check(!normal.RecoveredFromCorruptSettings && normal.RecoveredSettingsBackupPath is null &&
              normal.Language == "en" && File.ReadAllText(firstBackup!) == corruptContent,
            "Saving recovered settings failed or changed the preserved backup.");

        var emptyPath = Path.Combine(root, "empty-settings.json");
        await File.WriteAllTextAsync(emptyPath, "");
        var empty = new AppSettingsService(emptyPath);
        Check(empty.RecoveredFromCorruptSettings &&
              empty.RecoveredSettingsBackupPath is not null &&
              File.Exists(empty.RecoveredSettingsBackupPath) &&
              new FileInfo(empty.RecoveredSettingsBackupPath).Length == 0 &&
              empty.Language == "ko",
            "Empty settings file was not recovered with an empty backup.");

        var nullJsonPath = Path.Combine(root, "null-settings.json");
        await File.WriteAllTextAsync(nullJsonPath, "null");
        var nullJson = new AppSettingsService(nullJsonPath);
        Check(nullJson.RecoveredFromCorruptSettings &&
              nullJson.RecoveredSettingsBackupPath is not null &&
              File.Exists(nullJson.RecoveredSettingsBackupPath),
            "Null JSON settings file was not recovered.");

        var semanticPath = Path.Combine(root, "semantic-settings.json");
        var semanticProjectFolder = Path.Combine(root, "semantic-project");
        await File.WriteAllTextAsync(semanticPath,
            $$"""
            {"Projects":[
              {"Id":"00000000-0000-0000-0000-000000000000","Name":"","Folder":""},
              {"Id":"{{Guid.NewGuid()}}","Name":"Valid","Folder":{{System.Text.Json.JsonSerializer.Serialize(semanticProjectFolder)}}},
              {"Id":"{{Guid.NewGuid()}}","Name":"Valid","Folder":{{System.Text.Json.JsonSerializer.Serialize(Path.Combine(root, "duplicate"))}}}
            ]}
            """);
        var semantic = new AppSettingsService(semanticPath);
        Check(!semantic.RecoveredFromCorruptSettings &&
              semantic.Projects.Count == 1 &&
              semantic.Projects[0].Name == "Valid" &&
              semantic.Projects[0].Folder == semanticProjectFolder,
            "Semantically invalid project entries were not normalized safely.");

        var oversizedPath = Path.Combine(root, "oversized-settings.json");
        await File.WriteAllTextAsync(oversizedPath,
            new string(' ', checked((int)AppSettingsService.MaxSettingsFileBytes) + 1));
        var oversized = new AppSettingsService(oversizedPath);
        Check(oversized.RecoveredFromCorruptSettings &&
              oversized.RecoveredSettingsBackupPath is not null &&
              File.Exists(oversized.RecoveredSettingsBackupPath) &&
              new FileInfo(oversized.RecoveredSettingsBackupPath).Length >
              AppSettingsService.MaxSettingsFileBytes &&
              oversized.Language == "ko",
            "Oversized settings file was not preserved and replaced with defaults.");

        var prunedSettingsPath = Path.Combine(root, "pruned-settings.json");
        AppSettingsService? latestPruned = null;
        for (var index = 0; index < AppSettingsService.MaxCorruptSettingsBackups + 2; index++)
        {
            await File.WriteAllTextAsync(prunedSettingsPath, $"{{ corrupt-{index}");
            latestPruned = new AppSettingsService(prunedSettingsPath);
            Check(latestPruned.RecoveredFromCorruptSettings,
                "Pruning fixture did not recover a corrupt settings file.");
        }
        var prunedBackups = Directory.GetFiles(root, "pruned-settings.json.corrupt-*")
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        Check(prunedBackups.Length == AppSettingsService.MaxCorruptSettingsBackups &&
              latestPruned?.RecoveredSettingsBackupPath == prunedBackups[^1] &&
              File.ReadAllText(prunedBackups[^1]) == "{ corrupt-6" &&
              !File.ReadAllText(prunedBackups[^1]).Contains("corrupt-0", StringComparison.Ordinal),
            "Corrupt settings backups were not pruned to the configured limit.");

        var previousLanguage = LocalizationManager.Instance.Language;
        var previousTheme = ThemeManager.CurrentTheme;
        try
        {
            var vmRoot = Path.Combine(root, "vm");
            var vmSettingsPath = Path.Combine(vmRoot, "settings.json");
            Directory.CreateDirectory(vmRoot);
            await File.WriteAllTextAsync(vmSettingsPath, "{");
            var vmSettings = new AppSettingsService(vmSettingsPath);
            var vmBackupPath = vmSettings.RecoveredSettingsBackupPath;
            Check(vmSettings.RecoveredFromCorruptSettings &&
                  !string.IsNullOrEmpty(vmBackupPath) && File.Exists(vmBackupPath),
                "View model settings fixture was not marked recovered.");
            await using var database = new RecentDatabase(Path.Combine(vmRoot, "history.db"));
            await database.InitializeAsync();
            var recent = Path.Combine(vmRoot, "recent");
            Directory.CreateDirectory(recent);
            var log = new AppLogService(Path.Combine(vmRoot, "logs"));
            await using var monitor = new RecentItemsMonitor(
                database, new ShortcutResolver(), recent, log, vmSettings);
            using var vm = new MainViewModel(
                database, monitor, new AutoStartService(), vmSettings, log);
            await vm.InitializeAsync();
            Check(vm.StatusText == "손상된 설정 파일을 백업하고 기본 설정으로 시작했습니다.",
                "Recovered settings status was not shown after startup.");
            Check(vm.RecoveredFromCorruptSettings && vm.HasRecoveredSettingsBackup &&
                  vm.RecoveredSettingsNoticeText ==
                  "손상된 설정 파일을 백업하고 기본 설정으로 시작했습니다.",
                "Data storage recovery notice was not available.");
            var maskedDiagnostics = await vm.BuildDiagnosticsReportAsync(maskSensitivePaths: true);
            Check(maskedDiagnostics.Contains("이번 실행 설정 복구: 발생") &&
                  maskedDiagnostics.Contains("설정 백업 파일: <path>") &&
                  !maskedDiagnostics.Contains(vmRoot, StringComparison.OrdinalIgnoreCase),
                "Diagnostics report did not include the masked settings backup path.");
            var fullDiagnostics = await vm.BuildDiagnosticsReportAsync(maskSensitivePaths: false);
            Check(fullDiagnostics.Contains($"설정 백업 파일: {vmBackupPath}"),
                "Diagnostics report omitted the settings backup path when masking was off.");
            LocalizationManager.Instance.SetLanguage("en");
            Check(vm.StatusText ==
                  "The settings file was corrupted. A backup was kept and default settings were restored." &&
                  vm.RecoveredSettingsNoticeText ==
                  "The settings file was corrupted. A backup was kept and default settings were restored.",
                "Recovered settings notices were not localized.");
            var englishDiagnostics = await vm.BuildDiagnosticsReportAsync(maskSensitivePaths: true);
            Check(englishDiagnostics.Contains("Settings recovery this session: Occurred") &&
                  englishDiagnostics.Contains("Settings backup file: <path>"),
                "Localized diagnostics report did not include settings recovery details.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
            ThemeManager.Apply(previousTheme);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
