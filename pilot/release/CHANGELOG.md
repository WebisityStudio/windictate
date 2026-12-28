# Changelog: WinDictate Restricted Pilot

## {{VERSION}} (commit `{{COMMIT_SHORT}}`, built {{BUILD_DATE}})

Restricted pilot build using **NVIDIA {{MODEL_DISPLAY_NAME}}** on **Microsoft ONNX Runtime {{ONNXRUNTIME_VERSION}}** (CPU, telemetry disabled), building on the verified `0.3.1` Parakeet baseline.

### Changed in 0.3.3

- Open Licence and Third-party notices in a scrollable, read-only window inside WinDictate.
- Report startup readiness only after both the shortcut and the verified speech model are available.
- Expand long microphone names using Windows audio endpoint information where available. Match saved short names from earlier pilot builds and ask for a new selection when a moved device is ambiguous.

- Discard hands-free and held recordings on input desktop interruption. Check the active desktop independently of hotkey state and prevent queued automatic insertion across a switch.
- Read source ZIP text incrementally during release checks. Stop with an incomplete scan if the directory, expanded contents, line length or findings exceed the inspection limits.

- Track clipboard writes after Windows publishes the final text formats. Withdraw abandoned offers when a busy reader lets go and preserve the original copy on retries.
- Warn about partial typing. Respect short hands-free recordings and handle duplicate microphone names in the settings test.
- Handle exit requests during the first-run notice, report failed saves and preserve unreadable settings.
- Verify installation ownership and process paths before upgrades and removal. Keep existing user data by default.
- Isolate release outputs, verify model downloads before caching and reserve pilot packages for the pilot workflow.

- **Capture and recovery.** A device that opens without delivering its first buffer times out after five seconds. Automatic recovery preserves pictures, files and formatted copies. Choose **Copy last dictation** to replace them explicitly.
- **Safer upgrades and removal.** A matching install receipt is required for automatic replacement. Review older installations manually. Uninstall keeps settings and logs by default and leaves managed startup entries alone.

- **No third-party audio library**: the microphone is now read through Windows' own waveIn API (`winmm.dll`), and NAudio is no longer included. Buffers are handed on strictly in the order they were filled, the ring holds about 240 ms instead of 90 ms so a busy processor does not lose audio, the last part-filled buffer is kept, and all capture memory is overwritten after use.
- **Optional hands-free mode** (Settings > Advanced, off by default): tap the shortcut to start, tap again to stop, up to 5 minutes. The indicator stays on screen while the microphone is on; the pill also says "Ctrl+Alt to stop", and the Edge glow stays wordless. Holding the shortcut works as before.
- **Words no longer lost in tidying**: ERM, ER and UM (capitals) and "err" are not treated as hesitation; "had had", "that that" and "IT it" are left alone.
- **Capitals and decimals**: no capital is forced after "e.g.", "approx." or "vs.", names such as iPhone keep their form at the start of a dictation, and "is .5%" keeps its space.
- **Recording limit cannot be raised** above 5 minutes by editing `settings.json`; other out-of-range or empty values there fall back to safe ones.
- **Tray status**: "Shortcut unavailable" and "Paused" are no longer replaced by "Ready" when the model finishes loading or a dictation ends.
- **Bundled .NET updated** from 10.0.15 to {{RUNTIME_VERSION}}, Microsoft's security release of 8 December 2026.

### Changed in 0.3.2

- **Model integrity hardening (TOCTOU & reload verification)**:
  - Small model files (`nemo128.onnx`, `decoder_joint-model.int8.onnx`, `vocab.txt`) are now read once into memory, verified by exact byte length and SHA-256, and loaded directly from those verified bytes with no reopen window.
  - The 622 MiB `encoder-model.int8.onnx` is verified on an open `FileShare.Read` handle (denying concurrent write, delete or rename on Windows NTFS) with reparse-point rejection and canonical handle-path resolution (`GetFinalPathNameByHandleW`), avoiding a ~622 MiB startup RAM spike on 8 GB machines.
  - Startup loading now honours `Threads` from `settings.json`, and any runtime encoder reload routes through the same verified locked-handle loader (failing closed with `ModelUnavailableException` on mismatch).
- **Audio memory hygiene**: `ParakeetAudio.ReadPcm16MonoWav` now parses directly from publicly visible `MemoryStream` buffers with zero copies and zeroes any temporary fallback buffer in `finally`.
- **Win32 interop hardening**: removed dead `GetWindowTextW` / `GetWindowTitle` code and unused overlay P/Invoke duplicates from `NativeMethods.cs`, and added `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` on `WinDictate`.
- **Installer hardening (`Install-WinDictate.ps1`)**: verifies `--exit` completion before replacing files, rejects unexpected unlisted files in `01-Runtime/win-x64` outside `SHA256SUMS.txt`, and stages replacements cleanly so stale files from older versions are removed on upgrade.
- **Build reproducibility & supply-chain hardening**:
  - Added repository-root `NuGet.config` (`<packageSourceMapping>`), Central Package Management (`Directory.Packages.props`), and default `<Deterministic>true</Deterministic>` in `Directory.Build.props`.
  - Updated `ReleaseKit` to default `BuildDate` to the commit timestamp (or `SOURCE_DATE_EPOCH` / `--build-date`), store `.onnx` files uncompressed in the ZIP, emit LF line endings consistently, derive branch and ONNX Runtime versions dynamically, omit host-OS fields from `RELEASE-MANIFEST.json`, validate file-based NuGet licences from package files rather than assuming MIT, and restore `ReleaseKit` itself in `--locked-mode`.
  - Generated `PilotModel` metadata at build time from `pilot/model.json` (`pilot/GeneratePilotModel.targets`) as a single source of truth (without embedding download URLs in the compiled binary).
  - Updated the upstream HuggingFace revision pointer in `pilot/model.json` from removed commit `0bbb45a33658` to tagged commit `d42ebff74ad2` (`onnx-asr-v0.13`), which hosts the exact byte-identical four Parakeet files (all four sizes and SHA-256 hashes unchanged), restoring clean builds without a pre-populated model cache.
  - Pinned GitHub Actions by commit SHA and runner version (`windows-2025`) with `--locked-mode` restores in `build.yml` and `ui-smoke.yml`.
  - Excluded SHA-256-verified pinned ONNX model binaries from raw byte-substring matching in `ReleaseKit` `Sanitiser` (preventing random collisions on short build-machine usernames), and resolved test repository paths from runtime directories under `ContinuousIntegrationBuild=true`.
- **Operational logging hygiene**: enforced 1 MB `windictate.log` rotation during runtime writes and restricted text/clipboard catch-path logging to exception type and HRESULT.

### Changed in 0.3.1 / 0.3.0 (Parakeet baseline)

- Fixed extra spaces and repeated letters when WinDictate inserts text directly into Windows 11 Notepad, including when the clipboard contains formatted content. WinDictate checks the original editor again immediately before inserting.
- Added **Right Ctrl** under **Settings → Advanced → Shortcut keys** for users whose editor opens menu shortcuts on **Ctrl+Alt**. A fresh installation uses **Ctrl+Alt** and the **Glass Pill** indicator.
- **Speech engine and model**: replaced `whisper.cpp` (`Whisper.net`) + Whisper `small.en` with **Microsoft ONNX Runtime {{ONNXRUNTIME_VERSION}}** (MIT) + **NVIDIA Parakeet TDT 0.6B v2** (INT8 ONNX, CC-BY-4.0 weights, MIT `onnx-asr` conversion/preprocessor) for higher English accuracy, stronger punctuation and faster CPU latency on short dictations (no 30-second padding).
- **Multi-file model verification**: all {{MODEL_FILE_COUNT}} pinned files (`nemo128.onnx`, `encoder-model.int8.onnx`, `decoder_joint-model.int8.onnx`, `vocab.txt`) have their size and SHA-256 checked at build time and at every start.
- **Audio trimming & laptop CPU tuning**: leading and trailing silence are trimmed before recognition (preserving 200 ms padding), long recordings split cleanly at quiet pauses, and default CPU threads are capped to 2–6 for hybrid corporate laptops.
- **Deterministic transcript tidying**: strips unambiguous hesitation fillers (`um`, `uh`, `er`, `erm`), collapses immediate accidental repeated function words, fixes sentence-start capitalisation, and applies `Custom words` deterministically (exact acronym casing and optional `heard=written` replacements).

### Removed for the pilot

- **External AI cleanup**: the optional OpenAI-compatible clean-up service, its endpoint, model and API-key settings, and all network code.
- **Model download**: the program never downloads anything. One fixed model ships in the package.
- **Transcript history**: the option and the history file.
- **Model and language choice**, **keep dictations on the clipboard**, and **start with Windows**.

### Added for the pilot

- **Fixed, verified speech model**: `{{MODEL_FILE}}` in the program's `models` folder; size and SHA-256 checked at every start; a clear message and exit if it is missing or different.
- **Start-up checks**: processor (AVX, AVX2, FMA) and Microsoft Visual C++ runtime, each with a plain message.
- **Pilot-use notice** on first launch, which must be acknowledged; available again from About.
- **About window**: version, build date, source commit, model hash and check result, the disabled features, licences.
- **Clipboard always put back** after a paste. If the clipboard holds a picture, files or formatted text, the dictation is typed instead so nothing is lost. Dictated text is marked to stay out of Windows clipboard history and cloud clipboard. Text that could not be inserted is removed after 2 minutes and when WinDictate exits.
- **Paste confirmed before the clipboard is put back**: the dictation is offered with Windows' delayed rendering, and the user's clipboard comes back only after the application has read it, so a busy application never pastes the user's earlier clipboard instead. A paste that nothing reads (no text field under the cursor) keeps the dictation on the clipboard with a "check it arrived" notice.
- **AltGr no longer opens the microphone**: the Ctrl key event Windows adds to AltGr is ignored, so typing € and other AltGr characters is not Ctrl+Alt.
- **Copy last dictation** (tray menu, for 2 minutes, memory only) for a dictation that went somewhere unintended.
- **Glass pill** shows the target application name when available. The edge glow omits the name.
- **Lost microphone handling**: an unplugged or silent device ends the recording at once with a notice; its audio is discarded.
- **Audio buffers overwritten** after use.
- **`WinDictate.exe --exit`** to close a running copy cleanly (for scripts); the tray item is now called **Exit**.
- **Data in Local AppData** (`%LOCALAPPDATA%\WinDictate`), not roaming.
- **Install and uninstall scripts**, the submission package, SBOM, licences, manifest, hashes and sanitisation report.

### Build

- .NET SDK {{SDK_VERSION}} pinned; .NET runtime {{RUNTIME_VERSION}} (security release of 8 December 2026); package versions locked.
- Speech engine shipped for x64 only.
- Guard tests fail the build if network code, a cleanup endpoint, transcript history, audio files or a start-up entry come back.

### Included from WinDictate (open-source, after 0.1.3)

- Hotkey reliability: it no longer stays dead after a cancel; a watchdog handles key releases that never arrive; the keyboard hook runs on its own thread.
- Back-to-back dictation with an in-order queue; nothing is inserted while recording or while a modifier key is held.
- Text is inserted only into the window (and, where possible, field) where the dictation started; otherwise it goes to the clipboard with a notice.
- No dictation is dropped silently: undelivered text goes to the clipboard with a short notice.
- Words in brackets kept; a trailing space between dictations; quieter microphones handled; microphone choice survives docking.
- Lock and sleep cancel a recording; dictations finished before a lock are not typed after unlock.
- The quiet glass "pill" indicator (or edge glow), and the restyled Settings window.
- .NET 10 (long-term support).
