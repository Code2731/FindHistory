$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/Update-PublishDirectory.ps1')
. (Join-Path $PSScriptRoot '../scripts/Remove-OldArtifacts.ps1')
. (Join-Path $PSScriptRoot '../scripts/New-ReleaseZip.ps1')
. (Join-Path $PSScriptRoot '../scripts/Get-ProjectVersion.ps1')
. (Join-Path $PSScriptRoot '../scripts/Assert-PeArchitecture.ps1')
$workspace = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/publish-test-' + [Guid]::NewGuid().ToString('N'))
try {
    $source = Join-Path $workspace 'artifacts/payload'
    $target = Join-Path $workspace 'publish'
    [IO.Directory]::CreateDirectory($source) | Out-Null
    [IO.Directory]::CreateDirectory($target) | Out-Null
    [IO.File]::WriteAllText((Join-Path $source 'FindHistory.exe'), 'new-exe')
    [IO.File]::WriteAllText((Join-Path $source 'FindHistory.dll'), 'new-dll')
    [IO.File]::WriteAllText((Join-Path $target 'old-file.txt'), 'previous-publish')
    $result = Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $source
    if ($result.VerifiedFiles -ne 2 -or !(Test-Path -LiteralPath (Join-Path $result.BackupDirectory 'old-file.txt')) -or
        (Test-Path -LiteralPath (Join-Path $target 'old-file.txt')) -or
        [IO.File]::ReadAllText((Join-Path $target 'FindHistory.dll')) -ne 'new-dll') {
        throw 'Publish replacement or backup failed.'
    }
    $firstHash = (Get-FileHash -LiteralPath (Join-Path $target 'FindHistory.dll')).Hash
    foreach ($invalidSource in @((Join-Path $workspace 'missing'), $target)) {
        $rejected = $false
        try { Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $invalidSource | Out-Null }
        catch { $rejected = $true }
        if (!$rejected) { throw "Accepted invalid source: $invalidSource" }
    }
    [IO.File]::WriteAllText((Join-Path $source 'settings.json'), '{}')
    $rejected = $false
    try { Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $source | Out-Null }
    catch { $rejected = $true }
    if (!$rejected -or (Get-FileHash -LiteralPath (Join-Path $target 'FindHistory.dll')).Hash -ne $firstHash) {
        throw 'Data-file rejection did not preserve publish.'
    }
    $cleanSource = Join-Path $workspace 'artifacts/clean-payload'
    [IO.Directory]::CreateDirectory($cleanSource) | Out-Null
    [IO.File]::WriteAllText((Join-Path $cleanSource 'FindHistory.exe'), 'next-exe')
    [IO.File]::WriteAllText((Join-Path $cleanSource 'FindHistory.dll'), 'next-dll')
    # Simulate a failure after the old publish directory has been moved to backup.
    $script:failRestore = $false
    function Move-Item {
        param([string]$LiteralPath, [string]$Destination)
        $leaf = Split-Path -Leaf $LiteralPath
        if ($leaf -like 'publish-stage-*') {
            throw 'Injected stage move failure.'
        }
        if ($script:failRestore -and $leaf -like 'publish-before-update-*') {
            throw 'Injected restore failure.'
        }
        Microsoft.PowerShell.Management\Move-Item -LiteralPath $LiteralPath -Destination $Destination
    }
    $rejected = $false
    try { Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $cleanSource | Out-Null }
    catch { $rejected = $true }
    if (!$rejected -or (Get-FileHash -LiteralPath (Join-Path $target 'FindHistory.dll')).Hash -ne $firstHash) {
        throw 'Failed replacement did not restore the previous publish directory.'
    }
    $script:failRestore = $true
    $failureMessage = $null
    try { Update-PublishDirectory -WorkspaceRoot $workspace -SourceDirectory $cleanSource | Out-Null }
    catch { $failureMessage = $_.Exception.Message }
    $script:failRestore = $false
    if (!$failureMessage -or $failureMessage -notlike '*could not be restored*' -or
        $failureMessage -notlike '*Injected stage move failure.*' -or
        $failureMessage -notlike '*Injected restore failure.*' -or
        $failureMessage -notlike '*publish-before-update-*') {
        throw "Restore failure was not reported clearly: $failureMessage"
    }
    $publishPath = Join-Path $workspace 'publish'
    $rejected = $false
    try {
        Assert-PublishDirectoryNotInUse -PublishDirectory $publishPath `
            -Processes @([pscustomobject]@{ Path = (Join-Path $publishPath 'FindHistory.exe') })
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Did not detect a process running from publish.' }
    $rejected = $false
    try {
        Assert-PublishDirectoryNotInUse -PublishDirectory $publishPath `
            -Processes @([pscustomobject]@{ Path = (Join-Path (Join-Path $workspace 'publish-old') 'FindHistory.exe') })
    }
    catch { $rejected = $true }
    if ($rejected) { throw 'Blocked a process outside publish.' }
    $rejected = $false
    try {
        Assert-PublishDirectoryNotInUse -PublishDirectory $publishPath `
            -Processes @([pscustomobject]@{ Path = $null })
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Did not treat an unknown process path as blocking.' }

    $version = Get-ProjectVersion -ProjectPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'FindHistory.csproj')
    if ($version -notmatch '^\d+\.\d+\.\d+([-.][A-Za-z0-9.-]+)?$') {
        throw "Unexpected project version: $version"
    }
    $invalidProject = Join-Path $workspace 'artifacts/invalid-version.csproj'
    [IO.File]::WriteAllText($invalidProject,
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Version>not-a-version</Version></PropertyGroup></Project>')
    $rejected = $false
    try { Get-ProjectVersion -ProjectPath $invalidProject | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Accepted an invalid project version.' }

    $versionRoot = Join-Path $workspace 'artifacts/version-project'
    [IO.Directory]::CreateDirectory($versionRoot) | Out-Null
    $versionProps = @'
<Project>
  <PropertyGroup Condition="'$(Configuration)' == 'Release'">
    <Version>2.3.4</Version>
  </PropertyGroup>
  <PropertyGroup Condition="'$(Configuration)' != 'Release'">
    <Version>9.9.9</Version>
  </PropertyGroup>
</Project>
'@
    [IO.File]::WriteAllText((Join-Path $versionRoot 'Directory.Build.props'), $versionProps)
    [IO.File]::WriteAllText((Join-Path $versionRoot 'Version.csproj'),
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
    $conditionalVersion = Get-ProjectVersion -ProjectPath (Join-Path $versionRoot 'Version.csproj')
    if ($conditionalVersion -ne '2.3.4') {
        throw "Version was not evaluated for Release: $conditionalVersion"
    }

    $zipSource = Join-Path $workspace 'artifacts/zip-payload'
    $zipPath = Join-Path $workspace 'artifacts/zip-payload.zip'
    [IO.Directory]::CreateDirectory((Join-Path $zipSource 'nested')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $zipSource 'FindHistory.exe'), 'exe')
    [IO.File]::WriteAllText((Join-Path $zipSource 'nested/FindHistory.dll'), 'dll')
    $hiddenFile = Join-Path $zipSource 'hidden.txt'
    [IO.File]::WriteAllText($hiddenFile, 'hidden')
    (Get-Item -LiteralPath $hiddenFile).Attributes = 'Hidden'
    New-ReleaseZip -SourceDirectory $zipSource -DestinationPath $zipPath
    $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') } | Sort-Object)
    }
    finally { $archive.Dispose() }
    if (($names -join ',') -ne 'FindHistory.exe,hidden.txt,nested/FindHistory.dll') {
        throw "ZIP content mismatch: $($names -join ',')"
    }
    $rejected = $false
    try { New-ReleaseZip -SourceDirectory $zipSource -DestinationPath $zipPath | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Overwrote an existing ZIP.' }

    $rejected = $false
    try {
        New-ReleaseZip -SourceDirectory $zipSource `
            -DestinationPath (Join-Path $workspace 'artifacts/missing-parent/zip.zip') | Out-Null
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Accepted a missing destination directory.' }

    $zipDirectory = Join-Path $workspace 'artifacts'
    $relativeZip = 'relative-payload.zip'
    Push-Location $zipDirectory
    try {
        New-ReleaseZip -SourceDirectory $zipSource -DestinationPath $relativeZip
    }
    finally { Pop-Location }
    if (!(Test-Path -LiteralPath (Join-Path $zipDirectory $relativeZip) -PathType Leaf)) {
        throw 'Relative ZIP destination was not resolved against the PowerShell location.'
    }

    $retentionRoot = Join-Path $workspace 'artifacts/retention'
    [IO.Directory]::CreateDirectory($retentionRoot) | Out-Null
    $base = [DateTime]::UtcNow.AddDays(-10)
    for ($i = 0; $i -lt 4; $i++) {
        $directory = Join-Path $retentionRoot "release-v1.0.$i"
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        [IO.File]::WriteAllText((Join-Path $directory 'payload.txt'), "v$i")
        $item = Get-Item -LiteralPath $directory
        $item.LastWriteTimeUtc = $base.AddDays($i)
        if ($i -eq 0) { $item.Attributes = $item.Attributes -bor [IO.FileAttributes]::Hidden }
    }
    $removed = Remove-OldArtifacts -ArtifactsRoot $retentionRoot -Pattern 'release-v*' -Keep 2
    $remaining = @(Get-ChildItem -LiteralPath $retentionRoot -Directory -Force |
        Sort-Object -Property Name | Select-Object -ExpandProperty Name)
    if ($removed -ne 2 -or ($remaining -join ',') -ne 'release-v1.0.2,release-v1.0.3') {
        throw "Artifact retention failed: removed=$removed remaining=$($remaining -join ',')"
    }

    function New-FakePeImage {
        param([string]$Path, [uint16]$Machine)
        $bytes = [byte[]]::new(0x100)
        $bytes[0] = 0x4D
        $bytes[1] = 0x5A
        [BitConverter]::GetBytes([int]0x40).CopyTo($bytes, 0x3c)
        [BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 0x40)
        [BitConverter]::GetBytes([uint16]$Machine).CopyTo($bytes, 0x44)
        [IO.File]::WriteAllBytes($Path, $bytes)
    }
    $fakeX64 = Join-Path $workspace 'artifacts/fake-x64.exe'
    $fakeArm64 = Join-Path $workspace 'artifacts/fake-arm64.exe'
    New-FakePeImage -Path $fakeX64 -Machine ([uint16]0x8664)
    New-FakePeImage -Path $fakeArm64 -Machine ([uint16]0xAA64)
    if ((Get-PeMachine -Path $fakeX64) -ne 0x8664 -or
        (Get-PeMachine -Path $fakeArm64) -ne 0xAA64) {
        throw 'PE machine parsing failed.'
    }
    Assert-PeArchitecture -Path $fakeX64 -RuntimeIdentifier win-x64
    Assert-PeArchitecture -Path $fakeArm64 -RuntimeIdentifier win-arm64
    $rejected = $false
    try { Assert-PeArchitecture -Path $fakeX64 -RuntimeIdentifier win-arm64 }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Accepted a mismatched PE architecture.' }
    $invalidPe = Join-Path $workspace 'artifacts/invalid-pe.exe'
    [IO.File]::WriteAllText($invalidPe, 'not-pe')
    $rejected = $false
    try { Get-PeMachine -Path $invalidPe | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Accepted an invalid PE image.' }
    Write-Output 'PASS: replacement, backup, hashes, invalid input, data protection, rollback, restore-failure report, process scope, version, ZIP contents, relative paths, retention, hidden artifacts, PE architecture.'
}
finally {
    Remove-Item Function:\Move-Item -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction SilentlyContinue
}
