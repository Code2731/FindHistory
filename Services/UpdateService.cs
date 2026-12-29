using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FindHistory.Localization;
using FindHistory.Models;

namespace FindHistory.Services;

public sealed class UpdateService : IDisposable
{
    public const string ReleaseApiUrl = "https://api.github.com/repos/Code2731/FindHistory/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/Code2731/FindHistory/releases/latest";
    public const long MaximumInstallerBytes = 300L * 1024 * 1024;
    private const int MaximumReleaseResponseBytes = 2 * 1024 * 1024;
    private const int MaximumChecksumBytes = 4096;
    private const int MaximumReleaseNotesLength = 4000;

    private readonly HttpClient _httpClient;
    private readonly Uri _releaseApiUri;
    private readonly SemanticVersion _currentVersion;
    private readonly long _maximumInstallerBytes;
    private readonly IAuthenticodeSignatureVerifier _signatureVerifier;

    public UpdateService(
        string? updateDirectory = null,
        HttpMessageHandler? handler = null,
        string? currentVersion = null,
        string? runtimeIdentifier = null,
        string? releaseApiUrl = null,
        TimeSpan? timeout = null,
        long maximumInstallerBytes = MaximumInstallerBytes,
        IAuthenticodeSignatureVerifier? signatureVerifier = null)
    {
        if (maximumInstallerBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumInstallerBytes));
        }
        var versionText = currentVersion ?? typeof(UpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
        if (!SemanticVersion.TryParse(versionText, out var parsedVersion))
        {
            throw new ArgumentException("Invalid current version.", nameof(currentVersion));
        }
        var runtime = runtimeIdentifier ?? RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.Arm64 => "win-arm64",
            _ => throw new PlatformNotSupportedException("Unsupported architecture for update installation.")
        };
        if (runtime is not ("win-x64" or "win-arm64"))
        {
            throw new ArgumentException("Unsupported runtime identifier.", nameof(runtimeIdentifier));
        }
        if (!Uri.TryCreate(releaseApiUrl ?? ReleaseApiUrl, UriKind.Absolute, out var releaseUri) ||
            releaseUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Invalid release API URL.", nameof(releaseApiUrl));
        }

        _currentVersion = parsedVersion;
        _releaseApiUri = releaseUri;
        _maximumInstallerBytes = maximumInstallerBytes;
        _signatureVerifier = signatureVerifier ?? new AuthenticodeSignatureVerifier();
        CurrentVersion = parsedVersion.Normalized;
        RuntimeIdentifier = runtime;
        UpdateDirectory = Path.GetFullPath(updateDirectory ?? AppPaths.UpdateDirectory);
        _httpClient = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(30)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"FindHistory/{CurrentVersion}");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    public string CurrentVersion { get; }
    public string RuntimeIdentifier { get; }
    public string UpdateDirectory { get; }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(
            _releaseApiUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(LocalizationManager.Instance.Format(
                "GitHub 릴리스 확인에 실패했습니다: HTTP {0}",
                "GitHub release check failed: HTTP {0}", (int)response.StatusCode));
        }
        var json = await ReadLimitedStringAsync(response.Content, MaximumReleaseResponseBytes,
            LocalizationManager.Instance.Translate("GitHub 응답이 너무 큽니다."), cancellationToken).ConfigureAwait(false);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("GitHub 릴리스 정보를 해석하지 못했습니다."), ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetString(root, "tag_name", out var tagName) ||
                !SemanticVersion.TryParse(tagName, out var latestVersion))
            {
                throw new InvalidDataException(
                    LocalizationManager.Instance.Translate("최신 릴리스 정보의 버전 형식이 올바르지 않습니다."));
            }
            var releasePageUrl = TryGetString(root, "html_url", out var htmlUrl) &&
                                 IsAllowedHttpsUri(htmlUrl)
                ? htmlUrl
                : ReleasesPageUrl;
            var releaseNotes = TryGetString(root, "body", out var body)
                ? body.Trim()
                : string.Empty;
            if (releaseNotes.Length > MaximumReleaseNotesLength)
            {
                releaseNotes = releaseNotes[..MaximumReleaseNotesLength] + "…";
            }
            DateTimeOffset? publishedAt = null;
            if (TryGetString(root, "published_at", out var publishedText) &&
                DateTimeOffset.TryParse(publishedText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedPublishedAt))
            {
                publishedAt = parsedPublishedAt;
            }
            if (latestVersion.CompareTo(_currentVersion) <= 0)
            {
                return new UpdateCheckResult(false, CurrentVersion, latestVersion.Normalized,
                    releasePageUrl, null, null, null, 0, null, releaseNotes, publishedAt);
            }

            var expectedInstaller = $"FindHistory-Setup-v{latestVersion.Normalized}-{RuntimeIdentifier}.exe";
            var expectedChecksum = $"FindHistory-Setup-v{latestVersion.Normalized}-{RuntimeIdentifier}.sha256";
            JsonElement? installerAsset = null;
            JsonElement? checksumAsset = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object ||
                        !TryGetString(asset, "name", out var assetName))
                    {
                        continue;
                    }
                    if (string.Equals(assetName, expectedInstaller, StringComparison.OrdinalIgnoreCase))
                    {
                        installerAsset = asset;
                    }
                    else if (string.Equals(assetName, expectedChecksum, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumAsset = asset;
                    }
                }
            }
            if (installerAsset is null)
            {
                throw new InvalidDataException(LocalizationManager.Instance.Translate(
                    "이 컴퓨터의 아키텍처에 맞는 설치 프로그램이 최신 릴리스에 없습니다."));
            }
            if (checksumAsset is null)
            {
                throw new InvalidDataException(LocalizationManager.Instance.Translate(
                    "이 컴퓨터의 아키텍처에 맞는 체크섬 파일이 최신 릴리스에 없습니다."));
            }

            var installerUri = ParseAssetUri(installerAsset.Value);
            var checksumUri = ParseAssetUri(checksumAsset.Value);
            var installerSize = ParseAssetSize(installerAsset.Value, _maximumInstallerBytes);
            _ = ParseAssetSize(checksumAsset.Value, MaximumChecksumBytes);
            var digest = ParseDigest(installerAsset.Value);
            return new UpdateCheckResult(true, CurrentVersion, latestVersion.Normalized, releasePageUrl,
                installerUri, checksumUri, expectedInstaller, installerSize, digest, releaseNotes,
                publishedAt);
        }
    }

    public async Task<DownloadedUpdate> DownloadAndVerifyAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (!update.IsUpdateAvailable || update.InstallerUri is null || update.ChecksumUri is null ||
            string.IsNullOrWhiteSpace(update.InstallerFileName))
        {
            throw new InvalidOperationException(
                LocalizationManager.Instance.Translate("다운로드할 업데이트가 없습니다."));
        }
        if (update.InstallerFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetFileName(update.InstallerFileName), update.InstallerFileName,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("업데이트 파일 이름이 올바르지 않습니다."));
        }
        if (update.InstallerSize < 0 || update.InstallerSize > _maximumInstallerBytes)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("최신 릴리스의 설치 프로그램 크기가 올바르지 않습니다."));
        }
        var installerUri = ValidateAssetUri(update.InstallerUri.AbsoluteUri);
        var checksumUri = ValidateAssetUri(update.ChecksumUri.AbsoluteUri);
        Directory.CreateDirectory(UpdateDirectory);

        var checksumText = await GetChecksumAsync(checksumUri, cancellationToken).ConfigureAwait(false);
        var expectedHash = ParseExpectedHash(checksumText, update.InstallerFileName);
        if (!string.IsNullOrWhiteSpace(update.InstallerDigest) &&
            !string.Equals(update.InstallerDigest, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "업데이트 체크섬과 GitHub 릴리스 정보가 일치하지 않습니다."));
        }

        var finalPath = Path.Combine(UpdateDirectory, update.InstallerFileName);
        if (File.Exists(finalPath))
        {
            var existingHash = await ComputeFileHashAsync(finalPath, cancellationToken).ConfigureAwait(false);
            if (string.Equals(existingHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                var signatureState = VerifyUpdateSignature(finalPath);
                progress?.Report(1.0);
                CleanupOldInstallers(finalPath);
                return new DownloadedUpdate(update.LatestVersion, update.InstallerFileName,
                    finalPath, existingHash, signatureState);
            }
        }

        var partPath = finalPath + ".part";
        try
        {
            using var response = await _httpClient.GetAsync(
                installerUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(LocalizationManager.Instance.Format(
                    "업데이트 다운로드에 실패했습니다: HTTP {0}",
                    "Update download failed: HTTP {0}", (int)response.StatusCode));
            }
            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is { } declaredLength && declaredLength > _maximumInstallerBytes)
            {
                throw new InvalidDataException(
                    LocalizationManager.Instance.Translate("업데이트 파일이 너무 큽니다."));
            }
            if (contentLength is { } headerLength && update.InstallerSize > 0 &&
                headerLength != update.InstallerSize)
            {
                throw new InvalidDataException(LocalizationManager.Instance.Translate(
                    "업데이트 다운로드가 완료되지 않았습니다."));
            }
            var expectedTotal = contentLength ?? (update.InstallerSize > 0 ? update.InstallerSize : null);
            string actualHash;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             81920, useAsync: true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    total += read;
                    if (total > _maximumInstallerBytes)
                    {
                        throw new InvalidDataException(
                            LocalizationManager.Instance.Translate("업데이트 파일이 너무 큽니다."));
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    if (expectedTotal is > 0)
                    {
                        progress?.Report(Math.Min(1.0, (double)total / expectedTotal.Value));
                    }
                }
                if (total == 0 || (expectedTotal is > 0 && total != expectedTotal.Value))
                {
                    throw new InvalidDataException(LocalizationManager.Instance.Translate(
                        "업데이트 다운로드가 완료되지 않았습니다."));
                }
                actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(LocalizationManager.Instance.Translate(
                    "업데이트 파일의 SHA-256이 일치하지 않습니다."));
            }
            var verifiedSignatureState = VerifyUpdateSignature(partPath);
            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(1.0);
            CleanupOldInstallers(finalPath);
            return new DownloadedUpdate(update.LatestVersion, update.InstallerFileName,
                finalPath, actualHash, verifiedSignatureState);
        }
        catch
        {
            try
            {
                File.Delete(partPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of an incomplete download.
            }
            throw;
        }
    }

    private AuthenticodeSignatureState VerifyUpdateSignature(string path)
    {
        var state = _signatureVerifier.Verify(path);
        if (state == AuthenticodeSignatureState.Invalid)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "업데이트 설치 프로그램의 Authenticode 서명이 유효하지 않습니다."));
        }
        return state;
    }

    private async Task<string> GetChecksumAsync(Uri checksumUri, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            checksumUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(LocalizationManager.Instance.Format(
                "업데이트 체크섬 파일을 읽지 못했습니다: HTTP {0}",
                "Could not read the update checksum file: HTTP {0}", (int)response.StatusCode));
        }
        return await ReadLimitedStringAsync(response.Content, MaximumChecksumBytes,
            LocalizationManager.Instance.Translate("업데이트 체크섬 파일이 너무 큽니다."),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ReadLimitedStringAsync(
        HttpContent content,
        int maximumBytes,
        string tooLargeMessage,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maximumBytes)
        {
            throw new InvalidDataException(tooLargeMessage);
        }
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[4096];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            total += read;
            if (total > maximumBytes)
            {
                throw new InvalidDataException(tooLargeMessage);
            }
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    private static string ParseExpectedHash(string checksumText, string expectedFileName)
    {
        var trimmed = checksumText.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaximumChecksumBytes)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("업데이트 체크섬 형식이 올바르지 않습니다."));
        }
        var firstLine = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        var parts = firstLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || parts[0].Length != 64 ||
            !parts[0].All(Uri.IsHexDigit))
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("업데이트 체크섬 형식이 올바르지 않습니다."));
        }
        if (parts.Length == 2)
        {
            var checksumName = parts[1].TrimStart('*');
            if (!string.Equals(checksumName, expectedFileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(LocalizationManager.Instance.Translate(
                    "업데이트 체크섬의 파일 이름이 설치 프로그램과 일치하지 않습니다."));
            }
        }
        return parts[0].ToLowerInvariant();
    }

    private static Uri ParseAssetUri(JsonElement asset)
    {
        if (!TryGetString(asset, "browser_download_url", out var url))
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "업데이트 다운로드 주소가 올바르지 않습니다."));
        }
        return ValidateAssetUri(url);
    }

    private static Uri ValidateAssetUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowedHttpsUri(url))
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "업데이트 다운로드 주소가 올바르지 않습니다."));
        }
        return uri;
    }

    private static bool IsAllowedHttpsUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Host, "githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static long ParseAssetSize(JsonElement asset, long maximumBytes)
    {
        if (!asset.TryGetProperty("size", out var sizeElement))
        {
            return 0;
        }
        if (sizeElement.ValueKind != JsonValueKind.Number ||
            !sizeElement.TryGetInt64(out var size) ||
            size <= 0)
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "최신 릴리스의 설치 프로그램 크기가 올바르지 않습니다."));
        }
        if (size > maximumBytes)
        {
            throw new InvalidDataException(
                LocalizationManager.Instance.Translate("업데이트 파일이 너무 큽니다."));
        }
        return size;
    }

    private static string? ParseDigest(JsonElement asset)
    {
        if (!TryGetString(asset, "digest", out var digest) || string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var hash = digest[prefix.Length..].Trim();
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException(LocalizationManager.Instance.Translate(
                "GitHub 릴리스 정보를 해석하지 못했습니다."));
        }
        return hash.ToLowerInvariant();
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        if (element.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.String &&
            property.GetString() is { Length: > 0 } text)
        {
            value = text;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static async Task<string> ComputeFileHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void CleanupOldInstallers(string currentInstallerPath)
    {
        try
        {
            var currentFullPath = Path.GetFullPath(currentInstallerPath);
            foreach (var path in Directory.EnumerateFiles(UpdateDirectory, "FindHistory-Setup-v*.exe"))
            {
                if (string.Equals(Path.GetFullPath(path), currentFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep old update packages when they are temporarily in use.
                }
            }
            foreach (var path in Directory.EnumerateFiles(UpdateDirectory, "*.part"))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of interrupted downloads.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup must never block a verified update.
        }
    }

    public void Dispose() => _httpClient.Dispose();

    private readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? Prerelease)
        : IComparable<SemanticVersion>
    {
        public string Normalized => Prerelease is null
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{Prerelease}";

        public static bool TryParse(string? text, out SemanticVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            var trimmed = text.Trim();
            if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            {
                trimmed = trimmed[1..];
            }
            var metadataIndex = trimmed.IndexOf('+');
            if (metadataIndex >= 0)
            {
                trimmed = trimmed[..metadataIndex];
            }
            string? prerelease = null;
            var prereleaseIndex = trimmed.IndexOf('-');
            if (prereleaseIndex >= 0)
            {
                prerelease = trimmed[(prereleaseIndex + 1)..];
                trimmed = trimmed[..prereleaseIndex];
                if (prerelease.Length == 0 ||
                    prerelease.Split('.').Any(part => part.Length == 0))
                {
                    return false;
                }
            }
            var parts = trimmed.Split('.');
            if (parts.Length != 3 ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            {
                return false;
            }
            version = new SemanticVersion(major, minor, patch, prerelease);
            return true;
        }

        public int CompareTo(SemanticVersion other)
        {
            var numeric = Major.CompareTo(other.Major);
            if (numeric != 0) return numeric;
            numeric = Minor.CompareTo(other.Minor);
            if (numeric != 0) return numeric;
            numeric = Patch.CompareTo(other.Patch);
            if (numeric != 0) return numeric;
            if (Prerelease is null && other.Prerelease is null) return 0;
            if (Prerelease is null) return 1;
            if (other.Prerelease is null) return -1;
            var leftParts = Prerelease.Split('.');
            var rightParts = other.Prerelease.Split('.');
            for (var index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
            {
                var left = leftParts[index];
                var right = rightParts[index];
                var leftNumeric = long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
                var rightNumeric = long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);
                int comparison;
                if (leftNumeric && rightNumeric)
                {
                    comparison = leftNumber.CompareTo(rightNumber);
                }
                else if (leftNumeric != rightNumeric)
                {
                    comparison = leftNumeric ? -1 : 1;
                }
                else
                {
                    comparison = string.CompareOrdinal(left, right);
                }
                if (comparison != 0) return comparison;
            }
            return leftParts.Length.CompareTo(rightParts.Length);
        }
    }
}
