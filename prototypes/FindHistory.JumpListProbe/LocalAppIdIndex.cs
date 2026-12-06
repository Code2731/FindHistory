using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace FindHistory.JumpListProbe;

/// <summary>
/// Builds a local-only AppID lookup from installed Store packages, Start Menu
/// shortcuts, registered App Paths, and Explorer feature-usage history. The
/// index contains names and executable file names, never full user paths.
/// </summary>
public sealed class LocalAppIdIndex
{
    private static readonly Regex GenericName = new(
        "^(App|Application|Client|Desktop|Default|MainProcess|Toasts|UI|V\\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> ExplicitAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Windows.Explorer"] = "Windows Explorer",
        ["Valve.Steam.Client"] = "Steam",
        ["MSEdge.UserData.Default"] = "Microsoft Edge",
        ["MSEdge"] = "Microsoft Edge",
        ["Chrome"] = "Google Chrome",
        ["Microsoft.VisualStudioCode"] = "Visual Studio Code",
        ["Microsoft.VisualStudio.Installer"] = "Visual Studio Installer",
        ["com.squirrel.Discord.Discord"] = "Discord",
        ["com.ridi.books"] = "Ridibooks",
        ["Naver_Whale"] = "Naver Whale",
        ["Google.NearbyShare"] = "Nearby Share",
        ["Ubisoft.UPC.MainProcess"] = "Ubisoft Connect",
        ["VisualStudio.3167cdd3"] = "Visual Studio",
        ["VisualStudio.9e352242"] = "Visual Studio"
    };

    private readonly Dictionary<string, AppIdMatch> _matches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _packageNames = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _matches.Count;

    public static LocalAppIdIndex Build()
    {
        var index = new LocalAppIdIndex();
        index.ScanAppxPackages();
        index.ScanFeatureUsage();
        index.ScanStartMenuShortcuts();
        index.ScanAppPaths();
        return index;
    }

    public bool TryGet(string appId, out AppIdMatch? match)
    {
        return _matches.TryGetValue(appId, out match);
    }

    public void AddExecutable(string executablePath, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return;
        }

        name ??= FriendlyExecutableName(executablePath);
        string detail = Path.GetFileName(executablePath.Trim().Trim('"'));
        foreach (string candidate in AppIdPathNormalizer.EnumerateCandidates(executablePath))
        {
            AddHash(AppIdHash.Compute(candidate), name, "executable", detail);
        }
    }

    public void AddAumid(string aumid, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return;
        }

        string value = aumid.Trim();
        name ??= FriendlyAumidName(value);
        AddHash(AppIdHash.Compute(value), name, "aumid", value);
    }

    public void AddExplicit(string value, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string trimmed = value.Trim();
        name ??= FriendlyExplicitName(trimmed);
        AddHash(AppIdHash.Compute(trimmed), name, "registry", trimmed);
    }

    private void AddHash(string hash, string name, string source, string? detail)
    {
        if (string.IsNullOrWhiteSpace(name) || _matches.ContainsKey(hash))
        {
            return;
        }

        _matches[hash] = new AppIdMatch(name, source, detail);
    }

    private void ScanAppxPackages()
    {
        try
        {
            using RegistryKey? repository = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (repository is null)
            {
                return;
            }

            foreach (string fullName in repository.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? package = repository.OpenSubKey(fullName);
                    if (package is null)
                    {
                        continue;
                    }

                    string? packageFamilyName = DerivePackageFamilyName(fullName);
                    if (packageFamilyName is null)
                    {
                        continue;
                    }

                    string? displayName = package.GetValue("DisplayName") as string;
                    displayName = CleanDisplayName(displayName);
                    if (displayName is not null)
                    {
                        _packageNames[packageFamilyName] = displayName;
                    }

                    string? root = package.GetValue("PackageRootFolder") as string;
                    var applicationIds = ReadApplicationIds(root);
                    string fallbackName = displayName ?? FriendlyPackageName(packageFamilyName);
                    if (applicationIds.Count == 0)
                    {
                        AddAumid(packageFamilyName + "!App", fallbackName);
                    }
                    else
                    {
                        foreach (string applicationId in applicationIds)
                        {
                            AddAumid(packageFamilyName + "!" + applicationId, fallbackName);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private void ScanFeatureUsage()
    {
        string[] keys =
        [
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppSwitched",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppLaunch",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\ShowJumpView"
        ];

        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string keyPath in keys)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
                if (key is null)
                {
                    continue;
                }

                foreach (string valueName in key.GetValueNames())
                {
                    AddUsefulValue(valueName);
                }

                foreach (string valueName in key.GetValueNames())
                {
                    if (key.GetValue(valueName) is string value)
                    {
                        AddUsefulValue(value);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        foreach (string value in values)
        {
            try
            {
                if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    AddExecutable(value);
                }
                else if (value.Contains('!'))
                {
                    AddAumid(value);
                }
                else if (value.Contains('\\'))
                {
                    AddExecutable(value);
                }
                else
                {
                    AddExplicit(value);
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
            }
        }

        void AddUsefulValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string trimmed = value.Trim();
            if (trimmed.StartsWith("*PID", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith('@'))
            {
                return;
            }

            values.Add(trimmed);
        }
    }

    private void ScanStartMenuShortcuts()
    {
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        ];

        foreach (string folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                foreach (string shortcut in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories))
                {
                    try
                    {
                        byte[] bytes = File.ReadAllBytes(shortcut);
                        if (!ShellLinkParser.TryParse(bytes, out ShellLinkInfo? link, out _) || link is null)
                        {
                            continue;
                        }

                        string? target = link.TargetPath ?? link.EnvironmentTarget;
                        if (!string.IsNullOrWhiteSpace(target)
                            && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            AddExecutable(target);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void ScanAppPaths()
    {
        string[] subKeys =
        [
            @"Software\Microsoft\Windows\CurrentVersion\App Paths",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"
        ];

        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                foreach (string subKey in subKeys)
                {
                    try
                    {
                        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using RegistryKey? appPaths = baseKey.OpenSubKey(subKey);
                        if (appPaths is null)
                        {
                            continue;
                        }

                        foreach (string name in appPaths.GetSubKeyNames())
                        {
                            try
                            {
                                using RegistryKey? executableKey = appPaths.OpenSubKey(name);
                                if (executableKey?.GetValue(null) is string executable
                                    && executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                {
                                    AddExecutable(executable);
                                }
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                            {
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                    }
                }
            }
        }
    }

    private List<string> ReadApplicationIds(string? packageRoot)
    {
        var ids = new List<string>();
        if (string.IsNullOrWhiteSpace(packageRoot))
        {
            return ids;
        }

        string manifestPath = Path.Combine(packageRoot, "AppxManifest.xml");
        try
        {
            if (!File.Exists(manifestPath))
            {
                return ids;
            }

            XDocument document = XDocument.Load(manifestPath, LoadOptions.None);
            foreach (XElement application in document.Descendants()
                         .Where(element => element.Name.LocalName == "Application"))
            {
                string? id = application.Attribute("Id")?.Value;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
        }

        return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? DerivePackageFamilyName(string packageFullName)
    {
        string[] parts = packageFullName.Split('_');
        if (parts.Length < 3 || parts[0].Length == 0 || parts[^1].Length == 0)
        {
            return null;
        }

        return parts[0] + "_" + parts[^1];
    }

    private static string? CleanDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.StartsWith('@')
            || value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string cleaned = value.Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string FriendlyExecutableName(string executablePath)
    {
        string name;
        try
        {
            name = Path.GetFileNameWithoutExtension(executablePath.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            name = executablePath;
        }

        if (name.Length > 4
            && (name.EndsWith("64", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("32", StringComparison.OrdinalIgnoreCase)))
        {
            name = name[..^2];
        }

        return name.Length == 0 ? executablePath : name;
    }

    private static string FriendlyAumidName(string aumid)
    {
        int separator = aumid.IndexOf('!');
        string package = separator > 0 ? aumid[..separator] : aumid;
        int versionSeparator = package.IndexOf('_');
        string packageFamilyName = versionSeparator > 0 ? package[..versionSeparator] : package;
        return FriendlyPackageName(packageFamilyName);
    }

    private static string FriendlyPackageName(string packageFamilyName)
    {
        string name = packageFamilyName.Trim();
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < name.Length)
        {
            name = name[(dot + 1)..];
        }

        name = name.Replace('_', ' ').Trim();
        return name.Length == 0 ? packageFamilyName : name;
    }

    private static string FriendlyExplicitName(string value)
    {
        if (ExplicitAliases.TryGetValue(value, out string? alias))
        {
            return alias;
        }

        string[] parts = value.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2)
        {
            string last = parts[^1];
            if (GenericName.IsMatch(last) && parts.Length >= 3)
            {
                string previous = parts[^2];
                return GenericName.IsMatch(previous) ? value : previous;
            }

            if (!GenericName.IsMatch(last) || last.Length > 2)
            {
                return last.Replace('_', ' ');
            }
        }

        return value.Length > 0 ? value : "unknown";
    }
}
