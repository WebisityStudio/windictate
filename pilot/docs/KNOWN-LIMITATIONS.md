# Known limitations

WinDictate Restricted Pilot {{VERSION}}. Known before the pilot, stated plainly so the pilot scope can account for them.

## Recognition

- **Accuracy is not guaranteed.** Speech recognition makes mistakes, most often with names, numbers, amounts, acronyms, specialist terms and strong regional accents. Every dictation must be reviewed.
- **US-English spelling tendency.** Parakeet TDT 0.6B v2 is trained primarily on US English corpora and may output US spellings (for example "organize" or "color"). **Custom words** under Settings > Advanced can fix exact acronym casing or apply `heard=written` replacements deterministically after recognition.
- **English only.** The model is English-only; other languages are not recognised.
- **Speed depends on the laptop.** Recognition uses the processor (no GPU), scaling linearly with spoken duration. Expect roughly 1 to 3 seconds for a typical sentence on a modern laptop. UAT test T-2 measures it.
- **Background noise and distance** from the microphone reduce accuracy; a headset is recommended.

## Insertion

- **Fields inside browsers and some apps cannot be told apart.** Edge, Chrome, Teams, new Outlook and other single-window apps report one control for the whole window. If the user clicks into another field of the same app before the text is ready, it goes into the new field (other windows are protected). UAT F-3.
- **Check the destination before pasting again.** A clipboard read can come from another program. If nothing reads the text within two seconds, WinDictate tries to keep it for manual paste. A change of focus or a new copy just as Windows processes Ctrl+V can still affect the result.
- **Clipboard managers that read every new clipboard content** hide the paste's own read from WinDictate; it then waits 1.5 s before putting the user's clipboard back. Windows clipboard history does not do this (dictations are marked to be left out).
- **Typing instead of pasting.** When the clipboard holds a picture, files or formatted text, the dictation is typed (so the clipboard is not lost). Typing into an area that is not a text field can trigger that application's single-key shortcuts. This is also true of the optional "Typing" mode. Always dictate with the cursor in a text field.
- **Clipboard cleanup can fail.** WinDictate tries to restore previous plain text or clear recovery text after two minutes and at normal exit. If another app keeps the clipboard busy, a transcript can remain. If Windows refuses both the new write and repeated attempts to restore the previous text, the clipboard can stay empty. Copy something else to replace it. Choosing **Copy last dictation** replaces pictures, files or formatting and cannot restore them. Automatic recovery leaves those formats alone.
- **Dictations not yet inserted when WinDictate exits are discarded.**
- **Remote sessions (Citrix, Remote Desktop) are not supported.** Insertion into remote windows is not tested, and clipboard redirection may be disabled there.
- **Administrator windows.** Windows can block input to elevated programs. Check the recovery notice before pasting.

## Hotkey and indicator

- **Hands-free cannot be switched off centrally.** It is off by default, but each user can switch it on in Settings > Advanced; there is no policy setting that prevents it.
- **Windows prompts.** A prompt on the normal desktop may leave hands-free recording active. Stop dictation before entering sensitive information. A switch to the Windows secure desktop cancels capture when detected.
- **Hands-free and other keys.** While a hands-free recording runs, other keys do what they normally do. Esc cancels the recording and also reaches the application in front, which may react to it (for example by closing a dialog).
- **Hands-free and moving to another window.** The text goes only where the dictation was started. If another window is in front when it ends, the text goes to the clipboard with a notice.

- **AltGr.** To Windows, AltGr is Ctrl+Alt: it adds a marked left-Ctrl key event to every AltGr press. WinDictate ignores that marked event, so typing AltGr characters (for example € with AltGr+4) never starts a dictation or opens the microphone. Holding the real Ctrl key together with AltGr still counts as the shortcut. This is checked by unit tests; it can only be confirmed with a physical UK or European keyboard (UAT H-5).
- **The indicator appears 0.18 s after the microphone starts delivering audio**, so brushing the keys never flashes it. Both modes require at least 300 ms of captured audio and detected speech. Hold-to-talk also checks the configured hold time (500 ms by default). Windows' own microphone icon shows from the first moment.
- **The keyboard hook can be blocked** by some security software. WinDictate then says so at start-up, and dictation is unavailable.
- **The Edge glow style does not name the target application**, or say how to stop a hands-free recording (it has no words by design). The glass pill, the default, does both.

## Platform and operations

- **Windows 11 x64 only**, on processors with AVX2 and FMA. Older processors get a clear message instead of working.
- **The Microsoft Visual C++ 2015-2022 Redistributable (x64) is required and not included.**
- **Not code-signed.** Windows SmartScreen or application control may warn about or block the unsigned program and scripts until IT signs or approves them.
- **No automatic updates.** Every fix, including .NET security updates to the bundled runtime ({{RUNTIME_VERSION}} at build time), needs a new pilot build with a new version number and new hashes.
- **No central policy settings.** Settings are per user; the pilot's fixed behaviours (no history, no cleanup, no network, fixed model) are built into the program rather than enforced by policy.
- **No accessibility announcements.** The indicator is visual (it follows high contrast and reduced-motion settings) but is not announced by screen readers.
- **Crash dumps** collected by Windows Error Reporting follow the PC's policy and could contain in-memory data from a dictation in progress (see DATA-FLOW-AND-PRIVACY.md).

## Tested where

The automated checks run on a fresh GitHub-hosted Windows Server 2025 virtual machine (same Windows code base as Windows 11 24H2) without a microphone, so recognition there is tested with synthesised speech from a file. Real microphones, real laptops, real applications, Bluetooth headsets, docking and AltGr keyboards are covered only by the UAT test plan.
