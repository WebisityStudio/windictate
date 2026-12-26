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
    folder must be empty or match a receipt from this installer. Keep
    Pilot-Install.ps1 next to this script. Use an absolute local path.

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
    [ValidateNotNullOrEmpty()] [string] $Destination
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Pilot-Install.ps1')
$source = Join-Path $PSScriptRoot 'win-x64'

if (-not (Test-Path -LiteralPath (Join-Path $source 'WinDictate.exe'))) {
    throw "WinDictate.exe was not found in $source. Run this script from the 01-Runtime folder of the package."
}
$Destination = Get-PilotDestination $Destination
$installedExe = Join-Path $Destination 'WinDictate.exe'
Assert-PlainPath $source
$prefix = $source + [IO.Path]::DirectorySeparatorChar
if (($Destination + [IO.Path]::DirectorySeparatorChar).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a destination outside the package runtime.'
}
$before = if (Test-Path -LiteralPath $Destination) { Confirm-PilotFolder $Destination -AllowEmpty }
function Get-InstallShortcut {
    $link = Get-PilotShortcut
    if ((Test-Path -LiteralPath $link.FullName) -and (-not $before.Receipt -or -not (Test-PilotShortcut $link))) {
        throw "Start Menu shortcut already in use: $($link.FullName)"
    }
    return $link
}
$shortcut = (Get-InstallShortcut).FullName
$entries = @(Get-PilotEntries $source)
if (Test-Path -LiteralPath (Join-Path $source $receiptName)) { throw 'Unexpected install receipt in package.' }
$inventory = Get-PilotInventory $source $entries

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
        if ($relative -match '(^|/)\.{0,2}(/|$)|[:\\]' -or -not $expectedFiles.Add($relative)) {
            throw "Invalid or duplicate package entry: $relative"
        }
        $file = Join-Path $source ($relative -replace '/', '\')
        if (-not (Test-Path -LiteralPath $file)) { throw "Missing from the package: $relative" }
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw "Checksum mismatch, not installing: $relative" }
        $checked++
    }
    if ($checked -eq 0) {
        throw "SHA256SUMS.txt contained no 01-Runtime/win-x64 entries; refusing to install."
    }

    $unlisted = New-Object System.Collections.Generic.List[string]
    foreach ($item in $entries) {
        if ($item -is [IO.DirectoryInfo]) { continue }
        $rel = $item.FullName.Substring($source.Length + 1).Replace('\', '/')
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
if ($before.Receipt -and (Test-PilotRunning $installedExe -ForUpgrade)) {
    $exitProc = Start-Process -FilePath (Join-Path $source 'WinDictate.exe') -ArgumentList '--exit' -PassThru -Wait -WindowStyle Hidden
    if ($exitProc.ExitCode -ne 0) {
        throw "Running WinDictate instance did not exit cleanly (--exit returned $($exitProc.ExitCode)). Close WinDictate from the tray and run the installer again."
    }
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $stillRunning = Test-PilotRunning $installedExe
        if (-not $stillRunning) { break }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    if ($stillRunning) {
        throw "WinDictate.exe in $Destination is still running after --exit. Close it and run the installer again."
    }
}

# Rename within one volume. Directory.Move refuses collisions instead of nesting
# one folder inside another. Never clear a pre-existing scratch directory.
$id = [guid]::NewGuid().ToString('N')
$staging = "$Destination.staging-$id"
$backup = "$Destination.previous-$id"
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    foreach ($item in $entries) {
        $target = Join-Path $staging $item.FullName.Substring($source.Length + 1)
        if ($item -is [IO.DirectoryInfo]) { [void][IO.Directory]::CreateDirectory($target) }
        else { [IO.File]::Copy($item.FullName, $target) }
    }
    $receipt = Get-PilotReceipt $inventory
    [IO.File]::WriteAllText((Join-Path $staging $receiptName), $receipt)
    [void](Confirm-PilotFolder $staging)
    if ($before) { [IO.Directory]::Move($Destination, $backup) }
    $placed = $false
    try {
        if ($before -and (Confirm-PilotFolder $backup -AllowEmpty).Receipt -cne $before.Receipt) {
            throw "Destination changed during installation: $Destination"
        }
        [IO.Directory]::Move($staging, $Destination)
        $placed = $true
        # Recheck the shortcut after copying. Another installer may have claimed it.
        $link = Get-InstallShortcut
        if (-not (Test-Path -LiteralPath $shortcut)) {
            $link.TargetPath = $installedExe
            $link.WorkingDirectory = $Destination
            $link.Description = 'Local push-to-talk dictation (restricted pilot)'
            $link.Save()
        }
    } catch {
        if ($placed) {
            # Move back only the exact replacement. Preserve any changed trees for review.
            if ((Confirm-PilotFolder $Destination).Receipt -cne $receipt) { throw 'Installation changed during rollback.' }
            [IO.Directory]::Move($Destination, $staging)
        }
        if ($before -and -not (Test-Path -LiteralPath $Destination)) {
            [IO.Directory]::Move($backup, $Destination)
        }
        throw
    }
    if ($before) { Remove-PilotFolder $backup $before.Receipt }
} catch {
    foreach ($path in $staging, $backup) {
        if (Test-Path -LiteralPath $path) { Write-Warning "Preserved for review: $path" }
    }
    throw
}

$version = (Get-Item -LiteralPath $installedExe).VersionInfo.ProductVersion
Write-Output "Installed $productName $version to $Destination"
Write-Output "Start Menu shortcut: $shortcut"
Write-Output 'Not added: start-up entry, service, scheduled task. Start WinDictate from the Start Menu.'
