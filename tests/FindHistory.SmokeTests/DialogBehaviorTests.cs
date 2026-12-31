using System.Xml.Linq;

internal static class DialogBehaviorTests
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
            throw new InvalidOperationException("Solution root was not found for dialog behavior audit.");
        }

        foreach (var (fileName, closeHandler) in new[]
                 {
                     ("DiagnosticsWindow.xaml", "OnCloseClick"),
                     ("ItemDetailsWindow.xaml", "OnCloseClick"),
                     ("ProjectSettingsWindow.xaml", "OnClose"),
                     ("StorageSettingsWindow.xaml", "OnCloseClick")
                 })
        {
            var document = XDocument.Load(Path.Combine(directory.FullName, fileName));
            var closeButton = document.Descendants()
                .SingleOrDefault(element => element.Name.LocalName == "Button" &&
                    GetAttribute(element, "Click") == closeHandler);
            Check(closeButton is not null && GetAttribute(closeButton, "IsCancel") == "True",
                $"Dialog close button does not support Escape: {fileName}");
        }
        var deleteDocument = XDocument.Load(Path.Combine(directory.FullName, "HistoryDeleteWindow.xaml"));
        Check(deleteDocument.Descendants().Any(element =>
                element.Name.LocalName == "Button" && GetAttribute(element, "IsCancel") == "True"),
            "History delete dialog cancel button does not support Escape.");

        var projectDocument = XDocument.Load(Path.Combine(directory.FullName, "ProjectSettingsWindow.xaml"));
        var projectDelete = projectDocument.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "Button" && GetAttribute(element, "Name") == "DeleteProjectButton");
        Check(projectDelete is not null &&
              GetAttribute(projectDelete, "IsEnabled") == "False" &&
              GetAttribute(projectDelete, "Click") == "OnDeleteProject",
            "Project delete button was not disabled initially.");
        var projectCode = File.ReadAllText(Path.Combine(directory.FullName, "ProjectSettingsWindow.xaml.cs"));
        Check(projectCode.Contains("DeleteProjectButton.IsEnabled = true;", StringComparison.Ordinal) &&
              projectCode.Contains("DeleteProjectButton.IsEnabled = false;", StringComparison.Ordinal),
            "Project delete button state is not synchronized with project selection.");

        var storageDocument = XDocument.Load(Path.Combine(directory.FullName, "StorageSettingsWindow.xaml"));
        var removeButton = storageDocument.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "Button" && GetAttribute(element, "Name") == "RemoveExcludedFolderButton");
        var folderList = storageDocument.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "ListBox" && GetAttribute(element, "Name") == "ExcludedFolderList");
        Check(removeButton is not null && GetAttribute(removeButton, "IsEnabled") == "False" &&
              folderList is not null &&
              GetAttribute(folderList, "SelectionChanged") == "OnExcludedFolderSelectionChanged",
            "Excluded-folder remove button was not disabled or synchronized with selection.");
        var storageCode = File.ReadAllText(Path.Combine(directory.FullName, "StorageSettingsWindow.xaml.cs"));
        Check(storageCode.Contains("OnExcludedFolderSelectionChanged", StringComparison.Ordinal) &&
              storageCode.Contains("RemoveExcludedFolderButton.IsEnabled", StringComparison.Ordinal),
            "Excluded-folder remove button handler was not wired.");

        var saveSearchCode = File.ReadAllText(Path.Combine(directory.FullName, "SaveSearchDialog.cs"));
        Check(saveSearchCode.Contains("IsCancel = true", StringComparison.Ordinal),
            "Save search dialog cancel button does not support Escape.");

        var mainDocument = XDocument.Load(Path.Combine(directory.FullName, "MainWindow.xaml"));
        Check(mainDocument.Descendants().Any(element =>
                element.Name.LocalName == "TextBlock" &&
                GetAttribute(element, "Text") == "{Binding StatusText}" &&
                GetAttribute(element, "ToolTip") == "{Binding StatusText}"),
            "Main status text does not expose its full message as a tooltip.");
        var projectSettings = XDocument.Load(Path.Combine(directory.FullName, "ProjectSettingsWindow.xaml"));
        Check(projectSettings.Descendants().Count(element =>
                element.Name.LocalName == "TextBox" &&
                GetAttribute(element, "KeyDown") == "OnProjectFieldKeyDown") == 2 &&
              projectCode.Contains("OnProjectFieldKeyDown", StringComparison.Ordinal) &&
              projectCode.Contains("OnSaveProject(sender, e);", StringComparison.Ordinal),
            "Project fields do not save with Enter.");
        var mainDocumentForSavedSearches = XDocument.Load(Path.Combine(directory.FullName, "MainWindow.xaml"));
        var mainCode = File.ReadAllText(Path.Combine(directory.FullName, "MainWindow.xaml.cs"));
        Check(mainDocumentForSavedSearches.Descendants().Any(element =>
                element.Name.LocalName == "Button" &&
                GetAttribute(element, "Content") == "{loc:Translate '선택 삭제'}" &&
                GetAttribute(element, "Click") == "OnRemoveSavedSearchClick" &&
                GetAttribute(element, "IsEnabled") == "{Binding HasSelectedSavedSearch}") &&
              mainCode.Contains("OnRemoveSavedSearchClick", StringComparison.Ordinal) &&
              mainCode.Contains("_viewModel.RemoveSavedSearchCommand.Execute(null);", StringComparison.Ordinal),
            "Saved search deletion is not guarded by confirmation or selection state.");
        Check(mainCode.Contains("OnClearRecentSearchesClick", StringComparison.Ordinal) &&
              mainCode.Contains("최근 검색어를 모두 지울까요?", StringComparison.Ordinal) &&
              mainCode.Contains("_viewModel.ClearRecentSearches();", StringComparison.Ordinal),
            "Clearing all recent searches is not guarded by confirmation.");
        Check(mainCode.Contains("ExcludedFolderPathRules.IsExcluded(folder, _viewModel.ExcludedFolders)",
                StringComparison.Ordinal) &&
              mainCode.Contains("이미 제외된 폴더입니다.", StringComparison.Ordinal),
            "Excluding an already excluded folder is not detected before confirmation.");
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
