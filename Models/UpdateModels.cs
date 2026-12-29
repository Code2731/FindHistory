namespace FindHistory.Models;

public enum AuthenticodeSignatureState
{
    Unsigned,
    Valid,
    Invalid
}

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleasePageUrl,
    Uri? InstallerUri,
    Uri? ChecksumUri,
    string? InstallerFileName,
    long InstallerSize,
    string? InstallerDigest,
    string? ReleaseNotes = null,
    DateTimeOffset? PublishedAt = null);

public sealed record DownloadedUpdate(
    string Version,
    string InstallerFileName,
    string InstallerPath,
    string Sha256,
    AuthenticodeSignatureState SignatureState);
