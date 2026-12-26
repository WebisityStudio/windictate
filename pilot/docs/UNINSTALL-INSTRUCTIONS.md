# Uninstall instructions

WinDictate Restricted Pilot {{VERSION}}.

## With the reference script

Exit the tray app in every session using this copy. Keep the reference scripts together in the trusted package's `01-Runtime` folder. From there, run

```powershell
powershell -ExecutionPolicy Bypass -File .\Uninstall-WinDictate.ps1
```

Use the same `-AllUsers` (as administrator) and absolute `-Destination` options as at installation. A missing destination does nothing. The script checks the install receipt, scope, location and contents before removing the program. It removes `WinDictate Restricted Pilot.lnk` in the selected Start Menu only if it still targets this executable without arguments. An unreadable process path stops removal. Close running copies in all sessions and retry. It does not edit startup folders or the registry. Remove deployment-managed entries through their deployment tool.

**Settings and logs are shared by copies running as the same user.** They are kept by default. The old `-KeepUserData` switch is still accepted. To reset the current account after its last copy, include `-RemoveUserData` on the uninstall command. This removes only `settings.json`, `settings.json.bad`, `windictate.log` and `windictate.log.old` from `%LOCALAPPDATA%\WinDictate`, and the directory if empty. For an elevated command this is the account running the command. Review other users' files separately.

Omit `-Destination` for the default path. An explicit empty value is rejected. With `-RemoveUserData`, a link in any of the known settings or log paths stops removal before the program folder is touched.

## Older, manual or changed installations

If the folder was moved, contains links or extra files, has a missing or changed program file, or lacks a valid receipt, the script refuses removal. Do not manufacture a receipt or run an older uninstaller over the folder.

1. Close the app and have the deployment owner check the path and files against the original package.
2. Save unrelated files. Remove only confirmed program files and matching shortcuts. Use the original deployment tool for managed installs and startup entries.
3. Keep shared settings and logs unless the last user of that profile has confirmed removal.

## What does not need removing

- **No transcript or audio files exist.** WinDictate never writes audio to disk and keeps no history of what was dictated. The automated tests check that dictating leaves no such file, and that the log contains no dictated text.
- **No temporary files.** WinDictate creates none, in `%TEMP%` or elsewhere.
- **No registry settings, services, scheduled tasks or firewall rules** are created.
- **Clipboard.** WinDictate attempts to clear retained dictations during normal exit. If it crashed or the clipboard was busy, check the clipboard and replace any remaining text. Other applications may have their own clipboard history.
- **Windows' own records.** Like any program, Windows may record that WinDictate ran (for example in the Start Menu's recently used list) and that it used the microphone (Settings > Privacy & security > Microphone > recent activity). These contain no dictated content.

## Reinstalling

Uninstall first, then install as normal. The pilot notice is shown again after a reinstall if the settings were removed.
