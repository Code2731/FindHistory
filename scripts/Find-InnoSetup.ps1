function Find-InnoSetup {
    [CmdletBinding()]
    param([string]$IsccPath)
    $ErrorActionPreference = 'Stop'
    if ($IsccPath) {
        if (!(Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
            throw "Inno Setup compiler not found: $IsccPath"
        }
        return (Resolve-Path -LiteralPath $IsccPath).Path
    }
    if ($env:FINDHISTORY_ISCC_PATH) {
        if (!(Test-Path -LiteralPath $env:FINDHISTORY_ISCC_PATH -PathType Leaf)) {
            throw "Inno Setup compiler not found from FINDHISTORY_ISCC_PATH: $env:FINDHISTORY_ISCC_PATH"
        }
        return (Resolve-Path -LiteralPath $env:FINDHISTORY_ISCC_PATH).Path
    }
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }
    $candidates = [Collections.Generic.List[string]]::new()
    foreach ($root in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, $env:LOCALAPPDATA)) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        if ($root -eq $env:LOCALAPPDATA) {
            foreach ($version in @('Inno Setup 7', 'Inno Setup 6')) {
                $candidates.Add((Join-Path $root "Programs\$version\ISCC.exe"))
            }
        }
        else {
            foreach ($version in @('Inno Setup 7', 'Inno Setup 6')) {
                $candidates.Add((Join-Path $root "$version\ISCC.exe"))
            }
        }
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    throw ('Inno Setup 6.3 or later was not found. Install Inno Setup, pass -IsccPath, ' +
        'or set FINDHISTORY_ISCC_PATH to ISCC.exe.')
}
