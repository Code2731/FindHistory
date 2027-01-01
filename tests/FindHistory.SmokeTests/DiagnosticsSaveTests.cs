using System.Xml.Linq;
using FindHistory.Localization;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class DiagnosticsSaveTests
{
    public static async Task RunAsync(string testRoot)
    {
        VerifyUiWiring();

        var root = Path.Combine(testRoot, "diagnostics-save");
        var vmRoot = Path.Combine(root, "vm");
        var logDirectory = Path.Combine(root, "logs");
        Directory.CreateDirectory(vmRoot);
        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            await using var database = new RecentDatabase(Path.Combine(vmRoot, "history.db"));
            await database.InitializeAsync();
            var recent = Path.Combine(vmRoot, "recent");
            Directory.CreateDirectory(recent);
            var settings = new AppSettingsService(Path.Combine(vmRoot, "settings.json"));
            var log = new AppLogService(logDirectory);
            await using var monitor = new RecentItemsMonitor(
                database, new ShortcutResolver(), recent, log, settings);
            using var vm = new MainViewModel(
                database, monitor, new AutoStartService(), settings, log);
            await vm.InitializeAsync();

            var maskedPath = Path.Combine(root, "masked-report.txt");
            await File.WriteAllTextAsync(maskedPath, "old-report");
            var maskedSaved = await vm.SaveDiagnosticsReportAsync(maskedPath, maskSensitivePaths: true);
            var maskedReport = await File.ReadAllTextAsync(maskedPath);
            Check(maskedSaved &&
                  maskedReport.Contains("FindHistory 진단 정보", StringComparison.Ordinal) &&
                  maskedReport.Contains("경로: <path>", StringComparison.Ordinal) &&
                  !maskedReport.Contains(vmRoot, StringComparison.OrdinalIgnoreCase) &&
                  !maskedReport.Contains("old-report", StringComparison.Ordinal) &&
                  vm.StatusText.StartsWith("진단 보고서를 저장했습니다: ", StringComparison.Ordinal) &&
                  !File.Exists(maskedPath + ".tmp"),
                "Masked diagnostics report was not saved atomically with paths hidden.");

            var fullPath = Path.Combine(root, "nested", "full-report.txt");
            var fullSaved = await vm.SaveDiagnosticsReportAsync(fullPath, maskSensitivePaths: false);
            var fullReport = await File.ReadAllTextAsync(fullPath);
            Check(fullSaved &&
                  fullReport.Contains($"경로: {vm.DatabasePath}", StringComparison.Ordinal) &&
                  fullReport.Contains(vmRoot, StringComparison.OrdinalIgnoreCase) &&
                  !File.Exists(fullPath + ".tmp"),
                "Unmasked diagnostics report did not save the current full paths.");

            var existingDirectory = Path.Combine(root, "existing-directory");
            Directory.CreateDirectory(existingDirectory);
            var failed = await vm.SaveDiagnosticsReportAsync(existingDirectory, maskSensitivePaths: true);
            Check(!failed &&
                  Directory.Exists(existingDirectory) &&
                  !File.Exists(existingDirectory + ".tmp") &&
                  vm.StatusText.StartsWith("진단 보고서 저장 실패: ", StringComparison.Ordinal),
                "Failed diagnostics report save did not clean up its temporary file or report the error.");

            LocalizationManager.Instance.SetLanguage("en");
            Check(LocalizationManager.Instance.Translate("보고서 저장") == "Save report" &&
                  LocalizationManager.Instance.Translate("진단 보고서 저장") == "Save diagnostics report" &&
                  LocalizationManager.Instance.Translate(
                      "텍스트 파일 (*.txt)|*.txt|모든 파일 (*.*)|*.*") ==
                  "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                "Diagnostics report save text was not localized in English.");
            var englishPath = Path.Combine(root, "english-report.txt");
            var englishSaved = await vm.SaveDiagnosticsReportAsync(englishPath, maskSensitivePaths: true);
            var englishReport = await File.ReadAllTextAsync(englishPath);
            Check(englishSaved &&
                  englishReport.Contains("FindHistory Diagnostics", StringComparison.Ordinal) &&
                  englishReport.Contains("Path: <path>", StringComparison.Ordinal) &&
                  !englishReport.Contains(vmRoot, StringComparison.OrdinalIgnoreCase) &&
                  vm.StatusText.StartsWith("Diagnostics report saved: ", StringComparison.Ordinal),
                "English diagnostics report was not saved with masked paths.");
            var englishFailed = await vm.SaveDiagnosticsReportAsync(
                existingDirectory, maskSensitivePaths: true);
            Check(!englishFailed &&
                  vm.StatusText.StartsWith("Diagnostics report save failed: ", StringComparison.Ordinal),
                "English diagnostics report save failure message was not localized.");

            var logText = string.Join("\n", Directory.EnumerateFiles(logDirectory, "*.log")
                .Select(File.ReadAllText));
            Check(logText.Contains("Diagnostics report saved.", StringComparison.Ordinal) &&
                  logText.Contains("Diagnostics report save failed", StringComparison.Ordinal) &&
                  !logText.Contains(root, StringComparison.OrdinalIgnoreCase) &&
                  !logText.Contains("masked-report.txt", StringComparison.OrdinalIgnoreCase) &&
                  !logText.Contains("FindHistory 진단 정보", StringComparison.Ordinal),
                "Diagnostics save logs leaked the save path or report content.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private static void VerifyUiWiring()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FindHistory.sln")))
        {
            directory = directory.Parent;
        }
        if (directory is null)
        {
            throw new InvalidOperationException("Solution root was not found for diagnostics save audit.");
        }

        var document = XDocument.Load(Path.Combine(directory.FullName, "DiagnosticsWindow.xaml"));
        var saveButton = document.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "Button" &&
            GetAttribute(element, "Name") == "SaveReportButton");
        Check(saveButton is not null &&
              GetAttribute(saveButton, "Content") == "{loc:Translate '보고서 저장'}" &&
              GetAttribute(saveButton, "Click") == "OnSaveReportClick",
            "Diagnostics save-report button is missing or not wired.");
        var code = File.ReadAllText(Path.Combine(directory.FullName, "DiagnosticsWindow.xaml.cs"));
        Check(code.Contains("SaveFileDialog", StringComparison.Ordinal) &&
              code.Contains("DefaultExt = \".txt\"", StringComparison.Ordinal) &&
              code.Contains("AddExtension = true", StringComparison.Ordinal) &&
              code.Contains("OverwritePrompt = true", StringComparison.Ordinal) &&
              code.Contains("FindHistory-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                  StringComparison.Ordinal) &&
              code.Contains("MaskSensitivePathsCheckBox.IsChecked == true", StringComparison.Ordinal) &&
              code.Contains("SaveDiagnosticsReportAsync(", StringComparison.Ordinal) &&
              code.Contains("SaveReportButton.IsEnabled = false;", StringComparison.Ordinal) &&
              code.Contains("_refreshRequested = true;", StringComparison.Ordinal) &&
              code.Contains("while (_refreshRequested);", StringComparison.Ordinal),
            "Diagnostics save dialog or refresh queue is not wired safely.");
    }

    private static string? GetAttribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.Ordinal))?.Value;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
