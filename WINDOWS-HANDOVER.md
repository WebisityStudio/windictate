# WinDictate 0.3.3 Windows handover

**This 0.3.3 pilot is for testing. Verify the exact build and complete the physical checks below before considering stable release.** [QA issue 1](https://github.com/WebisityStudio/windictate/issues/1) and its [evidence](https://github.com/WebisityStudio/windictate/tree/88399c0cb176cb0d7e71467a8f381bf2b8b8ac9f/test-evidence/0.3.3-windows-qa) cover `f932752`. That Windows run passed 386 portable tests, 32 of 33 desktop cases and 38 of 49 tooling tests. It exposed a stale clipboard sequence after close and a lost original copy while another program held the clipboard. The synthetic phrase passed four keywords but changed “the” to “a”. The microphone captured buffers without a confirmed human phrase.

[Windows run 51930182453](https://github.com/WebisityStudio/windictate/actions/runs/51930182453) on `07b3345` passed 447 unit, 54 Python and 42 desktop tests, including the clipboard regressions and both Settings themes. Both installation rounds, upgrade and exit from the first-run notice passed. No microphone was connected. The synthetic transcript still changed “the” to “a”. Defender identified the control file in its output, but the workflow found no matching history entry and skipped both package scans. The ZIP had verified GitHub provenance. The executable was unsigned.

[Baseline Windows run 51935030721](https://github.com/WebisityStudio/windictate/actions/runs/51935030721) on `6fa04c2` passed 447 portable, 55 Python and 42 desktop tests. Both Defender scans ran. Use invented text in a scratch document. Confirm the clipboard contents independently before pasting after a failure. Verify that Copy last dictation returns the most recent phrase.

[Windows run 51949635198](https://github.com/WebisityStudio/windictate/actions/runs/51949635198) on `647dd5a` passed ten rounds before the latest clipboard fixes. The hosted runner had no microphone. [Run 51958647451](https://github.com/WebisityStudio/windictate/actions/runs/51958647451) verified the clipboard changes at `341911d` before the desktop and archive fixes. Use the full new revision supplied separately. Require fresh evidence for the new ZIP. Read [AGENTS.md](AGENTS.md) and the [workflow checks](.agents/skills/workflow/SKILL.md). Use a fresh test profile. Keep source, GitHub, existing installations and security settings unchanged.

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
& .\tests\DefenderControl.Tests.ps1
python -B -m tools.check_tools
Assert-ToolSuccess 'Python checks'
```

Record actual counts, skips and the first failing assertion. Expect 466 portable and 64 Python tests, including 14 preflight and 20 ReleaseKit cases. The hosted run also requires 46 desktop tests. If Windows denies symlink creation with error 1314, the test simulates link metadata for that case. Leave Developer Mode unchanged. Continue independent checks if possible. Stop on a source mismatch or failed prerequisite.

The PowerShell test uses simulated reports. For a hosted build inspect both `MALWARE-SCAN.txt` and `CI-VERIFICATION.md` from the matching run. Require confirmation of the specific control detection and zero exit codes for both the ZIP and unpacked folder. A successful workflow alone is insufficient. Scan with approved endpoint protection before running on a real PC.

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

Run the verification block from the generated `START-HERE.md` in a separate PowerShell session inside the extracted submission. This keeps its checksum variable `$expected` separate from the pinned commit. Require its explicit success message for the ZIP sidecar and the complete inventory. Confirm `05-Release/RELEASE-MANIFEST.json` has the expected `sourceCommit`, version `0.3.3`, clean source, passed tests and release-candidate flags. Quarantine failed or mismatched output. Do not use a previous ZIP or attach an unrelated CI report. Check any matching CI evidence with `tools/review.py` per [tools/README.md](tools/README.md). Report local checksums, Authenticode and GitHub build attestation separately.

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

### Required retests for issue 1

| QA IDs | Passing evidence on the new commit |
|---|---|
| BUG-00 | Run the original `TextWaitingOnTheClipboard` case and all `ClipboardLifecycleTests`. Compare actual sequences after immediate write, keep and replacement. Confirm appended text, expiry, exit cleanup and preservation of a newer copy. |
| BUG-01, BUG-14 | Block the clipboard while an unread or rendered offer closes. Release it, start another recovery immediately and confirm the original plain text returns. No late write, permanent empty clipboard or deadlock. |
| BUG-02, BUG-03, BUG-06 | Verify the retry, failed restoration and concurrent-copy tests in `TextInserterTests` and `DictationControllerTests`. Confirm partial typing prompts a destination check and manual copy is available. |
| BUG-04, BUG-05, BUG-12 | Test a short latched recording with a 1500 ms hold threshold. Press Esc before the first buffer. Test duplicate 31-character input names, including a changed device list. Confirm “Um, we should, uh, send the invoice today.” becomes “We should send the invoice today.” in the cleanup test. |
| BUG-07 | In a fresh VM leave the first-run notice open. Run the installed executable with `--exit`. Require exit code 0 from both processes within ten seconds. Relaunch and confirm the notice returns. |
| BUG-08, BUG-13 | Run the installer fixtures and a real disposable install cycle. Include a trailing separator, an inaccessible running process, a relative path, an unrelated file and pre-existing staging and backup directories. The installer must refuse unsafe changes. |
| BUG-09 through BUG-11 | Verify Git, SDK discovery and the privilege fallback on Windows with no skipped preflight cases. |

## 4. Check the packaged app

Use invented text only. Follow the [manual test plan](pilot/docs/UAT-TEST-PLAN.md) on an isolated test machine. Leave any test requiring unavailable equipment or unapproved system changes marked as blocked. Prioritise these regressions.

| Area | What to prove |
|---|---|
| Licence reader | Open both documents from About. Confirm the texts are complete, scrollable and read-only without Windows asking for an app. Close the reader and confirm About is still open. |
| Startup log | On a clean launch, check for a single Ready entry after both verified model loading and keyboard hook installation. For M-1 and M-2, use only isolated test copies. Confirm exit code 3 and no Ready entry for that process. |
| Long microphone names | Check the selected input and its tooltip against the full Windows name. Save and reopen Settings. Compare two inputs with the same first 31 characters if available. Verify the intended device using its live level meter, then test dictation after a reconnect. |
| Recording | Capture a spoken phrase with a real microphone in a test editor. Pause while holding the shortcut. The microphone must stop. Release the keys and require a fresh shortcut to restart. Esc discards speech. Check hands-free taps either side of the configured threshold, with a 400 ms minimum. |
| Clipboard notices | If a paste is uncertain, check the editor first. While a recovery notice waits behind another recording, copy unrelated text. End recording and confirm the indicator no longer suggests Ctrl+V. After expiry it should offer no tray action. |
| Copy last dictation | Insert A. Fail delivery of B and then C. Check the tray copy preserves B and C together. Copy unrelated text and deliberately choose the tray action again. It should recover C alone. Check the previous plain text returns on cleanup. |
| Secure desktop | Follow UAT S-4 in a test account using invented speech. Cancel the Windows permission prompt. Confirm no interrupted text reaches the editor, clipboard or tray. Check that the microphone stopped and a fresh shortcut works. Record blocked if the prompt did not switch desktops. Leave security settings alone. |
| Focus and lock | Switch between two test editors during recognition and during long typing. Lock and unlock between dictation and delivery. No automatic text should reach the second editor or a newly unlocked session. |
| Clipboard | Test plain text, an image, rich text and a new formatted copy with the same words. Check delayed reads, a busy clipboard, recovery and expiry after two minutes. Preserve a newer copy. Record any retained transcript or formatting loss. Force failed delivery and confirm rich content survives until an explicit copy. |
| Devices and privacy | Try a real USB input if available. Test unplugging during capture and the settings level check. If available, use a device simulator that opens and delivers no first buffer. Verify the session ends about five seconds after opening. Confirm a distinctive inserted word is absent from a fresh log event with matching time and word count. Inspect only test data. |
| Installation | Run `powershell -NoProfile -File .\tests\Installer.Tests.ps1`. On a disposable VM, install into a dedicated empty path and verify the first-run notice, process exit code and exit acknowledgement. Add a test file and confirm upgrade and uninstall both refuse it. Remove that fixture, upgrade and uninstall. Confirm the matching shortcut is removed and startup entries and user data survive. Reinstall and try explicit `-RemoveUserData` with test data only. |
| Offline and scan | Check operation without network access and observe the process during dictation, separately from idle. Use existing approved scanning controls. Do not change Defender settings or run the hosted CI setup on a personal machine. Missing or inconclusive scan evidence stays unknown. |

## 5. Return evidence

Run `git status --short` and repeat the pinned preflight. Keep the results under `$out`, including a short Markdown report. Give the full commit, OS and SDK, test counts and skips, ZIP digest, actual transcript, live capture result, installation and scan results. For each check use **PASS**, **FAIL**, **BLOCKED** or **NOT RUN** with an evidence path. Include reproduction steps and severity for failures. Separate product defects from test or environment limitations. Redact personal paths and private data. Do not publish results, change code, merge, push or release anything during verification.
