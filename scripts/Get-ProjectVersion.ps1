function Get-ProjectVersion {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$ProjectPath)
    $ErrorActionPreference = 'Stop'
    $resolved = (Resolve-Path -LiteralPath $ProjectPath).Path
    # Let MSBuild evaluate the property so Directory.Build.props and conditional groups are honored.
    # Evaluate with the release configuration so conditional Version values match the published build.
    $output = & dotnet msbuild $resolved -nologo -p:Configuration=Release -getProperty:Version
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to evaluate project version: $resolved"
    }
    $version = (@($output) -join "`n").Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+([-.][A-Za-z0-9.-]+)?$') {
        throw "Invalid project version '$version' in $resolved."
    }
    return $version
}
