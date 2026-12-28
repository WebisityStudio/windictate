# User guide

WinDictate Restricted Pilot {{VERSION}}.

## Before you start

This pilot tool is for **dictating after the event**: notes after a meeting, a draft e-mail, an update to a record. Do not use it to record live conversations, calls or meetings. **Read every dictated sentence before you save, send or submit it**: speech recognition can mishear names, numbers and specialist terms.

## Dictate

1. Click where the text should go (an e-mail, a document, a form field).
2. **Hold Ctrl+Alt** (bottom-left of the keyboard). A small pill appears just above the taskbar, with moving bars and the name of the app your text will go into, for example "Outlook".
3. **Speak** naturally, in full sentences.
4. **Let go.** The pill shows three dots while it works, then a tick, and the text appears where your cursor is, followed by a space.

Each dictation can be up to 5 minutes long. You can start the next dictation while the previous one is still being worked on; they go in in the order you spoke them.

**To cancel**, press **Esc** before you let go. Nothing is inserted, and the audio is thrown away.

### Hands-free, for longer dictation

If holding the keys is tiring, switch on **Hands-free** in Settings > Advanced. A tap means releasing the shortcut in under 400 milliseconds, or under the **Quick taps** value if you set it higher. At the threshold or longer, releasing ends the recording.

1. **Tap Ctrl+Alt** and let go straight away. The indicator stays on screen for as long as the microphone is on: the pill also says "Ctrl+Alt to stop", and the Edge glow just stays lit.
2. **Speak** for as long as you need, up to 5 minutes. "Stops in 30 seconds" appears before the limit (for a few seconds, if you use the Edge glow); what you said up to then is kept.
3. **Tap Ctrl+Alt again** to finish. Stay in the same window, so the text can go in.

**Esc** cancels and throws the audio away (the app in front gets the Esc key too). Locking the PC or switching to the Windows secure desktop also cancels recording. After you return, start again with a fresh shortcut. Holding the keys still works as before. The microphone hears everything nearby while hands-free is on, so stop it before you talk to someone or answer a call.

## Check what you dictated

- Names, amounts, account numbers, dates and acronyms are the most likely to be wrong. Read them carefully.
- Punctuation is added automatically and may need adjusting.
- **Custom words** (Settings > Advanced) can fix capitalisation of acronyms (e.g. `GDPR, KYC`) or apply exact `heard=written` replacements after recognition. Do not put client names there.

## What the messages mean

| Message | What to do |
|---|---|
| "Didn't catch that" | Nothing was heard. Hold a moment longer and speak up |
| "Not inserted … press Ctrl+V" | The text could not be put in (for example Windows refused the keystrokes). It is on the clipboard: click where it should go and press Ctrl+V within 2 minutes |
| "Focus moved. Press Ctrl+V" | You clicked into another window or field before the text was ready, so it was not typed there. Go back and press Ctrl+V |
| "Partly typed. Check, then Ctrl+V" | Windows stopped accepting keystrokes part-way. Delete the partial text and press Ctrl+V |
| "Check first. Use Copy last dictation" | Check the destination for a partial or complete paste. Save any newer clipboard contents. Use the tray action if you still need the dictation and confirm it succeeded before pasting |
| "Clipboard changed. Check the destination" | The old paste advice no longer applies. Inspect the destination and clipboard before taking any action |
| "Check it arrived. If not, Ctrl+V" | The paste may not have gone in: no text field had the cursor, or Windows only partly accepted the keystrokes. Look first, so you do not paste it twice; if it is not there, click where it should go and press Ctrl+V |
| "Not pasted. Use Copy last dictation" | Something else was copied just as the text was being pasted, so WinDictate left the clipboard alone. Right-click the WinDictate icon next to the clock, choose **Copy last dictation** (within 2 minutes), then click where the text should go and press Ctrl+V |
| "Use Copy last dictation" or "Partly typed. Use Copy last dictation" | Check for partial text first. Save anything you need on the clipboard, then choose **Copy last dictation** within two minutes to replace it. Check that the copy succeeded before pasting |
| "Microphone disconnected" | The input stopped or sent no audio buffers for five seconds after opening. Check the device and try again |
| "Microphone wasn't ready" / "Microphone not responding" | The microphone took too long to start. Wait for the moving bars before speaking, or choose another microphone in Settings |
| "Cancelled" | You pressed another key, or Windows showed a security screen, while you were holding the shortcut |

## The text went nowhere?

A clipboard reader can make a paste look successful even if the text field missed it. Check the destination first. **Copy last dictation** is available for two minutes after processing, including when delivery failed. If several undelivered phrases are still together on the clipboard, choosing it keeps them together. After you copy something else, the tray action recovers only the most recent phrase.

## The tray icon

Right-click the microphone icon next to the clock:

| Item | What it does |
|---|---|
| Enabled | Untick to pause. This stops the microphone and can still process speech already recorded. Use **Esc** to discard it instead. Release the keys before starting again after you resume |
| Copy last dictation | Puts your last dictation on the clipboard (available for 2 minutes) |
| Settings… | Indicator style, microphone, typing or pasting, custom words |
| About… | Version, build, privacy details, pilot notice and the built-in readers for Licence and Third-party notices |
| Open log | The event log, for support (it never contains what you said) |
| Exit | Stops WinDictate completely |

## Settings

- **Indicator**: *Glass pill* (default: shows the target app's name) or *Edge glow* (the top edge of the taskbar lights up; no words). **Preview** shows it.
- **Space after each dictation**: on by default so sentences do not run together.
- **Microphone** shows a moving bar when you choose **Test** and speak. The test keeps no audio. Under Advanced, choose a microphone and hover over the selection to read its full name. If Windows only supplies a short name, use the device number and the level test to distinguish similar entries. If an older choice says “choose again”, select the correct input and save. WinDictate uses the system default until you choose.
- **Advanced**: shortcut keys (if Ctrl+Alt clashes with another program), hands-free, quick taps, pasting or typing, microphone, custom words.
- **Privacy (fixed in this pilot)**. No dictation history or network access. WinDictate tries to restore plain text after pasting. If typing fails, pictures, files and formatting stay on the clipboard. Choosing **Copy last dictation** replaces them.

## Good habits

- Dictate in a quiet, private place, with a headset if possible.
- Pause WinDictate (untick **Enabled**) during calls and meetings.
- Keep sentences short and speak numbers clearly ("one five zero zero pounds").
- Read before you send.

## Help

If WinDictate says the speech model is missing or failed its check, or that the PC is not supported, contact the pilot support contact listed by your pilot team. About > **Copy details** copies the version information they need.
