# WinDictate 0.3.3 Restricted Pilot 2 — Bug Report & Environmental Limitations

- **Product:** WinDictate Restricted Pilot 0.3.3 (`v0.3.3-pilot.2`)
- **Commit:** `380646afc4460569a8d833f330e0972b6accff8f`
- **Package SHA-256:** `f5489bee4c379f893a9f2b6a8048020affc67c79c5ba63b0d21bcfd12dbb8ac3`
- **Audit Scope:** Physical Windows 11 Home 26H2 (`10.0.26300.10251`) PC — installation, verification, UI/tray/settings, model-integrity, security-control, privacy/network, and 17.85-hour stability checks. (Live physical-keyboard / human-voice / clipboard / focus / UAC tests deferred by user.)
- **Confirmed Defect Summary:** 0 Critical, 0 High, 0 Medium, **3 Low**.

---

## Confirmed Product Defects / Observations

### QA-P2-01 — About "Licence" and "Third-party notices" trigger Windows "OpenWith" picker when `.txt` has no default handler

- **Unique Bug ID:** `QA-P2-01`
- **Severity:** Low
- **Affected Feature:** About dialog (`Licence` and `Third-party notices` buttons; `INS-5`)
- **Exact Reproduction Steps:**
  1. Ensure Windows has no explicit default `.txt` file association (`assoc .txt` reports `.txt=txtfilelegacy` with empty `ftype txtfile`).
  2. Launch installed `WinDictate.exe`.
  3. Open Tray menu → **About…**.
  4. Click **Licence** (or **Third-party notices**).
- **Expected Behaviour:** `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` open directly and readably (either in Notepad or an in-app read-only text viewer) without prompting the user to pick an application.
- **Actual Behaviour:** Windows opens `OpenWith.exe` ("How do you want to open this file?") instead of displaying the file, because WinDictate delegates `.txt` opening directly to shell association.
- **Frequency:** Always (100%) on systems without a configured default `.txt` association.
- **Supporting Evidence:** Verified locally on physical PC (`FG: '' PID=6276 Proc=OpenWith`, `assoc .txt => .txt=txtfilelegacy`); both `LICENSE.txt` (1,090 bytes) and `THIRD-PARTY-NOTICES.txt` (98,788 bytes) are present in the installation folder; screenshot `screenshots/02-about.png`.
- **Suspected Root Cause (Hypothesis):** `AboutWindow` likely launches `LICENSE.txt` / `THIRD-PARTY-NOTICES.txt` via `Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })`, which relies on the OS `.txt` ProgID association.
- **Recommended Fix:** Display `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` in a simple read-only scrollable WPF dialog inside WinDictate (guaranteeing zero external handler issues and consistent dark/light/high-contrast styling), or fall back explicitly to `notepad.exe` when `UseShellExecute` has no associated handler.

---

### QA-P2-02 — Startup logs `"Ready. Hotkey = Ctrl+Alt, hook installed"` during fatal missing/corrupted model exits (`M-1`, `M-2`)

- **Unique Bug ID:** `QA-P2-02`
- **Severity:** Low
- **Affected Feature:** Startup model checksum verification & operational logging (`M-1`, `M-2`)
- **Exact Reproduction Steps:**
  1. Copy `01-Runtime\win-x64` to an isolated folder.
  2. Remove `models\encoder-model.int8.onnx` (`M-1`) OR flip 1 byte in `models\encoder-model.int8.onnx` (`M-2`).
  3. Launch `WinDictate.exe` from that isolated folder, dismiss the error dialog, and inspect `%LOCALAPPDATA%\WinDictate\windictate.log`.
- **Expected Behaviour:** Model verification runs before logging `"Ready. Hotkey = Ctrl+Alt, hook installed"` (or skips hook installation entirely until the speech model is verified), logging only the failure and shutdown.
- **Actual Behaviour:** The app correctly shows the exact error dialog and exits cleanly with `ExitCode=3`, **but** `windictate.log` records `[INFO ] Ready. Hotkey = Ctrl+Alt, hook installed` immediately alongside/before `[ERROR] Speech model check failed: Missing|WrongHash (encoder-model.int8.onnx)` and `[INFO ] Shutting down`.
- **Frequency:** Always (2/2 isolated runs: both `M-1` and `M-2`).
- **Supporting Evidence:** `logs/sanitised-windictate.log` timestamps `15:29:59` (`M-1`) and `15:30:10–15:30:12` (`M-2`).
- **Suspected Root Cause (Hypothesis):** Model verification runs asynchronously on a background thread while the UI thread proceeds to install the keyboard hook and log `"Ready"` before the background verification failure invokes shutdown.
- **Recommended Fix:** Delay logging `"Ready"` (and optionally hook activation) until model checksum verification completes, or log `"Hook installed (verifying speech model…)"` and log `"Ready"` only after model verification and ONNX load succeed.

---

### QA-P2-03 — `Settings > Advanced > Microphone to use` truncates device names at 31 characters

- **Unique Bug ID:** `QA-P2-03`
- **Severity:** Low
- **Affected Feature:** `Settings > Advanced > Microphone to use` dropdown
- **Exact Reproduction Steps:**
  1. Connect or enable an audio input device whose name exceeds 31 characters (e.g., `Microphone (Steam Streaming Microphone)`).
  2. Open Tray menu → **Settings…** → expand **Advanced** → open **Microphone to use**.
- **Expected Behaviour:** Full human-readable device name is displayed cleanly without mid-word truncation.
- **Actual Behaviour:** The dropdown renders `1: Microphone (Steam Streaming Mic` (truncated at 31 characters, missing the closing parenthesis and remaining characters).
- **Frequency:** Always for any audio input name > 31 characters.
- **Supporting Evidence:** UI Automation inspection of `ComboBox 'Microphone to use'` (`0: Microphone (AIRHUG 21)`, `1: Microphone (Steam Streaming Mic`); `logs/sanitised-system-specs.txt`.
- **Suspected Root Cause (Hypothesis):** `winmm.dll` `waveInGetDevCapsW` returns `WAVEINCAPSW.szPname` as a fixed 32-`WCHAR` buffer (31 characters + null terminator). While WinDictate already handles duplicate 31-char names internally, the Settings UI still displays the raw WinMM truncated string rather than querying WASAPI/MMDevice friendly names (`PKEY_Device_FriendlyName`).
- **Recommended Fix:** Resolve full friendly names via Core Audio `IMMDeviceEnumerator` (`PKEY_Device_FriendlyName`) for display in the Settings dropdown while retaining WinMM device mapping (or migrate audio capture/enumeration to WASAPI).

---

## Environmental & Scope Limitations (NOT Product Defects)

The following items are environmental, hardware, or scope constraints on this physical test PC and must **not** be conflated with WinDictate product bugs:

| Limitation | Affected Tests | Details |
|---|---|---|
| **Unsigned Pilot Binary & Script** | Package / SmartScreen | `WinDictate.exe` and `Install-WinDictate.ps1` report `Authenticode Status = NotSigned`. Explicitly documented as expected for Restricted Pilot 2 until IT code-signs or approves them. |
| **Security Control Blocks Injected Keys (`LLKHF_INJECTED`)** | `H-1`–`H-3`, `H-5`–`H-9`, `I-1`–`I-3`, `T-1`–`T-3`, `T-5`, `A-1`–`A-3`, `A-5`–`A-6`, `F-1`–`F-3`, `C-1`–`C-8`, `L-1` | `KeyboardHook.cs` intentionally ignores software-injected keystrokes so background programs cannot secretly activate the microphone. This is a **positive security feature**, meaning live dictation tests require physical keyboard presses and human speech (deferred by user to a later hands-on pass). |
| **Windows 11 Home Core (No Disposable VM)** | `U-2`, `X-2`, `X-3`, upgrade rollback | Windows 11 Home (`EditionID=Core`) does not include Windows Sandbox or Hyper-V, and no third-party hypervisor is installed. User instructions prohibit uninstalling the working installation. |
| **Microsoft Teams Not Installed** | `A-4`, `I-2` (Teams portion) | Teams is not present on this PC. |
| **Hardware Platform Constraints** | `U-1`, `S-3`, `D-1`, `D-2`, `D-3` | PC is a Dell Inspiron 3881 desktop with an AVX2/FMA CPU (`i5-10400`) and no laptop lid; physical USB unplug/docking and admin audio-device disablement require hands-on physical testing. |
| **Secure Desktop / OS Lock / Network Toggle** | `S-1`, `S-2`, `S-4`, `T-4` | `Win+L`, `Ctrl+Alt+Del`, UAC Secure Desktop prompts, and Airplane mode require direct human interaction and cannot be automated safely. |
