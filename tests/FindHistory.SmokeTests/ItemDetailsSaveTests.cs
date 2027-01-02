using System.Xml.Linq;
using FindHistory.Localization;

internal static class ItemDetailsSaveTests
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
            throw new InvalidOperationException("Solution root was not found for item details save audit.");
        }

        var document = XDocument.Load(Path.Combine(directory.FullName, "ItemDetailsWindow.xaml"));
        var saveButton = document.Descendants().SingleOrDefault(element =>
            element.Name.LocalName == "Button" &&
            GetAttribute(element, "Name") == "SaveReportButton");
        Check(saveButton is not null &&
              GetAttribute(saveButton, "Content") == "{loc:Translate '저장'}" &&
              GetAttribute(saveButton, "Click") == "OnSaveClick" &&
              GetAttribute(saveButton, "ToolTip") ==
              "{loc:Translate '상세 정보를 텍스트 파일로 저장합니다'}",
            "Item details save button is missing or not wired.");
        var code = File.ReadAllText(Path.Combine(directory.FullName, "ItemDetailsWindow.xaml.cs"));
        Check(code.Contains("SaveFileDialog", StringComparison.Ordinal) &&
              code.Contains("DefaultExt = \".txt\"", StringComparison.Ordinal) &&
              code.Contains("AddExtension = true", StringComparison.Ordinal) &&
              code.Contains("OverwritePrompt = true", StringComparison.Ordinal) &&
              code.Contains("FindHistory-item-details-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                  StringComparison.Ordinal) &&
              code.Contains("TextReportFile.WriteAtomicAsync(", StringComparison.Ordinal) &&
              code.Contains("SaveReportButton.IsEnabled = false;", StringComparison.Ordinal),
            "Item details save dialog or atomic writer is not wired safely.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(LocalizationManager.Instance.Translate("항목 상세 저장") == "Save item details" &&
                  LocalizationManager.Instance.Translate("상세 정보를 텍스트 파일로 저장합니다") ==
                  "Save details to a text file",
                "Item details save text was not localized in English.");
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
