using System.Xml.Linq;

internal static class MainLayoutTests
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
            throw new InvalidOperationException("Solution root was not found for main layout audit.");
        }

        var xaml = XDocument.Load(Path.Combine(directory.FullName, "MainWindow.xaml"));
        var wrapPanels = xaml.Descendants()
            .Where(element => element.Name.LocalName == "WrapPanel")
            .ToArray();
        var filterRow = wrapPanels.SingleOrDefault(panel =>
            HasLocalizedLabel(panel, "확장자") &&
            HasLocalizedLabel(panel, "폴더 선택") &&
            HasLocalizedLabel(panel, "필터 초기화") &&
            !HasLocalizedLabel(panel, "저장 검색 목록") &&
            !HasLocalizedLabel(panel, "검색 저장"));
        var savedSearchRow = wrapPanels.SingleOrDefault(panel =>
            HasLocalizedLabel(panel, "저장 검색 목록") &&
            HasLocalizedLabel(panel, "검색 저장") &&
            HasLocalizedLabel(panel, "선택 삭제") &&
            !HasLocalizedLabel(panel, "폴더 선택") &&
            !HasLocalizedLabel(panel, "필터 초기화"));
        if (filterRow is null || savedSearchRow is null || ReferenceEquals(filterRow, savedSearchRow))
        {
            throw new InvalidOperationException(
                "Filter controls and saved-search controls must be laid out on separate rows to avoid overlap.");
        }
        return Task.CompletedTask;
    }

    private static bool HasLocalizedLabel(XElement container, string key)
    {
        var expected = $"{{loc:Translate '{key}'}}";
        return container.Descendants().Any(element =>
            GetAttribute(element, "Content") == expected ||
            GetAttribute(element, "AutomationProperties.Name") == expected);
    }

    private static string? GetAttribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.Ordinal))?.Value;
}
