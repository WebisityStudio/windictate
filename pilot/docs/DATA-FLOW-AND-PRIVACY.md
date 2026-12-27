# Data flow and privacy

WinDictate Restricted Pilot {{VERSION}}. Everything below happens on the user's PC; nothing is sent anywhere.

## Summary

| Data | Where it exists | How long | Written to disk |
|---|---|---|---|
| Microphone audio | Process memory | While the shortcut is held (or, with the optional hands-free setting, until it is pressed again), until recognition ends; then overwritten | Never |
| Transcript | Process memory; the target application | Until inserted; the last one stays in memory for 2 minutes for "Copy last dictation" | Never by WinDictate (the user saves it in the target application) |
| Clipboard | Windows clipboard | During paste or recovery. Cleanup attempted after two minutes and at exit | WinDictate requests exclusion from history and cloud sync. Other programs can still read the clipboard |
| Settings | `%LOCALAPPDATA%\WinDictate\settings.json` | Until explicitly removed | Yes: preferences only, no dictated content |
| Log | `%LOCALAPPDATA%\WinDictate\windictate.log` | Rotated at 1 MB, one older copy kept | Yes: operational events only |
| Speech model | Program folder | Until uninstalled | Yes: read-only, shipped in the package |

## Microphone data

- The microphone is opened when the shortcut is pressed and closed when it is released, cancelled, interrupted or ends at 5 minutes. WinDictate never listens in the background.
- **Hands-free** (Settings > Advanced, off by default): a tap of the shortcut opens the microphone, and it stays open until the shortcut is pressed again, for at most 5 minutes. While it is on, speech near the PC is recorded in memory although no key is held, so the indicator stays on screen for the whole time. Esc, locking the PC, sleep and pausing WinDictate also close the microphone. In either recording mode a detected desktop switch or inability to confirm the input desktop cancels capture and discards the interrupted audio. Only a fresh shortcut restarts recording.
- Audio is captured as 16 kHz mono 16-bit samples into a memory stream, in 30 ms buffers.
- Each audio buffer WinDictate owns is overwritten with zeros once it is no longer needed: after recognition, or as soon as a recording is discarded. Both modes discard recordings with less than 300 ms of captured audio, no detected speech, a cancellation or a lost microphone. Hold-to-talk also ignores holds shorter than the configured threshold (500 ms by default). The buffers Windows fills from the microphone are overwritten too. Buffers inside the speech engine are released to the .NET garbage collector, which frees but does not wipe them.
- The level shown by the indicator and the Settings microphone test is a loudness number only. The Settings test listens for up to 6 seconds, keeps nothing and transcribes nothing.
- No audio is ever written to a file. The source has no file-writing code outside settings and the log, and a guard test fails the build if any appears.

## Transcript lifecycle

1. Produced in memory by the speech engine; non-speech annotations such as `[BLANK_AUDIO]` are removed.
2. Inserted into the target application by paste or keystrokes.
3. Kept in memory for 2 minutes, so the user can use **Copy last dictation** if the text went nowhere (for example the cursor was not in a text field). Then forgotten.
4. Never logged, never saved by WinDictate, never sent anywhere.

Dictations still in the queue when WinDictate exits are discarded.

## Clipboard lifecycle

| Situation | What happens |
|---|---|
| Paste (default) | WinDictate offers the transcript using delayed rendering. Before sending Ctrl+V it checks the window, input readiness and clipboard ownership. A read triggers an attempt to restore the previous plain text after a short delay. A read alone cannot prove insertion |
| Paste that nothing reads within 2 s | The notice asks the user to check before pasting. The transcript is retained for recovery if WinDictate still owns the clipboard |
| Clipboard holds pictures, files or formatted text | WinDictate tries typing. If delivery fails, automatic recovery leaves these formats in place. Choosing **Copy last dictation** replaces them and cannot restore them |
| Clipboard cannot be read | WinDictate tries typing. If it still cannot read the clipboard after failed delivery, it offers **Copy last dictation** for two minutes |
| Another program reads the clipboard before the paste (for example a clipboard manager) | The paste's own read cannot be seen; the previous content is put back after 1.5 s |
| Another program replaces the offer | WinDictate checks ownership before sending and restoring. If it detects a change before confirmation, check the destination and use **Copy last dictation** within two minutes if needed. Windows cannot make checking and sending one indivisible operation |
| Type mode (setting) | The clipboard is never used, unless insertion fails |
| Insertion fails (changed focus, held keys, blocked input or workstation lock) | When the clipboard is empty or contains only plain text, WinDictate tries to keep the text there for manual paste. For 30 seconds it protects that copy from subsequent pastes. After two minutes from retention or the recovery notice, whichever is later, it tries up to three times to restore previous plain text or clear the clipboard. A changed clipboard is left alone |
| Recovery or cleanup write fails | WinDictate checks that the privacy formats are available before clearing the clipboard. If publication fails it tries to restore the previous plain text while it holds the clipboard. If restoration also fails, it retries the original only while the clipboard sequence still matches. Persistent failure can leave the clipboard empty |
| A reader locks an unfinished offer | WinDictate keeps the owner window alive and retries restoring the original plain text while it still owns the clipboard. A later dictation can use typing while restoration is pending. Check the destination before using **Copy last dictation** |
| WinDictate exits | During normal exit it tries to clean up retained text. If another application holds the clipboard, or WinDictate crashes, the text can remain |
| Every clipboard write | Marked with `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0` and `CanUploadToCloudClipboard = 0` to request exclusion from Windows history and cloud sync. Clipboard managers can ignore these markers |

The previous plain text can remain in memory through the recovery period and cleanup retries. After a failed cleanup, recovery state can remain until replaced, cleared or the app exits. WinDictate does not log the contents.

## Settings

`settings.json` holds the shortcut, quick-tap threshold, hands-free choice, insertion method, indicator style, trailing-space choice, microphone name and index, custom words, recording limit, sensitivity values, and the version of the pilot notice acknowledged. **Custom words** are entered by the user to fix capitalisation of acronyms or apply `heard=written` replacements deterministically after recognition; ask pilot users not to enter client names there. Settings from other builds of WinDictate (for example a cleanup endpoint or API key) are ignored and removed on the next save.

## Model storage

`<program folder>\models\` ({{MODEL_FILE_COUNT}} pinned files, {{MODEL_SIZE}} bytes total; encoder `{{MODEL_FILE}}` SHA-256 `{{MODEL_SHA256}}`; full list in `04-Compliance/MODEL-SOURCE-LICENCE-AND-HASH.md`). Read-only, checked at every start, never downloaded or replaced by the program, never trained or updated with user data.

## Logs

`windictate.log` records versions, start and exit, the model check result, the keyboard hook's state, microphone problems, the duration and word count of each dictation, how it was inserted (paste or type), and error types and codes with stack traces. It never records audio, transcripts, clipboard contents, text sent to other applications, window titles or document names. A unit test dictates distinctive words and fails if they appear in the log or anywhere in the data folder.

## Crash dumps

WinDictate creates no crash dumps. .NET writes one only when the `DOTNET_DbgEnableMiniDump` environment variable is set. Windows Error Reporting (WER) may collect a dump of any crashing process according to the PC's WER policy, and such a dump could contain whatever was in memory at the time, including audio or text of a dictation in progress. Organisations that restrict WER for other applications should apply the same policy to `WinDictate.exe`.

## Network behaviour

None. The program has no network code: no update check, telemetry, licence check, model download or cleanup service. Unit tests on the source and Windows tests on the compiled program check for networking code. The official build runs the packaged program with Windows' connection auditing on and fails if any connection attempt is recorded. The .NET runtime bundled with the program includes network libraries (as every .NET application does), but WinDictate never calls them.

## Absence of transcript history and audio files

There is no history feature, setting or file in this build. The guard tests fail the build if `transcription-history`, a history setting, or any audio-file writing appears in the source.

## Windows' own records

Windows itself may note that WinDictate used the microphone (Settings > Privacy & security > Microphone > recent activity) and that it ran. These contain no dictated content.
