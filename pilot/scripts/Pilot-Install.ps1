# Shared by the two reference scripts. A receipt protects against mistakes,
# not hostile changes. Use only trusted packages and private install folders.
$productName = 'WinDictate Restricted Pilot'
$receiptName = '.windictate-install'
$scope = if ($AllUsers) { 'machine' } else { 'user' }

function Assert-PlainPath([string] $Path) {
    for ($p = $Path; $p; $p = [IO.Path]::GetDirectoryName($p)) {
        if ((Test-Path -LiteralPath $p) -and
            ([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing a linked path: $p"
        }
    }
}

function Get-PilotDestination([string] $Path) {
    if (-not $Path) {
        $Path = if ($AllUsers) { Join-Path $env:ProgramFiles $productName }
                else { Join-Path $env:LOCALAPPDATA "Programs\$productName" }
    }
    if ([IO.Path]::DirectorySeparatorChar -eq '\' -and $Path -notmatch '^[a-z]:') { throw 'Use a local drive path.' }
    if ($Path -notmatch '^(?:[a-z]:[\\/]|/(?!/))[^:*?]*$') { throw 'Use an absolute local destination.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if (-not $full -or $full -match '^[a-z]:$|[. ]([\\/]|$)') { throw "Unsafe destination: $Path" }
    Assert-PlainPath $full
    return $full
}

# A protected or exiting process can throw on Path, or return no path at all.
# Check every process before deciding whether the per-session exit helper is safe.
function Test-PilotRunning([string] $Exe, [switch] $ForUpgrade) {
    $found = $false
    foreach ($instance in Get-Process -Name WinDictate -ErrorAction SilentlyContinue) {
        try {
            $path = $instance.Path
            if (-not $path -or -not [IO.Path]::IsPathRooted($path)) { throw 'Missing process path.' }
            if ([IO.Path]::GetFullPath($path) -ine $Exe) { continue }
            if ($ForUpgrade) { $sessionId = $instance.SessionId }
        } catch {
            throw 'Cannot verify a running WinDictate process. Close WinDictate in all sessions and try again.'
        }
        if ($ForUpgrade -and $sessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId) {
            throw 'WinDictate is running in another session. Close it there before upgrading.'
        }
        $found = $true
    }
    return $found
}

# Walk one level at a time so a junction is rejected before descent.
function Get-PilotEntries([string] $Root) {
    foreach ($item in ([IO.DirectoryInfo]::new($Root)).GetFileSystemInfos()) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing linked item: $($item.FullName)" }
        $item
        if ($item -is [IO.DirectoryInfo]) { Get-PilotEntries $item.FullName }
    }
}

function Get-PilotInventory([string] $Root, [array] $Entries) {
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($item in $Entries) {
        $name = $item.FullName.Substring($Root.Length + 1).Replace('\', '/')
        if ($name -eq $receiptName) { continue }
        $hash = if ($item -is [IO.DirectoryInfo]) { 'dir' }
                else { (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash }
        $lines.Add("$hash  $name")
    }
    $lines.Sort([StringComparer]::Ordinal)
    return $lines -join "`n"
}

function Get-PilotReceipt([string] $Inventory) {
    return "$productName`n$scope`n$Destination`n$Inventory"
}

# Empty directories are allowed only on a first install. Never infer ownership
# from the executable name, or use paths read from a receipt to delete files.
function Confirm-PilotFolder([string] $Root, [switch] $AllowEmpty) {
    Assert-PlainPath $Root
    if ($AllowEmpty -and ([IO.Directory]::GetFileSystemEntries($Root)).Length -eq 0) { return @{ Receipt = ''; Entries = @() } }
    $receipt = Join-Path $Root $receiptName
    if (-not [IO.File]::Exists($receipt) -or -not [IO.File]::Exists((Join-Path $Root 'WinDictate.exe'))) {
        throw "Unrecognised installation in $Root. Use an empty folder or have the deployment owner review it."
    }
    $entries = @(Get-PilotEntries $Root)
    $expected = Get-PilotReceipt (Get-PilotInventory $Root $entries)
    if (-not [StringComparer]::OrdinalIgnoreCase.Equals([IO.File]::ReadAllText($receipt), $expected)) {
        throw "Wrong scope, moved installation or changed contents in $Root. No automatic removal."
    }
    return @{ Receipt = $expected; Entries = $entries }
}

function Remove-PilotFolder([string] $Root, [string] $Proof) {
    $verified = Confirm-PilotFolder $Root -AllowEmpty
    if ($verified.Receipt -cne $Proof) { throw "Folder changed: $Root" }
    # Delete only verified entries, children first. A late addition must make
    # Directory.Delete fail, never be swept up by a recursive delete.
    if ($Proof) {
        $dirs = @()
        foreach ($item in $verified.Entries) {
            if ($item -is [IO.DirectoryInfo]) { $dirs += $item; continue }
            if ($item.Name -eq $receiptName -and $item.DirectoryName -eq $Root) { continue }
            $item.Delete()
        }
        [array]::Reverse($dirs)
        foreach ($dir in $dirs) { $dir.Delete() }
        [IO.File]::Delete((Join-Path $Root $receiptName))
    }
    [IO.Directory]::Delete($Root)
}

function Get-PilotShortcut {
    $folder = if ($AllUsers) { 'CommonPrograms' } else { 'Programs' }
    $path = Join-Path ([Environment]::GetFolderPath($folder)) "$productName.lnk"
    Assert-PlainPath $path
    return (New-Object -ComObject WScript.Shell).CreateShortcut($path)
}

function Test-PilotShortcut($Link) {
    return $Link.TargetPath -ieq (Join-Path $Destination 'WinDictate.exe') -and -not $Link.Arguments
}

function Get-PilotDataFiles([string] $Root) {
    Assert-PlainPath $Root
    if (-not [IO.Directory]::Exists($Root)) { return }
    foreach ($name in 'settings.json', 'settings.json.bad', 'windictate.log', 'windictate.log.old') {
        $file = Join-Path $Root $name
        Assert-PlainPath $file
        if ([IO.File]::Exists($file)) { $file }
    }
}

function Remove-PilotData([string] $Root, [string[]] $Files) {
    Assert-PlainPath $Root
    if (-not [IO.Directory]::Exists($Root)) { return }
    foreach ($file in $Files) {
        Assert-PlainPath $file
        [IO.File]::Delete($file)
    }
    if ([IO.Directory]::GetFileSystemEntries($Root).Length -eq 0) { [IO.Directory]::Delete($Root) }
    else { Write-Warning "Other files remain in $Root." }
}
