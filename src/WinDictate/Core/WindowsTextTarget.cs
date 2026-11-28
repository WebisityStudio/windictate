using System.Runtime.InteropServices;

namespace WinDictate.Core;

/// <summary>
/// Windows implementation of the insertion primitives: the clipboard through
/// <see cref="ClipboardAccess"/> (its own STA thread, never the UI thread) and
/// keystrokes through SendInput. Nothing is sent while a modifier key is
/// physically held, because Ctrl+V would become Ctrl+Alt+V. Clipboard and
/// transcript contents are never logged.
/// </summary>
internal sealed class WindowsTextTarget : ITextTarget
{
    public Task<IPasteOffer?> OfferForPasteAsync(string text) => ClipboardOffer.OpenAsync(text);

    public Task<bool> SetClipboardTextAsync(string text) => ClipboardAccess.TrySetTextAsync(text);

    public Task<ClipboardSnapshot> ReadClipboardAsync() => ClipboardAccess.TryReadAsync();

    public Task<bool> ClearClipboardAsync() => ClipboardAccess.TryClearAsync();

    public long ClipboardSequence => NativeMethods.GetClipboardSequenceNumber();

    public InsertionTarget CurrentTarget() => NativeMethods.CurrentInsertionTarget();

    public SendResult SendPaste()
    {
        if (NativeMethods.AnyModifierHeld()) return SendResult.KeysHeld;
        var delivery = NativeMethods.SendCtrlV();
        if (delivery == NativeMethods.InputDelivery.All) return SendResult.Sent;
        int error = Marshal.GetLastWin32Error();
        bool partial = delivery == NativeMethods.InputDelivery.Partial;
        Logger.Warn($"Windows rejected {(partial ? "part of the" : "the")} Ctrl+V keystrokes (error {error}); " +
                    "an elevated window or secure desktop may have focus");
        // Partial: the V key went down, so the paste may have happened all the same.
        return partial ? SendResult.Partial : SendResult.Failed;
    }

    public SendResult TypeText(string text, InsertionTarget target)
    {
        if (NativeMethods.AnyModifierHeld()) return SendResult.KeysHeld;
        if (NativeMethods.IsModernNotepadEditor(target))
            return NativeMethods.InsertInNotepad(text, target);
        if (!target.Matches(CurrentTarget())) return SendResult.TargetChanged;
        var delivery = NativeMethods.SendUnicodeText(text);
        if (delivery == NativeMethods.InputDelivery.All) return SendResult.Sent;
        int error = Marshal.GetLastWin32Error();
        bool partial = delivery == NativeMethods.InputDelivery.Partial;
        Logger.Warn($"Windows rejected {(partial ? "part of the" : "the")} typed keystrokes (error {error}); " +
                    "an elevated window or secure desktop may have focus");
        return partial ? SendResult.Partial : SendResult.Failed;
    }
}

/// <summary>Windows implementation of the controller's OS queries.</summary>
internal sealed class WindowsDictationPlatform : IDictationPlatform
{
    public InsertionTarget CurrentTarget() => NativeMethods.CurrentInsertionTarget();

    public bool ModifierKeysHeld() => NativeMethods.AnyModifierHeld();

    public int ResolveMicrophone(AppSettings settings) => AudioRecorder.ResolveDevice(settings);

    public IAudioCapture CreateRecorder() => new AudioRecorder();
}
