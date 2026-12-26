# WinDictate Restricted Pilot {{VERSION}}: start here
{{DIRTY_WARNING}}
WinDictate is a push-to-talk dictation tool for Windows 11. Hold **Ctrl+Alt**, speak, let go: the words are recognised on the PC and inserted where the cursor is. This package is a fixed, restricted build for a controlled workplace pilot.

## What it does, and what is deliberately switched off

| | |
|---|---|
| Speech recognition | On the PC only, with one fixed English model shipped in the package |
| Network | Not used. The program contains no network code; nothing is downloaded at first run |
| External AI cleanup | Removed from this build (no endpoint, no API key, no settings) |
| Transcript history | Removed: no setting, no file |
| Audio | Held in memory while the shortcut is held (or during an optional hands-free recording, off by default, up to 5 minutes); never written to disk; overwritten after use |
| Clipboard | Tries to restore plain text after paste. Only an explicit copy replaces other formats. Cleanup after two minutes can fail if the clipboard stays busy |
| Start with Windows | Not offered; installation adds no start-up entry |
| First run | Shows a pilot-use notice that must be acknowledged |

## This build

| | |
|---|---|
| Version | {{VERSION}} |
| Source | {{REPO_URL}}, commit `{{COMMIT}}` ({{COMMIT_DATE}}) |
| Built | {{BUILD_DATE}} with .NET SDK {{SDK_VERSION}}; self-contained .NET {{RUNTIME_VERSION}} runtime for win-x64 |
| Speech model | {{MODEL_DISPLAY_NAME}} ({{MODEL_FILE_COUNT}} pinned files in `models/`, {{MODEL_SIZE}} bytes total; encoder SHA-256 `{{MODEL_SHA256}}`) |
| Program folder | `01-Runtime/win-x64`: {{RUNTIME_FILE_COUNT}} files, {{RUNTIME_SIZE_MB}} MB including the model |

## Where things are

| Folder | Contents |
|---|---|
| `01-Runtime/win-x64` | The program, ready to run: no installer needed. `models/` holds the speech model |
| `01-Runtime/Install-WinDictate.ps1`, `Uninstall-WinDictate.ps1`, `Pilot-Install.ps1` | Reference install and removal scripts (per user, or all users) |
| `02-Source` | `{{SOURCE_ZIP}}` (the exact source of the commit), `SOURCE_COMMIT.txt`, `BUILD_INSTRUCTIONS.md` |
| `03-Documentation` | Pilot readme, installation, removal, architecture, data flow and privacy, security controls, user guide, UAT test plan, known limitations, support template |
| `04-Compliance` | SBOM (`SBOM.cdx.json` CycloneDX 1.5, `SBOM.csv`), `COMPONENT-INVENTORY.md`, `THIRD-PARTY-NOTICES.txt`, `LICENCES/`, operational AI factsheet, model source and hash record |
| `05-Release` | `RELEASE-MANIFEST.json`, `CHANGELOG.md`, `RELEASE-CHECKLIST.md`, `SANITISATION-REPORT.md`, `BUILD-LOG.txt`, `SHA256SUMS.txt` |

## Requirements

Windows 11 x64; a processor with AVX, AVX2 and FMA; the Microsoft Visual C++ 2015-2022 Redistributable (x64), which is **not** included and should come through the normal software deployment route; about 1.5 GB of free memory and 900 MB of disk. Details: `03-Documentation/INSTALLATION-INSTRUCTIONS.md`.

## Verify the package

Extract the ZIP into a new folder beside the ZIP and its `.sha256` file. Compare the ZIP digest with an independently trusted release record before running any included script. A matching sidecar alone cannot identify the publisher.

Run this check in Windows PowerShell from the extracted package root. It checks the ZIP against the sidecar and every extracted file against the inventory. The inventory excludes itself.

```powershell
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath .).FullName
$zip = Join-Path (Split-Path -Parent $root) '{{ZIP_NAME}}'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
$sidecar = @(Get-Content -LiteralPath "$zip.sha256" -Encoding UTF8)
if ($sidecar.Count -ne 1 -or $sidecar[0] -ne "$hash  {{ZIP_NAME}}") { throw 'ZIP checksum mismatch' }

function Get-SubmissionFiles([IO.DirectoryInfo]$Folder) {
    foreach ($item in $Folder.GetFileSystemInfos()) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link' }
        if ($item -is [IO.DirectoryInfo]) { Get-SubmissionFiles $item }
        else { $item }
    }
}
$files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($item in Get-SubmissionFiles $root) {
    $name = $item.FullName.Substring($root.Length + 1).Replace('\', '/')
    if ($name -cne '05-Release/SHA256SUMS.txt') { $files.Add($name, $item.FullName) }
}
$count = $files.Count
if (!$count) { throw 'Empty submission' }
foreach ($line in Get-Content -LiteralPath './05-Release/SHA256SUMS.txt' -Encoding UTF8) {
    if ($line -notmatch '^([a-f0-9]{64})  (.+)$') { throw 'Invalid inventory line' }
    $expected = $Matches[1]
    $name = $Matches[2]
    if (!$files.ContainsKey($name)) { throw "Missing or duplicate file $name" }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $files[$name]).Hash -ne $expected) {
        throw "Checksum mismatch for $name"
    }
    [void]$files.Remove($name)
}
if ($files.Count) { throw 'Files missing from the inventory' }
"Verified $count files and the ZIP sidecar. ZIP SHA-256 $hash"
```

Proceed only after an explicit success message and the independent digest comparison. If either check fails, keep the package separate and ask the release owner for a verified copy.

## Build it yourself

`02-Source/BUILD_INSTRUCTIONS.md` rebuilds this package from the source snapshot. The release tool checks the commit, the pinned SDK, the locked package versions and the model hash, and runs the tests and the sanitisation scan.

## Test it

`03-Documentation/UAT-TEST-PLAN.md` lists the checks for a Windows 11 laptop. `05-Release/RELEASE-CHECKLIST.md` maps every requirement of the build brief to its evidence.
