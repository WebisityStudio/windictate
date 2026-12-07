| Check ID | Check | Result | Evidence | Notes |
|---|---|---|---|---|
| BUILD | Published package and installed files | Pass | [build-hashes.csv](build-hashes.csv) | Tool measured the sealed ZIP and every installed program file. |
| STARTUP | App launch, shortcut hook and verified model | Pass | [startup-observation.json](startup-observation.json) | Tool found release startup, verified-model and installed Ctrl+Alt hook markers in this session. |
| V-06 | Live microphone | Pass | [microphone-test.json](microphone-test.json) | Operator saw microphone response. Live Notepad transcript was also reported by the operator. |
| V-08 | Physical Ctrl+Alt shortcut | Pass | [operator-observations.json](operator-observations.json) | Operator used the instructed physical shortcut and reported insertion. Scoped timing helper observed Ctrl+Alt release and a 61-character edit. See timing-observations.csv and accuracy.csv. |
| V-09 | Windows 11 Notepad | Not tested | [timing-trials.csv](timing-trials.csv) | Basic insertion in Paste and Type settings passed. The complete requested Windows 11 suite is unfinished: read-only and busy Notepad were not exercised. |
| V-12 | Clipboard handling | Not tested | [text-limit-result.json](text-limit-result.json) | Clipboard marker preservation and full-text recovery observed. Native paste/restore, rich formats, expiry and history visibility were not fully tested. |
| V-14 | Listening TCP/UDP endpoints | Pass | [monitor-coverage.json](monitor-coverage.json) | No TCP/UDP endpoints observed in app-present polls; 1,626 protocol rows report none, 44 absent-process rows, no query errors. Polling can miss transient endpoints. |
| V-16 | Network throughout every step | Pass | [network-counts-per-step.csv](network-counts-per-step.csv) | Zero matching WinDictate Security events during the monitored startup-to-exit session. Positive control passed; no collector gap reported. Observed interval only. |
| V-24 | Audio and history files | Not tested | [file-activity-summary.json](file-activity-summary.json) | No changed audio-extension candidates; one pre-existing history-name/TSV candidate outside app data changed without process attribution. Snapshots cannot prove absence of all recording/history files. |
| V-31 | Standard-account test | Not tested | [environment.json](environment.json) | The account belongs to local Administrators. WinDictate was launched without elevation. A standard-user account was unavailable in this session. |
| NET-CTRL | Network positive control | Pass | [network-control.json](network-control.json) | Tool matched curl.exe PID and Security event 5156. |
| MIC-TEST | Settings microphone test | Pass | [microphone-test.json](microphone-test.json) | Operator saw the level indicator respond while speaking. |
| H-1 | Basic physical dictation | Not tested | [operator-observations.json](operator-observations.json) | Physical Ctrl+Alt produced the scripted text with a trailing space in Notepad. Operator confirmed the Glass pill remained visible and named Notepad. Individual transition icons were not separately observed. |
| H-2 | Cancel | Pass | [operator-observations.json](operator-observations.json) | Operator confirmed Esc cancelled the physical shortcut and inserted nothing. See file-check-H-2.json. |
| H-3 | Quick tap | Pass | [operator-observations.json](operator-observations.json) | Operator saw no indicator and no text after a brief Ctrl+Alt tap. Saved fixtures unchanged. |
| H-4 | Shortcut available at every start | Pass | [windictate-cleaned.log](windictate-cleaned.log) | Both initial start and disconnected restart logged Ctrl+Alt hook ready; successful dictation followed each start. |
| H-5 | AltGr in Word | Not tested | [operator-observations.json](operator-observations.json) | The specified Word application was not detected. Keyboard layout alone does not demonstrate physical AltGr behaviour. See environment.json and app-availability.json. |
| H-6 | Shortcut clash | Not tested | — | Not performed before the operator ended the live session. |
| I-1 | Indicator throughout recording | Not tested | [operator-observations.json](operator-observations.json) | Operator confirmed the Glass pill stayed visible during the 14.009-second utterance and displayed Notepad. Disappearance was not separately reported. |
| I-2 | Target application name | Not tested | [operator-observations.json](operator-observations.json) | Notepad label observed; the full named-application comparison was not done. |
| I-3 | Edge glow preview and dictation | Not tested | [clipboard-glow-observation.json](clipboard-glow-observation.json) | Edge glow was observed during dictation, but the complete procedure includes the Preview button, which was not separately confirmed. See GLOW-LIVE. |
| I-4 | Appearance and motion settings | Not tested | — | Not performed before the operator ended the live session. |
| T-1 | Names, numbers and amounts | Pass | [operator-observations.json](operator-observations.json) | Operator saved the UAT invoice script in N02. Tool comparison matched 23/23 words; one trailing space, no doubled spaces; first edit 576.7 ms after final modifier release. See accuracy.csv and timing-observations.csv. |
| T-2 | Latency for scripted speech | Pass | [operator-observations.json](operator-observations.json) | N03 had 28/28 reference words; 14.009 seconds held; 760.5 ms from release to first observed edit. |
| T-3 | Back-to-back dictations | Pass | [operator-observations.json](operator-observations.json) | Two separate physical releases and insertions observed, 205.5 and 229.1 ms. Operator reported both sentences appeared in order. Saved text matched all 14 reference words across both dictations. |
| T-4 | Disconnected restart and microphone dictation | Pass | [operator-observations.json](operator-observations.json) | Operator reported offline restart and automatic insertion. Process restart, model load and dictation were between disconnected adapter samples; all reference words matched; release-to-edit 432.1 ms; zero attributed network events; connection restored. See offline-result.json. |
| T-5 | Long dictation and over-90-second extension | Fail | [operator-observations.json](operator-observations.json) | Duration objective met: 104.741 s physical hold. App retained 217 words for clipboard recovery; operator used Ctrl+V. Automatic delivery was not observed in this setup-affected run. See long-trial-note.json. |
| D-1 | Disconnect a headset | Not tested | [microphone-environment.json](microphone-environment.json) | A removable USB/Bluetooth microphone was not established; no disconnect test performed. |
| D-2 | Undock and redock | Not tested | [operator-observations.json](operator-observations.json) | No dock was established for this desktop session. See environment.json and app-availability.json. |
| D-3 | All microphones disabled | Not tested | [session-closure.json](session-closure.json) | Input devices were not disabled; operator ended testing before this procedure. |
| S-1 | Lock and unlock | Not tested | — | Not performed before the operator ended the live session. |
| S-2 | Secure desktop while holding shortcut | Not tested | — | Not performed before the operator ended the live session. |
| S-3 | Sleep and resume | Not tested | — | Not performed before the operator ended the live session. |
| A-1 | Classic Outlook | Not tested | [operator-observations.json](operator-observations.json) | Classic Outlook was not found in the checked paths or registrations. See environment.json and app-availability.json. |
| A-2 | New Outlook | Not tested | [operator-observations.json](operator-observations.json) | New Outlook was not registered for the current user. See environment.json and app-availability.json. |
| A-3 | Word | Not tested | [operator-observations.json](operator-observations.json) | Word was not found in the checked paths or registrations. See environment.json and app-availability.json. |
| A-4 | Teams | Not tested | [operator-observations.json](operator-observations.json) | Teams was not found in the checked current-user installations. See environment.json and app-availability.json. |
| A-5 | Browser form | Pass | [operator-observations.json](operator-observations.json) | Confirmed local page in Microsoft Edge. Operator pasted exact resulting text and instrument output: original first, changed first, 4.29 s hold, 277 ms release-to-input. All six reference words match ignoring case and punctuation. See browser-dictations.json. |
| A-6 | Other permitted application | Not tested | — | Not performed before the operator ended the live session. |
| C-1 | Restore plain clipboard | Not tested | [operator-observations.json](operator-observations.json) | Word unavailable. Notepad marker preservation passed using typing fallback in Paste mode. A native delayed-rendering paste and restore is still untested. |
| C-2 | Preserve rich clipboard | Not tested | — | Not performed before the operator ended the live session. |
| C-3 | Failed insertion recovery | Not tested | — | Not performed before the operator ended the live session. |
| C-4 | Recovery expiry | Not tested | — | Not performed before the operator ended the live session. |
| C-5 | Clipboard history | Not tested | — | Not performed before the operator ended the live session. |
| C-6 | No editable target | Not tested | — | Not performed before the operator ended the live session. |
| C-7 | Copy last dictation | Not tested | [text-limit-result.json](text-limit-result.json) | Copy-last functionality demonstrated, including full recovery after truncation. Word destination and two-minute menu expiry not tested. |
| C-8 | Busy Word document | Not tested | [operator-observations.json](operator-observations.json) | The specified Word installation was not detected; browser or Notepad tests do not substitute for busy Word. See environment.json and app-availability.json. |
| F-1 | Switch window | Not tested | — | Not performed before the operator ended the live session. |
| F-2 | Switch field in a draft | Not tested | [operator-observations.json](operator-observations.json) | The specified classic Outlook client was not detected. See environment.json and app-availability.json. |
| F-3 | Switch browser fields | Pass | [browser-field-switch-result.json](browser-field-switch-result.json) | Observation procedure completed: second field received text without warning, as documented. This is not protection against accidental field changes. |
| L-1 | No dictated words in current log | Pass | [log-check.json](log-check.json) | The distinctive spoken word apricot and full distinctive phrase are absent from the original current-session app log. Cleaned app-only extract supplied; this is a scoped check. |
| L-2 | App data folder contents | Pass | [final-footprint.json](final-footprint.json) | Final app-data folder contains only settings.json and windictate.log; no other files or subdirectories. |
| L-3 | Search for audio or history files | Not tested | [file-activity-summary.json](file-activity-summary.json) | Before/after metadata comparison completed; no changed audio-extension candidates. One existing history-name/TSV candidate elsewhere changed; writer unknown. Full no-persistence assertion unverified. |
| NP-10 | Ten or more Notepad dictations | Pass | [timing-trials.csv](timing-trials.csv) | Thirteen identified Notepad dictation attempts, including two repeats and one manually recovered long attempt; additional unassigned raw observations excluded. |
| NP-P | Modern Notepad Paste mode | Pass | [operator-observations.json](operator-observations.json) | Initial Paste mode, modern Notepad. N01 saved 11/11 reference words, one trailing space, no doubled spaces. See notepad-first-observation.json. |
| NP-T | Modern Notepad Type mode | Pass | [operator-observations.json](operator-observations.json) | The operator saw one insertion. Type mode verified in settings; N06 had two word substitutions, with first edit after 391.0 ms. Delivery passed; recognition differences remain in accuracy-errors.csv. |
| NP-RO | Read-only document | Not tested | — | Not performed before the operator ended the live session. |
| NP-B | Busy Notepad | Not tested | — | Not performed before the operator ended the live session. |
| OI-01 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| OI-02 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| OI-03 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| OI-08 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| OI-12 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| OI-21 | Review open item | Not tested | — | Definition unavailable in supplied material. No mapping assumed. |
| GLOW-LIVE | Edge glow during live dictation | Pass | [clipboard-glow-observation.json](clipboard-glow-observation.json) | Operator saw Edge glow during dictation; setting independently verified. |
| COPY-LAST | Copy-last recovery portion | Pass | [text-limit-result.json](text-limit-result.json) | Operator selected tray Copy last dictation; saved browser recovery field contains all nine words and one trailing space. Expiry excluded. |
| BROWSER-LIMIT | Short browser field and recovery | Pass | [text-limit-result.json](text-limit-result.json) | 15-character box retained “The orange kite”; full 54-character text recovered. Operator saw no warning. Observation/recovery passed; warning detection was not demonstrated. |
| BROWSER-READONLY | Read-only browser box | Not tested | [step-times.csv](step-times.csv) | A page was prepared, but discussion and field-switch retries occurred during this label; no read-only outcome was collected. |
| LONG-90 | Longer than 90 seconds | Pass | [long-trial-note.json](long-trial-note.json) | 104.741-second physical hold measured. Text was manually recovered; automatic delivery is not included in this duration-only pass. |
| EXIT | Clean exit | Pass | [final-footprint.json](final-footprint.json) | App logged shutdown at 20:32:57 UTC; subsequent process sample and final check found no WinDictate process. Exit used --exit rather than tray click. |
| RESTORE | Restore temporary changes | Pass | [session-closure.json](session-closure.json) | Original audit policy and settings-file hash restored; physical networking/default route present. Collectors stopped. |
| RELEASE-ORDER | Modifier-release compatibility | Not tested | [release-order-observation.json](release-order-observation.json) | Operator reported Alt-first release causes a Notepad focus warning. Individual release order and focused control were not captured; controlled comparison not completed. |
| INS-1 | Package integrity | Pass | [build-check.json](build-check.json) | Original ZIP and all 263 installed files matched; no reinstall needed. |
| INS-2 | Fresh installation | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| INS-3 | First-run notice | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| INS-4 | Microphone permission off/on | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| INS-5 | Complete About panel check | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| M-1 | Missing model | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| M-2 | Altered model | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| U-1 | Unsupported processor | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| U-2 | Missing runtime | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| X-2 | Uninstall | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| X-3 | Reinstall | Not tested | [session-closure.json](session-closure.json) | Not exercised in this session; existing installation and release were preserved. |
| N-1 | Network observation | Pass | [monitor-coverage.json](monitor-coverage.json) | Measured by Windows connection auditing and endpoint polls instead of Resource Monitor; no app network events/endpoints observed. |
| X-1 | Tray exit procedure | Not tested | [final-footprint.json](final-footprint.json) | Process exit verified using --exit; the specified tray-click/icon-disappearance procedure was not separately observed. |

## Completed development test session — 7 December 2026

WinDictate 0.3.1 was tested on physical hardware with the operator's live speech. Core dictation, physical Ctrl+Alt, modern Notepad, Edge, offline restart, cancel, clipboard preservation through typing fallback, and full-text recovery were exercised. This is a completed record of a deliberately limited session, not a completed full UAT plan or deployment approval. The operator ended further testing after the short-field recovery check. All outstanding checks are explicitly marked **Not tested**; a partially completed suite is not promoted to a full pass.

The original [source commit](https://github.com/WebisityStudio/windictate/tree/982236edaecee84825205e77fb7e78035ec09c01) is `982236edaecee84825205e77fb7e78035ec09c01`, from [build run 46187422092](https://github.com/WebisityStudio/windictate/actions/runs/46187422092). The unchanged submission ZIP is `WinDictate-Restricted-Pilot-0.3.1-Submission.zip`, SHA-256 `34734b58a1cd19be11081739da45c598f54ae7412c4922d8be887607c7fd46a5`. It is not duplicated in this small manual-test supplement. The separate earlier technical evidence pack retains the compiled ZIP and exact source snapshot.

## Test environment and build

Windows 11 Home 26H2, build 26300.9974; Notepad 11.2609.11.0; Microsoft Edge. Dell Inspiron 3881 desktop, Intel Core i5-10400 at 2.90 GHz, 12 logical processors and 15.7 GiB usable RAM. Microsoft Defender Antivirus was registered with Windows Security Center. Word, classic/new Outlook and Teams were not found in the checked installations/registrations; their tests are not replaced with browser results.

The account belongs to local Administrators; WinDictate ran without elevation. This does not substitute for a separate standard-user-account test. No domain/Entra join or Windows device-management registration was reported. Ownership remains unconfirmed. No account, organisation, domain or device identifiers are included. The system-default microphone responded to speech and correlated with onboard audio, but the attached physical microphone type was not established.

Tool hashes matched all **263 installed files**, including the **four packaged model assets**, to the supplied release manifest; no unexpected installed program files were counted. Startup and offline restart both logged the pinned 0.3.1 build and verified bundled Parakeet model. Source, model, dependencies and package were unchanged.

## Methods and coverage

Operator observations (physical keys, speech, visible warnings and tray commands) are distinguished from tool measurements (hashes, saved text, process samples, editor-length changes and browser-saved input events). No audio or screen recording was made. Times are UTC, which was also the PC's local time on the session date. Step boundaries in [step-times.csv](step-times.csv) are coordinator intervals and can include instructions or discussion, not only the action itself.

Redaction note: on 7 December 2026, after the session, two personal details that are not test results were removed from this report and from environment.json: a place name and one account-configuration detail. No measurement, result or other record changed, and SHA256SUMS.txt was regenerated.

The approved elevated collector enabled Filtering Platform Connection success/failure auditing, passed a PID-correlated curl-to-example.com event 5156 control, and collected app events from **19:23:13 to 20:33:03 UTC**, before the initial app launch and after shutdown. It polled record-ID ranges, independently retained matching rows, and checked for overwritten-cursor gaps; no gap was reported. The original Security log remained circular and its retention policy was not changed. **Zero matching WinDictate events** were observed for 5154/5155/5156/5157. This does not guarantee every possible runtime behaviour, cover unrelated helper processes, or demonstrate that network calls are impossible. See [monitor coverage](monitor-coverage.json), [positive control](network-control.json), [per-step counts](network-counts-per-step.csv) and [final audit state](network-final.json).

TCP/UDP polling produced 1,626 app-present protocol rows with no endpoint, 44 absent-process rows and no query errors. Median poll spacing was 5.008 s; the maximum was 7.242 s. Transient endpoints between polls can be missed. Memory sampling produced 16,297 app-present samples, nominally every 250 ms (maximum timestamp gap 2.877 s), plus 872 absent-process samples. Adapter sampling corroborated offline disconnection and reconnection; it does not prove the absence of every conceivable communications channel.

Files were checked using before/after metadata snapshots, not Process Monitor. The baseline counted 1,231,830 files and the final snapshot 1,230,858; 1,742 reparse points were skipped and no unreadable entries were reported. No changed audio-extension candidate was found. One pre-existing history-name/TSV candidate outside the app-data scope changed, with no process attribution. The install scope had no metadata differences. App data contained only settings.json and windictate.log; the original settings bytes were restored. These non-atomic snapshots can miss temporary files, other formats and skipped paths, and cannot prove no retention anywhere. See [file activity summary](file-activity-summary.json). Private keyed metadata databases are excluded.

## Dictation results and timings

[timing-trials.csv](timing-trials.csv) identifies thirteen Notepad dictation attempts plus browser checks. [timing-observations.csv](timing-observations.csv) preserves all scoped helper observations, including extras and target losses; [timing-disposition.json](timing-disposition.json) identifies records not assigned to a planned trial. Notepad timing starts when **both** Ctrl and Alt have been released and ends at the first observed editor-length change. The app may end capture on the first release, so this is not identical to first-key-release latency or full rendering time. Polling was nominally 20 ms while the designated editor was recognised. A same-poll zero in an unassigned PAUSED record is not zero processing time.

| Trial | Observed delivery | Release-to-first-edit | Accuracy evidence |
|---|---|---|---|
| N01 quarterly report | Automatic | 308.8 ms | 11/11 reference words |
| N02 names, numbers and amount | Automatic | 576.7 ms | 23/23 reference words |
| N06 Type mode | Automatic, once | 391.0 ms | 2 substitutions out of 11 words |
| N04/N05 back to back | Automatic, in order | 205.5 / 229.1 ms | 7/7 words each |
| N10 free speech, 73.118 s hold | Automatic | 4,890.0 ms | Unscored: operator spoke in their own words |
| N10 retry, 104.741 s hold | Manual Ctrl+V recovery | Not measured | 36 printed-reference edits / 235 words, including spoken deviations |
| N03 blue folder, 14.009 s hold | Automatic | 760.5 ms | 28/28 words; extracted suffix has two trailing spaces |
| N09 repeated distinctive phrase | Two observed insertions | 288.6 / 246.8 ms | Standalone accuracy unscored after other document edits |
| Clipboard preservation, Paste setting | Automatic typing fallback | 473.6 ms | 6/6 words; previous clipboard marker preserved |
| Disconnected restart | Automatic | 432.1 ms | 9/9 words |
| Initial Copy last dictation | Automatic then recovery reported | 329.3 ms | No net saved-file delta for scoring |
| Edge first box | Automatic, operator confirmed | 277 ms, page reading supplied by operator | 6/6 reported words |
| Edge 15-character limit | Truncated; full text recovered | Not measured | Recovery field has 9/9 words and one trailing space |

Word error rate uses lowercase word tokens and ignores punctuation: (substitutions + deletions + insertions) / reference words. [accuracy.csv](accuracy.csv), [accuracy-errors.csv](accuracy-errors.csv), [dictation-scripts.csv](dictation-scripts.csv) and [saved-scripted-text.csv](saved-scripted-text.csv) retain the comparisons and every scored edit. N06 changed “three” to “green” and “squares” to “square” (18.18%). The long retry's 15.32% is a printed-reference difference score, **not a measured pure recognition error rate**: the operator spoke a correction involving “leaflet” and “left”, and no recording establishes every spoken word. That transcription is fictional and manually reviewed for sharing. Free speech remains private and unscored. No missing save is treated as an ASR failure.

N03 and the long retry used the same Notepad document. [saved-text-boundaries.json](saved-text-boundaries.json) explains the extracted prefix/suffix and the missing earlier prefix hash. N03's two trailing spaces are explicitly retained in the evidence; they are not described as exact whitespace or as a reproduction of the earlier large-gap defect.

## Specific findings and limitations

**Offline:** the app restarted, verified its model and inserted the complete script during disconnected adapter samples. The operator reported Wi-Fi off; tools recorded zero physical adapters up and no default route, followed by reconnection. See [offline-result.json](offline-result.json).

**Long dictation and focus:** the 73-second own-words trial inserted automatically. The 104.741-second retry produced text for manual clipboard recovery, so the automatic-delivery expectation failed for that run. A reading-window/test-tab setup overlapped its beginning and could have affected focus; this is not an isolated causal reproduction of a release defect. Separately, the operator reported an Alt-first release problem in Notepad but not Codex. Individual release order and menu focus were not measured. The earlier suggestion that a Codex prompt caused the problem was withdrawn. These observations are retained without assigning an unverified cause.

**Clipboard:** copying the fictional marker “folder” was preserved in Type mode and when Paste was selected. The latter explicitly used typing fallback because the clipboard held other content. It does not establish native clipboard paste-and-restore behaviour. Copy last dictation successfully recovered the complete sentence in the final browser test; the two-minute expiry was not checked.

**Changing browser fields:** the operator moved to the second field before insertion and text arrived there without a warning. This is documented at the pinned source and F-3 asks to record the outcome. Its earlier Fail classification assumed a stricter original-field protection requirement; the final Pass means the observational procedure was completed, **not** that field protection exists. The operator prefers intentional redirection. An accidental move has the same effect, and clicking elsewhere does not guarantee clipboard fallback in every case. The evidence preserves the original outcome and classification change.

**Short-field truncation:** [text-limit-browser-result.json](text-limit-browser-result.json) records `The orange kite` (15 characters) in an HTML input with maxlength=15. The unrestricted recovery field contains `The orange kite crossed the quiet garden before noon. ` (54 characters, including a trailing space). The operator saw **no warning**. Input events show two attempts in the limited field with a clear between them; each reached 15 characters. The app log records typing fallback in both attempts despite Paste being selected. Copy last dictation retained the full result. This demonstrates recoverability for this test, not automatic truncation detection or universal recovery across all applications. [text-limit-result.json](text-limit-result.json) records the scope.

**Cancel/quick tap and indicators:** operator observations and unchanged saved fixtures support the cancel and quick-tap results. Extra edits elsewhere in their coordinator intervals are retained as unassigned timing records, not silently counted as these actions. Pill visibility/name and live glow were observed; complete indicator transitions and the Preview button were not separately verified.

**Unfinished coverage:** read-only and busy Notepad, Office/Teams, AltGr in Word, secure desktop, lock/unlock, sleep/resume, removable devices, rich clipboard, timed recovery expiry, standard-user account and other unperformed cases remain Not tested. Definitions for OI-01/02/03/08/12/21 were not supplied, so no mapping was invented. No further live test is pending from the operator for this session.

## Memory and CPU

GiB below are bytes / 1,073,741,824; raw byte samples and aggregate values are supplied.

| Sampling window | Median working set GiB | Peak working set GiB | Median private GiB | Peak private GiB |
|---|---:|---:|---:|---:|
| Labelled idle/wait windows | 1.90 | 2.02 | 2.93 | 2.97 |
| Post-release to first editor change | 1.62 | 2.03 | 1.87 | 2.97 |
| All observed app samples | 1.19 | 2.03 | 1.30 | 2.98 |

The “idle” label includes operator wait, discussion and some activity; it is not a controlled idle benchmark. Post-release windows include inference and insertion and are a proxy, not separately instrumented inference-only intervals; they contain only 42 samples and exclude the unmeasured long-retry completion. Overall peak process CPU was 53.62% of this 12-logical-processor PC. The one-core-normalised measure can exceed 100%. See [resource-summary.csv](resource-summary.csv) and [memory-cpu.csv](memory-cpu.csv).

## Restoration, retained files and handoff

WinDictate exited at 20:32:57 UTC; later process checks found it absent. The approved audit collector restored original flags **0** and verified restoration at 20:33:03 UTC. The complete settings file matches its original SHA-256, restoring Ctrl+Alt, Paste and Edge glow. Networking is back on. All session collectors stopped and the final metadata snapshot completed at 20:34:44 UTC. Local fictional fixtures and helper/evidence files remain for review; no background service or scheduled task was created. Initial failed elevation/policy-read attempts are documented in [session-closure.json](session-closure.json).

The published-candidate folder contains only reviewed test evidence and fictional text; no screenshots, recordings, private free-speech transcript, profile inventory, original user message or unrelated application logs are included. The app log is an allowlisted current-session extract; omitted entries are marked. See [HANDOFF-CHECK.md](HANDOFF-CHECK.md), [FILES.md](FILES.md) and [SHA256SUMS.txt](SHA256SUMS.txt). The original code/package and earlier technical evidence pack are separate and unchanged. This new supplement is local; GitHub branch/commit/publication await the operator's requested review and approval.
