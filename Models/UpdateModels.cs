namespace FindHistory.Models;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleasePageUrl,
    Uri? InstallerUri,
    Uri? ChecksumUri,
    string? InstallerFileName,
    long InstallerSize,
    string? InstallerDigest);

public sealed record DownloadedUpdate(
    string Version,
    string InstallerFileName,
    string InstallerPath,
    string Sha256);
