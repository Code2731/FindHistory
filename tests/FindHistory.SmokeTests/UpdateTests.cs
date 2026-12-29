using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FindHistory.Localization;
using FindHistory.Models;
using FindHistory.Services;
using FindHistory.ViewModels;

internal static class UpdateTests
{
    public static async Task RunAsync(string testRoot)
    {
        var previousLanguage = LocalizationManager.Instance.Language;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            await VerifyUpdateServiceAsync(Path.Combine(testRoot, "update-service"));
            await VerifyAuthenticodeVerifierAsync(Path.Combine(testRoot, "authenticode"));
            LocalizationManager.Instance.SetLanguage("ko");
            await VerifyViewModelAsync(Path.Combine(testRoot, "update-view-model"));
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private static async Task VerifyUpdateServiceAsync(string root)
    {
        Directory.CreateDirectory(root);
        var installerBytes = Encoding.UTF8.GetBytes(new string('U', 8192));
        var installerHash = Convert.ToHexString(SHA256.HashData(installerBytes)).ToLowerInvariant();
        const string apiUrl = UpdateService.ReleaseApiUrl;
        const string version = "1.7.0";
        var installerName = $"FindHistory-Setup-v{version}-win-x64.exe";
        var checksumName = $"FindHistory-Setup-v{version}-win-x64.sha256";
        var installerUrl = $"https://github.com/Code2731/FindHistory/releases/download/v{version}/{installerName}";
        var checksumUrl = $"https://github.com/Code2731/FindHistory/releases/download/v{version}/{checksumName}";
        var releaseJson = ReleaseJsonWithNotes($"v{version}", "Release notes line 1\nline 2",
            Asset(installerName, installerUrl, installerBytes.Length, "sha256:" + installerHash),
            Asset(checksumName, checksumUrl, 100));

        var existingResponse = ReleaseJson("v1.6.0");
        var existingHandler = new FakeHttpMessageHandler(_ => TextResponse(existingResponse));
        using (var existingService = CreateService(Path.Combine(root, "existing"), existingHandler))
        {
            var existing = await existingService.CheckForUpdateAsync();
            Check(!existing.IsUpdateAvailable && existing.LatestVersion == "1.6.0" &&
                  existing.InstallerUri is null && existing.ChecksumUri is null,
                "Same-version release was reported as an update.");
            Check(existingHandler.Requests.Count == 1 && existingHandler.Requests[0] == apiUrl,
                "Update check did not use the fixed GitHub release endpoint.");
            Check(existingHandler.LastUserAgent?.StartsWith("FindHistory/1.6.0", StringComparison.Ordinal) == true,
                "Update check did not send the FindHistory user agent.");
        }

        var prereleaseService = CreateService(Path.Combine(root, "prerelease"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson("v1.6.0-rc.2"))));
        var prerelease = await prereleaseService.CheckForUpdateAsync();
        Check(!prerelease.IsUpdateAvailable,
            "Prerelease tag was reported as newer than the stable version.");
        prereleaseService.Dispose();
        var stableInstallerName = "FindHistory-Setup-v1.6.0-win-x64.exe";
        var stableChecksumName = "FindHistory-Setup-v1.6.0-win-x64.sha256";
        var prereleaseCurrentService = CreateService(Path.Combine(root, "prerelease-current"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson("v1.6.0",
                Asset(stableInstallerName, installerUrl, installerBytes.Length),
                Asset(stableChecksumName, checksumUrl, 100)))),
            currentVersion: "1.6.0-rc.1");
        var prereleaseCurrent = await prereleaseCurrentService.CheckForUpdateAsync();
        Check(prereleaseCurrent.IsUpdateAvailable &&
              prereleaseCurrent.LatestVersion == "1.6.0",
            "Stable release was not reported as newer than a prerelease.");
        prereleaseCurrentService.Dispose();

        var updateRoot = Path.Combine(root, "downloads with spaces");
        var handler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl) return TextResponse(releaseJson);
            if (uri == checksumUrl)
                return TextResponse($"{installerHash}  {installerName}\n", mediaType: "text/plain");
            if (uri == installerUrl) return BytesResponse(installerBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using (var service = CreateService(updateRoot, handler))
        {
            var update = await service.CheckForUpdateAsync();
            Check(update.IsUpdateAvailable && update.LatestVersion == version &&
                  update.InstallerFileName == installerName &&
                  update.InstallerSize == installerBytes.Length &&
                  update.InstallerDigest == installerHash &&
                  update.InstallerUri?.AbsoluteUri == installerUrl &&
                  update.ChecksumUri?.AbsoluteUri == checksumUrl,
                "Available update metadata did not match the release assets.");
            Check(update.ReleasePageUrl.Contains("github.com/Code2731/FindHistory", StringComparison.Ordinal),
                "Release page URL was not parsed.");
            Check(update.ReleaseNotes == "Release notes line 1\nline 2",
                "Release notes were not parsed.");
            Check(update.PublishedAt == new DateTimeOffset(2026, 12, 20, 8, 30, 0, TimeSpan.Zero),
                "Release publish date was not parsed.");

            var oldInstaller = Path.Combine(updateRoot, "FindHistory-Setup-v1.0.0-win-x64.exe");
            Directory.CreateDirectory(updateRoot);
            await File.WriteAllTextAsync(oldInstaller, "old");
            var progress = new RecordingProgress();
            var downloaded = await service.DownloadAndVerifyAsync(update, progress);
            Check(downloaded.InstallerPath == Path.Combine(updateRoot, installerName) &&
                  downloaded.Sha256 == installerHash &&
                  downloaded.SignatureState == AuthenticodeSignatureState.Unsigned &&
                  await File.ReadAllBytesAsync(downloaded.InstallerPath) is var saved &&
                  saved.SequenceEqual(installerBytes),
                "Downloaded update did not match the verified bytes.");
            Check(progress.Values.Contains(1.0) &&
                  progress.Values.All(value => value is >= 0 and <= 1),
                "Update download progress was not reported within 0..1.");
            Check(!File.Exists(oldInstaller) &&
                  !Directory.EnumerateFiles(updateRoot, "*.part").Any(),
                "Verified update did not clean up old or partial files.");
            var installerRequests = handler.Count(installerUrl);
            var progressAgain = new RecordingProgress();
            var reused = await service.DownloadAndVerifyAsync(update, progressAgain);
            Check(reused.InstallerPath == downloaded.InstallerPath &&
                  handler.Count(installerUrl) == installerRequests &&
                  progressAgain.Values.Contains(1.0),
                "Verified existing installer was not reused.");
        }

        LocalizationManager.Instance.SetLanguage("en");
        var missingInstaller = CreateService(Path.Combine(root, "missing-installer"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson($"v{version}",
                Asset(checksumName, checksumUrl, 100)))));
        var missingInstallerError = await CaptureAsync(() => missingInstaller.CheckForUpdateAsync());
        missingInstaller.Dispose();
        Check(missingInstallerError?.Message ==
              "The latest release does not include an installer for this computer's architecture.",
            $"Missing installer error was not localized: {missingInstallerError?.Message}");

        var missingChecksum = CreateService(Path.Combine(root, "missing-checksum"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson($"v{version}",
                Asset(installerName, installerUrl, installerBytes.Length)))));
        var missingChecksumError = await CaptureAsync(() => missingChecksum.CheckForUpdateAsync());
        missingChecksum.Dispose();
        Check(missingChecksumError?.Message ==
              "The latest release does not include a checksum file for this computer's architecture.",
            $"Missing checksum error was not localized: {missingChecksumError?.Message}");

        var invalidTagService = CreateService(Path.Combine(root, "invalid-tag"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson("not-a-version"))));
        var invalidTagError = await CaptureAsync(() => invalidTagService.CheckForUpdateAsync());
        invalidTagService.Dispose();
        Check(invalidTagError is InvalidDataException &&
              invalidTagError.Message == "The latest release version format is invalid.",
            "Invalid release tag was not rejected.");

        var invalidJsonService = CreateService(Path.Combine(root, "invalid-json"),
            new FakeHttpMessageHandler(_ => TextResponse("{ not json")));
        var invalidJsonError = await CaptureAsync(() => invalidJsonService.CheckForUpdateAsync());
        invalidJsonService.Dispose();
        Check(invalidJsonError is InvalidDataException &&
              invalidJsonError.Message == "Could not parse the GitHub release information.",
            "Invalid release JSON was not rejected.");

        var httpErrorService = CreateService(Path.Combine(root, "http-error"),
            new FakeHttpMessageHandler(_ => TextResponse("{}", HttpStatusCode.InternalServerError)));
        var httpError = await CaptureAsync(() => httpErrorService.CheckForUpdateAsync());
        httpErrorService.Dispose();
        Check(httpError is HttpRequestException &&
              httpError.Message == "GitHub release check failed: HTTP 500",
            $"HTTP update check error was not localized: {httpError?.Message}");

        var badUrlService = CreateService(Path.Combine(root, "bad-url"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson($"v{version}",
                Asset(installerName, "http://example.com/" + installerName, installerBytes.Length),
                Asset(checksumName, checksumUrl, 100)))));
        var badUrlError = await CaptureAsync(() => badUrlService.CheckForUpdateAsync());
        badUrlService.Dispose();
        Check(badUrlError is InvalidDataException &&
              badUrlError.Message == "The update download address is invalid.",
            "Non-HTTPS/non-GitHub asset URL was not rejected.");

        var tooLargeService = CreateService(Path.Combine(root, "too-large-asset"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson($"v{version}",
                Asset(installerName, installerUrl, UpdateService.MaximumInstallerBytes + 1),
                Asset(checksumName, checksumUrl, 100)))));
        var tooLargeError = await CaptureAsync(() => tooLargeService.CheckForUpdateAsync());
        tooLargeService.Dispose();
        Check(tooLargeError is InvalidDataException &&
              tooLargeError.Message == "The update file is too large.",
            "Oversized installer asset was not rejected.");

        var arm64InstallerName = $"FindHistory-Setup-v{version}-win-arm64.exe";
        var arm64ChecksumName = $"FindHistory-Setup-v{version}-win-arm64.sha256";
        var arm64Service = CreateService(Path.Combine(root, "arm64"),
            new FakeHttpMessageHandler(_ => TextResponse(ReleaseJson($"v{version}",
                Asset(installerName, installerUrl, installerBytes.Length),
                Asset(checksumName, checksumUrl, 100),
                Asset(arm64InstallerName, installerUrl.Replace(installerName, arm64InstallerName),
                    installerBytes.Length),
                Asset(arm64ChecksumName, checksumUrl.Replace(checksumName, arm64ChecksumName), 100)))),
            runtimeIdentifier: "win-arm64");
        var arm64Update = await arm64Service.CheckForUpdateAsync();
        arm64Service.Dispose();
        Check(arm64Update.InstallerFileName == arm64InstallerName,
            "ARM64 update check did not select the ARM64 installer.");

        var releaseJsonWithoutDigest = ReleaseJson($"v{version}",
            Asset(installerName, installerUrl, installerBytes.Length),
            Asset(checksumName, checksumUrl, 100));
        var checksumMismatchHandler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl) return TextResponse(releaseJsonWithoutDigest);
            if (uri == checksumUrl)
                return TextResponse($"{new string('0', 64)}  {installerName}\n", mediaType: "text/plain");
            if (uri == installerUrl) return BytesResponse(installerBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var checksumMismatchRoot = Path.Combine(root, "checksum-mismatch");
        using (var service = CreateService(checksumMismatchRoot, checksumMismatchHandler))
        {
            var update = await service.CheckForUpdateAsync();
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(update));
            Check(error is InvalidDataException &&
                  error.Message == "The downloaded update failed SHA-256 verification.",
                $"Checksum mismatch was not rejected: {error?.Message}");
            Check(!Directory.Exists(checksumMismatchRoot) ||
                  !Directory.EnumerateFileSystemEntries(checksumMismatchRoot).Any(),
                "Checksum mismatch left a partial or final file behind.");
        }

        var checksumNameMismatchHandler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl) return TextResponse(releaseJson);
            if (uri == checksumUrl)
                return TextResponse($"{installerHash}  WrongInstaller.exe\n", mediaType: "text/plain");
            return BytesResponse(installerBytes);
        });
        using (var service = CreateService(Path.Combine(root, "checksum-name-mismatch"),
                   checksumNameMismatchHandler))
        {
            var update = await service.CheckForUpdateAsync();
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(update));
            Check(error is InvalidDataException &&
                  error.Message == "The file name in the update checksum does not match the installer.",
                $"Checksum file-name mismatch was not rejected: {error?.Message}");
            Check(checksumNameMismatchHandler.Count(installerUrl) == 0,
                "Installer was downloaded despite a checksum filename mismatch.");
        }

        var digestMismatchJson = ReleaseJson($"v{version}",
            Asset(installerName, installerUrl, installerBytes.Length, "sha256:" + new string('0', 64)),
            Asset(checksumName, checksumUrl, 100));
        var digestMismatchHandler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl) return TextResponse(digestMismatchJson);
            if (uri == checksumUrl)
                return TextResponse($"{installerHash}  {installerName}\n", mediaType: "text/plain");
            if (uri == installerUrl) return BytesResponse(installerBytes);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using (var service = CreateService(Path.Combine(root, "digest-mismatch"), digestMismatchHandler))
        {
            var update = await service.CheckForUpdateAsync();
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(update));
            Check(error is InvalidDataException &&
                  error.Message == "The update checksum does not match the GitHub release information.",
                $"Digest confirmation mismatch was not rejected: {error?.Message}");
            Check(digestMismatchHandler.Count(installerUrl) == 0,
                "Installer was downloaded despite digest confirmation mismatch.");
        }

        var downloadErrorHandler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl) return TextResponse(releaseJson);
            if (uri == checksumUrl)
                return TextResponse($"{installerHash}  {installerName}\n", mediaType: "text/plain");
            return TextResponse("error", HttpStatusCode.InternalServerError);
        });
        using (var service = CreateService(Path.Combine(root, "download-error"), downloadErrorHandler))
        {
            var update = await service.CheckForUpdateAsync();
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(update));
            Check(error is HttpRequestException &&
                  error.Message == "Update download failed: HTTP 500",
                $"Download HTTP error was not localized: {error?.Message}");
        }

        var smallLimitRoot = Path.Combine(root, "small-limit");
        var smallLimitService = CreateService(smallLimitRoot,
            new FakeHttpMessageHandler(request =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri == checksumUrl)
                    return TextResponse($"{installerHash}  {installerName}\n", mediaType: "text/plain");
                return BytesResponse(installerBytes);
            }),
            maximumInstallerBytes: 16);
        var smallLimitUpdate = new UpdateCheckResult(true, "1.6.0", version,
            ReleaseServicePage(), UriFor(installerUrl), UriFor(checksumUrl), installerName, 0, installerHash);
        var smallLimitError = await CaptureAsync(() => smallLimitService.DownloadAndVerifyAsync(smallLimitUpdate));
        smallLimitService.Dispose();
        Check(smallLimitError is InvalidDataException &&
              smallLimitError.Message == "The update file is too large.",
            $"Oversized download was not rejected: {smallLimitError?.Message}");
        Check(!Directory.EnumerateFileSystemEntries(smallLimitRoot).Any(),
            "Oversized download left a partial file behind.");

        var incompleteRoot = Path.Combine(root, "incomplete");
        using (var service = CreateService(incompleteRoot,
                   new FakeHttpMessageHandler(request =>
                   {
                       var uri = request.RequestUri!.AbsoluteUri;
                       if (uri == checksumUrl)
                           return TextResponse($"{installerHash}  {installerName}\n", mediaType: "text/plain");
                       return BytesResponse(installerBytes);
                   })))
        {
            var incompleteUpdate = new UpdateCheckResult(true, "1.6.0", version,
                ReleaseServicePage(), UriFor(installerUrl), UriFor(checksumUrl), installerName,
                installerBytes.Length + 10, installerHash);
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(incompleteUpdate));
            Check(error is InvalidDataException &&
                  error.Message == "The update download did not complete.",
                $"Incomplete download was not rejected: {error?.Message}");
        }

        var noUpdateService = CreateService(Path.Combine(root, "no-update"),
            new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var noUpdate = new UpdateCheckResult(false, "1.6.0", "1.6.0", ReleaseServicePage(),
            null, null, null, 0, null);
        var noUpdateError = await CaptureAsync(() => noUpdateService.DownloadAndVerifyAsync(noUpdate));
        noUpdateService.Dispose();
        Check(noUpdateError is InvalidOperationException &&
              noUpdateError.Message == "There is no update to download.",
            "Downloading with no available update was not rejected.");

        var invalidSignatureVerifier = new FakeSignatureVerifier
        {
            State = AuthenticodeSignatureState.Invalid
        };
        var invalidSignatureRoot = Path.Combine(root, "invalid-signature");
        using (var service = CreateService(invalidSignatureRoot, handler,
                   signatureVerifier: invalidSignatureVerifier))
        {
            var update = await service.CheckForUpdateAsync();
            var error = await CaptureAsync(() => service.DownloadAndVerifyAsync(update));
            Check(error is InvalidDataException &&
                  error.Message == "The update installer's Authenticode signature is not valid.",
                $"Invalid Authenticode signature was not rejected: {error?.Message}");
            Check(invalidSignatureVerifier.VerifiedPaths.Count == 1 &&
                  invalidSignatureVerifier.VerifiedPaths[0].EndsWith(".exe.part",
                      StringComparison.OrdinalIgnoreCase) &&
                  !Directory.EnumerateFileSystemEntries(invalidSignatureRoot).Any(),
                "Invalid signature verification did not inspect the temporary file or clean it up.");
        }

        var validSignatureVerifier = new FakeSignatureVerifier
        {
            State = AuthenticodeSignatureState.Valid
        };
        var validSignatureRoot = Path.Combine(root, "valid-signature");
        using (var service = CreateService(validSignatureRoot, handler,
                   signatureVerifier: validSignatureVerifier))
        {
            var update = await service.CheckForUpdateAsync();
            var downloaded = await service.DownloadAndVerifyAsync(update);
            var reused = await service.DownloadAndVerifyAsync(update);
            Check(downloaded.SignatureState == AuthenticodeSignatureState.Valid &&
                  reused.SignatureState == AuthenticodeSignatureState.Valid &&
                  validSignatureVerifier.VerifiedPaths.Count == 2 &&
                  validSignatureVerifier.VerifiedPaths[0].EndsWith(".exe.part",
                      StringComparison.OrdinalIgnoreCase) &&
                  validSignatureVerifier.VerifiedPaths[1] ==
                  Path.Combine(validSignatureRoot, installerName),
                "Valid Authenticode signature was not recorded for downloaded and reused installers.");
        }
    }

    private static async Task VerifyAuthenticodeVerifierAsync(string root)
    {
        Directory.CreateDirectory(root);
        var verifier = new AuthenticodeSignatureVerifier();
        var dotnetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "dotnet", "dotnet.exe");
        Check(File.Exists(dotnetPath), "Signed dotnet.exe was not found for authenticode test.");
        Check(verifier.Verify(dotnetPath) == AuthenticodeSignatureState.Valid,
            "System signed executable was not recognized as valid.");
        var unsignedExe = Path.Combine(AppContext.BaseDirectory, "FindHistory.exe");
        Check(File.Exists(unsignedExe) && verifier.Verify(unsignedExe) == AuthenticodeSignatureState.Unsigned,
            "Unsigned FindHistory executable was not recognized as unsigned.");
        var tamperedPath = Path.Combine(root, "tampered-dotnet.exe");
        await File.WriteAllBytesAsync(tamperedPath, await File.ReadAllBytesAsync(dotnetPath));
        var tamperedBytes = await File.ReadAllBytesAsync(tamperedPath);
        tamperedBytes[tamperedBytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(tamperedPath, tamperedBytes);
        Check(verifier.Verify(tamperedPath) == AuthenticodeSignatureState.Invalid,
            "Tampered signed executable was not recognized as invalid.");
        Exception? missing = null;
        try
        {
            verifier.Verify(Path.Combine(root, "missing.exe"));
        }
        catch (Exception ex)
        {
            missing = ex;
        }
        Check(missing is FileNotFoundException,
            "Missing file for signature verification did not throw FileNotFoundException.");
    }

    private static async Task VerifyViewModelAsync(string root)
    {
        Directory.CreateDirectory(root);
        var dataRoot = Path.Combine(root, "data");
        var recent = Path.Combine(root, "recent");
        Directory.CreateDirectory(recent);
        var updateRoot = Path.Combine(dataRoot, "Updates");
        const string version = "99.0.0";
        var installerBytes = Encoding.UTF8.GetBytes(new string('V', 4096));
        var installerHash = Convert.ToHexString(SHA256.HashData(installerBytes)).ToLowerInvariant();
        var installerName = $"FindHistory-Setup-v{version}-win-x64.exe";
        var checksumName = $"FindHistory-Setup-v{version}-win-x64.sha256";
        var installerUrl = $"https://github.com/Code2731/FindHistory/releases/download/v{version}/{installerName}";
        var checksumUrl = $"https://github.com/Code2731/FindHistory/releases/download/v{version}/{checksumName}";
        var releaseJson = ReleaseJsonWithNotes($"v{version}", "Important update notes.",
            Asset(installerName, installerUrl, installerBytes.Length, "sha256:" + installerHash),
            Asset(checksumName, checksumUrl, 100));
        var checksumText = $"{installerHash}  {installerName}\n";
        const string apiUrl = UpdateService.ReleaseApiUrl;
        var apiStatus = HttpStatusCode.OK;
        var checksumFailure = false;
        var chunkedDownload = false;
        var blockingInstaller = false;
        var blockingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == apiUrl)
                return apiStatus == HttpStatusCode.OK
                    ? TextResponse(releaseJson)
                    : TextResponse("{}", apiStatus);
            if (uri == checksumUrl)
                return checksumFailure
                    ? TextResponse("error", HttpStatusCode.InternalServerError)
                    : TextResponse(checksumText, mediaType: "text/plain");
            if (uri == installerUrl)
            {
                if (blockingInstaller)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StreamContent(new BlockingReadStream(blockingStarted))
                    };
                }
                return chunkedDownload
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StreamContent(new ChunkedReadStream(installerBytes, 1024))
                    }
                    : BytesResponse(installerBytes);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var settings = new AppSettingsService(Path.Combine(dataRoot, "settings.json"));
        settings.SetRecordingPaused(true);
        await using var database = new RecentDatabase(Path.Combine(dataRoot, "history.db"));
        await database.InitializeAsync();
        var log = new AppLogService(Path.Combine(dataRoot, "logs"));
        await using var monitor = new RecentItemsMonitor(database, new ShortcutResolver(), recent, log, settings);
        using var updateService = new UpdateService(updateRoot, handler, "1.6.0", "win-x64",
            apiUrl, TimeSpan.FromSeconds(5), signatureVerifier: new FakeSignatureVerifier());
        using var vm = new MainViewModel(database, monitor, new AutoStartService(), settings, log,
            autoRetention: null, updateService: updateService);
        await vm.InitializeAsync();
        Check(vm.UpdateStatusText == "업데이트를 확인하지 않았습니다." &&
              !vm.IsUpdateAvailable && !IsUpdateDownloadEnabled(vm) && vm.IsUpdateCheckEnabled &&
              !vm.CanDownloadUpdate && !vm.IsUpdateReady &&
              vm.UpdateCurrentVersionText.Contains(vm.AppVersionText, StringComparison.Ordinal),
            "Initial update UI state is incorrect.");

        Check(await vm.CheckForUpdatesAsync(), "Update check command failed.");
        var releaseLocalDate = new DateTimeOffset(2026, 12, 20, 8, 30, 0, TimeSpan.Zero)
            .ToLocalTime().ToString("yyyy-MM-dd");
        Check(vm.IsUpdateAvailable && IsUpdateDownloadEnabled(vm) && vm.CanDownloadUpdate &&
              !vm.IsUpdateReady && vm.IsUpdateCheckEnabled &&
              vm.AvailableUpdateVersion == version &&
              vm.UpdateReleasePageUrl == $"https://github.com/Code2731/FindHistory/releases/tag/v{version}" &&
              vm.HasUpdateReleaseNotes && vm.UpdateReleaseNotes == "Important update notes." &&
              vm.HasUpdateReleaseMetadata &&
              vm.UpdateReleaseMetadataText ==
              $"릴리스 날짜: {releaseLocalDate} · 설치 프로그램 크기: 4 KB" &&
              vm.UpdateStatusText == $"새 버전 v{version}을(를) 사용할 수 있습니다.",
            "Update available UI state is incorrect.");

        vm.SelectedLanguage = "en";
        Check(vm.UpdateStatusText == $"A new version is available: v{version}." &&
              vm.UpdateCurrentVersionText.StartsWith("Current version: v1.6.0", StringComparison.Ordinal) &&
              vm.UpdateReleaseMetadataText ==
              $"Released: {releaseLocalDate} · Installer size: 4 KB",
            "Update UI text was not translated to English.");
        vm.SelectedLanguage = "ko";

        blockingInstaller = true;
        var cancelledDownload = vm.DownloadUpdateAsync();
        await blockingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(vm.IsUpdateDownloading && !vm.CanDownloadUpdate && !vm.IsUpdateReady,
            "Update download state before cancellation is incorrect.");
        vm.CancelUpdateDownload();
        Check(!await cancelledDownload, "Cancelled update download reported success.");
        blockingInstaller = false;
        Check(vm.UpdateStatusText == "업데이트 다운로드가 취소되었습니다." &&
              IsUpdateDownloadEnabled(vm) && vm.CanDownloadUpdate &&
              !vm.IsUpdateDownloading && !vm.IsUpdateReady &&
              !(Directory.Exists(updateRoot) && Directory.EnumerateFileSystemEntries(updateRoot).Any()),
            "Cancelled update download state or temporary file cleanup is incorrect.");
        Check(!Directory.EnumerateFiles(Path.Combine(dataRoot, "logs"))
                .SelectMany(path => File.ReadAllLines(path))
                .Any(line => line.Contains("Update download cancelled.", StringComparison.Ordinal) &&
                             line.Contains(root, StringComparison.OrdinalIgnoreCase)),
            "Update cancellation log leaked local paths.");

        var progressStatuses = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.UpdateStatusText) && vm.IsUpdateDownloading)
            {
                lock (progressStatuses)
                {
                    progressStatuses.Add(vm.UpdateStatusText);
                }
            }
        };
        chunkedDownload = true;
        Check(await vm.DownloadUpdateAsync(), "Update download command failed.");
        chunkedDownload = false;
        var expectedInstaller = Path.Combine(updateRoot, installerName);
        Check(vm.DownloadedUpdatePath == expectedInstaller && File.Exists(expectedInstaller) &&
              (await File.ReadAllBytesAsync(expectedInstaller)).SequenceEqual(installerBytes) &&
              vm.IsUpdateReady && !vm.CanDownloadUpdate && !vm.IsUpdateDownloading &&
              vm.UpdateDownloadPercent == 100 &&
              progressStatuses.Any(status => status ==
                  "v99.0.0 다운로드 및 검증 중… 25%") &&
              vm.UpdateStatusText ==
              "업데이트 설치 프로그램이 준비되었습니다. 트레이에서 FindHistory를 종료한 뒤 실행하세요.",
            "Update download, progress, verification, or ready state failed.");

        checksumFailure = true;
        Check(!await vm.DownloadUpdateAsync(), "Failed update checksum reported success.");
        Check(!vm.IsUpdateReady && IsUpdateDownloadEnabled(vm) && vm.CanDownloadUpdate &&
              vm.UpdateStatusText.StartsWith("업데이트 다운로드 실패:", StringComparison.Ordinal) &&
              vm.UpdateStatusText.Contains("HTTP 500", StringComparison.Ordinal) &&
              File.Exists(expectedInstaller),
            "Failed update download UI state is incorrect.");
        checksumFailure = false;
        Check(await vm.CheckForUpdatesAsync() && vm.CanDownloadUpdate,
            "Retry update check after download failure failed.");
        Check(await vm.DownloadUpdateAsync() && vm.IsUpdateReady &&
              vm.DownloadedUpdatePath == expectedInstaller,
            "Verified existing update installer was not reused.");

        apiStatus = HttpStatusCode.InternalServerError;
        Check(!await vm.CheckForUpdatesAsync(), "Failed update check reported success.");
        Check(!vm.IsUpdateAvailable && !IsUpdateDownloadEnabled(vm) && vm.IsUpdateCheckEnabled &&
              !vm.CanDownloadUpdate && !vm.HasUpdateReleaseNotes &&
              vm.UpdateReleaseNotes.Length == 0 && vm.UpdateReleasePageUrl is null &&
              !vm.HasUpdateReleaseMetadata && vm.UpdateReleaseMetadataText.Length == 0 &&
              vm.UpdateStatusText.StartsWith("업데이트 확인 실패:", StringComparison.Ordinal) &&
              vm.UpdateStatusText.Contains("HTTP 500", StringComparison.Ordinal),
            "Failed update check UI state is incorrect.");

        var logText = string.Join("\n", Directory.EnumerateFiles(Path.Combine(dataRoot, "logs"))
            .Select(File.ReadAllText));
        var updateLogLines = logText.Split('\n')
            .Where(line => line.Contains("Update", StringComparison.Ordinal))
            .ToArray();
        Check(updateLogLines.Any(line => line.Contains("version=99.0.0", StringComparison.Ordinal)) &&
              updateLogLines.All(line => !line.Contains(root, StringComparison.OrdinalIgnoreCase)),
            "Update logs did not record version results or leaked local paths.");
    }

    private static bool IsUpdateDownloadEnabled(MainViewModel viewModel) => viewModel.IsUpdateDownloadEnabled;

    private static UpdateService CreateService(
        string updateDirectory,
        FakeHttpMessageHandler handler,
        string currentVersion = "1.6.0",
        string runtimeIdentifier = "win-x64",
        long maximumInstallerBytes = UpdateService.MaximumInstallerBytes,
        IAuthenticodeSignatureVerifier? signatureVerifier = null) =>
        new(updateDirectory, handler, currentVersion, runtimeIdentifier,
            UpdateService.ReleaseApiUrl, TimeSpan.FromSeconds(5), maximumInstallerBytes,
            signatureVerifier ?? new FakeSignatureVerifier());

    private static string ReleaseJson(string tag, params Dictionary<string, object?>[] assets) =>
        ReleaseJsonWithNotes(tag, null, assets);

    private static string ReleaseJsonWithNotes(
        string tag,
        string? body,
        params Dictionary<string, object?>[] assets)
    {
        var payload = new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["html_url"] = $"https://github.com/Code2731/FindHistory/releases/tag/{tag}",
            ["published_at"] = "2026-12-20T08:30:00Z",
            ["assets"] = assets
        };
        if (body is not null)
        {
            payload["body"] = body;
        }
        return JsonSerializer.Serialize(payload);
    }

    private static Dictionary<string, object?> Asset(
        string name,
        string url,
        long? size = null,
        string? digest = null)
    {
        var asset = new Dictionary<string, object?>
        {
            ["name"] = name,
            ["browser_download_url"] = url
        };
        if (size is not null) asset["size"] = size.Value;
        if (digest is not null) asset["digest"] = digest;
        return asset;
    }

    private static string ReleaseServicePage() =>
        "https://github.com/Code2731/FindHistory/releases/latest";

    private static Uri UriFor(string url) => new(url);

    private static HttpResponseMessage TextResponse(
        string text,
        HttpStatusCode status = HttpStatusCode.OK,
        string mediaType = "application/json") =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, mediaType) };

    private static HttpResponseMessage BytesResponse(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class BlockingReadStream(TaskCompletionSource started) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WaitForCancellationAsync(cancellationToken);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(WaitForCancellationAsync(cancellationToken));

        private async Task<int> WaitForCancellationAsync(CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var length = Math.Min(Math.Min(count, chunkSize), data.Length - _position);
            if (length <= 0)
            {
                return 0;
            }
            Buffer.BlockCopy(data, _position, buffer, offset, length);
            _position += length;
            return length;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            var length = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _position);
            if (length <= 0)
            {
                return 0;
            }
            data.AsSpan(_position, length).CopyTo(buffer.Span);
            _position += length;
            return length;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RecordingProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    private sealed class FakeSignatureVerifier : IAuthenticodeSignatureVerifier
    {
        public AuthenticodeSignatureState State { get; set; } = AuthenticodeSignatureState.Unsigned;
        public List<string> VerifiedPaths { get; } = [];

        public AuthenticodeSignatureState Verify(string filePath)
        {
            VerifiedPaths.Add(filePath);
            return State;
        }
    }

    private sealed class FakeHttpMessageHandler(
        Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string? LastUserAgent { get; private set; }

        public int Count(string uri) => Requests.Count(request => request == uri);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri?.AbsoluteUri ?? string.Empty);
            LastUserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(handler(request));
        }
    }
}
