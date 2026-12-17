function Get-ArtifactSignatureStatus {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $ErrorActionPreference = 'Stop'
    try {
        return [string](Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop).Status
    }
    catch {
        return 'Unknown'
    }
}

function New-ReleaseManifest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$OutputPath,
        [Parameter(Mandatory)][object[]]$Artifacts
    )
    $ErrorActionPreference = 'Stop'
    if ($Version -notmatch '^\d+\.\d+\.\d+([-.][A-Za-z0-9.-]+)?$') {
        throw "Invalid release version: $Version"
    }
    if (@($Artifacts).Count -eq 0) {
        throw 'At least one release artifact is required.'
    }
    $outputFull = [IO.Path]::GetFullPath(
        $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath))
    $baseDirectory = Split-Path -Parent $outputFull
    if (!(Test-Path -LiteralPath $baseDirectory -PathType Container)) {
        throw "Release directory does not exist: $baseDirectory"
    }
    if (Test-Path -LiteralPath $outputFull) {
        throw "Release manifest already exists: $outputFull"
    }
    $seenNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $entries = [Collections.Generic.List[object]]::new()
    foreach ($spec in $Artifacts) {
        $runtime = [string]$spec.Runtime
        $kind = [string]$spec.Kind
        if ($runtime -notin @('win-x64', 'win-arm64')) {
            throw "Invalid manifest runtime: $runtime"
        }
        if ($kind -notin @('zip', 'installer')) {
            throw "Invalid manifest artifact kind: $kind"
        }
        if ([string]::IsNullOrWhiteSpace([string]$spec.Path) ||
            !(Test-Path -LiteralPath $spec.Path -PathType Leaf)) {
            throw "Manifest artifact does not exist: $($spec.Path)"
        }
        $resolved = (Resolve-Path -LiteralPath $spec.Path).Path
        if (![string]::Equals((Split-Path -Parent $resolved), $baseDirectory,
                [StringComparison]::OrdinalIgnoreCase)) {
            throw "Manifest artifact must be directly in the release directory: $resolved"
        }
        $fileName = [IO.Path]::GetFileName($resolved)
        if (!$seenNames.Add($fileName)) {
            throw "Duplicate manifest artifact: $fileName"
        }
        $item = Get-Item -LiteralPath $resolved
        $entries.Add([ordered]@{
            runtime = $runtime
            kind = $kind
            fileName = $fileName
            size = [long]$item.Length
            sha256 = (Get-FileHash -LiteralPath $resolved -Algorithm SHA256).Hash.ToLowerInvariant()
            signatureStatus = Get-ArtifactSignatureStatus -Path $resolved
        })
    }
    $sortedEntries = @($entries | Sort-Object { $_.runtime }, { $_.kind }, { $_.fileName })
    $manifest = [ordered]@{
        schemaVersion = 1
        version = $Version
        generatedAtUtc = [DateTime]::UtcNow.ToString('o')
        artifacts = $sortedEntries
    }
    $json = $manifest | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText($outputFull, $json + "`n", [Text.UTF8Encoding]::new($false))
    return [PSCustomObject]@{
        ManifestPath = $outputFull
        Version = $Version
        Artifacts = $sortedEntries
    }
}

function Test-ReleaseManifest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$ManifestPath,
        [string]$BaseDirectory
    )
    $ErrorActionPreference = 'Stop'
    $manifestFull = [IO.Path]::GetFullPath(
        $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ManifestPath))
    if (!(Test-Path -LiteralPath $manifestFull -PathType Leaf)) {
        throw "Release manifest not found: $manifestFull"
    }
    if ($BaseDirectory) {
        if (!(Test-Path -LiteralPath $BaseDirectory -PathType Container)) {
            throw "Release directory not found: $BaseDirectory"
        }
        $baseFull = (Resolve-Path -LiteralPath $BaseDirectory).Path
    }
    else {
        $baseFull = Split-Path -Parent $manifestFull
    }
    try {
        $manifest = Get-Content -LiteralPath $manifestFull -Raw -Encoding UTF8 |
            ConvertFrom-Json -Depth 20 -ErrorAction Stop
    }
    catch {
        throw "Release manifest is not valid JSON: $($_.Exception.Message)"
    }
    if ($manifest.schemaVersion -ne 1) {
        throw "Unsupported release manifest schemaVersion: $($manifest.schemaVersion)"
    }
    if ([string]::IsNullOrWhiteSpace([string]$manifest.version) -or
        [string]$manifest.version -notmatch '^\d+\.\d+\.\d+([-.][A-Za-z0-9.-]+)?$') {
        throw "Invalid release manifest version: $($manifest.version)"
    }
    $artifacts = @($manifest.artifacts)
    if ($artifacts.Count -eq 0) {
        throw 'Release manifest does not list any artifacts.'
    }
    $seenNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $basePrefix = $baseFull.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    foreach ($artifact in $artifacts) {
        $fileName = [string]$artifact.fileName
        if ([string]::IsNullOrWhiteSpace($fileName) -or
            ![string]::Equals($fileName, [IO.Path]::GetFileName($fileName), [StringComparison]::Ordinal) ||
            $fileName.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
            throw "Invalid manifest artifact file name: $fileName"
        }
        if (!$seenNames.Add($fileName)) {
            throw "Duplicate manifest artifact: $fileName"
        }
        if ([string]$artifact.runtime -notin @('win-x64', 'win-arm64')) {
            throw "Invalid manifest runtime: $($artifact.runtime)"
        }
        if ([string]$artifact.kind -notin @('zip', 'installer')) {
            throw "Invalid manifest artifact kind: $($artifact.kind)"
        }
        $fullPath = [IO.Path]::GetFullPath((Join-Path $baseFull $fileName))
        if (!$fullPath.StartsWith($basePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Manifest artifact escapes the release directory: $fileName"
        }
        if (!(Test-Path -LiteralPath $fullPath -PathType Leaf)) {
            throw "Release manifest artifact is missing: $fileName"
        }
        $item = Get-Item -LiteralPath $fullPath
        if ([long]$artifact.size -ne $item.Length) {
            throw "Release artifact size mismatch: $fileName"
        }
        $actualHash = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if (![string]::Equals($actualHash, ([string]$artifact.sha256).ToLowerInvariant(),
                [StringComparison]::Ordinal)) {
            throw "Release artifact SHA-256 mismatch: $fileName"
        }
        $actualStatus = Get-ArtifactSignatureStatus -Path $fullPath
        if (![string]::IsNullOrWhiteSpace([string]$artifact.signatureStatus) -and
            ![string]::Equals([string]$artifact.signatureStatus, $actualStatus,
                [StringComparison]::OrdinalIgnoreCase)) {
            throw "Release artifact signature status mismatch: $fileName"
        }
    }
    return [PSCustomObject]@{
        Version = [string]$manifest.version
        ArtifactCount = $artifacts.Count
        ManifestPath = $manifestFull
    }
}
