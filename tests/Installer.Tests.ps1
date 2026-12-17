$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/New-Installer.ps1')
. (Join-Path $PSScriptRoot '../scripts/Get-ProjectVersion.ps1')
$iscc = Find-InnoSetup
$workspace = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/installer-test-' + [Guid]::NewGuid().ToString('N'))
$programsDirectory = [Environment]::GetFolderPath('Programs')
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$testAutoStartValue = 'FindHistoryInstallerTest'
$uninstallRoot = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'

function Assert-Condition {
    param([bool]$Condition, [string]$Message)
    if (!$Condition) { throw $Message }
}

function New-FakePeImage {
    param([string]$Path, [uint16]$Machine)
    $bytes = [byte[]]::new(0x100)
    $bytes[0] = 0x4D
    $bytes[1] = 0x5A
    [BitConverter]::GetBytes([int]0x40).CopyTo($bytes, 0x3c)
    [BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 0x40)
    [BitConverter]::GetBytes([uint16]$Machine).CopyTo($bytes, 0x44)
    [IO.File]::WriteAllBytes($Path, $bytes)
}

function New-FakeSignerExecutable {
    param([string]$DestinationPath, [string]$LogPath)
    $csc = @(Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'Microsoft.NET\Framework64') `
        -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending) | Select-Object -First 1
    if ($null -eq $csc) { throw 'csc.exe was not found for the fake signer test.' }
    $sourcePath = "$DestinationPath.cs"
    $logLiteral = $LogPath.Replace('"', '""')
    $source = @"
using System;
using System.IO;

internal static class Program
{
    private static int Main(string[] args)
    {
        File.AppendAllText(@"$logLiteral", string.Join(" ", args) + Environment.NewLine);
        return 0;
    }
}
"@
    [IO.File]::WriteAllText($sourcePath, $source, [Text.UTF8Encoding]::new($false))
    & $csc.FullName /nologo /target:exe "/out:$DestinationPath" $sourcePath | Out-Null
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $DestinationPath -PathType Leaf)) {
        throw 'Failed to build the fake signer executable.'
    }
}

function New-TestPayload {
    param([string]$Path, [uint16]$Machine, [string]$ExecutableSource)
    [IO.Directory]::CreateDirectory($Path) | Out-Null
    if ($ExecutableSource) {
        Copy-Item -LiteralPath $ExecutableSource -Destination (Join-Path $Path 'FindHistory.exe')
    }
    else {
        New-FakePeImage -Path (Join-Path $Path 'FindHistory.exe') -Machine $Machine
    }
    New-FakePeImage -Path (Join-Path $Path 'e_sqlcipher.dll') -Machine $Machine
    [IO.File]::WriteAllText((Join-Path $Path 'FindHistory.dll'), 'test-dll')
    [IO.Directory]::CreateDirectory((Join-Path $Path 'nested')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $Path 'nested\data.txt'), 'nested-data')
    $hidden = Join-Path $Path 'hidden.txt'
    [IO.File]::WriteAllText($hidden, 'hidden-data')
    (Get-Item -LiteralPath $hidden).Attributes = 'Hidden'
}

function Get-RegistryValue {
    param([string]$Path, [string]$Name)
    $item = Get-ItemProperty -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($null -eq $item) { return $null }
    $property = $item.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Get-TestShortcuts {
    @(Get-ChildItem -LiteralPath $programsDirectory -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like 'FindHistory Installer Test.*' })
}

function Get-TestUninstallEntries {
    @(Get-ChildItem -LiteralPath $uninstallRoot -ErrorAction SilentlyContinue | ForEach-Object {
        $properties = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
        if ($properties -and $properties.DisplayName -like 'FindHistory Installer Test*') {
            [PSCustomObject]@{
                Key = $_.PSPath
                DisplayName = $properties.DisplayName
                InstallLocation = $properties.InstallLocation
            }
        }
    })
}

function Remove-TestInstallerState {
    foreach ($shortcut in Get-TestShortcuts) {
        Remove-Item -LiteralPath $shortcut.FullName -Force -ErrorAction SilentlyContinue
    }
    foreach ($entry in Get-TestUninstallEntries) {
        Remove-Item -LiteralPath $entry.Key -Recurse -Force -ErrorAction SilentlyContinue
    }
    $runItem = Get-Item -LiteralPath $runKey -ErrorAction SilentlyContinue
    if ($null -ne $runItem) {
        Remove-ItemProperty -LiteralPath $runKey -Name $testAutoStartValue -ErrorAction SilentlyContinue
    }
}

function Invoke-InstallerProcess {
    param([string]$FilePath, [string]$Arguments)
    $process = $null
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        try {
            $process = Start-Process -FilePath $FilePath -ArgumentList $Arguments -PassThru
            break
        }
        catch {
            Start-Sleep -Milliseconds 250
        }
    }
    if ($null -eq $process) { throw "Could not start process: $FilePath" }
    if (!$process.WaitForExit(60000)) {
        throw "Process timed out: $FilePath"
    }
    return $process.ExitCode
}

function Invoke-TestUninstall {
    param([string]$InstallDirectory)
    $uninstaller = Join-Path $InstallDirectory 'unins000.exe'
    Assert-Condition (Test-Path -LiteralPath $uninstaller -PathType Leaf) 'Missing uninstaller.'
    $exitCode = Invoke-InstallerProcess -FilePath $uninstaller `
        -Arguments '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    Assert-Condition ($exitCode -eq 0) "Uninstall failed with exit code $exitCode."
    for ($i = 0; $i -lt 100 -and (Test-Path -LiteralPath $InstallDirectory); $i++) {
        Start-Sleep -Milliseconds 200
    }
    Assert-Condition (!(Test-Path -LiteralPath $InstallDirectory)) 'Install directory remained after uninstall.'
}

try {
    Remove-TestInstallerState
    [IO.Directory]::CreateDirectory($workspace) | Out-Null

    $rejected = $false
    try { Find-InnoSetup -IsccPath (Join-Path $workspace 'missing-iscc.exe') }
    catch { $rejected = $true }
    Assert-Condition $rejected 'Find-InnoSetup accepted a missing compiler path.'
    Assert-Condition ((Find-InnoSetup -IsccPath $iscc) -eq $iscc) 'Find-InnoSetup did not return the explicit compiler.'

    $output = Join-Path $workspace 'output dir with spaces'
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $realAppHost = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin/Release/net10.0-windows/FindHistory.exe'
    $usingRealAppHost = Test-Path -LiteralPath $realAppHost -PathType Leaf
    $payload = Join-Path $workspace 'payload with spaces'
    New-TestPayload -Path $payload -Machine 0x8664 `
        -ExecutableSource $(if ($usingRealAppHost) { $realAppHost } else { $null })

    $version = Get-ProjectVersion -ProjectPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'FindHistory.csproj')
    $result = New-Installer -PayloadDirectory $payload -RuntimeIdentifier win-x64 -Version $version `
        -OutputDirectory $output -IsccPath $iscc -TestMode
    Assert-Condition (Test-Path -LiteralPath $result.InstallerPath -PathType Leaf) 'Installer was not created.'
    Assert-Condition (Test-Path -LiteralPath $result.ChecksumPath -PathType Leaf) 'Installer checksum was not created.'
    $hash = (Get-FileHash -LiteralPath $result.InstallerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumText = [IO.File]::ReadAllText($result.ChecksumPath).Trim()
    Assert-Condition ($checksumText -eq "$hash  $($result.FileName)") 'Installer checksum content mismatch.'
    Assert-Condition ($result.Sha256 -eq $hash) 'Returned installer checksum mismatch.'

    $existingHash = $hash
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $payload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $output -IsccPath $iscc -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer overwrote an existing installer.'
    Assert-Condition ((Get-FileHash -LiteralPath $result.InstallerPath -Algorithm SHA256).Hash.ToLowerInvariant() -eq
        $existingHash) 'Existing installer changed after rejected overwrite.'

    $rejected = $false
    try {
        New-Installer -PayloadDirectory $payload -RuntimeIdentifier win-x64 -Version 'not-a-version' `
            -OutputDirectory $output -IsccPath $iscc -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted an invalid version.'

    $invalidOutput = Join-Path $workspace 'invalid output'
    [IO.Directory]::CreateDirectory($invalidOutput) | Out-Null
    $missingPayload = Join-Path $workspace 'missing-payload'
    [IO.Directory]::CreateDirectory($missingPayload) | Out-Null
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $missingPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $invalidOutput -IsccPath $iscc -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted a payload without required files.'

    $dataPayload = Join-Path $workspace 'data-payload'
    Copy-Item -LiteralPath $payload -Destination $dataPayload -Recurse
    [IO.File]::WriteAllText((Join-Path $dataPayload 'settings.json'), '{}')
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $dataPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $invalidOutput -IsccPath $iscc -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted user data in the payload.'

    $wrongArchPayload = Join-Path $workspace 'wrong-arch-payload'
    New-TestPayload -Path $wrongArchPayload -Machine 0xAA64 -ExecutableSource $null
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $wrongArchPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $invalidOutput -IsccPath $iscc -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted a payload with mismatched PE architecture.'

    $productionOutput = Join-Path $workspace 'production output'
    [IO.Directory]::CreateDirectory($productionOutput) | Out-Null
    $productionResult = New-Installer -PayloadDirectory $payload -RuntimeIdentifier win-x64 -Version $version `
        -OutputDirectory $productionOutput -IsccPath $iscc
    Assert-Condition (Test-Path -LiteralPath $productionResult.InstallerPath -PathType Leaf) `
        'Production installer did not compile.'

    $arm64Output = Join-Path $workspace 'arm64 output'
    [IO.Directory]::CreateDirectory($arm64Output) | Out-Null
    $arm64Payload = Join-Path $workspace 'arm64-payload'
    New-TestPayload -Path $arm64Payload -Machine 0xAA64 -ExecutableSource $null
    $arm64Result = New-Installer -PayloadDirectory $arm64Payload -RuntimeIdentifier win-arm64 -Version $version `
        -OutputDirectory $arm64Output -IsccPath $iscc -TestMode
    Assert-Condition (Test-Path -LiteralPath $arm64Result.InstallerPath -PathType Leaf) `
        'ARM64 installer did not compile.'
    Assert-Condition ($arm64Result.FileName -eq "FindHistory-Setup-v$version-win-arm64.exe") `
        'ARM64 installer file name mismatch.'

    $signedOutput = Join-Path $workspace 'signed output'
    [IO.Directory]::CreateDirectory($signedOutput) | Out-Null
    $signedPayload = Join-Path $workspace 'signed-payload'
    New-TestPayload -Path $signedPayload -Machine 0x8664 -ExecutableSource $null
    $fakeSigner = Join-Path $workspace 'fake-signer.exe'
    $signerLog = Join-Path $workspace 'signer-log.txt'
    New-FakeSignerExecutable -DestinationPath $fakeSigner -LogPath $signerLog
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $signedPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $signedOutput -IsccPath $iscc -SignToolPath $fakeSigner -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted signing options without a certificate thumbprint.'
    $rejected = $false
    try {
        New-Installer -PayloadDirectory $signedPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $signedOutput -IsccPath $iscc -SigningCertificateThumbprint 'not-a-thumbprint' `
            -SignToolPath $fakeSigner -TestMode | Out-Null
    }
    catch { $rejected = $true }
    Assert-Condition $rejected 'New-Installer accepted an invalid certificate thumbprint.'
    $signFailure = $null
    try {
        New-Installer -PayloadDirectory $signedPayload -RuntimeIdentifier win-x64 -Version $version `
            -OutputDirectory $signedOutput -IsccPath $iscc `
            -SigningCertificateThumbprint ('A' * 40) -TimestampUrl 'http://timestamp.test' `
            -SignToolPath $fakeSigner -TestMode | Out-Null
    }
    catch { $signFailure = $_.Exception.Message }
    Assert-Condition ($signFailure -like '*Inno Setup compilation failed*' -and
        $signFailure -like '*does not have a digital signature*') `
        "Inno Setup did not reject fake signing: $signFailure"
    Assert-Condition (Test-Path -LiteralPath $signerLog -PathType Leaf) `
        'Inno Setup SignTool did not invoke the configured signer.'
    $signerLines = @(Get-Content -LiteralPath $signerLog | Where-Object { $_.Trim().Length -gt 0 })
    Assert-Condition ($signerLines.Count -ge 1) `
        'Inno Setup SignTool did not invoke the configured signer any files.'
    foreach ($line in $signerLines) {
        foreach ($token in @('sign /sha1', ('A' * 40), '/fd SHA256',
            '/tr http://timestamp.test', '/td SHA256')) {
            Assert-Condition ($line.Contains($token)) `
                "Inno Setup SignTool invocation is missing '$token': $line"
        }
        Assert-Condition ($line.Trim() -match '\.(exe|tmp)$') `
            "Inno Setup SignTool invocation did not end with a signable file path: $line"
    }
    Assert-Condition (!(Test-Path -LiteralPath (Join-Path $signedOutput "FindHistory-Setup-v$version-win-x64.exe"))) `
        'Unsigned installer remained after signature verification failure.'

    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -LiteralPath $runKey -Name $testAutoStartValue `
        -Value '"C:\old\FindHistory.exe" --background'
    $installDirectory = Join-Path $workspace 'installed app'
    $exitCode = Invoke-InstallerProcess -FilePath $result.InstallerPath `
        -Arguments "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$installDirectory`""
    Assert-Condition ($exitCode -eq 0) "Installer failed with exit code $exitCode."

    foreach ($file in Get-ChildItem -LiteralPath $payload -Recurse -File -Force) {
        $relative = [IO.Path]::GetRelativePath($payload, $file.FullName)
        $installed = Join-Path $installDirectory $relative
        Assert-Condition (Test-Path -LiteralPath $installed -PathType Leaf) "Missing installed file: $relative"
        Assert-Condition ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -eq
            (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash) "Installed file hash mismatch: $relative"
    }
    $shortcuts = Get-TestShortcuts
    Assert-Condition ($shortcuts.Count -eq 1) 'Start Menu shortcut was not created.'
    if ($usingRealAppHost) {
        Assert-Condition ($shortcuts[0].Extension -eq '.lnk') 'Start Menu shortcut is not a .lnk file.'
    }
    $uninstallEntries = Get-TestUninstallEntries
    Assert-Condition ($uninstallEntries.Count -eq 1) 'Uninstall registry entry was not created.'
    Assert-Condition ($uninstallEntries[0].DisplayName -eq "FindHistory Installer Test $version") `
        'Uninstall display name mismatch.'
    $autoStart = Get-RegistryValue -Path $runKey -Name $testAutoStartValue
    Assert-Condition ($autoStart -eq "`"$installDirectory\FindHistory.exe`" --background") `
        "Auto-start path was not moved to the install directory: $autoStart"

    [IO.File]::WriteAllText((Join-Path $payload 'FindHistory.dll'), 'test-dll-upgraded')
    [IO.File]::WriteAllText((Join-Path $payload 'new-file.txt'), 'new-file')
    $upgradeVersion = '1.6.1'
    $upgrade = New-Installer -PayloadDirectory $payload -RuntimeIdentifier win-x64 -Version $upgradeVersion `
        -OutputDirectory $output -IsccPath $iscc -TestMode
    $exitCode = Invoke-InstallerProcess -FilePath $upgrade.InstallerPath `
        -Arguments "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$installDirectory`""
    Assert-Condition ($exitCode -eq 0) "Upgrade install failed with exit code $exitCode."
    Assert-Condition ([IO.File]::ReadAllText((Join-Path $installDirectory 'FindHistory.dll')) -eq
        'test-dll-upgraded') 'Upgrade did not replace an existing file.'
    Assert-Condition (Test-Path -LiteralPath (Join-Path $installDirectory 'new-file.txt') -PathType Leaf) `
        'Upgrade did not add a new file.'
    $uninstallEntries = Get-TestUninstallEntries
    Assert-Condition ($uninstallEntries.Count -eq 1 -and
        $uninstallEntries[0].DisplayName -eq "FindHistory Installer Test $upgradeVersion") `
        'Upgrade did not update the uninstall entry.'
    $autoStart = Get-RegistryValue -Path $runKey -Name $testAutoStartValue
    Assert-Condition ($autoStart -eq "`"$installDirectory\FindHistory.exe`" --background") `
        'Upgrade changed the auto-start command.'

    Invoke-TestUninstall -InstallDirectory $installDirectory
    Assert-Condition ((Get-TestShortcuts).Count -eq 0) 'Shortcut remained after uninstall.'
    Assert-Condition ((Get-TestUninstallEntries).Count -eq 0) 'Uninstall registry entry remained.'
    Assert-Condition ($null -eq (Get-RegistryValue -Path $runKey -Name $testAutoStartValue)) `
        'Installed auto-start entry remained after uninstall.'

    $installDirectory2 = Join-Path $workspace 'installed app 2'
    $exitCode = Invoke-InstallerProcess -FilePath $upgrade.InstallerPath `
        -Arguments "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$installDirectory2`""
    Assert-Condition ($exitCode -eq 0) 'Second install failed.'
    Assert-Condition ($null -eq (Get-RegistryValue -Path $runKey -Name $testAutoStartValue)) `
        'Installer created an auto-start entry when none existed.'
    Set-ItemProperty -LiteralPath $runKey -Name $testAutoStartValue `
        -Value '"D:\other\FindHistory.exe" --background'
    Invoke-TestUninstall -InstallDirectory $installDirectory2
    Assert-Condition ((Get-RegistryValue -Path $runKey -Name $testAutoStartValue) -eq
        '"D:\other\FindHistory.exe" --background') 'Uninstall removed an unrelated auto-start entry.'

    Write-Output ('PASS: Inno Setup discovery, installer compiler validation, payload/architecture/data checks, ' +
        'silent install, hidden and nested files, shortcut, uninstall entry, auto-start migration, upgrade, ' +
        'uninstall cleanup, auto-start preservation, production and ARM64 compilation, ' +
        'Inno SignTool setup/uninstaller signing and signature verification failure.')
}
finally {
    Remove-TestInstallerState
    Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction SilentlyContinue
}
