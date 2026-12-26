<#
.SYNOPSIS
    Removes a verified WinDictate Restricted Pilot installation.

.DESCRIPTION
    Exit the tray app first. Keep Pilot-Install.ps1 beside this script.
    Match the install's -AllUsers and -Destination options. Per-user settings
    and logs are shared across copies and kept unless -RemoveUserData is given.
    Deployment-managed startup entries are left to the deployment owner.
#>
[CmdletBinding()]
param(
    [switch] $AllUsers,
    [ValidateNotNullOrEmpty()] [string] $Destination,
    [switch] $KeepUserData,
    [switch] $RemoveUserData
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Pilot-Install.ps1')
if ($RemoveUserData -and $KeepUserData) { throw 'Choose either -KeepUserData or -RemoveUserData.' }
$Destination = Get-PilotDestination $Destination
if (-not (Test-Path -LiteralPath $Destination)) {
    Write-Output "$productName was not installed for this scope; nothing to remove."
    return
}

$before = Confirm-PilotFolder $Destination
$exe = Join-Path $Destination 'WinDictate.exe'
if (Test-PilotRunning $exe) {
    throw 'Exit WinDictate in all sessions using this installation before uninstalling.'
}

$link = Get-PilotShortcut
if ($RemoveUserData) {
    $data = Join-Path $env:LOCALAPPDATA 'WinDictate'
    $files = @(Get-PilotDataFiles $data)
}
Remove-PilotFolder $Destination $before.Receipt
Write-Output "Removed program folder $Destination"
if (Test-Path -LiteralPath $link.FullName) {
    # A large model can take time to verify. Re-read the shortcut before deleting it.
    if ((Test-PilotShortcut $link) -and (Test-PilotShortcut (Get-PilotShortcut))) {
        [IO.File]::Delete($link.FullName)
        Write-Output "Removed Start Menu shortcut $($link.FullName)"
    } else { Write-Warning 'Kept a Start Menu shortcut with a different target or arguments.' }
}

if ($RemoveUserData) {
    Remove-PilotData $data $files
    Write-Output 'Removed any known settings and log files for the current user.'
} else { Write-Output 'Kept per-user settings and logs.' }
Write-Output 'Uninstall complete. Remove any separately deployed startup entries through their deployment tool.'
