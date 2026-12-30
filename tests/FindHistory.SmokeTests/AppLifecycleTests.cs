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
            !exiting.Contains("SaveWindowPlacement();", StringComparison.Ordinal) ||
            !exiting.Contains("SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Windows session ending or application exit must persist the window placement.");
        }
        if (!source.Contains("SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;",
                StringComparison.Ordinal) ||
            !source.Contains("WindowPlacementHelper.ClampToVirtualScreen(_window);",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Display configuration changes must re-clamp the main window into the virtual screen.");
        }
        foreach (var member in new[]
                 {
                     "_trayDataStorageItem", "_trayDiagnosticsItem", "_trayRefreshItem",
                     "_viewModel.RefreshCommand.Execute(null);",
                     "ShowDataStorageWindow();", "ShowDiagnosticsWindow();",
                     "new StorageSettingsWindow(_viewModel) { Owner = _window }.ShowDialog();",
                     "new DiagnosticsWindow(_viewModel) { Owner = _window }.ShowDialog();",
                     "OnWindowPlacementImported",
                     "WindowPlacementHelper.Apply(_window, placement);",
                     "WindowPlacementImported -= OnWindowPlacementImported;"
                 })
        {
            if (!source.Contains(member, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Tray quick-action wiring is missing: {member}");
            }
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
