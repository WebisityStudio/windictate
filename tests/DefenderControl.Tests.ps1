$ErrorActionPreference = 'Stop'
$check = Join-Path $PSScriptRoot '../tools/Test-DefenderControl.ps1'
$path = 'D:\a\_temp\av-control-[test 1]\control.txt'
$report = @"
Scanning $path found 1 threats.
----------------------------- Threat information ------------------------------
Threat                  : Virus:DOS/EICAR_Test_File
Resources               : 1 total
    file                : $path
-------------------------------------------------------------------------------
"@
if (-not (& $check $path 2 $report)) { throw 'Missed the control detection without a history entry' }
foreach ($code in 0, 1, 'none') {
    if (& $check $path $code $report) { throw "Accepted an invalid control exit code $code" }
}
foreach ($invalid in @(
    ''
    'Scan failed'
    $report.Replace('EICAR_Test_File', 'Other')
    $report.Replace('1 threats', '0 threats')
    $report.Replace("file                : $path", "file                : $path.old")
    $report.Replace("Scanning $path", "Scanning $path.old")
    "$report`n    file : $path.old"
    "$report`nThreat : Virus:DOS/Other"
)) {
    if (& $check $path 2 $invalid) { throw "Accepted an unconfirmed control scan: $invalid" }
}
Write-Output 'Defender control detection checks passed.'
