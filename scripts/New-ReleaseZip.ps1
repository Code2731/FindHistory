function New-ReleaseZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$SourceDirectory,
        [Parameter(Mandatory)][string]$DestinationPath
    )
    $ErrorActionPreference = 'Stop'
    $source = (Resolve-Path -LiteralPath $SourceDirectory).Path
    # Resolve against the PowerShell location, not the process working directory used by .NET APIs.
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DestinationPath)
    $destinationDirectory = Split-Path -Parent $destination
    if (!(Test-Path -LiteralPath $destinationDirectory -PathType Container)) {
        throw "Destination directory does not exist: $destinationDirectory"
    }
    if (Test-Path -LiteralPath $destination) {
        throw "Destination already exists: $destination"
    }
    # Compress-Archive omits hidden files. ZipFile keeps every file in the payload.
    [IO.Compression.ZipFile]::CreateFromDirectory(
        $source, $destination, [IO.Compression.CompressionLevel]::Optimal, $false)
    try {
        $files = @(Get-ChildItem -LiteralPath $source -Recurse -File -Force)
        $archive = [IO.Compression.ZipFile]::OpenRead($destination)
        try {
            $entries = @($archive.Entries | Where-Object { !$_.FullName.EndsWith('/') })
            $entryNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($entry in $entries) {
                [void]$entryNames.Add($entry.FullName.Replace('\', '/'))
            }
            foreach ($file in $files) {
                $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
                if (!$entryNames.Contains($relative)) {
                    throw "ZIP is missing file: $relative"
                }
            }
            if ($entries.Count -ne $files.Count) {
                throw "ZIP entry count mismatch: $($entries.Count) != $($files.Count)"
            }
        }
        finally { $archive.Dispose() }
    }
    catch {
        Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
        throw
    }
}
