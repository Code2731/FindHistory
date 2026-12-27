namespace FindHistory.Services;

public enum RevealTargetKind
{
    NotFound,
    WebAddress,
    Directory,
    File,
    ParentFolder
}

public sealed record RevealTarget(RevealTargetKind Kind, string? Path);

public static class RevealTargetResolver
{
    public static RevealTarget Resolve(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || targetPath.IndexOf('\0') >= 0)
        {
            return new RevealTarget(RevealTargetKind.NotFound, null);
        }
        if (WebUriRules.IsWebAddress(targetPath))
        {
            return new RevealTarget(RevealTargetKind.WebAddress, targetPath);
        }
        if (Directory.Exists(targetPath))
        {
            return new RevealTarget(RevealTargetKind.Directory, targetPath);
        }
        if (File.Exists(targetPath))
        {
            return new RevealTarget(RevealTargetKind.File, targetPath);
        }

        try
        {
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return new RevealTarget(RevealTargetKind.ParentFolder, parent);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return new RevealTarget(RevealTargetKind.NotFound, null);
    }
}
