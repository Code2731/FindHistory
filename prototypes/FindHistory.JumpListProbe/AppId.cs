using System.Text;

namespace FindHistory.JumpListProbe;

/// <summary>
/// Jump List AppID derivation. The AppID is the CRC-64 (polynomial
/// 0x92C64265D32139A4, initial value all ones) of an uppercase UTF-16LE
/// application identifier or executable path. Executable paths are normalized
/// with KNOWNFOLDERID replacements before hashing.
/// </summary>
public static class AppIdHash
{
    private const ulong Polynomial = 0x92C64265D32139A4;

    public static string Compute(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        ulong crc = ulong.MaxValue;
        foreach (byte valueByte in Encoding.Unicode.GetBytes(value.ToUpperInvariant()))
        {
            crc ^= valueByte;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ Polynomial : crc >> 1;
            }
        }

        return crc.ToString("x16");
    }

    /// <summary>
    /// Normalizes a 16 character hexadecimal AppID from a file name. Short IDs
    /// are left-padded because some published catalogs drop leading zeroes.
    /// </summary>
    public static string? NormalizeOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string candidate = value.Trim();
        if (candidate.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate[2..];
        }

        if (candidate.Length is 0 or > 16)
        {
            return null;
        }

        foreach (char c in candidate)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return null;
            }
        }

        return candidate.ToLowerInvariant().PadLeft(16, '0');
    }
}

/// <summary>
/// Produces the candidate normalized paths Windows hashes into an AppID.
/// </summary>
public static class AppIdPathNormalizer
{
    private const string SystemFolderId = "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}";
    private const string SystemX86FolderId = "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}";
    private const string WindowsFolderId = "{F38BF404-1D43-42F2-9305-67DE0B28FC23}";
    private const string ProgramFilesFolderId = "{905E63B6-C1BF-494E-B29C-65B732D3D21A}";
    private const string ProgramFilesX64FolderId = "{6D809377-6AF0-444b-8957-A3773F02200E}";
    private const string ProgramFilesX86FolderId = "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}";
    private const string CommonFilesFolderId = "{F7F1ED05-9F6D-47A2-AAAE-29D317C6F066}";
    private const string CommonFilesX64FolderId = "{6365D5A7-0F0D-45E5-87F6-0DA56B6A4F7D}";
    private const string CommonFilesX86FolderId = "{DE974D24-D9C6-4D3E-BF91-F4455120B917}";
    private const string LocalProgramsFolderId = "{5CD7AEE2-2219-4A67-B85D-6C9CE15660CB}";
    private const string LocalProgramsCommonFolderId = "{BCBD3057-CA5C-4622-B42D-BC56DB0AE516}";
    private const string ProfileFolderId = "{5E6C858F-0E22-4760-9AFE-EA3317B67173}";
    private const string RoamingAppDataFolderId = "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}";
    private const string LocalAppDataFolderId = "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}";
    private const string ProgramDataFolderId = "{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}";
    private const string PublicFolderId = "{DFDF76A2-C82A-4D63-906A-5644AC457385}";
    private const string UsersFolderId = "{0762D272-C50A-4BB0-A382-697DCD729B80}";
    private const string DesktopFolderId = "{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}";
    private const string DownloadsFolderId = "{374DE290-123F-4565-9164-39C4925E467B}";
    private const string DocumentsFolderId = "{FDD39AD0-238F-46AF-ADB4-6C85480369C7}";

    private static readonly string WindowsDirectory =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static readonly string[] ProgramFilesBases =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
    ];

    private static readonly (string Path, string FolderId)[] KnownFolderPrefixes = BuildKnownFolderPrefixes();

    public static IEnumerable<string> EnumerateCandidates(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            yield break;
        }

        string expanded;
        try
        {
            expanded = Environment.ExpandEnvironmentVariables(executablePath.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            yield break;
        }

        expanded = expanded.Replace('/', '\\');
        string directory = Path.GetDirectoryName(expanded) ?? string.Empty;
        string fileName = Path.GetFileName(expanded);
        if (directory.Length == 0 || fileName.Length == 0)
        {
            yield break;
        }

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (TryGetSystemRemainder(directory, out string systemRemainder))
        {
            candidates.Add(SystemFolderId + systemRemainder + "\\" + fileName);
            candidates.Add(SystemX86FolderId + systemRemainder + "\\" + fileName);
        }
        else if (TryGetCommonFilesRemainder(directory, out string commonRemainder))
        {
            candidates.Add(CommonFilesFolderId + commonRemainder + "\\" + fileName);
            candidates.Add(CommonFilesX64FolderId + commonRemainder + "\\" + fileName);
            candidates.Add(CommonFilesX86FolderId + commonRemainder + "\\" + fileName);
        }
        else if (TryGetProgramFilesRemainder(directory, out string programFilesRemainder))
        {
            candidates.Add(ProgramFilesFolderId + programFilesRemainder + "\\" + fileName);
            candidates.Add(ProgramFilesX64FolderId + programFilesRemainder + "\\" + fileName);
            candidates.Add(ProgramFilesX86FolderId + programFilesRemainder + "\\" + fileName);
        }
        else
        {
            candidates.Add(NormalizeKnownFolder(expanded));
        }

        foreach (string candidate in candidates)
        {
            yield return candidate;
        }
    }

    private static (string Path, string FolderId)[] BuildKnownFolderPrefixes()
    {
        var prefixes = new List<(string Path, string FolderId)>();
        Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LocalAppDataFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), RoamingAppDataFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ProfileFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), DesktopFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), DocumentsFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProgramDataFolderId);
        Add(Environment.GetEnvironmentVariable("PUBLIC"), PublicFolderId);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows), WindowsFolderId);

        string? localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            Add(Path.Combine(localAppData, "Programs"), LocalProgramsFolderId);
            Add(Path.Combine(localAppData, "Programs", "Common"), LocalProgramsCommonFolderId);
            Add(Path.Combine(localAppData, "Microsoft", "WindowsApps"), LocalProgramsFolderId);
        }

        string? userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            Add(Path.Combine(userProfile, "Downloads"), DownloadsFolderId);
        }

        string? systemDrive = Path.GetPathRoot(WindowsDirectory);
        if (!string.IsNullOrEmpty(systemDrive))
        {
            Add(Path.Combine(systemDrive, "Users"), UsersFolderId);
        }

        return prefixes.Where(p => !string.IsNullOrWhiteSpace(p.Path)).ToArray();

        void Add(string? path, string folderId)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                prefixes.Add((path.TrimEnd('\\'), folderId));
            }
        }
    }

    private static string NormalizeKnownFolder(string path)
    {
        foreach (var (prefix, folderId) in KnownFolderPrefixes.OrderByDescending(p => p.Path.Length))
        {
            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return folderId;
            }

            if (path.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return folderId + path[prefix.Length..];
            }
        }

        return path;
    }

    private static bool TryGetSystemRemainder(string directory, out string remainder)
    {
        if (!string.IsNullOrEmpty(WindowsDirectory))
        {
            foreach (string name in new[] { "System32", "SysWOW64", "Sysnative" })
            {
                string candidate = Path.Combine(WindowsDirectory, name);
                if (TryGetRemainder(directory, candidate, out remainder))
                {
                    return true;
                }
            }
        }

        remainder = string.Empty;
        return false;
    }

    private static bool TryGetCommonFilesRemainder(string directory, out string remainder)
    {
        foreach (string baseDirectory in ProgramFilesBases)
        {
            if (string.IsNullOrEmpty(baseDirectory))
            {
                continue;
            }

            string common = Path.Combine(baseDirectory, "Common Files");
            if (TryGetRemainder(directory, common, out remainder))
            {
                return true;
            }
        }

        remainder = string.Empty;
        return false;
    }

    private static bool TryGetProgramFilesRemainder(string directory, out string remainder)
    {
        foreach (string baseDirectory in ProgramFilesBases)
        {
            if (TryGetRemainder(directory, baseDirectory, out remainder))
            {
                return true;
            }
        }

        remainder = string.Empty;
        return false;
    }

    private static bool TryGetRemainder(string directory, string prefix, out string remainder)
    {
        if (directory.Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            remainder = string.Empty;
            return true;
        }

        if (directory.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
        {
            remainder = directory[prefix.Length..];
            return true;
        }

        remainder = string.Empty;
        return false;
    }
}

public sealed record AppIdResolution(
    string? AppId,
    string? Name,
    string? Source,
    string? Detail)
{
    public bool IsResolved => Name is not null;
}

/// <summary>
/// Resolves a Jump List file name AppID to an application name. A curated
/// public catalog is consulted first, then an optional machine-local index
/// built from installed packages, shortcuts, and Explorer feature usage.
/// No information leaves the machine.
/// </summary>
public sealed class AppIdResolver
{
    private readonly LocalAppIdIndex? _localIndex;

    public AppIdResolver(LocalAppIdIndex? localIndex)
    {
        _localIndex = localIndex;
    }

    public AppIdResolution Resolve(string? appId)
    {
        string? normalized = AppIdHash.NormalizeOrNull(appId);
        if (normalized is null)
        {
            return new AppIdResolution(null, null, null, null);
        }

        if (AppIdCatalog.TryGetName(normalized, out string? catalogName))
        {
            return new AppIdResolution(normalized, catalogName, "catalog", null);
        }

        if (_localIndex is not null && _localIndex.TryGet(normalized, out AppIdMatch? match) && match is not null)
        {
            return new AppIdResolution(normalized, match.Name, match.Source, match.Detail);
        }

        return new AppIdResolution(normalized, null, null, null);
    }
}

public sealed record AppIdMatch(string Name, string Source, string? Detail);
