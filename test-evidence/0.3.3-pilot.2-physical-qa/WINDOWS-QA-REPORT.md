# WinDictate 0.3.3 Restricted Pilot 2 — Physical Windows PC QA Report

**Final Pilot-Readiness Verdict: `NO-GO`** *(pending completion of deferred live physical keyboard, human microphone, clipboard, focus, application, and UAC secure-desktop UAT checks)*

---

## 1. Executive Summary

An independent physical-PC QA audit was executed on the **exact published GitHub release** of **WinDictate 0.3.3 Restricted Pilot 2** (`v0.3.3-pilot.2`, commit `380646afc4460569a8d833f330e0972b6accff8f`) on a physical Windows 11 Home 26H2 desktop PC with a physical USB microphone (`Microphone (AIRHUG 21)`).

**What passed cleanly (100% of executed autonomous checks):**
- **Package integrity & malware screening (`INS-1`):** Exact ZIP SHA-256 matched independently (`f5489bee4c379f893a9f2b6a8048020affc67c79c5ba63b0d21bcfd12dbb8ac3`), Windows Defender reported **0 threats** on both ZIP and extracted folder, and all **300/300** `START-HERE.md` inventory checks passed.
- **Clean per-user installation (`INS-2`):** The previous pre-receipt installation (`0.3.3+cb909f13`) was backed up and cleanly removed per user instruction. `powershell.exe -NoProfile -File .\Install-WinDictate.ps1` verified all **261 runtime files**, wrote the `.windictate-install` receipt, created the Start Menu shortcut, and added **0** startup entries, services, or scheduled tasks.
- **First-run notice, About, Settings, Tray & Clean Exit (`INS-3`, `INS-5`, `H-4`, `X-1`, `REG-01`–`REG-07`):** First-run notice exact text, `Exit WinDictate`, `--exit` during notice (`BUG-07`, `0` in 358 ms), `I understand`, About screen fields, Glass pill & Edge glow previews, Settings persistence, Tray Pause/Resume, and `Tray > Exit` (`442 ms`) all passed with zero hook conflicts.
- **Model tamper protection (`M-1`, `M-2`):** Tested in an isolated copy of the published runtime (leaving the working install untouched): both missing and 1-byte tampered `encoder-model.int8.onnx` displayed clear error dialogs and exited cleanly (`ExitCode=3`).
- **Privacy, network, security & 17.85-hour stability (`L-2`, `L-3`, `N-1`, `REG-02`, `REG-08`, `REG-09`):** **0** TCP/UDP sockets across all launches and a **17.85-hour** continuous overnight soak (`106.47 MB` trimmed WS, `0` crashes); only `settings.json` and `windictate.log` created in `%LOCALAPPDATA%\WinDictate`; **0** `.wav`/`.pcm`/`.tsv` files created; `KeyboardHook.cs` confirmed to reject software-injected keystrokes (`LLKHF_INJECTED`); **0** occurrences of unrelated brand names (`Assisto`, `Business Claw`, `Ciecle`/`Circle`, `Overwatch`, `Smart Corpo`) anywhere in the package, source ZIP, binaries, or git history.

**Why the verdict is currently `NO-GO`:**
- Zero Critical, High, or Medium defects were found (only **3 Low-severity UX/logging observations**).
- However, because `KeyboardHook.cs` intentionally ignores software-injected keystrokes (`LLKHF_INJECTED`) and the user deferred the live physical testing session (`"will test the app later"`), **34 of 58 UAT cases are `NOT RUN`** and **13 of 58 are `BLOCKED`** — including real human microphone accuracy (`T-1` and the 3× pilot sentence WER), hands-free operation (`H-7`–`H-9`), clipboard restoration/recovery/expiry (`C-1`–`C-8`), focus guards (`F-1`–`F-3`), application insertion (`A-1`–`A-6`), and UAC Secure Desktop (`S-4`).
- Per strict evidence-driven QA policy (never counting CI or synthetic audio as physical UAT), pilot sign-off remains **`NO-GO`** until the user completes the live hands-on pass. WinDictate Restricted Pilot 2 remains installed and running cleanly (`PID 19300`, Ready) for that session.

**UAT Scorecard (All 58 Cases):** **11 PASS** | **0 FAIL** | **13 BLOCKED** | **34 NOT RUN** (+ **9/9 PASS** on additional autonomous regression checks).

---

## 2. Exact Version, Commit and Package Checksum

| Field | Verified Value |
|---|---|
| **Product** | WinDictate Restricted Pilot |
| **Release Tag** | `v0.3.3-pilot.2` |
| **Version (`FileVersion` / `ProductVersion`)** | `0.3.3.0` / `0.3.3+380646afc4460569a8d833f330e0972b6accff8f` |
| **Source Commit** | `380646afc4460569a8d833f330e0972b6accff8f` |
| **Build Date (UTC)** | `2026-12-27T10:15:41Z` |
| **ZIP Asset** | `WinDictate-Restricted-Pilot-0.3.3-Submission.zip` (`739,755,504` bytes) |
| **Computed ZIP SHA-256** | `f5489bee4c379f893a9f2b6a8048020affc67c79c5ba63b0d21bcfd12dbb8ac3` (**Exact Match**) |
| **Installed `WinDictate.exe` SHA-256** | `28f81ef8117cfd38379720f0ff0e08379b46f4aac11090adaaeabadf2913365b` (**Exact Match**) |
| **Installed `WinDictate.dll` SHA-256** | `bd4ce095d66001baf2f496ff4698c146aecd58669f6d6e116fafd3bc9937eaf9` (**Exact Match**) |
| **Speech Model** | Parakeet TDT 0.6B v2 (INT8 ONNX), 4 pinned files (`661,331,448` bytes), encoder SHA-256 `3e0581fda6ab843888b51e56d7ee78b6d5bc3237ec113af1f732d1d5286aa155` |
| **Authenticode Status** | `NotSigned` on both `WinDictate.exe` and `Install-WinDictate.ps1` (expected unsigned pilot build) |

---

## 3. Windows and Hardware Specifications

| Component | Specification |
|---|---|
| **OS** | Microsoft Windows 11 Home 26H2 (`10.0.26300`, Build `26300.10251`, `EditionID: Core`, 64-bit) |
| **Hardware** | Dell Inc. Inspiron 3881 (Desktop) |
| **CPU** | Intel(R) Core(TM) i5-10400 @ 2.90 GHz (6 physical cores / 12 logical processors) |
| **CPU Intrinsics** | `AVX = True`, `AVX2 = True`, `FMA = True` |
| **Memory** | 15.74 GB total RAM (5.23 GB free at pre-install check) |
| **Disk Space (`C:`)** | 21.21 GB free / 198.27 GB used |
| **Visual C++ Runtime** | `vcruntime140.dll`, `vcruntime140_1.dll`, `msvcp140.dll` present in `System32` (`v14.50.35719.0`) |
| **Microphones (WinMM)** | `[0] Microphone (AIRHUG 21)` (physical USB, 2ch), `[1] Microphone (Steam Streaming Mic` (virtual, 2ch) |
| **Keyboard Layouts** | `00000409` (EN-US), `00000809` (EN-GB / UK with AltGr; active) |
| **Endpoint Protection** | Windows Defender (`AMServiceEnabled=True`, `RealTimeProtection=True`, Engine `1.1.26110.12`, Sig `1.467.195.0`) |
| **Disposable VM Availability** | None (Windows 11 Home Core lacks Windows Sandbox / Hyper-V; no third-party VM installed) |

---

## 4. Installation and Verification Results

1. **Pre-existing Installation Handling:** Detected older pre-receipt installation `0.3.3+cb909f138b7ef8f98bd233fe35b9f70eb406af0c` (261 files, no `.windictate-install` receipt, 0 running processes). Per explicit user instruction (*"also clean and delete the old version"*), old settings/logs were backed up outside the install folder and the old program directory, Start Menu shortcut, and `%LOCALAPPDATA%\WinDictate` were removed cleanly (`logs/sanitised-old-install-inventory.txt`).
2. **Windows Defender Scans:** Both `WinDictate-Restricted-Pilot-0.3.3-Submission.zip` and the extracted `WinDictate-Restricted-Pilot-0.3.3-Submission` directory scanned clean with `MpCmdRun.exe -Scan -ScanType 3 -DisableRemediation` (**0 threats**, exit code `0` for both). No security settings were modified.
3. **Package Inventory (`START-HERE.md`):** Executed the exact PowerShell verification script from the extracted root:
   - `Verified 300 files and the ZIP sidecar. ZIP SHA-256 F5489BEE4C379F893A9F2B6A8048020AFFC67C79C5BA63B0D21BCFD12DBB8AC3` (exit code `0`).
4. **Installation (`Install-WinDictate.ps1`):** Executed `powershell.exe -NoProfile -File .\Install-WinDictate.ps1` from `01-Runtime` (PowerShell `CurrentUser` ExecutionPolicy `RemoteSigned`, local extracted script ran with exit code `0`):
   - `Checked 261 program files against SHA256SUMS.txt.`
   - Installed to `%LOCALAPPDATA%\Programs\WinDictate Restricted Pilot` (**261 runtime files + `.windictate-install` receipt = 262 total files**).
   - Start Menu shortcut created (`WinDictate Restricted Pilot.lnk`, exact exe target, empty arguments).
   - Verified **0** `HKCU`/`HKLM` Run entries, **0** Startup folder entries, **0** scheduled tasks, and **0** Windows services added.
5. **First-Run, About & Running Executable:** Confirmed running path `%LOCALAPPDATA%\Programs\WinDictate Restricted Pilot\WinDictate.exe`, exact pilot notice (`screenshots/01-first-run-notice.jpg`), `About WinDictate` (`screenshots/02-about.png`), model checksum verification (`Loaded model parakeet-tdt-0.6b-v2`), and tray icon tooltip `WinDictate - Ready`.

---

## 5. Results for Every One of the 58 UAT Test Cases

### Install and First Run (5 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| INS-1 | Package integrity | **PASS** | Independent SHA-256 match, Defender 0 threats (ZIP & folder), 300/300 `START-HERE.md` inventory checks passed (`logs/sanitised-package-verification.txt`). |
| INS-2 | Install for the current user | **PASS** | `Install-WinDictate.ps1` verified 261 files, installed 261 runtime files + receipt + Start Menu shortcut, 0 startup/service/task entries (`logs/sanitised-install-output.txt`). |
| INS-3 | First launch and pilot notice | **PASS** | Exact pilot notice shown (`screenshots/01-first-run-notice.jpg`); `Exit WinDictate` quit without acknowledging; `--exit` during notice returned `0` in `358 ms`; `I understand` started tray app and reached `Ready` in ~4.1 s. |
| INS-4 | Microphone permission | **NOT RUN** | Baseline HKCU microphone privacy confirmed `Allow` for desktop apps; toggling privacy off/on with live dictation deferred to user physical session. |
| INS-5 | About | **PASS** | All version, build date, commit, checksum-verified model, disabled history/AI cleanup, and Network `Not used` fields verified (`screenshots/02-about.png`); `Copy details` verified. Local `Licence`/`Third-party notices` triggered Windows `OpenWith` chooser due to unassociated `.txt` (`QA-P2-01`). |

### Hotkey and Indicator (13 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| H-1 | Basic dictation | **NOT RUN** | `KeyboardHook.cs` blocks software-injected keys (`LLKHF_INJECTED`); requires physical `Ctrl+Alt` + live voice. |
| H-2 | Cancel | **NOT RUN** | Deferred to physical keyboard session. |
| H-3 | Quick tap | **NOT RUN** | Deferred to physical keyboard session. |
| H-4 | Shortcut available | **PASS** | Zero shortcut registration failures across 6+ launches with Windows Defender Real-Time Protection active (`logs/sanitised-windictate.log`). |
| H-5 | Keyboard with AltGr (UK/European layout) | **NOT RUN** | UK English (`00000809`) layout confirmed active; physical `AltGr+4` check deferred to user session. |
| H-6 | Shortcut clash | **NOT RUN** | All 6 shortcut choices confirmed in Settings (`screenshots/04-settings-advanced.png`); physical dictation on alternate shortcut deferred. |
| H-7 | Hands-free (Settings > Advanced) | **NOT RUN** | Hands-free toggle persisted to `settings.json` and updated tray menu hint dynamically; live 60 s tap-to-start/stop dictation deferred. |
| H-8 | Hands-free ends by itself | **NOT RUN** | 5-minute auto-stop and `Win+L` lock cancellation deferred to physical session. |
| H-9 | Hands-free cancel, and off again | **NOT RUN** | Deferred to physical session. |
| I-1 | Indicator follows the microphone | **NOT RUN** | Deferred to physical session. |
| I-2 | Target shown | **NOT RUN** | Deferred to physical session (also Microsoft Teams not installed). |
| I-3 | Edge glow | **NOT RUN** | Settings `Edge glow` → `Preview` rendered luminous taskbar top-edge strip with zero text (`screenshots/07-preview-edge-glow.png`); live dictation with Edge glow deferred. |
| I-4 | Dark mode, high contrast, reduced motion | **NOT RUN** | Dark mode UI verified readable across all dialogs and previews (`screenshots/01`–`08`); High Contrast & Reduced Motion toggles deferred to avoid changing user Windows theme. |

### Transcription (5 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| T-1 | Accuracy | **NOT RUN** | Deferred to human physical voice session (synthetic audio not substituted). |
| T-2 | Speed | **NOT RUN** | Deferred to human physical voice session. |
| T-3 | Back-to-back | **NOT RUN** | Deferred to human physical voice session. |
| T-4 | Offline | **BLOCKED** | Disconnecting PC network / Airplane mode disrupts active session; requires offline physical user test. |
| T-5 | Long dictation | **NOT RUN** | Deferred to human physical voice session. |

### Applications (6 cases)

| ID | Application and Field | Status | Actual Result & Evidence |
|---|---|---|---|
| A-1 | Outlook (classic): new e-mail body | **NOT RUN** | Installed (Office16); live dictation deferred to physical session. |
| A-2 | New Outlook: new e-mail body | **NOT RUN** | Installed (`1.2026.1207.200`); live dictation deferred to physical session. |
| A-3 | Word: document body | **NOT RUN** | Installed (Office16); live dictation deferred to physical session. |
| A-4 | Teams: chat message box | **BLOCKED** | Microsoft Teams is not installed on this physical PC. |
| A-5 | Edge or Chrome: web form field | **NOT RUN** | Both Edge and Chrome installed; live dictation deferred to physical session. |
| A-6 | Line-of-business application | **NOT RUN** | Local test editors (Notepad, etc.) available; live dictation deferred to physical session. |

### Focus Safety (3 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| F-1 | Switch window | **NOT RUN** | Deferred to physical session. |
| F-2 | Switch field | **NOT RUN** | Deferred to physical session. |
| F-3 | Single-window apps | **NOT RUN** | Deferred to physical session. |

### Clipboard (8 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| C-1 | Clipboard restored | **NOT RUN** | Deferred to physical session. |
| C-2 | Picture preserved | **NOT RUN** | Deferred to physical session. |
| C-3 | Failed insertion recovery | **NOT RUN** | Deferred to physical session. |
| C-4 | Recovery removed after 2 minutes | **NOT RUN** | Deferred to physical session. |
| C-5 | Clipboard history | **NOT RUN** | Windows Clipboard History confirmed enabled (`EnableClipboardHistory=1`); live dictation check deferred. |
| C-6 | No text field | **NOT RUN** | Deferred to physical session. |
| C-7 | Copy last dictation | **NOT RUN** | Tray menu item confirmed present and disabled before dictation; live A/B/C recovery and 2-minute expiry deferred. |
| C-8 | Busy application | **NOT RUN** | Deferred to physical session. |

### Security Transitions and Devices (7 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| S-1 | Lock right after dictating | **BLOCKED** | Requires physical `Win+L` immediately after dictation. |
| S-2 | Secure desktop while holding | **BLOCKED** | Requires physical `Ctrl+Alt+Del`. |
| S-3 | Sleep | **BLOCKED** | Test PC is a desktop (`Inspiron 3881`, no lid); sleep interrupts active session. |
| S-4 | Hands-free desktop switch | **BLOCKED** | Requires human mouse trigger & cancellation of Windows UAC Secure Desktop prompt during live hands-free dictation. |
| D-1 | Microphone disconnected | **BLOCKED** | Requires physically unplugging USB `AIRHUG 21` mid-sentence. |
| D-2 | Docking | **BLOCKED** | `0: Microphone (AIRHUG 21)` verified selectable in Settings; physical undock/redock requires hardware interaction. |
| D-3 | No microphone | **BLOCKED** | Disabling all Windows audio input devices requires admin elevation and risks disrupting working PC audio. |

### Model, Processor and Runtime (4 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| M-1 | Missing model | **PASS** | Tested on isolated copy of exact published runtime (working install untouched): removing `encoder-model.int8.onnx` displayed clear error dialog and exited cleanly (`ExitCode=3`); minor log-ordering note `QA-P2-02`. |
| M-2 | Altered model | **PASS** | Tested on isolated copy of exact published runtime: flipping 1 byte in `encoder-model.int8.onnx` displayed exact checksum mismatch dialog and exited cleanly (`ExitCode=3`); minor log-ordering note `QA-P2-02`. |
| U-1 | Unsupported processor | **BLOCKED** | PC has Intel i5-10400 with AVX/AVX2/FMA; no non-AVX2 machine available. |
| U-2 | Visual C++ runtime missing | **BLOCKED** | VC++ `14.50.35719.0` already installed; Windows 11 Home Core lacks disposable VM capability. |

### Logs, Files and Network (4 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| L-1 | Log has no dictated text | **NOT RUN** | Ad-hoc user dictation at `15:53:49` logged `Dictated 2.2s of audio into 3 words` with zero transcript text (positive indicator), but controlled check matching a known distinctive inserted word is deferred to physical session. |
| L-2 | No other files | **PASS** | `%LOCALAPPDATA%\WinDictate` contains strictly `settings.json` (393 B) and `windictate.log` (5,072 B). |
| L-3 | No audio or history files | **PASS** | 0 `.wav`, `.pcm`, or `.tsv` files created today in `%TEMP%`, `%USERPROFILE%\Documents`, or `%LOCALAPPDATA%\WinDictate`. |
| N-1 | No network activity | **PASS** | 0 TCP connections and 0 UDP endpoints for `WinDictate.exe` across startup, 3× restarts, Settings/Preview/Mic Test, and 17.85 h soak (`logs/sanitised-startup-bench.txt`). Re-confirm during active dictation in physical session. |

### Exit, Uninstall, Reinstall (3 cases)

| ID | Test | Status | Actual Result & Evidence |
|---|---|---|---|
| X-1 | Exit | **PASS** | `Tray > Exit` removed tray icon and exited cleanly in `442 ms` (`0` remaining processes); `--exit` averaged `294 ms`; Start Menu relaunch restored `Ready`. |
| X-2 | Uninstall | **BLOCKED** | User instruction forbids uninstalling the working installation, and Windows 11 Home lacks a disposable VM. |
| X-3 | Reinstall | **BLOCKED** | Depends on `X-2`; prohibited on working installation without a disposable VM. |

---

## 6. Additional Regression Test Results

| Check ID | Area | Status | Actual Result |
|---|---|---|---|
| `REG-01` | `BUG-07`: `--exit` while pilot notice open | **PASS** | `WinDictate.exe --exit` exited cleanly (`ExitCode=0`) in `358 ms`; original process exited; `NoticeAcknowledged` remained `""` and notice returned on relaunch. |
| `REG-02` | Security control: `LLKHF_INJECTED` rejection | **PASS** | Software-injected `SendInput` `Ctrl+Alt` was ignored completely by `KeyboardHook.cs` — no microphone activation, no pill (`screenshots/05-pill-recording-notepad.png`), no log events. |
| `REG-03` | Single-instance guard | **PASS** | Launching a 2nd `WinDictate.exe` opened the modal `WinDictate` notice dialog and prevented duplicate tray processes. |
| `REG-04` | Tray `Enabled` Pause / Resume | **PASS** | Unticking `Enabled` updated tooltip to `WinDictate - Paused`; re-ticking restored `WinDictate - Ready`. |
| `REG-05` | Settings persistence & dynamic tray hint | **PASS** | Enabling Hands-free persisted `HandsFree: true` in `settings.json` and updated tray menu hint to `Hold Ctrl+Alt, or tap to start and stop · Esc cancels`; restoring `false` persisted across restart. |
| `REG-06` | Indicator Previews (`Glass pill` & `Edge glow`) | **PASS** | Both previews rendered crisply above / along the Windows 11 taskbar (`screenshots/06-preview-glass-pill.png`, `screenshots/07-preview-edge-glow.png`). |
| `REG-07` | Settings Microphone Test & device list | **PASS** | `Settings > Advanced > Microphone to use` listed `System default`, `0: Microphone (AIRHUG 21)`, and `1: Microphone (Steam Streaming Mic` (`QA-P2-03`); `Test` button toggled cleanly to `Stop` with `"Say something: the bar should move"` (`screenshots/08-settings-mic-test-active.png`). |
| `REG-08` | 17.85-hour overnight idle stability soak | **PASS** | `PID 19300` ran continuously for `17.85 h` with 0 crashes, WorkingSet trimmed to `106.47 MB`, `742.54 MB` private commit, `10.12 s` total CPU, `504` handles, `18` threads, `0` TCP/UDP sockets. |
| `REG-09` | Unrelated brand-name sanitisation audit | **PASS** | Case-insensitive scan for `Assisto`, `Business Claw`/`claw`, `Ciecle`/`Circle`, `Overwatch`, and `Smart Corpo`/`corpo` returned **0 matches** across all extracted release files, `02-Source` ZIP, compiled `WinDictate.exe`/`WinDictate.dll` (ASCII & UTF-16LE), and git commit history. |
| Handover §4 | Live clipboard/focus/copy-last-dictation/UAC regressions | **NOT RUN / BLOCKED** | Deferred to user's upcoming physical keyboard & microphone pass (A/B/C Copy last dictation, delayed notice invalidation, busy clipboard, RTF preservation, UAC `S-4`, pause-while-holding). |

---

## 7. Real Microphone and Transcription Accuracy Results

- **Physical Microphone Verified Present:** `Microphone (AIRHUG 21)` enumerated cleanly via Windows PnP (`Status=OK`), WinMM `waveInGetDevCapsW` (`[0]`, 2ch), and `WinDictate Settings > Advanced > Microphone to use`.
- **Ad-hoc Uncontrolled Observation:** `windictate.log` recorded one real live dictation at `2026-12-27 15:53:49` (`Dictated 2.2s of audio into 3 words`) with zero transcript text logged, confirming the installed runtime captured and transcribed live audio without errors.
- **3× Pilot Reference Sentence (`"Please send the quarterly report to the finance team by Friday."`) & `T-1` WER:** **NOT RUN** (deferred per user request `"will test the app later"`). No synthetic audio or prior GitHub CI transcript results are substituted here.

---

## 8. Clipboard and Insertion Reliability

- **Verified:** Initial tray state (`Copy last dictation` disabled before dictation), `About > Copy details` clipboard output, and Windows Clipboard History precondition (`EnableClipboardHistory=1`).
- **Not Yet Verified (`NOT RUN`):** Plain-text restoration (`C-1`), image preservation (`C-2`), RTF preservation, Shift-hold failed-delivery recovery (`C-3`), 2-minute expiry (`C-4`), `Win+V` exclusion (`C-5`), desktop/no-field notice (`C-6`), A/B/C `Copy last dictation` flow (`C-7`), busy Word document (`C-8`), busy/locked clipboard contention, and delayed recovery notice invalidation after a newer user copy. All deferred to the physical session.

---

## 9. Performance Measurements

Full methodology and per-run tables are in `PERFORMANCE-RESULTS.md`. Key measured values on Dell Inspiron 3881 (`i5-10400`, 15.74 GB RAM):

- **Cold launch to First-Run Notice (`N=1`):** `811 ms`
- **Startup to Hook Ready (`N=3`):** `762`, `733`, `704 ms` (**mean `733 ms`**)
- **Startup to Model Verified & Loaded (`N=3`):** `4,143`, `3,991`, `4,239 ms` (**mean `4,124 ms` / `4.12 s`**)
- **Idle RAM post-load (`N=4`):** `~774.5 MB` WorkingSet / `~715.4 MB` Private (Peak load WS: `811.2 MB` restart mean, `853.81 MB` initial notice run)
- **Idle CPU (5 s window):** `0.000%` (`0 ms` CPU delta)
- **Clean Shutdown:** `--exit` mean **`294 ms`** from Ready (`358 ms` during notice); `Tray > Exit` **`442 ms`**
- **17.85-Hour Overnight Soak (`PID 19300`):** `106.47 MB` WS (trimmed), `742.54 MB` Private, `10.12 s` total CPU, `504` handles, `18` threads, **0** crashes
- **Active dictation latency / repeated dictation / active CPU:** **NOT RUN** (deferred to physical session)

---

## 10. Privacy and Network Observations

- **Network (`N-1`):** `0` TCP connections and `0` UDP endpoints observed for `WinDictate.exe` across cold launch, 3× restart cycles, Settings/Preview/Mic Test, and 17.85 hours of continuous runtime.
- **Data Footprint (`L-2`, `L-3`):** `%LOCALAPPDATA%\WinDictate` contains strictly `settings.json` and `windictate.log`; `0` `.wav`, `.pcm`, or `.tsv` files created in `%TEMP%`, Documents, or app data.
- **Log Hygiene (`L-1` partial):** Observed `Dictated 2.2s of audio into 3 words` with zero transcript words logged; controlled known-word verification remains `NOT RUN`.
- **Input Security Control (`REG-02`):** Verified `KeyboardHook.cs` ignores software-injected `Ctrl+Alt` (`LLKHF_INJECTED`), preventing background software from covertly opening the microphone.
- **Sanitisation (`REG-09`):** `0` occurrences of unrelated project/brand names across package, source ZIP, binaries, and git history.

---

## 11. Application Compatibility Matrix

| Application | Installed on Test PC | Status | Notes |
|---|---|---|---|
| **Notepad** | Yes (`notepad.exe`) | **NOT RUN** | Live dictation deferred to physical session. |
| **Microsoft Word** | Yes (`Office16\WINWORD.EXE`) | **NOT RUN** | Live dictation (`A-3`, `F-1`, `C-8`) deferred to physical session. |
| **Outlook (Classic)** | Yes (`Office16\OUTLOOK.EXE`) | **NOT RUN** | Live dictation (`A-1`, `F-2`) deferred to physical session. |
| **New Outlook** | Yes (`1.2026.1207.200`) | **NOT RUN** | Live dictation (`A-2`) deferred to physical session. |
| **Microsoft Teams** | **No** | **BLOCKED** | Not installed on this PC (`A-4`). |
| **Microsoft Edge** | Yes (`msedge.exe`) | **NOT RUN** | Live form/field dictation (`A-5`, `F-3`) deferred to physical session. |
| **Google Chrome** | Yes (`chrome.exe`) | **NOT RUN** | Live form/field dictation (`A-5`) deferred to physical session. |

---

## 12. All Defects and Unexpected Behaviour

Full details are in `BUG-REPORT.md`. **0 Critical, 0 High, 0 Medium, 3 Low confirmed findings:**

1. **`QA-P2-01` (Low — Confirmed UX):** `About > Licence` and `About > Third-party notices` invoke Windows shell association on `.txt` files; on PCs without a configured `.txt` handler (`txtfilelegacy`), Windows opens the `OpenWith.exe` picker instead of showing the notice directly.
2. **`QA-P2-02` (Low — Confirmed Operational Logging):** On missing (`M-1`) and 1-byte tampered (`M-2`) model startup failures, `windictate.log` logs `[INFO ] Ready. Hotkey = Ctrl+Alt, hook installed` alongside `[ERROR] Speech model check failed` before exiting cleanly (`ExitCode=3`).
3. **`QA-P2-03` (Low — Confirmed UI Display):** `Settings > Advanced > Microphone to use` truncates audio device names at 31 characters due to WinMM `WAVEINCAPSW.szPname` (`1: Microphone (Steam Streaming Mic`).

**Separated Environmental Limitations (not product bugs):** Unsigned pilot executables (`NotSigned`), missing Microsoft Teams (`A-4`), Windows 11 Home Core lacking disposable VM (`U-2`, `X-2`, `X-3`), AVX2/FMA desktop hardware (`U-1`, `S-3`), and deliberate `LLKHF_INJECTED` rejection requiring physical keyboard/voice/UAC interaction.

---

## 13. Remaining Limitations and Untested Scenarios

- **34 `NOT RUN` cases (deferred by user for hands-on testing):** All live dictation, human microphone WER (including 3× `"Please send the quarterly report to the finance team by Friday."` and `T-1`), hotkey/hands-free (`H-1`–`H-3`, `H-5`–`H-9`), live indicator (`I-1`–`I-4`), live app insertion (`A-1`–`A-3`, `A-5`–`A-6`), focus guards (`F-1`–`F-3`), clipboard lifecycle/recovery/expiry (`C-1`–`C-8`), controlled `L-1`, and `INS-4`.
- **13 `BLOCKED` cases:** `T-4` (offline toggle), `A-4` (Teams absent), `S-1`/`S-2`/`S-3`/`S-4` (OS lock/CAD/sleep/UAC secure desktop), `D-1`/`D-2`/`D-3` (physical USB unplug/docking/admin disable), `U-1`/`U-2` (hardware/no disposable VM), `X-2`/`X-3` (prohibited uninstall of working copy + no disposable VM).

---

## 14. Recommended Fixes in Priority Order

1. **Before Pilot Sign-Off (Test Gate — Blocking):** Complete the deferred physical-PC hands-on UAT pass covering the 3× pilot reference sentence WER, `T-1`–`T-5`, `H-1`–`H-9`, `C-1`–`C-8` + Handover §4 clipboard regressions, `F-1`–`F-3`, `A-1`–`A-5`, and `S-4` (UAC Secure Desktop), plus an isolated disposable-VM check of `U-2`, `X-2`, `X-3`, and upgrade rollback.
2. **Code Signing (Operational / Pilot Deployment):** Sign `WinDictate.exe` and the PowerShell install/uninstall scripts with an approved organizational certificate before distributing to pilot users to prevent SmartScreen / execution-policy friction.
3. **`QA-P2-01` (Low):** Render `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` in an in-app read-only scrollable dialog (or fall back to `notepad.exe`) instead of relying solely on Windows `.txt` shell association.
4. **`QA-P2-02` (Low):** Defer logging `"Ready"` (and hook activation) until speech model checksum verification succeeds so failed-model logs never contain a misleading `"Ready"` line.
5. **`QA-P2-03` (Low):** Query WASAPI/MMDevice friendly names (`PKEY_Device_FriendlyName`) for the `Settings > Advanced > Microphone to use` dropdown so device names over 31 characters display cleanly.

---

## 15. Final Pilot-Readiness Verdict

**Verdict: `NO-GO`**

Every verified installation, checksum, Defender scan, security-control, model-integrity, UI, privacy, network, and 17.85-hour stability gate **passed** with zero Critical, High, or Medium defects — indicating a clean, well-engineered package ready for hands-on UAT. However, because live human-microphone accuracy, hotkey/hands-free flows, clipboard recovery/expiry, focus protection, target-application insertion, and UAC secure-desktop cancellation (`S-4`) have not yet been executed on this physical PC (deferred by user to a later session), this build cannot be cleared as `GO` or `CONDITIONAL GO` yet. Once those physical checks pass with no blocking defects, the verdict can be upgraded.
