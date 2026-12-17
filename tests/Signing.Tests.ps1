$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/Sign-ReleaseArtifacts.ps1')
$workspace = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/signing-test-' + [Guid]::NewGuid().ToString('N'))
$thumbprint = '0123456789ABCDEF0123456789ABCDEF01234567'
$spacedThumbprint = (($thumbprint -replace '(.{8})', '$1 ')).Trim()
try {
    [IO.Directory]::CreateDirectory($workspace) | Out-Null

    $rejected = $false
    try { Find-SignTool -SignToolPath (Join-Path $workspace 'missing-signtool.exe') | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Find-SignTool accepted a missing path.' }

    $fakeSignTool = Join-Path $workspace 'fake signtool.cmd'
    $recordPath = Join-Path $workspace 'recorded-args.txt'
    [IO.File]::WriteAllText($fakeSignTool,
        "@echo off`r`necho %* > `"$recordPath`"`r`nexit /b 0`r`n")
    $resolvedFake = Find-SignTool -SignToolPath $fakeSignTool
    if ($resolvedFake -ne (Resolve-Path -LiteralPath $fakeSignTool).Path) {
        throw 'Find-SignTool did not resolve the explicit sign tool path.'
    }

    $arguments = @(Get-SignToolArguments -FilePath 'C:\app with spaces\FindHistory.exe' `
        -CertificateThumbprint $spacedThumbprint -TimestampUrl 'http://timestamp.test')
    $expected = @('sign', '/sha1', $thumbprint, '/fd', 'SHA256', '/tr', 'http://timestamp.test',
        '/td', 'SHA256', 'C:\app with spaces\FindHistory.exe')
    if (($arguments -join '|') -ne ($expected -join '|')) {
        throw "SignTool arguments mismatch: $($arguments -join '|')"
    }
    $untimestamped = @(Get-SignToolArguments -FilePath 'C:\app\FindHistory.exe' `
        -CertificateThumbprint $thumbprint -TimestampUrl '')
    if (($untimestamped -join '|') -ne
        (@('sign', '/sha1', $thumbprint, '/fd', 'SHA256', 'C:\app\FindHistory.exe') -join '|')) {
        throw "Untimestamped SignTool arguments mismatch: $($untimestamped -join '|')"
    }
    $innoCommand = Get-InnoSignToolCommand -SignToolPath $fakeSignTool `
        -CertificateThumbprint $spacedThumbprint -TimestampUrl 'http://timestamp.test'
    $expectedInnoCommand = '$q' + (Resolve-Path -LiteralPath $fakeSignTool).Path +
        '$q sign /sha1 ' + $thumbprint +
        ' /fd SHA256 /tr http://timestamp.test /td SHA256 $f'
    if ($innoCommand -ne $expectedInnoCommand) {
        throw "Inno SignTool command mismatch: $innoCommand"
    }
    $innoUntimestamped = Get-InnoSignToolCommand -SignToolPath $fakeSignTool `
        -CertificateThumbprint $thumbprint -TimestampUrl ''
    if ($innoUntimestamped -notlike '* sign /sha1 * /fd SHA256 $f' -or
        $innoUntimestamped -like '*/tr *') {
        throw "Untimestamped Inno SignTool command mismatch: $innoUntimestamped"
    }
    foreach ($case in @(
        @{ Name = 'Invalid thumbprint'; Action = {
            Get-SignToolArguments -FilePath 'x.exe' -CertificateThumbprint 'not-a-thumbprint' | Out-Null } },
        @{ Name = 'Invalid timestamp URL'; Action = {
            Get-SignToolArguments -FilePath 'x.exe' -CertificateThumbprint $thumbprint `
                -TimestampUrl 'ftp://timestamp.test' | Out-Null } },
        @{ Name = 'Invalid thumbprint signing'; Action = {
            Invoke-ArtifactSigning -Paths @('x.exe') -CertificateThumbprint 'xyz' `
                -SignToolPath $fakeSignTool | Out-Null } },
        @{ Name = 'Missing signing target'; Action = {
            Invoke-ArtifactSigning -Paths @((Join-Path $workspace 'missing.exe')) `
                -CertificateThumbprint $thumbprint -SignToolPath $fakeSignTool | Out-Null } }
    )) {
        $rejected = $false
        try { & $case.Action }
        catch { $rejected = $true }
        if (!$rejected) { throw "Accepted invalid signing input: $($case.Name)" }
    }

    $buildExe = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin/Release/net10.0-windows/FindHistory.exe'
    if (!(Test-Path -LiteralPath $buildExe -PathType Leaf)) {
        throw "Built FindHistory.exe was not found: $buildExe"
    }
    $unsignedExe = Join-Path $workspace 'unsigned-app.exe'
    Copy-Item -LiteralPath $buildExe -Destination $unsignedExe
    $rejected = $false
    $failureMessage = $null
    try {
        Invoke-ArtifactSigning -Paths @($unsignedExe) -CertificateThumbprint $thumbprint `
            -SignToolPath $fakeSignTool -TimestampUrl 'http://timestamp.test' | Out-Null
    }
    catch {
        $rejected = $true
        $failureMessage = $_.Exception.Message
    }
    if (!$rejected -or $failureMessage -notlike '*Authenticode signature verification failed*') {
        throw "Unsigned target was not rejected after signing: $failureMessage"
    }
    $recorded = [IO.File]::ReadAllText($recordPath)
    foreach ($token in @('sign', '/sha1', $thumbprint, '/fd', 'SHA256',
        '/tr', 'http://timestamp.test', '/td', 'SHA256', $unsignedExe)) {
        if ($recorded -notlike "*$token*") {
            throw "Fake sign tool did not receive expected argument '$token': $recorded"
        }
    }

    $cmdPath = Join-Path $env:SystemRoot 'System32\cmd.exe'
    $cmdSignature = Get-AuthenticodeSignature -LiteralPath $cmdPath
    if ($cmdSignature.Status -ne 'Valid') {
        throw "System cmd.exe signature was not valid: $($cmdSignature.Status)"
    }
    $verified = Assert-SignedArtifact -Path $cmdPath -ExpectedThumbprint $cmdSignature.SignerCertificate.Thumbprint
    if ($verified.SignerCertificate.Thumbprint -ne $cmdSignature.SignerCertificate.Thumbprint) {
        throw 'Assert-SignedArtifact returned a different signer certificate.'
    }
    $rejected = $false
    try {
        Assert-SignedArtifact -Path $cmdPath -ExpectedThumbprint ('0' * 40) | Out-Null
    }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Assert-SignedArtifact accepted a signer thumbprint mismatch.' }

    Write-Output ('PASS: SignTool discovery, thumbprint/timestamp argument validation, ' +
        'fake signer invocation, unsigned rejection, and system Authenticode verification.')
}
finally {
    Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction SilentlyContinue
}
