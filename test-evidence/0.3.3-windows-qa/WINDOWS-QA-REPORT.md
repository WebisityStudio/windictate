# WinDictate 0.3.3 — Independent Windows QA Audit Report

**Recommendation: NO-GO for Restricted Pilot Release**

---

## 1. Executive Summary & Audit Metadata

An independent Windows QA audit was performed against a clean fresh clone of `WinDictate` on branch `handoff/windows-0.3.3` at pinned commit `f932752b33cb49d464dfb1bc133a92189d09ea03`. Both automated non-desktop checks and real Windows 11 interactive desktop, clipboard, UI screenshot, and live `winmm.dll` microphone tests were executed (using isolated temp app-data paths so existing host settings, files, and installations remained untouched). No repository code, GitHub state, or security settings were modified.

| Field | Value |
|---|---|
| **Audit Date (UTC)** | 2026-12-26 |
| **Repository** | `https://github.com/WebisityStudio/windictate.git` |
| **Requested Branch** | `handoff/windows-0.3.3` |
| **Expected & Verified Commit** | `f932752b33cb49d464dfb1bc133a92189d09ea03` (exact match, clean checkout before & after audit) |
| **Default Branch (`origin/main`)** | `f3367f83f9243c1e334ca84149fb53d75291cee2` (general edition; diverges from pilot) |
| **Latest Published Release** | `pilot-v0.3.2` — annotated tag `74731bacef136f4ea1dc7016af2a7e0cea9b314c` -> peeled commit `cb909f138b7ef8f98bd233fe35b9f70eb406af0c` (3 commits behind `handoff/windows-0.3.3`) |
| **Latest CI Run on GitHub** | Run `51859335463` on `fix/text-accuracy-and-windows-audio` (`560b79bb`, 1 commit behind); **0 CI runs exist for `handoff/windows-0.3.3` (`f932752b`)** |
| **Audit Host OS** | Windows 11 Home x64 (`EditionID: Core`, `DisplayVersion: 26H2`, `OSVersion: Microsoft Windows NT 10.0.26300.0`, Build `26300.10251`, 12 logical processors, AVX/AVX2/FMA supported) |
| **PowerShell 5.1** | `5.1.26100.10248` |
| **.NET SDK** | `10.0.405` (exact match to `global.json`; `.NET Runtime 10.0.16` self-contained) |
| **Python** | `Python 3.13.2` |
| **Disposable Windows VM Available** | **No** (Windows 11 Home lacks Windows Sandbox & Hyper-V; interactive desktop smoke tests were run on this PC at user request with isolated temp data; destructive installer/uninstaller scripts were not executed over the host's existing installation) |
| **Final Pilot Verdict** | **NO-GO** |

### Why NO-GO (Release Blockers)

1. **[CRITICAL / BLOCKER] BUG-00 — Real Windows 11 failure in `WinDictate.UiSmoke` (`TextWaitingOnTheClipboard_IsLeftAlone_UntilTheUserCopiesOrTimePasses` FAILED):**
   - `ClipboardOffer.ChangeAsync` and `ClipboardOffer.ReplaceWithAsync` read `NativeMethods.GetClipboardSequenceNumber()` **inside `OpenClipboard`..`CloseClipboard`, BEFORE calling `CloseClipboard()`**.
   - On Windows 11, calling `CloseClipboard()` after writing `CF_UNICODETEXT` automatically synthesizes `CF_LOCALE`, `CF_TEXT`, and `CF_OEMTEXT`, **incrementing the Windows clipboard sequence number by `+3`** (`238 -> 241`, `246 -> 249`, `330 -> 333`).
   - Because `_recoverySequence` is permanently off by `-3` from the real Windows clipboard sequence, **`IsOurRecoveryOnClipboard()` is ALWAYS `false` on real Windows 11**!
   - **Impact:** **100% of clipboard recovery protection, multi-dictation append, 2-minute expiry cleanup (`ClearExpiredRecoveryAsync`), and app-exit clipboard cleanup (`ClearRecoveryNowAsync`) are broken on Windows 11.** Every undelivered dictation stays on the Windows clipboard permanently and is overwritten by the very next paste!
2. **[HIGH] BUG-01 & BUG-02 — Additional clipboard privacy/retention & data-wipe bugs in `f932752b`:**
   - **BUG-01 (High):** Under a busy clipboard during `TargetChanged` / `MaybePasted` / `KeysHeld`, when `offer.KeepAsync()` fails with `WrittenSequence == null`, `PasteAsync` returns `InsertOutcome.Lost (ClipboardChanged)` without `TrackRecovery()`. On `offer.Dispose()`, `WM_RENDERALLFORMATS` either leaks an untracked transcript permanently onto the clipboard (if the busy app released it) OR leaves the user's original clipboard wiped completely empty (`''`, reproduced live on real Windows 11!).
   - **BUG-02 (High):** On retry after an interrupted send (`_retryRestore == true`), `TextInserter.PasteAsync` passes `current.Text` (the old transcript) instead of `previous?.Text` (the user's original clipboard) to `OfferForPasteAsync`; if the offer withdraws, the old transcript is restored and orphaned forever.
3. **[MEDIUM] Six product/recording/installer defects (BUG-03 through BUG-08):**
   - **BUG-03:** After `ClipboardNotRestored = true`, `TrackRecovery` passes `retry: interrupted` (`false`) instead of `retry: !recover` (`true`), causing Dictation 2 to re-write Dictation 1's transcript onto the clipboard.
   - **BUG-04:** `DictationController.FinishRecordingAsync` checks `session.HeldMs >= settings.MinHoldMs` without checking `session.HandsFree`, silently discarding valid short hands-free dictations (when `MinHoldMs > 400`) and suppressing `"Cancelled"` on quick hands-free `Esc` cancels even at default `MinHoldMs = 500`.
   - **BUG-05:** `MicrophoneSelector.MatchesSelection` (added in `f932752b`) breaks Settings > Microphone > **Test** whenever two audio endpoints share a 31-character truncated `waveIn` name.
   - **BUG-06:** `TypeAsync` partial delivery + concurrent clipboard change misreports `"Not pasted. Use Copy last dictation"`, concealing partial text typed into the document.
   - **BUG-07:** `WinDictate.exe --exit` hangs 10 seconds and exits with code `1` while the first-run Pilot Notice modal is open (`ListenForExitRequests()` is registered too late).
   - **BUG-08:** `Uninstall-WinDictate.ps1` lacks path normalization on `-Destination` and lacks `try/catch` around `$_.Path` under `$ErrorActionPreference = 'Stop'`.
4. **Python tooling suite fails on Windows (`test_preflight.py`: 9 FAIL, 2 ERROR out of 13 tests — BUG-09, BUG-10, BUG-11).**
5. **No signed binary, no GitHub CI attestation for `f932752b`, no controlled EICAR Defender verification, and no clean-VM installer/uninstall or live spoken human UAT run yet.**

---

## 2. Check Matrix & Actual Test Counts

Every check uses **PASS**, **FAIL**, **BLOCKED**, or **NOT RUN** per `WINDOWS-HANDOVER.md`.

### 2.1 Source, Build & Automated Test Suites

| Check | Status | Actual Counts / Details | Evidence Path (redacted) |
|---|---|---|---|
| Fresh clone & commit pin (`f932752b...`) | **PASS** | Exact match on `handoff/windows-0.3.3`; clean tree before & after | Repeated `tools/preflight.py` (exit 0) |
| Locked restore (`Tests`, `UiSmoke`, `ReleaseKit`) | **PASS** | All 3 projects restored with `--locked-mode` cleanly | PowerShell 5.1 log |
| `.NET` Unit Tests (`WinDictate.Tests`, Release) | **PASS** | **386 / 386 passed, 0 failed, 0 skipped** (15 s; matches Mac baseline of 386) | `<OUT>\unit.trx` |
| Desktop & `ReleaseKit` Release Builds | **PASS** | 0 warnings, 0 errors (`WinDictate.UiSmoke` 19.2 s, `ReleaseKit` 25.2 s) | PowerShell 5.1 build log |
| Python tooling tests (`tools/tests`) | **FAIL** | **38 passed, 9 failed, 2 errors, 0 skipped (49 total)**: `test_package` 15/15, `test_review` 14/14, `test_releasekit` 7/7, `test_preflight` 2/13 (9 fail, 2 error) | `<OUT>\python-tests-full.txt`, `<OUT>\python-tests-releasekit.txt` |

### 2.2 Release Packaging, Integrity, Signing & Provenance

| Check | Status | Details | Evidence Path (redacted) |
|---|---|---|---|
| `.\pilot\build-release.ps1 -Output <OUT> -Model <existing-models>` | **PASS** | Built clean RC package `0.3.3` (261 program files, 299 submission files, `705 MB` ZIP); ran 386/386 unit tests inside build | `<OUT>\WinDictate-Restricted-Pilot-0.3.3-Submission\05-Release\BUILD-LOG.txt` |
| `ReleaseKit verify --path <submission>` | **PASS** | `All 299 files match SHA256SUMS.txt.` (exit 0) | Step 2 verification log |
| `python -IB tools/package.py . <zip> --expect <commit>` | **PASS** | `verified: true`, `checksums: 299`, `source_export: "crlf"`, `source_files: 150`, `lf_byte_mismatches: 144`, `source_tree_clean: true`, `version: "0.3.3"` | Step 2 verification log |
| Local ZIP SHA-256 vs adjacent `.zip.sha256` | **PASS** | Exact match: `1cd2e12df3940894c2dc9c27bbe5d5ff6de5c25aa88f12bc61a1b677dd26317f` | `<OUT>\WinDictate-Restricted-Pilot-0.3.3-Submission.zip.sha256` |
| `05-Release/RELEASE-MANIFEST.json` & `SANITISATION-REPORT.md` | **PASS** | All release flags `true`, all privacy flags `false`, 0 blocking sanitisation findings across 298 + 150 archived files | `<OUT>\WinDictate-Restricted-Pilot-0.3.3-Submission\05-Release\` |
| Authenticode signature (`WinDictate.exe`) | **FAIL (Unsigned)** | `Status: NotSigned` | Step 2 verification log |
| GitHub Build Attestation (`gh attestation verify`) | **FAIL / NOT PRESENT** | HTTP 404 Not Found; 0 CI runs on `handoff/windows-0.3.3` | `gh run list` & `gh attestation verify` |
| Windows Defender local scan (`MpCmdRun.exe -ScanType 3`) | **UNKNOWN** | ZIP & unpacked folder: `found no threats` (exit 0). Classified **UNKNOWN** because no EICAR control file was run and Defender settings were not altered on this personal PC | Local `MpCmdRun.exe` logs |

### 2.3 Full Interactive Desktop Suite (`WinDictate.UiSmoke` on Real Windows 11)

Ran with `WINDICTATE_UI_SMOKE_DISPOSABLE=1`, `PILOT_SMOKE_REQUIRED=1`, `PILOT_RUNTIME_DIR`, `PILOT_SPEECH_WAV`:
- **Total test cases executed: 33**
- **Passed: 32**
- **Failed: 1** — `AppSmokeTests.TextWaitingOnTheClipboard_IsLeftAlone_UntilTheUserCopiesOrTimePasses` (**BUG-00**)
- **Skipped: 0**
- **Duration:** `2.67 min`
- **Evidence:** `<OUT>\desktop-full-real.trx`, `<OUT>\uismoke-full-real.txt`, `<OUT>\desktop\notes.txt`, and **55 captured PNG screenshots** in `<OUT>\desktop\`

| Test Group | Result | Details |
|---|---|---|
| `IndicatorSmokeTests` (9 cases: GlassPill all states, EdgeGlow all states, Demo Pill/Glow animated & still, HandsFree Pill & Glow, StyleNames) | **PASS (9/9)** | All overlay styles (`WS_EX_TRANSPARENT`, `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, `WS_EX_LAYERED`), taskbar positioning, minimize-restore, light/dark, animated/still passed |
| `AppSmokeTests` — UI Windows (`SettingsWindow` light/dark, `PilotNotice` & `About` light/dark, `Presenter` Pill/Glow, `ThePill_NamesTheTargetApplication`) | **PASS (7/7)** | Everyday Settings height `520 x 633` (<= 648 limit, 0 scroll), `TitleRow` separated from scrolled list, fixed privacy labels present, forbidden controls absent; visual inspection of PNG screenshots passed cleanly |
| `AppSmokeTests` — Cross-Process Paste, Typing, Focus, Picture, Privacy Markers, Copy-During-Paste, Paste-to-Nowhere, Slow Write | **PASS (8/8)** | `PasteReceiver` child process received exact text and exited 0 (`1213 ms`); picture survived dictation; all 3 privacy markers verified on immediate & delayed writes; focus change moved text to clipboard without leaking to window 2; copy-during-paste preserved newer copy |
| `AppSmokeTests` — `TextWaitingOnTheClipboard_IsLeftAlone_UntilTheUserCopiesOrTimePasses` | **FAIL (0/1)** | Failed at line 570: `"typed rather than pasted while text waits on the clipboard"` — proved **BUG-00** (`CloseClipboard()` `+3` sequence synthesis) |
| `AppSmokeTests` — System, Networking, Hook, Mic API, Isolation (`SystemChecks`, `NoNetworkingCode`, `KeyboardHook_Installs`, `KeyboardHook_DispatchesOnlyNonInjected`, `MicrophoneCapture_UsesWindowsOwnApi`, `SmokeTests_UseIsolatedData`) | **PASS (6/6)** | AVX2/FMA + VC++ runtimes present; 0 network refs; `KeyboardHook` installed, reinstalled, stopped promptly (`316 ms`); `winmm.dll` accepted 16 kHz mono |
| `PilotPackageTests` (`ThePackagedModel_PassesTheProgramsOwnCheck`, `ThePackagedEngineAndModel_RecogniseSpeechKeywords`) | **PASS (2/2)** | All 4 model files verified + NTFS `FileShare.Read` lock denied writer (`7342 ms`); ONNX DLLs matched; 4/4 keywords matched in `1.2 s` (not verbatim: `the` -> `a`) |

### 2.4 Real Win32 Clipboard, Live Microphone & Visual Screenshot Checks

| Check | Status | Details | Evidence Path (redacted) |
|---|---|---|---|
| **Visual UI Screenshot Audit (55 PNGs captured; key screens inspected)** | **PASS** | Inspected `settings-light.png`, `settings-dark-advanced.png`, `pilot-notice-light.png`, `about-dark.png`, `handsfree-pill-dark-ctrl-alt.png`, `handsfree-pill-light-stops.png`, `pill-listening-with-target.png`, `glow-1-listening-dark.png`, `typing-and-pasting.png`, `insert-only-where-started.png`. Clean Windows 11 typography, crisp dark/light contrast, clean scroll clip line below title row, no clipped hint text, accurate insertion/focus isolation screenshots | `<OUT>\desktop\*.png` |
| **Real Win32 RTF & New Formatted Copy With Same Words** | **PASS** | RTF detected as `OnlyText=False, CanRestore=False`; copying HTML-formatted `"Same words"` over plain `"Same words"` bumped sequence `273 -> 284`, caused `OfferForPasteAsync` to return `null`, and preserved formatting | `<OUT>\qa-probe-real-evidence.txt` |
| **Real Win32 Busy Clipboard + `TargetChanged`** | **FAIL** | Reproduces **BUG-01** on real Windows 11: user's `"User pre-dictation text"` was wiped to `''`, dictation not kept, false `ClipboardChanged` reported | `<OUT>\qa-probe-real-evidence.txt` |
| **Real Win32 `KeepForRecoveryAsync` & `ClearExpiredRecoveryAsync`** | **FAIL** | Reproduces **BUG-00** on real Windows 11: `_recoverySequence=238` vs real `241` (`+3`); `ClearExpiredRecoveryAsync()` returned `False`, leaving `'Waiting recovery text. '` on clipboard permanently | `<OUT>\qa-probe-real-evidence.txt` |
| **Real Win32 Live Microphone Hardware Capture (`AudioRecorder` / `winmm.dll`)** | **PASS (Hardware Flow) / BLOCKED (Spoken Phrase)** | Opened `Microphone (AIRHUG 21)` via `SystemDefault`; `CaptureStarted=True` in `276 ms`, `Lost=False`, `52` PCM buffers, `1.54 s`, `49,262` WAV bytes, `MaxPeak=0.28110`, parsed cleanly into `24,609` float samples by `ParakeetAudio`. Real spoken human phrase & pause-while-holding-key UAT still require human tester | `<OUT>\qa-probe-real-evidence.txt` |
| **Installer / Upgrade / `--exit` / Uninstall / Reinstall Execution** | **BLOCKED (Host Protection) / FAIL (Code Audit)** | Skipped running destructive `Install-WinDictate.ps1` / `Uninstall-WinDictate.ps1` on this PC to protect the existing host installation (`0.3.3+cb909f13`) and `%LOCALAPPDATA%\WinDictate`; static audit proved **BUG-07**, **BUG-08**, **BUG-13** | Code inspection |

---

## 3. Real Speech Recognition Evidence (Packaged Parakeet TDT 0.6B v2 INT8 ONNX)

| Case | Audio | Infer Time | Spoken Input | Actual Output | Verbatim? | Notes |
|---|---|---|---|---|---|---|
| `pilot-speech` (`UiSmoke`) | 4.7 s | 1.2 s (model load 8.0 s) | `Please send the quarterly report to the finance team by Friday.` | `Please send a quarterly report to the finance team by Friday.` | No | **4/4 keywords PASS** (`quarterly`, `report`, `finance`, `Friday`); 10/11 words exact (`the` -> `a`) |
| `uat-t1` (`QaProbe`) | 8.9 s | 1.80 s | `Please call Test User at Example Company Ltd about the invoice for one thousand five hundred pounds due on the twelfth of March.` | `Please call test user at example company LTD about the invoice for £1,500 due on 12 March.` | No | Strong ITN (`£1,500`, `12 March`); lowercase `test user`, `example company`; uppercase `LTD` |
| `vocab-test` (`QaProbe`, custom words `GDPR, WinDictate, windictate=WinDictate, win dictate=WinDictate`) | 4.9 s | 0.92 s | `Please review the GDPR compliance checklist for WinDictate.` | `Please review the GDPR compliance checklist for WinDictate.` | **Yes** | Exact verbatim match |
| `filler-test` (`QaProbe`) | 4.8 s | 0.99 s | `Um, we should, uh, send the invoice today.` | `We should, send the invoice today.` | No | Leading `Um,` stripped; `, uh,` left stray comma (**BUG-12**) |

**Microphone Capture Assessment (per `.agents/skills/workflow/SKILL.md`):**
- Live hardware capture (`winmm.dll` -> `AudioRecorder` -> PCM WAV): **yes (hardware audio flowed cleanly: 52 buffers, 1.54 s, MaxPeak 0.28110)**; live spoken speech transcription through physical microphone: **untested (human speech required)**.

---

## 4. Bugs & Defects Ranked by Severity

### 4.1 Product Defects

#### [CRITICAL / BLOCKER] BUG-00: `ClipboardOffer.ChangeAsync` & `ReplaceWithAsync` read `GetClipboardSequenceNumber()` BEFORE `CloseClipboard()` — breaking 100% of clipboard recovery protection, 2-minute expiry, and exit cleanup on Windows 11

- **Area:** Clipboard recovery / Privacy (`f932752b` clipboard fix — **fails `WinDictate.UiSmoke` on real Windows 11**)
- **Location:**
  - `src/WinDictate/Core/ClipboardOffer.cs` lines 69–74 (`ChangeAsync`)
  - `src/WinDictate/Core/ClipboardOffer.cs` lines 122–134 (`ReplaceWithAsync`)
- **Root Cause:**
  Both `ChangeAsync` and `ReplaceWithAsync` capture `NativeMethods.GetClipboardSequenceNumber()` **while the clipboard is still open**, right before the `finally { Win32.CloseClipboard(); }` block:
  ```csharp
  if (text != null && (!PutPrivacyMarkers() || !PutText(text))) return null;
  return NativeMethods.GetClipboardSequenceNumber();
  // finally { Win32.CloseClipboard(); } runs AFTER this!
  ```
  When `CloseClipboard()` executes on Windows 11 after `CF_UNICODETEXT` is placed on the clipboard, Windows automatically synthesizes delayed formats (`CF_LOCALE`, `CF_TEXT`, `CF_OEMTEXT`), incrementing the system clipboard sequence number by **`+3`** after `ChangeAsync` / `ReplaceWithAsync` has already captured the lower sequence number!
  Consequently:
  1. `TextInserter._recoverySequence` is **immediately stale by `-3`** on every single `KeepForRecoveryAsync` / `OfferAsync` / `StoreAsync` call.
  2. `IsOurRecoveryOnClipboard()` (`_target.ClipboardSequence == _recoverySequence`) immediately returns **`false`**.
  3. **Recovery protection fails completely** (`TextWaitingOnTheClipboard_IsLeftAlone_UntilTheUserCopiesOrTimePasses` fails at line 570 because the next dictation pastes over waiting recovery text instead of typing).
  4. **2-minute expiry cleanup fails completely** (`ClearExpiredRecoveryAsync()` returns `false`, leaving undelivered transcripts on the clipboard indefinitely).
  5. **Exit cleanup fails completely** (`ClearRecoveryNowAsync()` returns `false`, leaking undelivered transcripts after app exit).
  6. `ReplaceWithAsync` also records `WrittenSequence` off by `-3` (`330` vs actual `333`), breaking `_recoverySequence = written` when restoring waiting recovery text after an expired-protection paste!
- **Reproduction Steps:**
  1. Run `dotnet test tests/WinDictate.UiSmoke -c Release` with `WINDICTATE_UI_SMOKE_DISPOSABLE=1` on Windows 11.
  2. Or run `QaProbeReal` Sections A & E (`<OUT>\qa-probe-real-evidence.txt`).
- **Observed Result:**
  ```
  Failed WinDictate.UiSmoke.AppSmokeTests.TextWaitingOnTheClipboard_IsLeftAlone_UntilTheUserCopiesOrTimePasses
    typed rather than pasted while text waits on the clipboard

  After KeepForRecoveryAsync: Outcome=CopiedOnly, _recoverySequence=238, CurrentClipboardSequence=241, MatchImmediately=False
  ClearExpiredRecoveryAsync() (after 450ms > 200ms): cleared=False, ClipboardNow='Waiting recovery text. '
  ChangeClipboardAsync direct: expected=241, returned=246, rightAfter=249, after100ms=249
  ReplaceWithAsync: result=Replaced, WrittenSequence=330, CurrentSeq=333, Match=False
  ```
- **Expected Result:** Read `GetClipboardSequenceNumber()` **after `CloseClipboard()`** (or explicitly supply / account for synthesized formats, and verify ownership/window still owns clipboard right after `CloseClipboard()` before destroying the message window), so `ChangeAsync` and `ReplaceWithAsync` return the true post-close sequence number (`249`, `333`).

---

#### [HIGH] BUG-01: Busy clipboard during failed `KeepAsync()` either leaks an untracked transcript permanently (`WM_RENDERALLFORMATS`) OR wipes the user's pre-dictation clipboard empty (`''`)

- **Area:** Clipboard recovery / Privacy (`f932752b` clipboard fix)
- **Location:**
  - `src/WinDictate/Core/TextInserter.cs` lines 421–430 (`PasteAsync`)
  - `src/WinDictate/Core/ClipboardOffer.cs` lines 242–255 (`WM_RENDERALLFORMATS`)
- **Root Cause:**
  When `PasteAsync` hits `TargetChanged` / `MaybePasted` / `KeysHeld` and calls `offer.KeepAsync()`, if another app holds the clipboard open for >300 ms, `KeepAsync()` returns `false` while `WrittenSequence == null`. Line 426 computes `ours = false` and returns `InsertOutcome.Lost (ClipboardChanged)` without calling `TrackRecovery(...)`. Then `offer.Dispose()` destroys the owner window, firing `WM_RENDERALLFORMATS`:
  - **Case A (busy app released clipboard before `WM_RENDERALLFORMATS` — reproduced in `QaProbe` #6):** `WM_RENDERALLFORMATS` executes `PutText(_text)`, writing the sensitive transcript onto the clipboard with **no recovery tracking**, so neither 2-minute expiry nor app exit ever clears it.
  - **Case B (busy app still holds clipboard during `WM_RENDERALLFORMATS` — reproduced on real Windows 11 in `QaProbeReal` Section D):** `OpenClipboard(window)` fails in `WM_RENDERALLFORMATS`, the delayed promise dies with the window, **the user's pre-dictation clipboard (`"User pre-dictation text"`) is permanently wiped to `''`**, the dictation is lost from the clipboard, and WinDictate falsely reports `ClipboardChanged`.
- **Observed Results:**
  - In-memory (`QaProbe` #6): `Outcome=Lost, Reason=ClipboardChanged`, `Actual clipboard after offer.Dispose(): 'Sensitive recovery phrase. '`, `ClearRecoveryNowAsync(): False`.
  - Real Windows 11 (`QaProbeReal` D): `LockAcquired=True, Outcome=Lost, Reason=ClipboardChanged, OnClipboard=False`, `Actual Windows Clipboard = ''` (user's `"User pre-dictation text"` wiped!).
- **Expected Result:** Never leave an untracked transcript on the clipboard and never silently lose the user's clipboard while reporting `ClipboardChanged`; track recovery when the offer still owns the clipboard or retry restore/keep cleanly.

---

#### [HIGH] BUG-02: `PasteAsync` passes the old transcript (not the user's original clipboard) to `OfferForPasteAsync` on retry, permanently orphaning the transcript if the offer withdraws

- **Area:** Clipboard recovery / Privacy (`f932752b` retry-restore fix)
- **Location:** `src/WinDictate/Core/TextInserter.cs` lines 378–384 & `src/WinDictate/Core/ClipboardOffer.cs` lines 192, 315–321
- **Root Cause:** Line 382 passes `current.Text` (the old transcript when `retry == true`) instead of `previous?.Text` (`original?.Text`) to `OfferForPasteAsync`. If `OfferForPasteAsync` calls `WithdrawOffer()` and returns `null`, `WithdrawOffer()` writes the old transcript onto the clipboard and increments `ClipboardSequence`, making `IsOurRecoveryOnClipboard()` `false` so `ClearRecoveryNowAsync()` returns `false` and the transcript is orphaned forever.
- **Observed Result (`QaProbe` #5):** `previousArgPassed='Interrupted transcript. '`, `ClipboardNow='Interrupted transcript. '`, `ClearedOnExit=False`.

---

#### [MEDIUM] BUG-03: After `ClipboardNotRestored`, the next dictation restores the old already-inserted transcript back onto the clipboard instead of the user's original clipboard

- **Location:** `src/WinDictate/Core/TextInserter.cs` lines 378–427
- **Root Cause:** Line 427 passes `retry: interrupted` (`false`) instead of `retry: !recover` (`true`) when `ClipboardNotRestored = true`. Dictation 2 then reads `previous = current` (Dictation 1's already-inserted transcript) and restores THAT onto the clipboard instead of `original`.
- **Observed Result (`QaProbe` #4):** After Dictation 2 succeeds, `ClipboardNow='Secret dictation one. '` instead of `'User original note'`.

---

#### [MEDIUM] BUG-04: Valid hands-free dictations shorter than `MinHoldMs` (and quick hands-free `Esc` cancels) are silently discarded with zero feedback

- **Location:** `src/WinDictate/Core/DictationController.cs` lines 417 & 446–453
- **Root Cause:** `bool deliberate = session.HeldMs >= settings.MinHoldMs;` omits `session.HandsFree`.
- **Observed Result (`QaProbe` #8):** With `HandsFree = true, MinHoldMs = 1500` and ~600 ms spoken hands-free dictation: `TranscribeCalls=0, Flashes=[]`. At default `MinHoldMs = 500`, `Esc` at ~200 ms produces `Flashes=[]` (no `"Cancelled"`).

---

#### [MEDIUM] BUG-05: `MicrophoneSelector.MatchesSelection` breaks Settings > Microphone > Test when two devices share a 31-character `waveIn` name

- **Location:** `src/WinDictate/Core/MicrophoneSelector.cs` lines 39–41 & `src/WinDictate/UI/SettingsWindow.xaml.cs` lines 231–239
- **Root Cause:** `MatchesSelection` enforces `devices.Count(SameName) == 1`, contradicting `MicrophoneSelector.Resolve` (which supports duplicate 31-char truncated names; 31-char truncation was observed directly on this host: `Microphone (Steam Streaming Mic`).
- **Observed Result (`QaProbe` #3):** `Resolve(name, 0, dupDevices) = 0`, `MatchesSelection(name, 0, dupDevices) = False`.

---

#### [MEDIUM] BUG-06: Partial typing (`TypeAsync`) + concurrent clipboard change misreports `"Not pasted. Use Copy last dictation"`, hiding partial text typed into the document

- **Location:** `src/WinDictate/Core/TextInserter.cs` lines 352–366 & `src/WinDictate/Core/DictationController.cs` lines 740–746
- **Observed Result (`QaProbe` #7):** `TypeMode Partial + concurrent copy: Outcome=Lost, Reason=ClipboardChanged`.

---

#### [MEDIUM] BUG-07: `WinDictate.exe --exit` hangs 10 seconds and fails with exit code `1` while the first-run Pilot Notice modal is open

- **Location:** `src/WinDictate/App.xaml.cs` lines 47, 78–87, 145, 161–189
- **Root Cause:** `ListenForExitRequests()` is called only after modal `PilotNoticeWindow.AskOnFirstRun` and `KeyboardHook.Start()`.

---

#### [MEDIUM] BUG-08: `Uninstall-WinDictate.ps1` lacks path normalization and `try/catch` around `$_.Path`

- **Location:** `pilot/scripts/Uninstall-WinDictate.ps1` lines 31–48
- **Root Cause:** Trailing slashes or relative `-Destination` break `$_.Path -eq $exe`; elevated processes throw unhandled `Win32Exception` under `$ErrorActionPreference = 'Stop'`.

---

#### [LOW] BUG-12: `TranscriptText.Tidy` leaves a stray comma after removing `", uh,"`

- **Location:** `src/WinDictate/Core/TranscriptText.cs` line 153
- **Observed Result (`QaProbe` `filler-test`):** `"Um, we should, uh, send the invoice today."` -> `"We should, send the invoice today."`

#### [LOW] BUG-13: `Install-WinDictate.ps1` can destructively overwrite an arbitrary non-empty `-Destination` directory and pre-existing `.staging`/`.previous` folders

- **Location:** `pilot/scripts/Install-WinDictate.ps1` lines 111–137

#### [LOW] BUG-14: `ClipboardOffer.OnThread` and `Run()` finally block execute Win32 clipboard actions off the owner thread / after window destruction

- **Location:** `src/WinDictate/Core/ClipboardOffer.cs` lines 214–220 & 299–311

---

### 4.2 Test & Tooling Defects (Windows)

- **[MEDIUM] BUG-09 (`tools/tests/test_preflight.py`, 9 tests FAIL/ERROR):** `setUp()` wipes `PATH` to an empty folder; on Windows `os.defpath` is `.;C:\bin` (lacking Git for Windows), causing `preflight.git()` to fail with `git_unavailable`.
- **[MEDIUM] BUG-10 (`test_sdk_absent_wrong_and_cached_never_executed`, FAIL):** `setUp()` patches `HOME` instead of `USERPROFILE` (so `Path.home()` still finds the host's `.dotnet` with `10.0.405`), and `install_fake()` writes POSIX `dotnet` instead of `dotnet.exe`.
- **[LOW] BUG-11 (`test_invalid_dotnet_pin_and_untrusted_project_paths`, ERROR):** `symlink_to` raises `WinError 1314` without Developer Mode or elevation.

---

## 5. Remaining Blocked / Unverified Items

1. **Clean-VM Installer / Upgrade / `--exit` / Uninstall / Reinstall execution** (kept unexecuted on this host to protect the existing WinDictate installation and `%LOCALAPPDATA%\WinDictate`).
2. **Manual hardware & application UAT (`UAT-TEST-PLAN.md`)**: live human speech into real microphone (internal + USB/Bluetooth), pause-while-holding-shortcut with real speech, USB unplug mid-capture, AltGr (`€`), Outlook/Word/Teams/Edge/LOB delivery, `Win+L` lock & `Ctrl+Alt+Del` secure desktop, live log privacy (`L-1`), offline network monitoring during active dictation (`N-1`, `T-4`).
3. **GitHub Actions `pilot-release` run on the fixed commit** for signed build attestation, `CI-VERIFICATION.md`, EICAR-verified Defender scan (`MALWARE-SCAN.txt`), and Authenticode code signing if required by IT.

---

## 6. Supporting Evidence Index

All audit outputs are stored outside the repository checkout (paths redacted):

- `<QA_ROOT>\WINDOWS-QA-REPORT.md` — this report
- `<OUT>\unit.trx` — `.NET` `WinDictate.Tests` (`386/386 passed`)
- `<OUT>\desktop-full-real.trx` & `<OUT>\uismoke-full-real.txt` — real Windows 11 `WinDictate.UiSmoke` (`32/33 passed`, `1 failed` = **BUG-00**)
- `<OUT>\desktop\notes.txt` & `<OUT>\desktop\*.png` — 55 captured UI & indicator screenshots
- `<OUT>\desktop.trx` & `<OUT>\uismoke-nondisposable.txt` — initial non-disposable `WinDictate.UiSmoke` run (`7 passed, 20 skipped`)
- `<OUT>\python-tests-full.txt` & `<OUT>\python-tests-releasekit.txt` — Python tooling suite (`38 passed, 9 failed, 2 errors`)
- `<OUT>\qa-probe-evidence.txt` — extended Parakeet speech tests & in-memory bug reproductions (BUG-01..BUG-06, BUG-12)
- `<OUT>\qa-probe-real-evidence.txt` — real Windows 11 clipboard sequence diagnosis (BUG-00), RTF/formatted copy checks, real busy-clipboard wipe (BUG-01), and real live `winmm.dll` microphone capture
- `<OUT>\WinDictate-Restricted-Pilot-0.3.3-Submission.zip` & `.zip.sha256` (`SHA-256: 1cd2e12df3940894c2dc9c27bbe5d5ff6de5c25aa88f12bc61a1b677dd26317f`)
- `<OUT>\WinDictate-Restricted-Pilot-0.3.3-Submission\05-Release\RELEASE-MANIFEST.json` & `SANITISATION-REPORT.md`
