using FindHistory.Localization;
using FindHistory.Services;

internal static class RevealTargetTests
{
    public static Task RunAsync(string testRoot)
    {
        var root = Path.Combine(testRoot, "reveal-target");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "existing.txt");
        File.WriteAllText(file, "sample");
        var missingFile = Path.Combine(root, "missing.txt");
        var missingNested = Path.Combine(root, "missing-folder", "missing.txt");

        var existingDirectory = RevealTargetResolver.Resolve(root);
        Check(existingDirectory.Kind == RevealTargetKind.Directory && existingDirectory.Path == root,
            "Existing directory reveal target was not preserved.");
        var existingFile = RevealTargetResolver.Resolve(file);
        Check(existingFile.Kind == RevealTargetKind.File && existingFile.Path == file,
            "Existing file reveal target was not preserved.");
        var missingWithParent = RevealTargetResolver.Resolve(missingFile);
        Check(missingWithParent.Kind == RevealTargetKind.ParentFolder &&
              missingWithParent.Path == root,
            "Missing file did not fall back to its existing parent folder.");
        var missingWithoutParent = RevealTargetResolver.Resolve(missingNested);
        Check(missingWithoutParent.Kind == RevealTargetKind.NotFound &&
              missingWithoutParent.Path is null,
            "Missing file with a missing parent folder was not rejected.");
        var web = RevealTargetResolver.Resolve("https://example.com/path?q=1");
        Check(web.Kind == RevealTargetKind.WebAddress && web.Path == "https://example.com/path?q=1",
            "Web address reveal target was not preserved.");
        foreach (var invalid in new[] { null, "", "   ", "invalid\0path" })
        {
            var resolved = RevealTargetResolver.Resolve(invalid);
            Check(resolved.Kind == RevealTargetKind.NotFound && resolved.Path is null,
                "Invalid reveal target was accepted.");
        }
        Check(ExcludedFolderPathRules.GetExcludedFolderForTarget(root) == root &&
              ExcludedFolderPathRules.GetExcludedFolderForTarget(file) == root &&
              ExcludedFolderPathRules.GetExcludedFolderForTarget(missingFile) == root &&
              ExcludedFolderPathRules.GetExcludedFolderForTarget(missingNested) is null &&
              ExcludedFolderPathRules.GetExcludedFolderForTarget("https://example.com/page") is null &&
              ExcludedFolderPathRules.GetExcludedFolderForTarget("invalid\0path") is null,
            "Excluded folder resolution did not match the selected item target.");

        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            Check(LocalizationManager.Instance.Translate("파일을 찾을 수 없어 상위 폴더를 열었습니다.") ==
                  "The file was not found, so its parent folder was opened.",
                "Fallback parent-folder message was not localized.");
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
