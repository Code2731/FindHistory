. (Join-Path $PSScriptRoot 'Assert-PeArchitecture.ps1')
. (Join-Path $PSScriptRoot 'Find-InnoSetup.ps1')
. (Join-Path $PSScriptRoot 'Sign-ReleaseArtifacts.ps1')

function New-Installer {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PayloadDirectory,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$RuntimeIdentifier,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$OutputDirectory,
        [string]$IsccPath,
        [string]$SigningCertificateThumbprint,
        [string]$TimestampUrl = 'http://timestamp.digicert.com',
        [string]$SignToolPath,
        [switch]$TestMode
    )
    $ErrorActionPreference = 'Stop'
    $signingEnabled = ![string]::IsNullOrWhiteSpace($SigningCertificateThumbprint)
    if (!$signingEnabled -and
        ($PSBoundParameters.ContainsKey('SignToolPath') -or $PSBoundParameters.ContainsKey('TimestampUrl'))) {
        throw 'Installer signing options require -SigningCertificateThumbprint.'
    }
    $normalizedThumbprint = $null
    if ($signingEnabled) {
        $normalizedThumbprint = $SigningCertificateThumbprint -replace '\s+', ''
        if ($normalizedThumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
            throw "Invalid signing certificate thumbprint: $SigningCertificateThumbprint"
        }
    }
    if ($Version -notmatch '^\d+\.\d+\.\d+([-.][A-Za-z0-9.-]+)?$') {
        throw "Invalid installer version: $Version"
    }
    if (!(Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
        throw "Output directory does not exist: $OutputDirectory"
    }
    if (!(Test-Path -LiteralPath $PayloadDirectory -PathType Container)) {
        throw "Payload directory does not exist: $PayloadDirectory"
    }
    $output = (Resolve-Path -LiteralPath $OutputDirectory).Path
    $payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    foreach ($path in @($payload, $output)) {
        if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Reparse point not supported: $path"
        }
    }
    foreach ($directory in @($payload, $output)) {
        if (Get-ChildItem -LiteralPath $directory -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
            throw "Reparse point found in: $directory"
        }
    }
    foreach ($name in @('FindHistory.exe', 'FindHistory.dll', 'e_sqlcipher.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)) {
            throw "Missing installer payload file: $name"
        }
    }
    $dataFiles = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force | Where-Object {
        $_.Name -match '\.(db|sqlite|sqlite3)($|-)|\.bak$' -or $_.Name -eq 'settings.json'
    })
    if ($dataFiles.Count -gt 0) {
        throw 'User data files found in installer payload. Move DB and settings to a separate data directory first.'
    }
    Assert-PeArchitecture -Path (Join-Path $payload 'FindHistory.exe') -RuntimeIdentifier $RuntimeIdentifier
    Assert-PeArchitecture -Path (Join-Path $payload 'e_sqlcipher.dll') -RuntimeIdentifier $RuntimeIdentifier
    $iscc = Find-InnoSetup -IsccPath $IsccPath
    $iss = (Resolve-Path -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'installer\FindHistory.iss')).Path
    $baseName = "FindHistory-Setup-v$Version-$RuntimeIdentifier"
    $installerPath = Join-Path $output "$baseName.exe"
    $checksumPath = Join-Path $output "$baseName.sha256"
    if (Test-Path -LiteralPath $installerPath) {
        throw "Installer already exists: $installerPath"
    }
    if (Test-Path -LiteralPath $checksumPath) {
        throw "Installer checksum already exists: $checksumPath"
    }
    $includeDir = Join-Path ([IO.Path]::GetTempPath()) "FindHistory-installer-$([Guid]::NewGuid().ToString('N'))"
    [IO.Directory]::CreateDirectory($includeDir) | Out-Null
    $isccArgs = @(
        '/Q',
        "/DAppVersion=$Version",
        "/DPayloadDir=$payload",
        "/DRuntimeIdentifier=$RuntimeIdentifier",
        "/DOutputDir=$output",
        "/DOutputBaseFilename=$baseName",
        "/I$includeDir"
    )
    if ($RuntimeIdentifier -eq 'win-arm64') {
        $isccArgs += '/DArm64=1'
    }
    if ($TestMode) {
        $isccArgs += '/DTestMode=1'
    }
    if ($signingEnabled) {
        $resolvedSignTool = Find-SignTool -SignToolPath $SignToolPath
        $innoSignCommand = Get-InnoSignToolCommand -SignToolPath $resolvedSignTool `
            -CertificateThumbprint $normalizedThumbprint -TimestampUrl $TimestampUrl
        $isccArgs += '/DSignToolName=fhsign'
        $isccArgs += "/Sfhsign=$innoSignCommand"
    }
    $isccArgs += $iss
    try {
        $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force | Sort-Object FullName)
        $fileEntries = [Text.StringBuilder]::new()
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($payload, $file.FullName)
            $relativeDirectory = [IO.Path]::GetDirectoryName($relative)
            $destDir = if ([string]::IsNullOrEmpty($relativeDirectory)) {
                '{app}'
            }
            else {
                '{app}\' + $relativeDirectory
            }
            [void]$fileEntries.AppendLine(
                "Source: `"{#PayloadDir}\$relative`"; DestDir: `"$destDir`"; Flags: ignoreversion")
        }
        [IO.File]::WriteAllText((Join-Path $includeDir 'FindHistory-payload-files.inc'),
            $fileEntries.ToString(), [Text.UTF8Encoding]::new($false))
        $directories = @(Get-ChildItem -LiteralPath $payload -Recurse -Directory -Force | Sort-Object FullName)
        $directoryEntries = [Text.StringBuilder]::new()
        foreach ($directory in $directories) {
            $relative = [IO.Path]::GetRelativePath($payload, $directory.FullName)
            [void]$directoryEntries.AppendLine("Name: `"{app}\$relative`"")
        }
        [IO.File]::WriteAllText((Join-Path $includeDir 'FindHistory-payload-dirs.inc'),
            $directoryEntries.ToString(), [Text.UTF8Encoding]::new($false))
        $compileOutput = & $iscc @isccArgs 2>&1
        if ($LASTEXITCODE -ne 0) {
            $detail = (@($compileOutput) | ForEach-Object { "$_" }) -join "`n"
            throw "Inno Setup compilation failed (exit $LASTEXITCODE).`n$detail"
        }
        if (!(Test-Path -LiteralPath $installerPath -PathType Leaf)) {
            throw "Inno Setup did not produce the installer: $installerPath"
        }
        if ($signingEnabled) {
            [void](Assert-SignedArtifact -Path $installerPath -ExpectedThumbprint $normalizedThumbprint)
        }
        $hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText($checksumPath, "$hash  $baseName.exe`n", [Text.UTF8Encoding]::new($false))
    }
    catch {
        Remove-Item -LiteralPath $installerPath -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $checksumPath -Force -ErrorAction SilentlyContinue
        throw
    }
    finally {
        Remove-Item -LiteralPath $includeDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    [PSCustomObject]@{
        InstallerPath = $installerPath
        ChecksumPath = $checksumPath
        FileName = "$baseName.exe"
        Sha256 = $hash
        RuntimeIdentifier = $RuntimeIdentifier
        Version = $Version
        Signed = $signingEnabled
    }
}
