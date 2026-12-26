# Exercise the packaged entry points in a temporary tree, with a file-backed
# substitute for the Start Menu. No real shortcut, process or registry changes.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("WinDictate tests " + [guid]::NewGuid().ToString('N'))
$oldLocal = $env:LOCALAPPDATA
$runtime = Join-Path $root '01-Runtime'
$source = Join-Path $runtime 'win-x64'
$dest = Join-Path $root 'Pilot'
$install = Join-Path $runtime 'Install-WinDictate.ps1'
$remove = Join-Path $runtime 'Uninstall-WinDictate.ps1'
$menu = Join-Path $root 'test.lnk'
$data = Join-Path $root 'WinDictate'
$settings = Join-Path $data 'settings.json'
$sums = Join-Path $root '05-Release/SHA256SUMS.txt'
$exe = Join-Path $dest 'WinDictate.exe'
$processStub = @{ Current = $null; AfterExit = $null; ExitRequests = 0 }

function Write-Fixture($Path, $Value = 'preserve') {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path, $Value)
}
function Assert-File($Path, $Value = 'preserve') {
    if ([IO.File]::ReadAllText($Path) -cne $Value) { throw "Unexpected change to $Path" }
}
function Assert-Absent($Path) {
    if (Test-Path -LiteralPath $Path) { throw "Unexpected path $Path" }
}
function Assert-Refusal([scriptblock] $Action, $Reason) {
    try { & $Action | Out-Null }
    catch { if ($_.Exception.Message -match $Reason) { return }; throw }
    throw "Expected refusal: $Reason"
}
function Update-Checksums {
    $lines = foreach ($file in Get-ChildItem -LiteralPath $source -Recurse -File) {
        $hash = (Get-FileHash -LiteralPath $file.FullName).Hash
        "$hash  01-Runtime/win-x64/" + $file.FullName.Substring($source.Length + 1).Replace('\', '/')
    }
    Write-Fixture $sums ($lines -join "`n")
}
try {
    $env:LOCALAPPDATA = $root
    Write-Fixture (Join-Path $source 'WinDictate.exe') 'version1'
    Write-Fixture (Join-Path $source 'models/retired.onnx')
    Update-Checksums
    Copy-Item -Path (Join-Path $PSScriptRoot '../pilot/scripts/*.ps1') -Destination $runtime
    Add-Content -LiteralPath (Join-Path $runtime 'Pilot-Install.ps1') -Value @'
function Get-Process { if ($processStub.Current) { $processStub.Current } }
function Start-Process {
    if (-not $processStub.AfterExit) { throw 'Unexpected process start' }
    $processStub.ExitRequests++
    $processStub.Current = $processStub.AfterExit
    [pscustomobject]@{ ExitCode = 0 }
}
function Get-PilotShortcut {
    $target = if ([IO.File]::Exists($menu)) { [IO.File]::ReadAllText($menu) }
    if ($retargetAfterRead -and $target -eq $exe) { Write-Fixture $menu 'Other application' }
    $stub = [pscustomobject]@{ FullName=$menu; TargetPath=$target; Arguments=''; WorkingDirectory=''; Description='' }
    $stub | Add-Member ScriptMethod Save {
        if ($failSave) { throw 'Simulated shortcut failure' }
        [IO.File]::WriteAllText($this.FullName, $this.TargetPath)
    }
    return $stub
}
'@
    Write-Fixture $settings
    Write-Fixture $menu
    & $remove -Destination $dest -RemoveUserData | Out-Null
    Assert-File $settings
    Assert-File $menu
    Assert-Refusal { & $install -Destination $dest } 'shortcut already in use'
    Assert-Refusal { & $install -Destination 'relative' } 'local'
    Assert-Refusal { & $remove -Destination 'relative' } 'local'
    Assert-Refusal { & $install -Destination ([IO.Path]::GetPathRoot($root)) } 'Unsafe destination'
    Assert-Refusal { & $install -Destination $source } 'outside the package'
    [IO.File]::Delete($menu)

    # A typo can name an ordinary folder with no executable at all.
    Write-Fixture "$dest/personal.txt"
    Assert-Refusal { & $install -Destination $dest } 'Unrecognised'
    Assert-Refusal { & $remove -Destination $dest -RemoveUserData } 'Unrecognised'
    Assert-File "$dest/personal.txt"
    Assert-File $settings
    [IO.File]::Delete("$dest/personal.txt")

    Write-Fixture $exe
    Assert-Refusal { & $install -Destination $dest } 'Unrecognised'
    Assert-Refusal { & $remove -Destination $dest } 'Unrecognised'
    Assert-File $exe
    [IO.File]::Delete($exe)
    Write-Fixture "$dest.staging/sentinel"
    Write-Fixture "$dest.previous/sentinel"
    Write-Fixture "$source/unlisted"
    Assert-Refusal { & $install -Destination $dest } 'Unexpected file'
    [IO.File]::Delete("$source/unlisted")
    Write-Fixture "$source/WinDictate.exe" 'altered'
    Assert-Refusal { & $install -Destination $dest } 'Checksum mismatch'
    Write-Fixture "$source/WinDictate.exe" 'version1'
    & $install -Destination $dest | Out-Null
    Assert-File $menu $exe
    Assert-File $exe 'version1'
    Assert-Refusal { & $remove -Destination $dest -AllUsers } 'Wrong scope'
    Assert-Refusal { & $remove -Destination $dest -KeepUserData -RemoveUserData } 'Choose either'
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $running = [pscustomobject]@{ Path = "$dest/./WinDictate.exe"; SessionId = $session }
    $processStub.Current = $running
    Assert-Refusal { & $remove -Destination "$dest/" } 'Exit WinDictate'
    $inaccessible = [pscustomobject]@{ SessionId = $session }
    $inaccessible | Add-Member ScriptProperty Path { throw [ComponentModel.Win32Exception]::new(5) }
    foreach ($unknown in $inaccessible, ([pscustomobject]@{ Path = $null; SessionId = $session })) {
        $processStub.Current = $unknown
        Assert-Refusal { & $remove -Destination $dest -RemoveUserData } 'Cannot verify'
        Assert-Refusal { & $install -Destination $dest } 'Cannot verify'
    }
    $processStub.Current = [pscustomobject]@{ Path = $exe; SessionId = $session + 1 }
    Assert-Refusal { & $install -Destination $dest } 'another session'
    $processStub.Current = $running
    $processStub.AfterExit = $inaccessible
    Assert-Refusal { & $install -Destination "$dest/" } 'Cannot verify'
    if ($processStub.ExitRequests -ne 1) { throw 'Expected one exit request.' }
    $processStub.Current = $null
    $processStub.AfterExit = $null
    Assert-File $exe 'version1'
    Assert-File $settings
    Assert-File $menu $exe

    Write-Fixture "$dest/models/notes"
    Assert-Refusal { & $install -Destination $dest } 'changed contents'
    Assert-Refusal { & $remove -Destination $dest } 'changed contents'
    Assert-File "$dest/models/notes"
    [IO.File]::Delete("$dest/models/notes")
    Write-Fixture $exe 'modified'
    Assert-Refusal { & $remove -Destination $dest } 'changed contents'
    Assert-File $exe 'modified'
    Write-Fixture $exe 'version1'
    $other = Join-Path $root 'moved'
    [IO.Directory]::Move($dest, $other)
    Assert-Refusal { & $remove -Destination $other } 'moved installation'
    [IO.Directory]::Move($other, $dest)

    $kind = if ([IO.Path]::DirectorySeparatorChar -eq '\') { 'Junction' } else { 'SymbolicLink' }
    $aliasPath = Join-Path $root 'alias'
    New-Item -ItemType $kind -Path $aliasPath -Target $dest | Out-Null
    try {
        Assert-Refusal { & $remove -Destination $aliasPath } 'linked path'
        Assert-Refusal { & $install -Destination "$aliasPath/child" } 'linked path'
    } finally { [IO.Directory]::Delete($aliasPath) }
    $child = Join-Path $dest 'other'
    New-Item -ItemType $kind -Path $child -Target $data | Out-Null
    try { Assert-Refusal { & $remove -Destination $dest } 'linked item' }
    finally { [IO.Directory]::Delete($child) }
    Assert-File $settings

    [IO.File]::Delete("$source/models/retired.onnx")
    Write-Fixture "$source/WinDictate.exe" 'version2'
    Write-Fixture "$source/models/current.onnx"
    Update-Checksums
    # A missing shortcut must be recreated. If that fails, keep the old installation usable.
    [IO.File]::Delete($menu)
    $failSave = $true
    Assert-Refusal { & $install -Destination $dest } 'Simulated shortcut failure'
    Assert-File $exe 'version1'
    Assert-File "$dest/models/retired.onnx"
    Assert-Absent "$dest/models/current.onnx"
    Assert-Absent $menu
    $failSave = $false
    # The helper may stop this copy while an unrelated executable remains.
    $processStub.Current = $running
    $processStub.AfterExit = [pscustomobject]@{ Path = "$root/other/WinDictate.exe"; SessionId = $session }
    & $install -Destination $dest | Out-Null
    if ($processStub.ExitRequests -ne 2) { throw 'Expected the upgrade to request a clean exit.' }
    $processStub.AfterExit = $null
    Assert-File $menu $exe
    Assert-Absent "$dest/models/retired.onnx"
    Assert-File "$dest/models/current.onnx"
    Assert-File $exe 'version2'
    $retargetAfterRead = $true
    & $remove -Destination $dest | Out-Null
    $processStub.Current = $null
    $retargetAfterRead = $false
    Assert-Absent $dest
    Assert-File $settings
    Assert-File $menu 'Other application'
    Assert-Refusal { & $install -Destination $dest } 'shortcut already in use'
    Assert-File $menu 'Other application'
    [IO.File]::Delete($menu)
    & $install -Destination $dest | Out-Null
    Write-Fixture "$data/personal"
    # Preflight all requested removals before deleting the program or the first settings file.
    $foreign = Join-Path $root 'unrelated'
    Write-Fixture "$foreign/notes.txt"
    $linkedLog = Join-Path $data 'windictate.log'
    New-Item -ItemType $kind -Path $linkedLog -Target $foreign | Out-Null
    try {
        Assert-Refusal { & $remove -Destination $dest -RemoveUserData } 'linked path'
        Assert-File $exe 'version2'
        Assert-File $settings
        Assert-File $menu $exe
        Assert-File "$foreign/notes.txt"
    } finally { [IO.Directory]::Delete($linkedLog) }
    & $remove -Destination $dest -RemoveUserData | Out-Null
    Assert-Absent $settings
    Assert-File "$data/personal"
    Assert-Absent $menu
    Assert-Absent $dest
    Assert-File "$dest.staging/sentinel"
    Assert-File "$dest.previous/sentinel"

    # An explicit empty value must never silently select the default installation.
    & $install | Out-Null
    $defaultExe = Join-Path $root 'Programs/WinDictate Restricted Pilot/WinDictate.exe'
    Assert-File $defaultExe 'version2'
    Assert-Refusal { & $remove -Destination '' } 'Destination'
    Assert-Refusal { & $install -Destination '' } 'Destination'
    Assert-File $defaultExe 'version2'
    & $remove | Out-Null
    Assert-Absent $defaultExe
    # Explicit cleanup with no data is also valid.
    & $install -Destination $dest | Out-Null
    & $remove -Destination $dest -RemoveUserData | Out-Null
    Assert-Absent $dest
    Assert-File "$data/personal"
    Write-Output 'Installer lifecycle and refusal tests passed.'
} finally {
    $env:LOCALAPPDATA = $oldLocal
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
