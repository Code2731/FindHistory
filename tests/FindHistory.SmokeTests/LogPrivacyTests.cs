using FindHistory.Services;

internal static class LogPrivacyTests
{
    public static async Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "log-privacy");
        var logDirectory = Path.Combine(root, "logs");
        Directory.CreateDirectory(root);
        var logger = new AppLogService(logDirectory);
        logger.Information(
            "open failed: C:\\Users\\Alice\\Documents\\secret.txt and " +
            "'C:\\Users\\Bob\\My File.pdf' and https://example.com/private?token=abc");
        logger.Error("Backup failed.", new IOException(
            "Could not find file \"C:\\Users\\Alice\\Picture.jpg\" or 'D:\\Data\\Secret Folder\\notes.txt'."));
        logger.Warning("No sensitive data: rotation-check C:\\Windows\\System32\\kernel32.dll");
        logger.Information("Plain message remains readable.");

        await Task.Yield();
        var logText = string.Join("\n", Directory.EnumerateFiles(logDirectory, "*.log")
            .Select(File.ReadAllText));
        Check(logText.Contains("open failed:", StringComparison.Ordinal) &&
              logText.Contains("Backup failed.", StringComparison.Ordinal) &&
              logText.Contains("No sensitive data: rotation-check", StringComparison.Ordinal) &&
              logText.Contains("Plain message remains readable.", StringComparison.Ordinal),
            "Log redaction removed normal diagnostic messages.");
        Check(logText.Contains("<path>", StringComparison.Ordinal) &&
              logText.Contains("<url>", StringComparison.Ordinal) &&
              logText.Contains("IOException", StringComparison.Ordinal),
            "Log redaction did not replace paths or URLs with placeholders.");
        foreach (var sensitive in new[]
                 {
                     "Alice", "Bob", "secret.txt", "My File.pdf", "private?token=abc",
                     "example.com", "Picture.jpg", "Secret Folder", "notes.txt", "kernel32.dll",
                     "C:\\Windows"
                 })
        {
            Check(!logText.Contains(sensitive, StringComparison.OrdinalIgnoreCase),
                $"Diagnostic log leaked a local path, file name, or URL component: {sensitive}");
        }
        Check(!logText.Contains(testRoot, StringComparison.OrdinalIgnoreCase),
            "Diagnostic log leaked the test root path.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
