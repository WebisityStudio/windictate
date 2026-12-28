# Technical architecture

WinDictate Restricted Pilot {{VERSION}}, commit `{{COMMIT_SHORT}}`.

## Overview

```text
Keyboard (Ctrl+Alt held)
  -> low-level keyboard hook (observes keys only, on its own thread)
  -> hotkey state machine: start / end / cancel a session
Microphone
  -> in-memory audio buffer (16 kHz mono, 16-bit), while the shortcut is held (or hands-free, if switched on)
  -> silence trim + local Microsoft ONNX Runtime (telemetry disabled) and the fixed, checksum-verified Parakeet TDT 0.6B v2 model
  -> deterministic text tidy in application memory (audio buffers overwritten)
  -> verified insertion into the window and field where the dictation started
  -> user review in the destination application
  -> attempt clipboard restoration and expire the last-dictation shortcut after 2 minutes
```

There is no server component and no network path. Everything runs in one per-user Windows process, `WinDictate.exe`, in the user's session with standard user rights (`asInvoker`).

## Components

| Component | Technology | Role |
|---|---|---|
| WinDictate | C#, .NET {{RUNTIME_VERSION}}, WPF and Windows Forms (tray icon) | The application: hotkey, recording, queue, insertion, indicator, settings |
| Speech engine | Microsoft ONNX Runtime {{ONNXRUNTIME_VERSION}} (`Microsoft.ML.OnnxRuntime`, native `onnxruntime.dll` and `onnxruntime_providers_shared.dll`, CPU, telemetry disabled) | Speech-to-text on the CPU |
| Speech model | {{MODEL_DISPLAY_NAME}} (`{{MODEL_FILE_COUNT}}` files in `models/`, INT8 ONNX format) | Fixed model bundle, every file verified by SHA-256 before loading |
| Audio capture | Windows waveIn API (`winmm.dll`, part of Windows), called directly | Microphone input |
| Microphone labels | Windows Core Audio endpoint properties | Expand a 31-character waveIn name using the endpoint ID for that input. Keep the original label if the lookup fails or the name no longer matches. |
| .NET runtime | Self-contained, bundled | No separate .NET installation needed |
| C/C++ runtime | Microsoft Visual C++ 2015-2022 (x64), installed separately | Needed by the native speech engine |

Full inventory with versions, licences and files: `04-Compliance/COMPONENT-INVENTORY.md` and the SBOM.

## Process flow

1. **Start-up.** WinDictate checks the running instance, processor and runtime, loads the settings and shows the first-run pilot notice if required. A dedicated thread installs the keyboard hook. The model loads in the background after size and SHA-256 verification. The log records hook installation and model loading separately. It reports Ready once both succeed and dictation is enabled. A failed model check stops the program with an explanation.
2. **Hotkey down.** The hook sees Ctrl and Alt held (other keys are not recorded or logged). A session starts: the target window and focused control are noted, and the microphone opens on a worker thread.
3. **Recording.** Audio buffers (30 ms) are appended to a memory stream. The indicator appears once audio is flowing. After the device opens, a timer checks every 500 ms for a missing first buffer (5 seconds) or a gap between buffers (2 seconds). Either timeout ends the session and discards its audio. Windows desktop switch notifications and an independent input desktop check on the 100 ms watchdog protect both recording modes. WinDictate checks the desktop again before retaining audio and before automatic insertion. The watchdog also detects missed key releases. Lock, sleep, a lost microphone or the 5-minute limit end it too.
4. **Hotkey up.** The microphone is stopped and closed. With the optional hands-free setting, letting go before the greater of 400 ms and the quick-tap setting keeps recording instead, and the next press of the shortcut stops it. A hold must reach the configured threshold (500 ms by default). A latched hands-free session bypasses that hold check. Both modes require at least 300 ms of captured audio and a positive voice check. WinDictate discards cancelled, short and silent recordings and wipes their buffers.
5. **Transcription.** A queue processes one dictation at a time, in the order spoken, so a new recording can start while an earlier one is being recognised. The audio buffer is overwritten as soon as recognition finishes.
6. **Insertion.** WinDictate checks recording state, workstation locks, modifiers and the target window before sending input. Generic typing repeats those checks between batches. Paste uses delayed rendering and checks ownership before sending Ctrl+V. A clipboard manager can read the text before the destination does. If nothing reads it within two seconds, WinDictate attempts manual recovery. Rich clipboard content prompts a typing attempt first. If typing fails, the app offers Copy last dictation for two minutes and leaves that content in place. See the clipboard table in `DATA-FLOW-AND-PRIVACY.md` for timing and failure cases.
7. **Exit.** Tray > Exit or `WinDictate.exe --exit` removes the hook, stops the queue, discards pending audio and attempts to clean up recovery text. Shutdown has a bounded wait for clipboard access.

## Threads

| Thread | Work |
|---|---|
| UI (WPF dispatcher) | Tray, windows, indicator |
| Keyboard hook | `WH_KEYBOARD_LL` callback only: must return within milliseconds |
| Worker threads | Microphone, transcription, insertion, model check and load |
| Clipboard threads | Reads time out after two seconds. A slow write stays pending so the caller can track the result. The UI thread does not wait during normal insertion |

## Configuration

`%LOCALAPPDATA%\WinDictate\settings.json`, stores the following preferences and the pilot notice acknowledgement. The preferences include shortcut keys, quick-tap threshold, hands-free, insertion method (paste or type), indicator style, trailing space, microphone, custom words. The model, history, clipboard behaviour, network use and start-up behaviour are fixed in this build, and there are no settings for them. Unknown settings from other builds are ignored and dropped on save.

The app saves preferences from Settings and attempts to save first-run acknowledgement. At startup it creates missing defaults or backs up malformed data to `settings.json.bad` before replacing it. If reading or backup fails, including when a backup already exists, it uses temporary defaults and blocks saving for that session. A save writes a unique temporary file alongside the original and renames it after flushing.

## Build and supply chain

- .NET SDK {{SDK_VERSION}} pinned (`global.json`); package sources mapped (`NuGet.config`), versions managed centrally (`Directory.Packages.props`) and locked (`packages.lock.json`, restored in locked mode including `ReleaseKit`).
- Compiler determinism enabled (`Directory.Build.props`, `ContinuousIntegrationBuild`, `Deterministic`), no debug symbols, the commit and build timestamp recorded in the program.
- Native speech engine for x64 only (the package's x86 and ARM64 copies are excluded).
- Release assembled by `pilot/tools/ReleaseKit`, which uses only the .NET base library. Official build and checks: `.github/workflows/pilot-release.yml` on a fresh Windows virtual machine.

## Interfaces with other applications

| Interface | Direction | Detail |
|---|---|---|
| Keyboard hook | Observe | Ctrl, Alt, Shift and Win state to detect the shortcut. Ordinary typing cancels a held recording. During hands-free recording, ordinary typing is allowed and Esc cancels. AltGr's added Ctrl (scan code 0x21D) is ignored, so AltGr never counts as Ctrl+Alt. Keys are never recorded, changed or blocked. Injected keystrokes (including WinDictate's own) are ignored |
| Focus query | Read | `GetGUIThreadInfo` (window and focused control) when the shortcut goes down and before inserting |
| Clipboard | Read/write | Paste, recovery, **Copy last dictation** in the tray and **Copy details** in About. A message-only window owns delayed offers. Writes check the sequence or owner with the clipboard open and record the sequence after Windows closes it |
| `SendInput` | Write | Ctrl+V, or the text as Unicode keystrokes, to the focused application |
| Process name | Read | The product description of the target program, for the glass pill when available (for example Outlook). Never the window title |
