# WinDictate 0.3.3 Windows handover

**Goal — verify the restricted pilot on Windows 11 x64.** Use the exact commit in the handover message on `handoff/windows-0.3.3`. The general edition on `main`, the older tag and the earlier Windows run on `560b79b` do not establish results for this branch.

The Mac baseline passed 386 .NET tests and 49 Python tooling tests. The Windows app, smoke project and ReleaseKit compiled there. Windows input, WPF, packaged recognition, real audio, installation and Defender still need evidence. Read [AGENTS.md](AGENTS.md) and the [workflow checks](.agents/skills/workflow/SKILL.md). Verify first. Keep code, GitHub, security settings and existing installations unchanged.

## 1. Establish the source and build

Start in a fresh clone in **Windows PowerShell 5.1**, with Git, Python 3.9+ and the x64 .NET SDK **10.0.405**. Set `$expected` to the full commit from the handover message **independently** of the checkout. Use a new session and keep all output outside the repository. Substitute `py -3` for `python` if required.

```powershell
$ErrorActionPreference = 'Stop'
function Assert-ToolSuccess([string]$Step) {
    if ($LASTEXITCODE -ne 0) { throw "$Step failed with exit code $LASTEXITCODE" }
}
if ($expected -notmatch '^[a-f0-9]{40}$') { throw 'Supply the expected full commit first' }
if ((git rev-parse HEAD) -ne $expected) { throw 'Wrong source commit' }
python -IB tools/preflight.py . --expect $expected
Assert-ToolSuccess 'Preflight'
if ((dotnet --version) -ne '10.0.405') { throw 'Wrong SDK' }
$out = Join-Path $env:TEMP ("WinDictate-verify-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $out | Out-Null
foreach ($project in 'tests/WinDictate.Tests','tests/WinDictate.UiSmoke','pilot/tools/ReleaseKit') {
    dotnet restore $project --locked-mode
    Assert-ToolSuccess "Restore $project"
}
dotnet test tests/WinDictate.Tests -c Release --no-restore --results-directory $out --logger 'trx;LogFileName=unit.trx'
Assert-ToolSuccess 'Unit tests'
dotnet build tests/WinDictate.UiSmoke -c Release --no-restore
Assert-ToolSuccess 'Desktop build'
dotnet build pilot/tools/ReleaseKit -c Release --no-restore
Assert-ToolSuccess 'ReleaseKit build'
python -B -m unittest discover -s tools/tests
Assert-ToolSuccess 'Python checks'
```

Record actual counts, skips and the first failing assertion. The Python fixtures include a shell-style fake SDK and a symlink case. If Windows handles them differently, report the exact failure without enabling developer mode or weakening tests. Continue independent checks if possible. Stop on a source mismatch or failed prerequisite.

## 2. Build and verify the local package

Use the same clean checkout. The script can fetch locked dependencies and the pinned model. If you already have all four model files, add `-Model <folder>`. Do not skip tests or allow a dirty build. If script execution is blocked, record the policy and leave it alone.

```powershell
.\pilot\build-release.ps1 -Output $out
$submission = Join-Path $out 'WinDictate-Restricted-Pilot-0.3.3-Submission'
$zip = "$submission.zip"
$runtime = Join-Path $submission '01-Runtime\win-x64'
dotnet run --project pilot/tools/ReleaseKit -c Release --no-build -- verify --path $submission
Assert-ToolSuccess 'Submission inventory'
python -IB tools/package.py . $zip --expect $expected
Assert-ToolSuccess 'Package and source'
Get-FileHash -Algorithm SHA256 -LiteralPath $zip
Get-AuthenticodeSignature -FilePath (Join-Path $runtime 'WinDictate.exe') | Select-Object Status, StatusMessage
```

Compare the ZIP digest with its adjacent `.sha256`. Confirm `05-Release/RELEASE-MANIFEST.json` has the expected `sourceCommit`, version `0.3.3`, clean source, passed tests and release-candidate flags. Quarantine failed or mismatched output. Do not use a previous ZIP or attach an unrelated CI report. Check any matching CI evidence with `tools/review.py` per [tools/README.md](tools/README.md). Report local checksums, Authenticode and GitHub build attestation separately.

## 3. Exercise the interactive desktop

**Only continue in a disposable Windows VM with clipboard sharing disabled, an unlocked interactive session and no unrelated apps or personal data.** These tests replace the clipboard, take focus and send real keystrokes. Use a snapshot taken before testing. If this environment is unavailable, leave the opt-in unset and report the desktop checks as blocked. Run steps 1 and 2 in that VM before continuing.

```powershell
$wav = Join-Path $out 'pilot-speech.wav'
Add-Type -AssemblyName System.Speech
$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    $format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
    $synth.SetOutputToWaveFile($wav, $format)
    $synth.Rate = -1
    $synth.Speak('Please send the quarterly report to the finance team by Friday.')
} finally { $synth.Dispose() }
$env:UI_SMOKE_OUT = Join-Path $out 'desktop'
$env:PILOT_RUNTIME_DIR = $runtime
$env:PILOT_SPEECH_WAV = $wav
$env:PILOT_SMOKE_REQUIRED = '1'
$env:WINDICTATE_UI_SMOKE_DISPOSABLE = '1'
try {
    dotnet test tests/WinDictate.UiSmoke -c Release --no-restore --results-directory $out --logger 'trx;LogFileName=desktop.trx' --logger 'console;verbosity=normal'
    Assert-ToolSuccess 'Desktop and packaged speech tests'
} finally {
    Remove-Item Env:WINDICTATE_UI_SMOKE_DISPOSABLE, Env:PILOT_SMOKE_REQUIRED, Env:PILOT_RUNTIME_DIR, Env:PILOT_SPEECH_WAV -ErrorAction SilentlyContinue
}
Get-Content -LiteralPath (Join-Path $env:UI_SMOKE_OUT 'notes.txt')
```

Read both TRX files and inspect the screenshots. Verify the child editor received the paste and exited. Record the actual synthetic transcript. Score the four keywords and a word-for-word comparison separately, including articles. Enumerating devices or checking the default microphone format does not prove a live recording.

## 4. Check the packaged app

Use invented text only. Follow the [manual test plan](pilot/docs/UAT-TEST-PLAN.md) on an isolated test machine. Leave any test requiring unavailable equipment or unapproved system changes marked as blocked. Prioritise these regressions.

| Area | What to prove |
|---|---|
| Recording | Capture a spoken phrase with a real microphone in a test editor. Pause while holding the shortcut. The microphone must stop. Release the keys and require a fresh shortcut to restart. Esc discards speech. Check hands-free taps either side of the configured threshold, with a 400 ms minimum. |
| Focus and lock | Switch between two test editors during recognition and during long typing. Lock and unlock between dictation and delivery. No automatic text should reach the second editor or a newly unlocked session. |
| Clipboard | Test plain text, an image, rich text and a new formatted copy with the same words. Check delayed reads, a busy clipboard, recovery and expiry after two minutes. Preserve a newer copy. Record any retained transcript or formatting loss. Recovery can overwrite non-text content. |
| Devices and privacy | Try a real USB input if available. Test unplugging during capture and the settings level check. Confirm a distinctive inserted word is absent from a fresh log event with matching time and word count. Inspect only test data. |
| Installation | The current scripts can delete an entire destination, sibling staging or backup trees and shared startup entries. Never use a real or shared installation. Only exercise install, upgrade, requested exit, uninstall and reinstall on a clean disposable VM with dedicated empty paths and no existing WinDictate data. Verify the first-run notice, process exit code and exit acknowledgement. |
| Offline and scan | Check operation without network access and observe the process during dictation, separately from idle. Use existing approved scanning controls. Do not change Defender settings or run the hosted CI setup on a personal machine. Missing or inconclusive scan evidence stays unknown. |

## 5. Return evidence

Run `git status --short` and repeat the pinned preflight. Keep the results under `$out`, including a short Markdown report. Give the full commit, OS and SDK, test counts and skips, ZIP digest, actual transcript, live capture result, installation and scan results. For each check use **PASS**, **FAIL**, **BLOCKED** or **NOT RUN** with an evidence path. Include reproduction steps and severity for failures. Separate product defects from test or environment limitations. Redact personal paths and private data. Do not publish results, change code, merge, push or release anything during verification.
