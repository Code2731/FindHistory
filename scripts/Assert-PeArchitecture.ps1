function Get-PeMachine {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $ErrorActionPreference = 'Stop'
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    $stream = [IO.File]::Open($resolved, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($stream.Length -lt 0x40) {
            throw "File is too small to be a PE image: $resolved"
        }
        $reader = [IO.BinaryReader]::new($stream, [Text.Encoding]::ASCII, $true)
        $stream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 0x40 -or $peOffset + 6 -gt $stream.Length) {
            throw "Invalid PE header offset: $resolved"
        }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x00004550) {
            throw "Invalid PE signature: $resolved"
        }
        return $reader.ReadUInt16()
    }
    finally {
        $stream.Dispose()
    }
}

function Assert-PeArchitecture {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string]$RuntimeIdentifier
    )
    $ErrorActionPreference = 'Stop'
    $expected = if ($RuntimeIdentifier -eq 'win-arm64') { [uint16]0xAA64 } else { [uint16]0x8664 }
    $actual = Get-PeMachine -Path $Path
    if ($actual -ne $expected) {
        throw ("Architecture mismatch for {0}: expected {1} (0x{2:X4}), got 0x{3:X4}." -f
            $Path, $RuntimeIdentifier, $expected, $actual)
    }
}
