using System.Xml.Linq;
using FindHistory.Localization;

internal static class ResultContextMenuTests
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
            throw new InvalidOperationException("Solution root was not found for context menu audit.");
        }

        var xaml = XDocument.Load(Path.Combine(directory.FullName, "MainWindow.xaml"));
        var contextMenu = xaml.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "ContextMenu" &&
            GetAttribute(element, "Key") == "ResultRowContextMenu");
        Check(contextMenu is not null, "Result row context menu resource was not found.");
        var menuItems = contextMenu!.Elements()
            .Where(element => element.Name.LocalName == "MenuItem")
            .ToArray();
        var expectedKeys = new[]
        {
            "열기", "위치 열기", "경로 복사", "파일 이름 복사", "존재 상태 다시 확인", "상세", "이 폴더 제외", "기록 삭제"
        };
        Check(menuItems.Length == expectedKeys.Length,
            "Result row context menu does not contain the expected actions.");
        for (var index = 0; index < expectedKeys.Length; index++)
        {
            var item = menuItems[index];
            Check(GetAttribute(item, "Header") == $"{{loc:Translate '{expectedKeys[index]}'}}" &&
                  GetAttribute(item, "AutomationProperties.Name") ==
                  $"{{loc:Translate '{expectedKeys[index]}'}}",
                $"Context menu action '{expectedKeys[index]}' is missing its localized header or accessible name.");
        }
        Check(contextMenu.Elements().Any(element => element.Name.LocalName == "Separator"),
            "Context menu does not separate detailed/destructive actions.");

        var codeBehind = File.ReadAllText(Path.Combine(directory.FullName, "MainWindow.xaml.cs"));
        var handlers = new[]
        {
            "OnResultsGridPreviewMouseRightButtonDown",
            "OnResultContextOpenClick",
            "OnResultContextRevealClick",
            "OnResultContextCopyPathClick",
            "OnResultContextCopyNameClick",
            "OnResultContextCheckExistenceClick",
            "OnResultContextDetailsClick",
            "OnResultContextExcludeFolderClick",
            "OnResultContextDeleteClick"
        };
        Check(handlers.All(handler => codeBehind.Contains(handler + "(", StringComparison.Ordinal)),
            "A context menu or right-click selection handler is missing from MainWindow code-behind.");
        Check(xaml.Descendants().Any(element =>
                element.Name.LocalName == "DataGrid" &&
                GetAttribute(element, "PreviewMouseRightButtonDown") ==
                "OnResultsGridPreviewMouseRightButtonDown") &&
              xaml.Descendants().Any(element =>
                  element.Name.LocalName == "Setter" &&
                  GetAttribute(element, "Property") == "ContextMenu" &&
                  GetAttribute(element, "Value") == "{StaticResource ResultRowContextMenu}"),
            "Result grid is not wired to select rows on right-click and show the row context menu.");
        Check(xaml.Descendants().Any(element =>
                element.Name.LocalName == "Button" &&
                GetAttribute(element, "Content") == "{loc:Translate '상세'}" &&
                GetAttribute(element, "IsEnabled") == "{Binding HasSelectedItem}"),
            "Details button was not disabled when no result item is selected.");
        Check(xaml.Descendants().Any(element =>
                element.Name.LocalName == "Button" &&
                GetAttribute(element, "Click") == "OnClearSearchClick" &&
                GetAttribute(element, "AutomationProperties.Name") ==
                "{loc:Translate '검색어 지우기'}" &&
                GetAttribute(element, "ToolTip") == "{loc:Translate '검색어 지우기 (Esc)'}"),
            "Search clear button is missing its wiring, tooltip, or accessible name.");
        Check(codeBehind.Contains("Key.Apps", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.F10", StringComparison.Ordinal) &&
              codeBehind.Contains("PlacementMode.Bottom", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.PageUp", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.PageDown", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.N", StringComparison.Ordinal) &&
              codeBehind.Contains("_viewModel.CopyNameCommand.Execute(null);", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.F1", StringComparison.Ordinal) &&
              codeBehind.Contains("ShowKeyboardShortcuts", StringComparison.Ordinal) &&
              codeBehind.Contains("Key.S", StringComparison.Ordinal) &&
              codeBehind.Contains("_viewModel.SaveSearchCommand.Execute(null);", StringComparison.Ordinal) &&
              codeBehind.Contains("Ctrl+Shift+S", StringComparison.Ordinal) &&
              codeBehind.Contains("_viewModel.ClearFiltersCommand.Execute(null);", StringComparison.Ordinal),
            "Keyboard context menu, pagination, filter reset, save-search shortcut, or shortcut help was not wired.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(LocalizationManager.Instance.Translate("열기") == "Open" &&
                  LocalizationManager.Instance.Translate("현재 검색 조건 저장") == "Save current search",
                "Context menu open action or save-search shortcut label was not localized.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }
        return Task.CompletedTask;
    }

    private static string? GetAttribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.Ordinal))?.Value;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
