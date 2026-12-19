<#
.SYNOPSIS
    Installs WinDictate Restricted Pilot from this package.

.DESCRIPTION
    Copies the verified program folder (win-x64, next to this script) to the
    install folder and adds a Start Menu shortcut. Nothing else: no service,
    no scheduled task, no start-up entry, no registry settings, no network
    access.

    Default: for the signed-in user only, no administrator rights needed, into
    %LOCALAPPDATA%\Programs\WinDictate Restricted Pilot.
    -AllUsers: for everyone on the PC (run as administrator), into
    %ProgramFiles%\WinDictate Restricted Pilot.

    Before copying, every file in win-x64 is checked against
    ..\05-Release\SHA256SUMS.txt when that file is present, and any unexpected
    unlisted files in win-x64 are rejected. On upgrade, any running instance
    from the destination folder must exit cleanly first, and the destination
    folder is replaced atomically via a sibling staging folder so stale files
    from older versions are never left behind.

    Windows PowerShell 5.1 or PowerShell 7. If scripts are blocked on the PC:
        powershell -ExecutionPolicy Bypass -File .\Install-WinDictate.ps1

.EXAMPLE
    .\Install-WinDictate.ps1
.EXAMPLE
    .\Install-WinDictate.ps1 -AllUsers
#>
[CmdletBinding()]
param(
    [switch] $AllUsers,
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
$productName = 'WinDictate Restricted Pilot'
$source = Join-Path $PSScriptRoot 'win-x64'

if (-not (Test-Path -LiteralPath (Join-Path $source 'WinDictate.exe'))) {
    throw "WinDictate.exe was not found in $source. Run this script from the 01-Runtime folder of the package."
}
if (-not $Destination) {
    $Destination = if ($AllUsers) { Join-Path $env:ProgramFiles $productName }
                   else { Join-Path $env:LOCALAPPDATA "Programs\$productName" }
}
$Destination = [System.IO.Path]::GetFullPath($Destination.TrimEnd('\', '/'))
$installedExe = Join-Path $Destination 'WinDictate.exe'

# 1. Check every runtime file against the package's SHA-256 list, when present,
#    and reject any extra unlisted files in win-x64.
$sums = Join-Path $PSScriptRoot '..\05-Release\SHA256SUMS.txt'
if (Test-Path -LiteralPath $sums) {
    $expectedFiles = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $checked = 0
    foreach ($line in Get-Content -LiteralPath $sums) {
        if ($line -notmatch '^([0-9a-f]{64})  (01-Runtime/win-x64/.+)$') { continue }
        $expected = $Matches[1]
        $relative = $Matches[2].Substring('01-Runtime/win-x64/'.Length)
        [void]$expectedFiles.Add($relative)
        $file = Join-Path $source ($relative -replace '/', '\')
        if (-not (Test-Path -LiteralPath $file)) { throw "Missing from the package: $relative" }
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw "Checksum mismatch, not installing: $relative" }
        $checked++
    }
    if ($checked -eq 0) {
        throw "SHA256SUMS.txt contained no 01-Runtime/win-x64 entries; refusing to install."
    }

    $sourceRoot = (Get-Item -LiteralPath $source).FullName.TrimEnd('\', '/')
    $unlisted = New-Object System.Collections.Generic.List[string]
    foreach ($item in Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force) {
        $rel = $item.FullName.Substring($sourceRoot.Length + 1).Replace('\', '/')
        if (-not $expectedFiles.Contains($rel)) { $unlisted.Add($rel) }
    }
    if ($unlisted.Count -gt 0) {
        throw "Unexpected file(s) in win-x64 not listed in SHA256SUMS.txt: $($unlisted -join ', ')"
    }
    Write-Output "Checked $checked program files against SHA256SUMS.txt."
} else {
    Write-Output 'SHA256SUMS.txt not found next to the package: skipping the file check (WinDictate still checks its speech model at every start).'
}

# 2. Stop a running copy from this destination and confirm it exited before replacing files.
if (Test-Path -LiteralPath $installedExe) {
    $exitProc = Start-Process -FilePath $installedExe -ArgumentList '--exit' -PassThru -Wait -WindowStyle Hidden
    if ($exitProc.ExitCode -ne 0) {
        throw "Running WinDictate instance did not exit cleanly (--exit returned $($exitProc.ExitCode)). Close WinDictate from the tray and run the installer again."
    }
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $stillRunning = @(Get-Process -Name 'WinDictate' -ErrorAction SilentlyContinue |
            Where-Object {
                try { $_.Path -and ([System.IO.Path]::GetFullPath($_.Path) -ieq $installedExe) } catch { $false }
            })
        if ($stillRunning.Count -eq 0) { break }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    if ($stillRunning.Count -gt 0) {
        throw "WinDictate.exe in $Destination is still running after --exit. Close it and run the installer again."
    }
}

# 3. Stage into a sibling folder and replace the destination cleanly so stale files
#    from earlier versions are never left behind.
$parentDir = Split-Path -Parent $Destination
if ($parentDir) { New-Item -ItemType Directory -Force -Path $parentDir | Out-Null }
$staging = "$Destination.staging"
$backup = "$Destination.previous"
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }

try {
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $staging -Recurse -Force

    $hadExisting = Test-Path -LiteralPath $Destination
    if ($hadExisting) {
        Move-Item -LiteralPath $Destination -Destination $backup
    }
    try {
        Move-Item -LiteralPath $staging -Destination $Destination
    } catch {
        if ($hadExisting -and (Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $Destination)) {
            Move-Item -LiteralPath $backup -Destination $Destination
        }
        throw
    }
    if (Test-Path -LiteralPath $backup) {
        Remove-Item -LiteralPath $backup -Recurse -Force
    }
} catch {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
    throw
}

# 4. Start Menu shortcut.
$programs = if ($AllUsers) { [Environment]::GetFolderPath('CommonPrograms') } else { [Environment]::GetFolderPath('Programs') }
$shortcut = Join-Path $programs "$productName.lnk"
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $installedExe
$link.WorkingDirectory = $Destination
$link.Description = 'Local push-to-talk dictation (restricted pilot)'
$link.Save()

$version = (Get-Item -LiteralPath $installedExe).VersionInfo.ProductVersion
Write-Output "Installed $productName $version to $Destination"
Write-Output "Start Menu shortcut: $shortcut"
Write-Output 'Not added: start-up entry, service, scheduled task. Start WinDictate from the Start Menu.'
