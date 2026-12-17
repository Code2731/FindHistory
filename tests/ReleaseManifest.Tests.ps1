$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/New-ReleaseManifest.ps1')
$workspace = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/manifest-test-' + [Guid]::NewGuid().ToString('N'))
try {
    [IO.Directory]::CreateDirectory($workspace) | Out-Null
    $zipX64 = Join-Path $workspace 'FindHistory-v1.6.0-win-x64.zip'
    $installerX64 = Join-Path $workspace 'FindHistory-Setup-v1.6.0-win-x64.exe'
    $zipArm64 = Join-Path $workspace 'FindHistory-v1.6.0-win-arm64.zip'
    $installerArm64 = Join-Path $workspace 'FindHistory-Setup-v1.6.0-win-arm64.exe'
    $files = [ordered]@{
        $zipX64 = [Text.Encoding]::UTF8.GetBytes('x64-zip-payload')
        $installerX64 = [Text.Encoding]::UTF8.GetBytes('x64-installer-payload')
        $zipArm64 = [Text.Encoding]::UTF8.GetBytes('arm64-zip-payload')
        $installerArm64 = [Text.Encoding]::UTF8.GetBytes('arm64-installer-payload')
    }
    foreach ($entry in $files.GetEnumerator()) {
        [IO.File]::WriteAllBytes($entry.Key, $entry.Value)
    }
    $manifestPath = Join-Path $workspace 'FindHistory-v1.6.0-release-manifest.json'
    $specs = @(
        [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'zip'; Path = $zipX64 },
        [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'installer'; Path = $installerX64 },
        [PSCustomObject]@{ Runtime = 'win-arm64'; Kind = 'zip'; Path = $zipArm64 },
        [PSCustomObject]@{ Runtime = 'win-arm64'; Kind = 'installer'; Path = $installerArm64 }
    )
    $created = New-ReleaseManifest -Version '1.6.0' -OutputPath $manifestPath -Artifacts $specs
    if ($created.ManifestPath -ne (Resolve-Path -LiteralPath $manifestPath).Path -or
        $created.Artifacts.Count -ne 4) {
        throw 'Manifest creation result is incorrect.'
    }
    $parsed = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($parsed.schemaVersion -ne 1 -or $parsed.version -ne '1.6.0' -or
        @($parsed.artifacts).Count -ne 4 -or [string]::IsNullOrWhiteSpace($parsed.generatedAtUtc)) {
        throw 'Manifest JSON header is incorrect.'
    }
    foreach ($artifact in @($parsed.artifacts)) {
        $path = Join-Path $workspace $artifact.fileName
        $expectedHash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        $expectedStatus = Get-ArtifactSignatureStatus -Path $path
        if ([long]$artifact.size -ne (Get-Item -LiteralPath $path).Length -or
            $artifact.sha256 -ne $expectedHash -or $artifact.signatureStatus -ne $expectedStatus) {
            throw "Manifest artifact entry is incorrect: $($artifact.fileName)"
        }
    }
    $verified = Test-ReleaseManifest -ManifestPath $manifestPath
    if ($verified.Version -ne '1.6.0' -or $verified.ArtifactCount -ne 4) {
        throw 'Manifest verification result is incorrect.'
    }
    $verifiedExplicitBase = Test-ReleaseManifest -ManifestPath $manifestPath -BaseDirectory $workspace
    if ($verifiedExplicitBase.ArtifactCount -ne 4) {
        throw 'Manifest verification with explicit base directory failed.'
    }

    $signedProbe = Join-Path $workspace 'signed-probe.exe'
    Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\cmd.exe') -Destination $signedProbe
    $signedManifest = Join-Path $workspace 'signed-manifest.json'
    $signedResult = New-ReleaseManifest -Version '1.6.0' -OutputPath $signedManifest -Artifacts @(
        [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'installer'; Path = $signedProbe }
    )
    if ($signedResult.Artifacts[0].signatureStatus -ne 'Valid') {
        throw "Signed artifact signature status was not captured: $($signedResult.Artifacts[0].signatureStatus)"
    }
    if ((Test-ReleaseManifest -ManifestPath $signedManifest -BaseDirectory $workspace).ArtifactCount -ne 1) {
        throw 'Signed manifest verification failed.'
    }

    $rejected = $false
    try {
        New-ReleaseManifest -Version '1.6.0' -OutputPath $manifestPath -Artifacts $specs | Out-Null
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'New-ReleaseManifest overwrote an existing manifest.' }

    foreach ($invalidSpec in @(
        @{ Name = 'runtime'; Runtime = 'linux-x64'; Kind = 'zip'; Path = $zipX64 },
        @{ Name = 'kind'; Runtime = 'win-x64'; Kind = 'msi'; Path = $zipX64 },
        @{ Name = 'missing path'; Runtime = 'win-x64'; Kind = 'zip'; Path = (Join-Path $workspace 'missing.zip') }
    )) {
        $invalidOutput = Join-Path $workspace ("invalid-$($invalidSpec.Name.Replace(' ', '-')).json")
        $rejected = $false
        try {
            New-ReleaseManifest -Version '1.6.0' -OutputPath $invalidOutput -Artifacts @(
                [PSCustomObject]@{ Runtime = $invalidSpec.Runtime; Kind = $invalidSpec.Kind; Path = $invalidSpec.Path }
            ) | Out-Null
        }
        catch { $rejected = $true }
        if (!$rejected) { throw "New-ReleaseManifest accepted invalid $($invalidSpec.Name)." }
    }

    $rejected = $false
    try {
        New-ReleaseManifest -Version '1.6.0' -OutputPath (Join-Path $workspace 'duplicate.json') -Artifacts @(
            [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'zip'; Path = $zipX64 },
            [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'installer'; Path = $zipX64 }
        ) | Out-Null
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'New-ReleaseManifest accepted duplicate artifacts.' }

    $outsideFile = Join-Path (Split-Path -Parent $workspace) 'manifest-outside-probe.bin'
    try {
        [IO.File]::WriteAllBytes($outsideFile, [Text.Encoding]::UTF8.GetBytes('outside'))
        $rejected = $false
        try {
            New-ReleaseManifest -Version '1.6.0' -OutputPath (Join-Path $workspace 'outside.json') -Artifacts @(
                [PSCustomObject]@{ Runtime = 'win-x64'; Kind = 'zip'; Path = $outsideFile }
            ) | Out-Null
        }
        catch { $rejected = $true }
        if (!$rejected) { throw 'New-ReleaseManifest accepted an artifact outside the release directory.' }
    }
    finally {
        Remove-Item -LiteralPath $outsideFile -Force -ErrorAction SilentlyContinue
    }

    $originalZip = [IO.File]::ReadAllBytes($zipX64)
    $sameLengthTampered = [byte[]]$originalZip.Clone()
    $sameLengthTampered[0] = $sameLengthTampered[0] -bxor 0xFF
    [IO.File]::WriteAllBytes($zipX64, $sameLengthTampered)
    $hashFailure = $null
    try { Test-ReleaseManifest -ManifestPath $manifestPath -BaseDirectory $workspace | Out-Null }
    catch { $hashFailure = $_.Exception.Message }
    if ($hashFailure -notlike '*SHA-256 mismatch*') {
        throw "Tampered artifact hash was not rejected: $hashFailure"
    }
    [IO.File]::WriteAllBytes($zipX64, $originalZip)
    Rename-Item -LiteralPath $zipX64 -NewName 'FindHistory-v1.6.0-win-x64.hidden'
    $missingFailure = $null
    try { Test-ReleaseManifest -ManifestPath $manifestPath -BaseDirectory $workspace | Out-Null }
    catch { $missingFailure = $_.Exception.Message }
    if ($missingFailure -notlike '*missing*') {
        throw "Missing artifact was not rejected: $missingFailure"
    }
    Rename-Item -LiteralPath (Join-Path $workspace 'FindHistory-v1.6.0-win-x64.hidden') `
        -NewName 'FindHistory-v1.6.0-win-x64.zip'

    $tamperedManifest = Join-Path $workspace 'tampered-manifest.json'
    $manifestObject = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $manifestObject.artifacts[0].fileName = '../escape.exe'
    [IO.File]::WriteAllText($tamperedManifest,
        ($manifestObject | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $rejected = $false
    try { Test-ReleaseManifest -ManifestPath $tamperedManifest -BaseDirectory $workspace | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Release manifest accepted a path traversal file name.' }

    $badSchemaManifest = Join-Path $workspace 'bad-schema-manifest.json'
    $badSchema = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $badSchema.schemaVersion = 2
    [IO.File]::WriteAllText($badSchemaManifest,
        ($badSchema | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $rejected = $false
    try { Test-ReleaseManifest -ManifestPath $badSchemaManifest -BaseDirectory $workspace | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Release manifest accepted an unsupported schema version.' }

    $invalidJsonManifest = Join-Path $workspace 'invalid-json-manifest.json'
    [IO.File]::WriteAllText($invalidJsonManifest, '{ not json', [Text.UTF8Encoding]::new($false))
    $rejected = $false
    try { Test-ReleaseManifest -ManifestPath $invalidJsonManifest -BaseDirectory $workspace | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Release manifest accepted invalid JSON.' }

    if ((Test-ReleaseManifest -ManifestPath $manifestPath -BaseDirectory $workspace).ArtifactCount -ne 4) {
        throw 'Release manifest did not verify again after restoring the artifact.'
    }
    Write-Output ('PASS: release manifest creation, deterministic hashes and signature status, ' +
        'offline verification, tamper/missing/traversal/schema/json rejection.')
}
finally {
    Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction SilentlyContinue
}
