using System.Runtime.InteropServices;

namespace WinDictate.Core;

/// <summary>
/// Windows implementation of the insertion primitives: the clipboard through
/// <see cref="ClipboardAccess"/> (its own STA thread, never the UI thread) and
/// keystrokes through SendInput. Nothing is sent while a modifier key is
/// physically held, because Ctrl+V would become Ctrl+Alt+V. Clipboard and
/// transcript contents are never logged.
/// </summary>
internal sealed class WindowsTextTarget(Func<uint, IntPtr, IntPtr>? publish = null) : ITextTarget
{
    public Task<bool> WaitForWithdrawalsAsync() => ClipboardOffer.WaitForWithdrawalsAsync();

    public Task<IPasteOffer?> OfferForPasteAsync(string text) => ClipboardOffer.OpenAsync(text);

    public Task<IPasteOffer?> OfferForPasteAsync(string text, long expected, string? previous) =>
        ClipboardOffer.OpenAsync(text, expected, previous);

    public Task<ClipboardWrite> ChangeClipboardAsync(long expected, string? text, string? rollback) =>
        ClipboardOffer.ChangeAsync(expected, text, rollback, publish);

    public Task<bool> SetClipboardTextAsync(string text) => ClipboardAccess.TrySetTextAsync(text);

    public Task<ClipboardSnapshot> ReadClipboardAsync() => ClipboardAccess.TryReadAsync();

    public Task<bool> ClearClipboardAsync() => ClipboardAccess.TryClearAsync();

    public long ClipboardSequence => NativeMethods.GetClipboardSequenceNumber();

    public InsertionTarget CurrentTarget() => NativeMethods.CurrentInsertionTarget();

    public SendResult SendPaste()
    {
        if (NativeMethods.AnyModifierHeld()) return SendResult.KeysHeld;
        return Translate(NativeMethods.SendCtrlV(), "Ctrl+V");
    }

    public SendResult TypeText(string text, InsertionTarget target) => TypeText(text, target, static () => true);

    public SendResult TypeText(string text, InsertionTarget target, Func<bool> ready)
    {
        if (!ready() || NativeMethods.AnyModifierHeld()) return SendResult.KeysHeld;
        if (NativeMethods.IsModernNotepadEditor(target))
            return NativeMethods.InsertInNotepad(text, target);
        if (!target.Matches(CurrentTarget())) return SendResult.TargetChanged;
        return Translate(NativeMethods.SendUnicodeText(text,
            () => ready() && !NativeMethods.AnyModifierHeld() && target.Matches(CurrentTarget())), "typed");
    }

    private static SendResult Translate(NativeMethods.InputDelivery delivery, string operation)
    {
        if (delivery == NativeMethods.InputDelivery.All) return SendResult.Sent;
        int error = Marshal.GetLastWin32Error();
        bool partial = delivery == NativeMethods.InputDelivery.Partial;
        Logger.Warn($"Windows rejected {(partial ? "part of the" : "the")} {operation} keystrokes (error {error}); " +
                    "an elevated window or secure desktop may have focus");
        return partial ? SendResult.Partial : SendResult.Failed;
    }
}

/// <summary>Windows implementation of the controller's OS queries.</summary>
internal sealed class WindowsDictationPlatform : IDictationPlatform
{
    public bool IsInputDesktop() => NativeMethods.IsInputDesktop();

    public InsertionTarget CurrentTarget() => NativeMethods.CurrentInsertionTarget();

    public bool ModifierKeysHeld() => NativeMethods.AnyModifierHeld();

    public int ResolveMicrophone(AppSettings settings) => AudioRecorder.ResolveDevice(settings);

    public IAudioCapture CreateRecorder() => new AudioRecorder();
}
