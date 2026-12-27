internal static class AppLifecycleTests
{
    public static Task RunAsync()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FindHistory.sln")))
        {
            directory = directory.Parent;
        }
        if (directory is null)
        {
            throw new InvalidOperationException("Solution root was not found for lifecycle audit.");
        }

        var source = File.ReadAllText(Path.Combine(directory.FullName, "App.xaml.cs"));
        var sessionEnding = ExtractMethod(source, "protected override void OnSessionEnding(SessionEndingCancelEventArgs e)");
        var exiting = ExtractMethod(source, "protected override void OnExit(ExitEventArgs e)");
        if (!sessionEnding.Contains("SaveWindowPlacement();", StringComparison.Ordinal) ||
            !sessionEnding.Contains("if (e.Cancel)", StringComparison.Ordinal) ||
            !exiting.Contains("SaveWindowPlacement();", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Windows session ending or application exit must persist the window placement.");
        }
        return Task.CompletedTask;
    }

    private static string ExtractMethod(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException($"Lifecycle override was not found: {signature}");
        }
        var next = source.IndexOf("protected override", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }
}
