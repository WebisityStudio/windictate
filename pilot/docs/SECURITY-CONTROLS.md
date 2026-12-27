# Security controls

WinDictate Restricted Pilot {{VERSION}}, commit `{{COMMIT_SHORT}}`. Each control lists how it is enforced and how it is verified. "Unit test" means the cross-platform tests required for a release candidate. "Windows test" means the smoke tests and checks that run on a fresh Windows virtual machine in the official build. "UAT" means the manual test plan. Check the build log and CI report for this commit. A skipped check provides no evidence.

## 1. No network access

| Control | Enforcement | Verification |
|---|---|---|
| No network code in the program | AI cleanup and model download removed; no HTTP, socket or web client code | Unit test `PilotGuardTests.NoNetworkCode` scans the source; Windows test `TheProgram_ReferencesNoNetworkingCode` inspects the compiled `WinDictate.dll` (no reference to `System.Net.Http`, sockets or the speech library's model downloader) |
| No endpoint or key can be configured | Settings have no endpoint, URL or key fields; unknown settings from other builds are dropped | Unit tests `NoRemoteCleanupEndpointOrKeys`, `NoWebAddresses_ExceptXamlAndManifestSchemas`, `SettingsFromAnotherBuild_DropCleanupAndHistory_WhenSaved` |
| No connection attempts at run time | — | Official build: the packaged program starts, verifies and loads the model, idles and exits, with Windows Filtering Platform connection auditing on; any connection event fails the build. UAT N-1 |
| Works offline from first run | The model ships in the package and is never downloaded | Official build: offline transcription test with the bundled model. UAT T-4 |

## 2. Fixed, verified model

| Control | Enforcement | Verification |
|---|---|---|
| Only the approved model is loaded | Size and SHA-256 generated from `pilot/model.json` into the compiled program (`{{MODEL_SHA256}}`); small files loaded directly from verified memory bytes, encoder verified under an open `FileShare.Read` handle + canonical path; reload path uses the same verified loader | Unit tests `PilotModelTests.*`, `TranscriberTests.*`; UAT M-1, M-2 |
| Missing or altered model fails clearly | The program shows the reason and exits | Unit test `ModelFailingItsCheck_IsReportedOnce_AndNothingIsInserted`; UAT M-1, M-2 |
| Model provenance recorded | `pilot/model.json`: repository, pinned revision, size, SHA-256, licence | Release tool verifies the file against it; `04-Compliance/MODEL-SOURCE-LICENCE-AND-HASH.md` |

## 3. No retention of dictated content

| Control | Enforcement | Verification |
|---|---|---|
| No transcript history | Feature, setting and file removed | Unit test `NoTranscriptHistory`; `NothingDictated_IsWrittenToDisk_NorToTheLog` |
| No audio files | Audio only in memory; no file-writing code outside settings and log | Unit tests `NoAudioFiles`, `FilesAreWrittenOnlyForSettingsAndTheLog`; official build lists new files after a run |
| Audio buffers overwritten | Buffers zeroed after recognition or discard | Unit tests `Audio_IsOverwritten_OnceItHasBeenTranscribed`, `…WhenADictationIsCancelled`, `MicrophoneUnplugged_…` |
| No dictated text in logs | Only counts, durations, types and codes are logged | Unit test `NothingDictated_IsWrittenToDisk_NorToTheLog`; UAT L-1 |
| Limit clipboard retention | Attempt restoration after paste and cleanup after two minutes or at normal exit. Request exclusion from history and cloud sync | Unit tests in `TextInserterTests` and `DictationControllerTests`; Windows tests `Clipboard_RoundTripsWithPrivacyMarkers_OnImmediateAndDelayedWrites` (marker names and values) and `TextWaitingOnTheClipboard_…`; UAT C-1 to C-5 |
| Preserve existing content during normal delivery | Restore plain text when possible. Type when the clipboard contains other formats. Require an explicit copy to replace them | Unit tests `BlockedTypingPreservesAllFormats`, `AutomaticRecoveryLeavesAPictureAlone_ExplicitCopyStillExpires`; Windows test `APictureOnTheClipboard_SurvivesADictation`; UAT C-2 |
| Reduce wrong pastes | Recheck focus and ownership before sending. A delayed read or busy clipboard can prevent confirmation. Check the destination before manual recovery | Unit tests `TheUsersClipboard_ComesBackOnlyAfterThePasteHasTakenTheText`, `APasteThatNothingReads_…`; Windows tests `PastingAcrossProcesses_ReachesTheOwnedEditorAndRestoresTheClipboard` (owned editor) and `PastingWhereThereIsNoTextField_…`; UAT C-6, C-8 |
| Protect a newer copy | Conditional writes check the clipboard sequence or owner while open. A simultaneous copy can still race keystroke dispatch | Unit tests `SomethingCopiedBeforeThePasteReadTheText_IsLeftAlone`, `SomethingCopiedJustAsADictationIsPasted_…`; Windows test `SomethingCopiedDuringAPaste_IsNeverOverwritten` |

## 4. Text goes only where it was dictated

| Control | Enforcement | Verification |
|---|---|---|
| Target recorded at hotkey-down | Foreground window and focused control | Unit and Windows tests `ADictationStartedInOneWindow_IsNotInsertedIntoAnother` |
| Verified before inserting | After a detected focus change, automatic delivery stops. The notice offers recovery when possible | Unit tests `FocusMovedToAnotherWindow_…`, `FocusMovedToAnotherField_…`; UAT F-1, F-2 |
| Target shown while recording | The glass pill shows the application name when available. Neither style shows the window title | Windows test `ThePill_NamesTheTargetApplication`; UAT I-2 |
| Lock, sleep, secure desktop | A desktop switch or failed input desktop check cancels the recording in both modes. Finished jobs wait for the normal desktop and use recovery after an interruption | Unit tests `HandsFree_DesktopSwitchDiscardsAudioEvenAfterImmediateReturn`, `DesktopInterrupted_…` and `WorkstationLockedAfterADictation_…`. UAT S-1 to S-4 include real desktop changes |
| No blind typing during key presses | Insertion waits until no modifier key is held (then the clipboard after 4 s) | Unit tests `NothingIsInserted_WhileModifierKeysAreHeld`, `ModifiersHeldTooLong_…` |

## 5. Recording only when the user starts it

| Control | Enforcement | Verification |
|---|---|---|
| Push-to-talk by default | Recording starts when the shortcut goes down and stops when it is released; there is no background mode | Unit tests (`HotkeyMonitorTests`, controller tests); UAT H-1 |
| Hands-free is opt-in | Off unless the user switches it on (Settings > Advanced). A tap then records without the keys being held, until the shortcut is pressed again. It can never start by itself. It ends at the 5-minute limit, on lock, sleep, a lost microphone, Esc, or when WinDictate is paused or closed | Unit tests `HandsFree_…` in `HotkeyMonitorTests` and `DictationControllerTests`; UAT H-7 to H-9 |
| Hands-free is always visible | The chosen indicator stays on screen for as long as the microphone is on, also during silence. The glass pill (default) also shows "Ctrl+Alt to stop"; the Edge glow has no words. Both show "Stops in 30 seconds" before the limit | Unit tests `HandsFree_SaysHowToStop_…`, `HandsFree_WarnsBeforeTheTimeLimit`; Windows tests `HandsFree_ThePillSaysHowToStop`, `HandsFree_TheGlowStaysLit_WithoutThePill`; UAT H-7 |
| Missed key release cannot keep the microphone open | Hold-to-talk: a watchdog ends the session within about 0.2 s when the keys are no longer held. Hands-free: the watchdog also notices the shortcut being pressed to stop if the hook missed it | `HotkeyWatchdogTests`; UAT S-2 |
| Lost microphone ends the recording | Device stop or 2 s without audio ends the session; audio discarded; notice shown | Unit test `MicrophoneUnplugged_…`; UAT D-1 |
| Cancel route | Esc (or any other key) before letting go; hands-free: Esc | Unit tests; UAT H-2 |
| AltGr never opens the microphone | AltGr's added Ctrl event is ignored, so typing € and other AltGr characters is not Ctrl+Alt | Unit tests `TypingWithAltGr_NeverStartsADictation`, `RealCtrl_WithAltGr_StillCounts`; UAT H-5 |
| Hotkey failure is reported | A message if the keyboard hook cannot be installed; tray shows "Shortcut unavailable" | Code review; UAT H-4 |
| Indicator | Shows while the microphone captures; disappears when it stops | Unit and Windows tests; UAT I-1 |

## 6. Least privilege and footprint

- Runs as the signed-in user (`asInvoker` manifest); no elevation, service, driver, scheduled task or firewall rule.
- No start-up entry; no registry writes (it reads only the Windows light/dark setting).
- The keyboard hook is passive: it never blocks, changes or records keystrokes, and it ignores injected input.
- Single instance per session; `--exit` for clean shutdown in scripts.

## 7. Build and supply chain

| Control | Detail |
|---|---|
| Pinned toolchain | .NET SDK {{SDK_VERSION}} (`global.json`, roll-forward disabled); .NET runtime {{RUNTIME_VERSION}}. Check it against Microsoft's current .NET 10 security release before every build |
| Locked dependencies | `NuGet.config` package source mapping, `Directory.Packages.props` central versions, `packages.lock.json` for every project (including `ReleaseKit`); restore in locked mode |
| Minimal dependencies | The Microsoft speech engine is the only package shipped, and every bundled library outside WinDictate's own code comes from Microsoft; the microphone is read through Windows' own `winmm.dll`; native speech engine for x64 only; first-party Win32 P/Invokes restricted to `System32`; the release tool uses no packages |
| Deterministic, symbol-free build | No PDBs or build-machine paths in the output |
| SBOM | CycloneDX 1.5 (`04-Compliance/SBOM.cdx.json`) and CSV; every shipped file mapped to a component |
| Hashes | SHA-256 of every file (`05-Release/SHA256SUMS.txt`) and of the ZIP |
| Sanitisation | Automated scan of every file and of the source snapshot; report in `05-Release/SANITISATION-REPORT.md` |
| Official build | Fresh GitHub-hosted Windows virtual machine; build log, test results and Microsoft Defender scan kept as run artefacts, with a signed build-provenance attestation |

## 8. Not provided (see KNOWN-LIMITATIONS.md)

The program and scripts are not code-signed. There is no centrally managed policy file (so hands-free cannot be switched off centrally), and no automatic updates. Security updates to the bundled .NET runtime need a new pilot build.
