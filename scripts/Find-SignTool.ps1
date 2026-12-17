function Find-SignTool {
    [CmdletBinding()]
    param([string]$SignToolPath)
    $ErrorActionPreference = 'Stop'
    if ($SignToolPath) {
        if (!(Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
            throw "SignTool not found: $SignToolPath"
        }
        return (Resolve-Path -LiteralPath $SignToolPath).Path
    }
    if ($env:FINDHISTORY_SIGNTOOL_PATH) {
        if (!(Test-Path -LiteralPath $env:FINDHISTORY_SIGNTOOL_PATH -PathType Leaf)) {
            throw "SignTool not found from FINDHISTORY_SIGNTOOL_PATH: $env:FINDHISTORY_SIGNTOOL_PATH"
        }
        return (Resolve-Path -LiteralPath $env:FINDHISTORY_SIGNTOOL_PATH).Path
    }
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }
    foreach ($root in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $kits = Join-Path $root 'Windows Kits\10\bin'
        if (!(Test-Path -LiteralPath $kits -PathType Container)) { continue }
        $versions = @(Get-ChildItem -LiteralPath $kits -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending)
        foreach ($version in $versions) {
            foreach ($fallback in @('x64', 'x86')) {
                $candidate = Join-Path $version.FullName "$fallback\signtool.exe"
                if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                    return (Resolve-Path -LiteralPath $candidate).Path
                }
            }
        }
    }
    throw ('signtool.exe was not found. Install the Windows SDK, pass -SignToolPath, ' +
        'or set FINDHISTORY_SIGNTOOL_PATH.')
}
