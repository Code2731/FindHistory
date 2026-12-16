[CmdletBinding()]
param(
    [ValidateRange(1, 100)][int]$KeepReleases = 5,
    [ValidateRange(1, 100)][int]$KeepBackups = 5,
    [string]$IsccPath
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
        foreach ($runtime in @('win-x64', 'win-arm64')) {
            $payload = Join-Path $release $runtime
            dotnet publish FindHistory.csproj -c Release -r $runtime --self-contained true -o $payload
            if ($LASTEXITCODE -ne 0) { throw "Windows $runtime publish failed." }
            Assert-PeArchitecture -Path (Join-Path $payload 'FindHistory.exe') -RuntimeIdentifier $runtime
            Assert-PeArchitecture -Path (Join-Path $payload 'e_sqlcipher.dll') -RuntimeIdentifier $runtime
            $zipName = "FindHistory-v$version-$runtime.zip"
            $zip = Join-Path $release $zipName
            New-ReleaseZip -SourceDirectory $payload -DestinationPath $zip
            $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
            [IO.File]::WriteAllText((Join-Path $release "FindHistory-v$version-$runtime.sha256"),
                "$hash  $zipName`n", [Text.UTF8Encoding]::new($false))
            $installer = New-Installer -PayloadDirectory $payload -RuntimeIdentifier $runtime `
                -Version $version -OutputDirectory $release -IsccPath $iscc
            $payloads[$runtime] = $payload
            $releaseZips += $zip
            $releaseInstallers += $installer.InstallerPath
            Write-Output "Release ZIP ($runtime): $zip"
            Write-Output "Installer ($runtime): $($installer.InstallerPath)"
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
