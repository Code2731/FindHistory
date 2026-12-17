. (Join-Path $PSScriptRoot 'Find-SignTool.ps1')

function Get-SignToolArguments {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [Parameter(Mandatory)][string]$CertificateThumbprint,
        [string]$TimestampUrl = 'http://timestamp.digicert.com'
    )
    $ErrorActionPreference = 'Stop'
    $normalized = $CertificateThumbprint -replace '\s+', ''
    if ($normalized -notmatch '^[0-9A-Fa-f]{40}$') {
        throw "Invalid certificate thumbprint: $CertificateThumbprint"
    }
    $toolArguments = @('sign', '/sha1', $normalized, '/fd', 'SHA256')
    if (![string]::IsNullOrWhiteSpace($TimestampUrl)) {
        if ($TimestampUrl -notmatch '^https?://[^\s]+$') {
            throw "Invalid timestamp URL: $TimestampUrl"
        }
        $toolArguments += @('/tr', $TimestampUrl, '/td', 'SHA256')
    }
    $toolArguments += $FilePath
    return $toolArguments
}

function Get-InnoSignToolCommand {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$SignToolPath,
        [Parameter(Mandatory)][string]$CertificateThumbprint,
        [string]$TimestampUrl = 'http://timestamp.digicert.com'
    )
    $ErrorActionPreference = 'Stop'
    if (!(Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
        throw "SignTool not found: $SignToolPath"
    }
    $toolPath = (Resolve-Path -LiteralPath $SignToolPath).Path
    $toolArguments = @(Get-SignToolArguments -FilePath '$f' `
        -CertificateThumbprint $CertificateThumbprint -TimestampUrl $TimestampUrl)
    $normalizedArguments = @($toolArguments[0..($toolArguments.Length - 2)])
    return ((@('$q' + $toolPath + '$q') + $normalizedArguments + @('$f')) -join ' ')
}

function Assert-SignedArtifact {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$ExpectedThumbprint
    )
    $ErrorActionPreference = 'Stop'
    $normalized = ($ExpectedThumbprint -replace '\s+', '').ToUpperInvariant()
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    $signature = Get-AuthenticodeSignature -LiteralPath $resolved -ErrorAction Stop
    if ($signature.Status -ne 'Valid') {
        throw ("Authenticode signature verification failed for {0}: {1} {2}" -f
            $resolved, $signature.Status, $signature.StatusMessage)
    }
    $actual = $signature.SignerCertificate.Thumbprint
    if ([string]::IsNullOrEmpty($actual) -or
        ![string]::Equals($actual, $normalized, [StringComparison]::OrdinalIgnoreCase)) {
        throw ("Authenticode signer thumbprint mismatch for {0}: expected {1}, got {2}" -f
            $resolved, $normalized, $actual)
    }
    return $signature
}

function Invoke-ArtifactSigning {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Paths,
        [Parameter(Mandatory)][string]$CertificateThumbprint,
        [string]$TimestampUrl = 'http://timestamp.digicert.com',
        [string]$SignToolPath
    )
    $ErrorActionPreference = 'Stop'
    $normalized = $CertificateThumbprint -replace '\s+', ''
    if ($normalized -notmatch '^[0-9A-Fa-f]{40}$') {
        throw "Invalid certificate thumbprint: $CertificateThumbprint"
    }
    if (@($Paths).Count -eq 0) {
        throw 'No files were supplied for signing.'
    }
    $resolvedPaths = [Collections.Generic.List[string]]::new()
    foreach ($path in $Paths) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "File to sign does not exist: $path"
        }
        $resolvedPaths.Add((Resolve-Path -LiteralPath $path).Path)
    }
    $signTool = Find-SignTool -SignToolPath $SignToolPath
    foreach ($path in $resolvedPaths) {
        $toolArguments = @(Get-SignToolArguments -FilePath $path `
            -CertificateThumbprint $normalized -TimestampUrl $TimestampUrl)
        $output = & $signTool @toolArguments 2>&1
        if ($LASTEXITCODE -ne 0) {
            $detail = (@($output) | ForEach-Object { "$_" }) -join "`n"
            throw "signtool failed for ${path} (exit $LASTEXITCODE).`n$detail"
        }
        [void](Assert-SignedArtifact -Path $path -ExpectedThumbprint $normalized)
    }
    return $resolvedPaths.ToArray()
}
