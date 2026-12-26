# A scan without remediation can report the detection without adding a history entry.
param([string]$Path, [string]$ExitCode, [string]$ScanOutput)

if ($ExitCode -ne '2' -or [string]::IsNullOrWhiteSpace($Path)) { return $false }

$lines = $ScanOutput -split '\r?\n'
$threats = @($lines -match '^\s*Threat\s*:')
$files = @($lines -match '^\s*file\s*:')
$escapedPath = [regex]::Escape($Path)
return (
    ($lines -match "^Scanning $escapedPath found 1 threats?\.$").Count -eq 1 -and
    $threats.Count -eq 1 -and $threats[0] -match '^\s*Threat\s*:\s*Virus:DOS/EICAR_Test_File\s*$' -and
    $files.Count -eq 1 -and $files[0] -match "^\s*file\s*:\s*$escapedPath\s*$"
)
