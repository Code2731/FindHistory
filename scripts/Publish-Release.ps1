[CmdletBinding()]
param(
    [ValidateRange(1, 100)][int]$KeepReleases = 5,
    [ValidateRange(1, 100)][int]$KeepBackups = 5,
    [string]$IsccPath,
    [string]$SigningCertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [string]$SignToolPath
)
$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$artifacts = Join-Path $workspace 'artifacts'
. (Join-Path $PSScriptRoot 'Update-PublishDirectory.ps1')
. (Join-Path $PSScriptRoot 'Remove-OldArtifacts.ps1')
. (Join-Path $PSScriptRoot 'New-ReleaseZip.ps1')
. (Join-Path $PSScriptRoot 'Get-ProjectVersion.ps1')
. (Join-Path $PSScriptRoot 'Assert-PeArchitecture.ps1')
. (Join-Path $PSScriptRoot 'Find-InnoSetup.ps1')
. (Join-Path $PSScriptRoot 'New-Installer.ps1')
. (Join-Path $PSScriptRoot 'Sign-ReleaseArtifacts.ps1')
. (Join-Path $PSScriptRoot 'New-ReleaseManifest.ps1')
$signingEnabled = ![string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)
if (!$signingEnabled -and
    ($PSBoundParameters.ContainsKey('SignToolPath') -or $PSBoundParameters.ContainsKey('TimestampUrl'))) {
    throw 'Signing options require -SigningCertificateThumbprint.'
}
if ($signingEnabled -and
    ($SigningCertificateThumbprint -replace '\s+', '') -notmatch '^[0-9A-Fa-f]{40}$') {
    throw "Invalid signing certificate thumbprint: $SigningCertificateThumbprint"
}
$lockPath = Join-Path $artifacts 'publish.lock'
$lockStream = $null
try {
    [IO.Directory]::CreateDirectory($artifacts) | Out-Null
    try {
        $lockStream = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    }
    catch {
        throw "Another publish is already running (lock: $lockPath). Wait for it to finish."
    }
    Assert-PublishDirectoryNotInUse -PublishDirectory (Join-Path $workspace 'publish') `
        -Message 'Exit FindHistory from the tray menu before publishing.'
    $iscc = Find-InnoSetup -IsccPath $IsccPath
    if ($signingEnabled) {
        [void](Find-SignTool -SignToolPath $SignToolPath)
    }
    Push-Location $workspace
    try {
        dotnet build FindHistory.sln -c Release
        if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
        dotnet run --project tests/FindHistory.SmokeTests -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw 'Smoke tests failed.' }
        & (Join-Path $workspace 'tests/PublishDirectory.Tests.ps1')
        $version = Get-ProjectVersion -ProjectPath (Join-Path $workspace 'FindHistory.csproj')
        $runId = [Guid]::NewGuid().ToString('N')
        $release = Join-Path $artifacts "release-v$version-$runId"
        $payloads = @{}
        $releaseZips = @()
        $releaseInstallers = @()
        $manifestArtifacts = @()
        foreach ($runtime in @('win-x64', 'win-arm64')) {
            $payload = Join-Path $release $runtime
            dotnet publish FindHistory.csproj -c Release -r $runtime --self-contained true -o $payload
            if ($LASTEXITCODE -ne 0) { throw "Windows $runtime publish failed." }
            Assert-PeArchitecture -Path (Join-Path $payload 'FindHistory.exe') -RuntimeIdentifier $runtime
            Assert-PeArchitecture -Path (Join-Path $payload 'e_sqlcipher.dll') -RuntimeIdentifier $runtime
            if ($signingEnabled) {
                $payloadSigningTargets = @('FindHistory.exe', 'FindHistory.dll',
                    'FindHistory.JumpList.dll', 'e_sqlcipher.dll') |
                    ForEach-Object { Join-Path $payload $_ } |
                    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
                [void](Invoke-ArtifactSigning -Paths @($payloadSigningTargets) `
                    -CertificateThumbprint $SigningCertificateThumbprint `
                    -TimestampUrl $TimestampUrl -SignToolPath $SignToolPath)
                Write-Output "Signed payload binaries ($runtime): $(@($payloadSigningTargets).Count)"
            }
            $zipName = "FindHistory-v$version-$runtime.zip"
            $zip = Join-Path $release $zipName
            New-ReleaseZip -SourceDirectory $payload -DestinationPath $zip
            $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
            [IO.File]::WriteAllText((Join-Path $release "FindHistory-v$version-$runtime.sha256"),
                "$hash  $zipName`n", [Text.UTF8Encoding]::new($false))
            $installer = New-Installer -PayloadDirectory $payload -RuntimeIdentifier $runtime `
                -Version $version -OutputDirectory $release -IsccPath $iscc
            if ($signingEnabled) {
                [void](Invoke-ArtifactSigning -Paths @($installer.InstallerPath) `
                    -CertificateThumbprint $SigningCertificateThumbprint `
                    -TimestampUrl $TimestampUrl -SignToolPath $SignToolPath)
                $installerHash = (Get-FileHash -LiteralPath $installer.InstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
                [IO.File]::WriteAllText($installer.ChecksumPath, "$installerHash  $($installer.FileName)`n",
                    [Text.UTF8Encoding]::new($false))
                $installer.Sha256 = $installerHash
                Write-Output "Signed installer ($runtime): $($installer.InstallerPath)"
            }
            $payloads[$runtime] = $payload
            $releaseZips += $zip
            $releaseInstallers += $installer.InstallerPath
            $manifestArtifacts += [PSCustomObject]@{
                Runtime = $runtime; Kind = 'zip'; Path = $zip
            }
            $manifestArtifacts += [PSCustomObject]@{
                Runtime = $runtime; Kind = 'installer'; Path = $installer.InstallerPath
            }
            Write-Output "Release ZIP ($runtime): $zip"
            Write-Output "Installer ($runtime): $($installer.InstallerPath)"
        }
        $manifestPath = Join-Path $release "FindHistory-v$version-release-manifest.json"
        $manifest = New-ReleaseManifest -Version $version -OutputPath $manifestPath `
            -Artifacts $manifestArtifacts
        $manifestCheck = Test-ReleaseManifest -ManifestPath $manifest.ManifestPath -BaseDirectory $release
        Write-Output "Release manifest: $($manifest.ManifestPath) ($($manifestCheck.ArtifactCount) artifacts)"
        if (!$signingEnabled) {
            Write-Output 'Code signing: skipped (no certificate thumbprint supplied).'
        }
        # Keep the primary publish directory on the existing x64 payload. ARM64 is packaged
        # alongside it so a release can attach both without changing the running deployment.
        Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $payloads['win-x64'] | Format-List
        $removedStages = Remove-OldArtifacts -ArtifactsRoot $artifacts -Pattern 'publish-stage-*' -Keep 0
        $removedBackups = Remove-OldArtifacts -ArtifactsRoot $artifacts -Pattern 'publish-before-update-*' -Keep $KeepBackups
        $removedReleases = Remove-OldArtifacts -ArtifactsRoot $artifacts -Pattern 'release-v*' -Keep $KeepReleases
        Write-Output "Retention: removed $removedStages stale stage(s), $removedBackups backup(s), $removedReleases release(s)."
        Write-Output "Release ZIPs: $($releaseZips -join ', ')"
        Write-Output "Release installers: $($releaseInstallers -join ', ')"
        Write-Output 'Local packaging completed. GitHub publishing is a separate, explicitly requested step.'
    }
    finally { Pop-Location }
}
finally {
    if ($null -ne $lockStream) { $lockStream.Dispose() }
}
