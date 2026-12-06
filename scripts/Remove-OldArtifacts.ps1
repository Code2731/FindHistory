function Remove-OldArtifacts {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$ArtifactsRoot,
        [Parameter(Mandatory)][string]$Pattern,
        [Parameter(Mandatory)][ValidateRange(0, [int]::MaxValue)][int]$Keep
    )
    $ErrorActionPreference = 'Stop'
    if (!(Test-Path -LiteralPath $ArtifactsRoot -PathType Container)) { return 0 }
    $items = @(Get-ChildItem -LiteralPath $ArtifactsRoot -Directory -Filter $Pattern -Force |
        Sort-Object -Property LastWriteTimeUtc -Descending)
    $removed = 0
    foreach ($item in ($items | Select-Object -Skip $Keep)) {
        try {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
            $removed++
        }
        catch {
            Write-Warning "Could not remove old artifact '$($item.FullName)': $($_.Exception.Message)"
        }
    }
    return $removed
}
