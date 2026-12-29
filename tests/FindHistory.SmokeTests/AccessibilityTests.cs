using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class AccessibilityTests
{
    private static readonly HashSet<string> NamedControlTypes =
    [
        "TextBox", "ComboBox", "DatePicker", "ListBox", "DataGrid", "ProgressBar"
    ];

    private static readonly Regex LiveStatusBinding = new(
        @"^\{Binding (StatusText|SummaryText|MonitorStatusText|UpdateStatusText|RecoveryStatusText|AutoBackupStatusText|AutoRetentionStatusText|RecoveredSettingsNoticeText|UpdateReleaseMetadataText)\}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static Task RunAsync(string testRoot)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FindHistory.sln")))
        {
            directory = directory.Parent;
        }
        if (directory is null)
        {
            throw new InvalidOperationException("Solution root was not found for XAML accessibility audit.");
        }

        var checkedControls = 0;
        foreach (var path in Directory.EnumerateFiles(directory.FullName, "*.xaml",
                     SearchOption.TopDirectoryOnly))
        {
            var document = XDocument.Load(path);
            foreach (var element in document.Descendants())
            {
                var localName = element.Name.LocalName;
                if (NamedControlTypes.Contains(localName))
                {
                    Check(HasAttribute(element, "AutomationProperties.Name"),
                        $"Input or collection control is missing AutomationProperties.Name: " +
                        $"{Path.GetFileName(path)} <{localName}>");
                    checkedControls++;
                }

                var textBinding = GetAttribute(element, "Text");
                if (textBinding is not null && LiveStatusBinding.IsMatch(textBinding))
                {
                    Check(string.Equals(GetAttribute(element, "AutomationProperties.LiveSetting"), "Polite",
                            StringComparison.Ordinal),
                        $"Status text is missing polite live setting: {Path.GetFileName(path)} {textBinding}");
                }
            }
        }
        Check(checkedControls >= 20,
            $"XAML accessibility audit found too few controls: {checkedControls}");
        var mainWindowCode = File.ReadAllText(Path.Combine(directory.FullName, "MainWindow.xaml.cs"));
        Check(mainWindowCode.Contains("Loaded += OnWindowLoaded;", StringComparison.Ordinal) &&
              mainWindowCode.Contains("Keyboard.Focus(SearchBox);", StringComparison.Ordinal),
            "Main window does not focus the search box when loaded.");
        return Task.CompletedTask;
    }

    private static bool HasAttribute(XElement element, string name) =>
        element.Attributes().Any(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.Ordinal));

    private static string? GetAttribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.Ordinal))?.Value;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
