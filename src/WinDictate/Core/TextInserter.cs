namespace WinDictate.Core;

/// <summary>
/// Where a dictation was meant to go: the foreground window and, when Windows
/// exposes one, its focused control, captured when the hotkey was pressed.
/// Browsers and other single-window apps report one control for all their
/// fields, so a move between fields inside such an app cannot be detected.
/// </summary>
public readonly record struct InsertionTarget(IntPtr Window, IntPtr Focus)
{
    /// <summary>True when <paramref name="current"/> is still the same place. A known original window is required. Control identity is best effort.</summary>
    public bool Matches(InsertionTarget current)
    {
        if (Window == IntPtr.Zero || current.Window != Window) return false;
        return Focus == IntPtr.Zero || current.Focus == IntPtr.Zero || current.Focus == Focus;
    }
}

public enum InsertOutcome
{
    /// <summary>The text was sent to the focused app.</summary>
    Inserted,

    /// <summary>The text could not be delivered and is on the clipboard for the user to paste.</summary>
    CopiedOnly,

    /// <summary>The text could be neither delivered nor copied (the user is told).</summary>
    Lost,

    /// <summary>A modifier key went down just before sending: nothing was sent, try again later.</summary>
    KeysHeld
}

/// <summary>Why a dictation ended up on the clipboard instead of in the app.</summary>
public enum RecoveryReason
{
    None,
    NotDelivered,  // keys held too long, input rejected, workstation locked since the dictation
    TargetChanged, // focus moved to another window or field since the hotkey was pressed
    PartlyTyped,   // Windows stopped accepting keystrokes part-way through
    MaybePasted,   // Windows took only part of Ctrl+V, or nothing read the clipboard: the paste may or may not have happened
    Requested,     // the user asked for the last dictation to be copied
    ClipboardChanged // Lost: another program put something on the clipboard before the paste read the dictation; that was left alone
}

public sealed record InsertResult(
    InsertOutcome Outcome,
    bool Typed = false,                 // delivered as keystrokes (type mode, or instead of pasting)
    bool OnClipboard = false,           // this text is on the clipboard afterwards
    bool EarlierTextKept = false,       // an earlier undelivered dictation stays on the clipboard instead
    int RecoveryCount = 0,              // CopiedOnly: how many dictations the clipboard now holds
    RecoveryReason Reason = RecoveryReason.None,
    bool ClipboardNotRestored = false,  // putting the user's clipboard back failed
    bool TypedToSpareClipboard = false) // typed because the clipboard held something that could not be put back exactly
{
    internal long? RecoverySequence { get; init; }
}

public enum SendResult
{
    Sent,
    TargetChanged, // the original editor lost focus just before delivery
    KeysHeld, // a modifier key is physically down: nothing was sent
    Partial,  // only part of the input was accepted
    Failed    // Windows did not accept the input (for example a secure desktop is active)
}

/// <summary>
/// What was on the clipboard. <see cref="OnlyText"/> is true when it held plain
/// text and nothing else (or nothing at all), which is the only case in which
/// WinDictate can put it back exactly.
/// </summary>
public sealed record ClipboardSnapshot(bool Readable, string? Text, bool OnlyText)
{
    public static readonly ClipboardSnapshot Unreadable = new(false, null, false);

    /// <summary>True when putting this back would restore the clipboard exactly.</summary>
    public bool CanRestore => Readable && OnlyText;
}

/// <summary>What happened after Ctrl+V was sent with text offered on the clipboard.</summary>
public enum PasteRead
{
    /// <summary>An application read the text after Ctrl+V: the paste happened.</summary>
    Read,

    /// <summary>Nothing read it in time: the paste went nowhere (no text field had the cursor), or the app is very busy.</summary>
    NotRead,

    /// <summary>Another program read the text before Ctrl+V, so the paste's own read cannot be seen.</summary>
    Unknown,

    /// <summary>Another program put something new on the clipboard before anything read the text:
    /// the paste did not take the dictation.</summary>
    Replaced
}

public enum ReplaceResult
{
    /// <summary>The clipboard now holds what was asked for.</summary>
    Replaced,

    /// <summary>Another program put something new on the clipboard meanwhile: it was left alone.</summary>
    LeftAlone,

    Failed
}

/// <summary>
/// Text put on the clipboard for one paste, in a way that tells WinDictate when an
/// application reads it (Windows: ClipboardOffer, with delayed rendering). Lets the
/// user's own clipboard be put back only after the target has taken the text.
/// </summary>
public interface IPasteOffer : IDisposable
{
    /// <summary>Call just before sending Ctrl+V: reads from then on count as the paste.</summary>
    void PasteSent();

    /// <summary>Whether the paste offer still owns the clipboard immediately before dispatch.</summary>
    bool? IsCurrent => null; // null for targets that only support sequence checks

    /// <summary>Sequence of a confirmed write, after the platform finishes publishing it.</summary>
    long? WrittenSequence => null;

    /// <summary>Waits up to <paramref name="timeoutMs"/> for the paste to read the text.</summary>
    Task<PasteRead> WaitForReadAsync(int timeoutMs);

    /// <summary>Puts <paramref name="text"/> (null: nothing) on the clipboard instead of the offer,
    /// unless another program has put something new there meanwhile.</summary>
    Task<ReplaceResult> ReplaceWithAsync(string? text);

    /// <summary>Leaves the offered text on the clipboard as ordinary text.</summary>
    Task<bool> KeepAsync();
}

/// <summary>A failed publication may still have emptied the clipboard. Only the
/// sequence confirmed by its owner after close is safe to use for a retry.</summary>
public enum ClipboardWriteStatus { Failed, Published, Restored, Emptied }
public readonly record struct ClipboardWrite(ClipboardWriteStatus Status, long? Sequence);

/// <summary>Operating-system primitives for inserting text (Windows: WindowsTextTarget).
/// Clipboard calls may take a while; they are only made from worker threads.</summary>
public interface ITextTarget
{
    /// <summary>Wait briefly for abandoned offers to return the user's clipboard.</summary>
    Task<bool> WaitForWithdrawalsAsync() => Task.FromResult(true);

    /// <summary>Offers text on the clipboard for one paste (see <see cref="IPasteOffer"/>);
    /// null if the clipboard cannot be taken.</summary>
    Task<IPasteOffer?> OfferForPasteAsync(string text);

    /// <summary>Platforms supporting atomic checks validate the snapshot again under the clipboard lock.</summary>
    Task<IPasteOffer?> OfferForPasteAsync(string text, long expected, string? previous) =>
        ClipboardSequence == expected ? OfferForPasteAsync(text) : Task.FromResult<IPasteOffer?>(null);

    /// <summary>Write only over the observed copy. If publication fails after
    /// emptying, try to put rollback back while still holding the clipboard.</summary>
    async Task<ClipboardWrite> ChangeClipboardAsync(long expected, string? text, string? rollback)
    {
        if (ClipboardSequence != expected) return default;
        bool changed = text == null
            ? await ClearClipboardAsync().ConfigureAwait(false)
            : await SetClipboardTextAsync(text).ConfigureAwait(false);
        return changed ? new(ClipboardWriteStatus.Published, ClipboardSequence) : default;
    }

    /// <summary>Puts text on the clipboard, marked so that Windows clipboard history
    /// and cloud clipboard leave it out.</summary>
    Task<bool> SetClipboardTextAsync(string text);

    /// <summary>Reads the clipboard without changing it.</summary>
    Task<ClipboardSnapshot> ReadClipboardAsync();

    Task<bool> ClearClipboardAsync();

    /// <summary>Changes whenever anyone changes the clipboard.</summary>
    long ClipboardSequence { get; }

    /// <summary>Where keyboard input would go right now.</summary>
    InsertionTarget CurrentTarget();

    /// <summary>Ctrl+V into the focused app, unless a modifier key is held. Partial means
    /// the V key went down but not every key event was accepted, so the paste has
    /// probably, but not certainly, happened.</summary>
    SendResult SendPaste();

    /// <summary>Types the text as Unicode keystrokes, unless a modifier key is held.</summary>
    SendResult TypeText(string text, InsertionTarget target);

    SendResult TypeText(string text, InsertionTarget target, Func<bool> ready) =>
        ready() ? TypeText(text, target) : SendResult.KeysHeld;
}

public sealed record InsertOptions(bool TypeMode, int ClipboardRestoreDelayMs)
{
    public static InsertOptions From(AppSettings settings) => new(
        string.Equals(settings.InsertMode, "type", StringComparison.OrdinalIgnoreCase),
        settings.ClipboardRestoreDelayMs);
}

/// <summary>
/// Inserts transcripts into the focused application without leaving them
/// behind.
///
/// "paste" mode (default): the user's clipboard is read, the transcript is
/// offered on the clipboard, Ctrl+V is sent, and once the application has read
/// the text the user's clipboard is put back. If nothing reads it within 2
/// seconds (no text field had the cursor), it is treated as undelivered; if
/// another program puts something on the clipboard before the paste reads it,
/// that is left alone and the dictation is reported as not pasted. Putting
/// back only works exactly for plain text, so when the clipboard holds anything else
/// (a picture, files, formatted text from Word or a web page) or cannot be read,
/// the transcript is typed instead and the clipboard is not touched at all. If
/// the clipboard cannot be set, the transcript is typed as well (never paste
/// whatever was there). "type" mode: synthesised Unicode key events; the
/// clipboard is only used on failure or for an explicit copy. Clipboard contents are held in memory only and never
/// logged; everything WinDictate puts on the clipboard is marked so that Windows
/// clipboard history and cloud clipboard leave it out.
///
/// Nothing is sent unless keyboard focus is still where the dictation was
/// started. If automatic recovery would destroy other formats, the caller
/// offers an explicit copy from memory instead.
///
/// That undelivered text is protected for a short while, so the user has time
/// to paste it: further undelivered dictations are appended to it, and
/// dictations that do go in are typed rather than pasted. The protection covers
/// dictations spoken before the user was told, and anything inserted in the
/// half minute after; it ends as soon as the user copies something else.
/// After <see cref="DefaultClearMs"/> the undelivered text is removed from the
/// clipboard (what was there before is put back if it was plain text), unless
/// the user has copied something else in the meantime.
///
/// Calls are serialised internally (<see cref="RecoveryAnnounced"/> may be called
/// from any thread at any time).
/// </summary>
public sealed class TextInserter
{
    /// <summary>How long undelivered text on the clipboard is protected after the user is told about it.</summary>
    public const int DefaultProtectMs = 30_000;

    /// <summary>How long undelivered text stays on the clipboard after the user is told about it.</summary>
    public const int DefaultClearMs = 120_000;

    /// <summary>How long a paste may take to read the clipboard before WinDictate treats it as having gone nowhere.</summary>
    public const int PasteReadTimeoutMs = 2000;

    /// <summary>When the paste's read cannot be seen (another program read first), how long to wait before putting the clipboard back.</summary>
    public const int UnseenPasteRestoreMs = 1500;

    private readonly ITextTarget _target;
    private readonly Func<int, Task> _delay;
    private readonly int _protectMs;
    private readonly int _clearMs;
    private readonly Func<long> _clock; // milliseconds; the timeline "startedAt" values are on
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _recoveryText;  // undelivered dictation(s) we left on the clipboard
    private long _recoverySequence; // clipboard sequence number while our recovery text is on it
    private int _recoveryCount;
    private long _recoveredAt;      // when the latest undelivered dictation went to the clipboard
    private long _announcedAt = long.MinValue; // when the user was last told about it (any thread)
    private ClipboardSnapshot? _beforeRecovery; // what the clipboard held before the recovery text, if it can be put back
    private bool _protected;        // later dictations still leave the recovery text alone

    // The previous paste could not restore the user's copy (even if delivery succeeded).
    private bool _retryRestore;

    public TextInserter(ITextTarget target, Func<int, Task>? delay = null,
        int protectMs = DefaultProtectMs, int clearMs = DefaultClearMs, Func<long>? clock = null)
    {
        _target = target;
        _delay = delay ?? (ms => Task.Delay(ms));
        _protectMs = Math.Max(0, protectMs);
        _clearMs = Math.Max(0, clearMs);
        _clock = clock ?? (() => Environment.TickCount64);
    }

    /// <param name="startedAt">When this dictation was started (hotkey down), on the
    /// inserter's clock. Leave out for "just now".</param>
    public Task<InsertResult> InsertAsync(string text, InsertOptions options, InsertionTarget target,
        long startedAt = long.MaxValue) => InsertAsync(text, options, target, startedAt, static () => true);

    internal async Task<InsertResult> InsertAsync(string text, InsertOptions options, InsertionTarget target,
        long startedAt, Func<bool> ready)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool protect = RecoveryIsProtected(startedAt);
            // While an undelivered dictation waits on the clipboard, type: a paste
            // would briefly replace it, and putting it back races with apps that
            // read the clipboard late.
            return options.TypeMode || protect
                ? await TypeAsync(text, target, protect, spareClipboard: false, ready).ConfigureAwait(false)
                : await PasteAsync(text, options, target, ready).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Insertion is impossible (keys held too long, input blocked, workstation
    /// locked since the dictation): try to retain the text over plain text only. An earlier
    /// undelivered dictation that is still protected there is kept and this one appended.
    /// </summary>
    public async Task<InsertResult> KeepForRecoveryAsync(string text, RecoveryReason reason = RecoveryReason.NotDelivered,
        long startedAt = long.MaxValue)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool append = RecoveryIsProtected(startedAt);
            return await StoreAsync(text, append, reason).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard because the user asked for it
    /// (the last dictation, from the tray menu). It is treated like undelivered
    /// text: protected briefly, then removed after <see cref="DefaultClearMs"/>.
    /// </summary>
    public async Task<bool> OfferAsync(string text) =>
        (await OfferLastAsync(text, null).ConfigureAwait(false)).RecoverySequence != null;

    internal long ClipboardSequence => _target.ClipboardSequence;

    internal async Task<InsertResult> OfferLastAsync(string text, long? retained)
    {
        long observed = ClipboardSequence;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A live copy may contain several undelivered phrases. Don't replace it
            // with just the last phrase, or overwrite a copy made while waiting.
            if (retained == observed && _recoveryText != null && IsOurRecoveryOnClipboard())
            {
                _protected = true;
                RecoveryAnnounced();
                return Copied(RecoveryReason.Requested);
            }
            var result = await StoreAsync(text, false, RecoveryReason.Requested, observed).ConfigureAwait(false);
            if (result.RecoverySequence.HasValue) RecoveryAnnounced();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The user has just been shown the notice about text waiting on the
    /// clipboard: their time to paste it starts now. (The notice can come later
    /// than the failure, because it waits for a recording in progress to end.)
    /// </summary>
    public void RecoveryAnnounced() => Volatile.Write(ref _announcedAt, _clock());

    /// <summary>
    /// Removes undelivered text from the clipboard once its time is up, putting
    /// back what was there before when that was plain text. Does nothing if the
    /// user has copied something since, or if the time is not up yet.
    /// </summary>
    /// <returns>True when text was removed.</returns>
    public Task<bool> ClearExpiredRecoveryAsync() => ClearRecoveryAsync(onlyIfExpired: true);

    /// <summary>As <see cref="ClearExpiredRecoveryAsync"/>, without waiting for the time to be up (when WinDictate exits).</summary>
    public Task<bool> ClearRecoveryNowAsync() => ClearRecoveryAsync(onlyIfExpired: false);

    private async Task<bool> ClearRecoveryAsync(bool onlyIfExpired)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await _target.WaitForWithdrawalsAsync().ConfigureAwait(false) || !HasRecovery) return false;
            if (!IsOurRecoveryOnClipboard())
            {
                ForgetRecovery(); // the user has copied something since: theirs now
                return false;
            }
            long told = Math.Max(_recoveredAt, Volatile.Read(ref _announcedAt));
            if (onlyIfExpired && _recoveryText != null && _clock() - told < _clearMs) return false;

            // On expiry retry the original, never a transcript that's due for removal.
            string? original = _beforeRecovery?.Text;
            var change = await _target.ChangeClipboardAsync(_recoverySequence, original, original).ConfigureAwait(false);
            bool restored = change.Status is ClipboardWriteStatus.Published or ClipboardWriteStatus.Restored;
            if (change.Status == ClipboardWriteStatus.Emptied && change.Sequence is long empty)
                RetryOriginal(empty, _beforeRecovery);
            if (restored || !IsOurRecoveryOnClipboard()) ForgetRecovery();
            else Logger.Warn("Clipboard cleanup failed, will retry only over the same copy");
            return restored;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static readonly InsertResult ClipboardChanged = new(InsertOutcome.Lost, Reason: RecoveryReason.ClipboardChanged);

    private async Task<InsertResult> StoreAsync(string text, bool append, RecoveryReason reason, long? observed = null)
    {
        if (!await _target.WaitForWithdrawalsAsync().ConfigureAwait(false))
            return new InsertResult(InsertOutcome.Lost, Reason: reason);
        long expected = observed ?? _target.ClipboardSequence;
        if (observed.HasValue && _target.ClipboardSequence != expected) return ClipboardChanged;
        bool ours = IsOurRecoveryOnClipboard();
        if (append && !ours) return ClipboardChanged;
        ClipboardSnapshot? before = ours ? _beforeRecovery : await _target.ReadClipboardAsync().ConfigureAwait(false);
        // Automatic recovery may only replace a copy we can put back. Copy last
        // dictation is an explicit request to replace the clipboard.
        if (!ours && reason != RecoveryReason.Requested && before is not { CanRestore: true })
            return new InsertResult(InsertOutcome.Lost, Reason: reason);
        string combined = append && _recoveryText != null ? Join(_recoveryText, text) : text;
        string? rollback = ours ? _recoveryText ?? before?.Text : before is { CanRestore: true } ? before.Text : null;
        var change = await _target.ChangeClipboardAsync(expected, combined, rollback).ConfigureAwait(false);
        if (change.Sequence is not long written)
            return _target.ClipboardSequence != expected ? ClipboardChanged : new InsertResult(InsertOutcome.Lost, Reason: reason);

        if (change.Status != ClipboardWriteStatus.Published)
        {
            if (change.Status == ClipboardWriteStatus.Emptied)
                RetryOriginal(written, before);
            else if (ours && _recoveryText != null)
                _recoverySequence = written; // the protected group was put back
            else ForgetRecovery();
            return new InsertResult(InsertOutcome.Lost, Reason: reason,
                ClipboardNotRestored: change.Status == ClipboardWriteStatus.Emptied);
        }
        TrackRecovery(combined, written, before, protect: true, count: append ? _recoveryCount + 1 : 1);
        return Copied(reason);
    }

    private InsertResult Copied(RecoveryReason reason) =>
        new(InsertOutcome.CopiedOnly, OnClipboard: true, RecoveryCount: _recoveryCount, Reason: reason)
            { RecoverySequence = _recoverySequence };

    private void TrackRecovery(string text, long sequence, ClipboardSnapshot? before, bool protect,
        int count = 1, bool retry = false)
    {
        _recoveryText = text;
        _recoveryCount = count;
        _recoverySequence = sequence;
        _recoveredAt = _clock();
        _beforeRecovery = before is { CanRestore: true } ? before : null;
        _protected = protect;
        _retryRestore = retry;
    }

    private async Task<InsertResult> TypeAsync(string text, InsertionTarget target, bool protect, bool spareClipboard,
        Func<bool> ready, long? observed = null)
    {
        long sequence = observed ?? _target.ClipboardSequence;
        var sent = target.Matches(_target.CurrentTarget())
            ? _target.TypeText(text, target, ready) : SendResult.TargetChanged;
        if (sent == SendResult.KeysHeld) return new InsertResult(InsertOutcome.KeysHeld);
        if (sent == SendResult.Sent)
            return new InsertResult(InsertOutcome.Inserted, Typed: true, EarlierTextKept: protect,
                TypedToSpareClipboard: spareClipboard);
        var result = await StoreAsync(text, protect, sent switch
        {
            SendResult.TargetChanged => RecoveryReason.TargetChanged,
            SendResult.Partial => RecoveryReason.PartlyTyped,
            _ => RecoveryReason.NotDelivered
        }, sequence).ConfigureAwait(false);
        // A concurrent copy can prevent recovery but cannot undo the delivered prefix.
        return sent == SendResult.Partial && result.Outcome == InsertOutcome.Lost
            ? result with { Reason = RecoveryReason.PartlyTyped } : result;
    }

    private async Task<InsertResult> PasteAsync(string text, InsertOptions options, InsertionTarget target, Func<bool> ready)
    {
        if (!await _target.WaitForWithdrawalsAsync().ConfigureAwait(false))
            return await TypeAsync(text, target, false, true, ready).ConfigureAwait(false);
        long sequence = _target.ClipboardSequence;
        var current = await _target.ReadClipboardAsync().ConfigureAwait(false);
        if (!current.CanRestore)
            return await TypeAsync(text, target, false, true, ready, sequence).ConfigureAwait(false);

        bool underneath = IsOurRecoveryOnClipboard();
        var original = underneath ? _beforeRecovery : current;
        bool retry = underneath && _retryRestore;
        var previous = retry ? original : current;
        // Withdrawal ends the offer without a sequence to track. Never reinstate
        // an old transcript there, even when it was awaiting expiry.
        using var offer = await _target.OfferForPasteAsync(text, sequence, original?.Text).ConfigureAwait(false);
        if (offer == null)
            return await TypeAsync(text, target, false, false, ready, sequence).ConfigureAwait(false);

        long offered = _target.ClipboardSequence;
        bool sameTarget = target.Matches(_target.CurrentTarget());
        bool canSend = ready();
        // A readiness check may wait for the controller lock while focus moves.
        sameTarget = sameTarget && target.Matches(_target.CurrentTarget());
        // A clipboard manager may render our delayed offer and increment the sequence.
        if (!(offer.IsCurrent ?? (_target.ClipboardSequence == offered))) return ClipboardChanged;
        SendResult sent;
        if (!canSend) sent = SendResult.KeysHeld;
        else if (!sameTarget) sent = SendResult.TargetChanged;
        else
        {
            offer.PasteSent();
            sent = _target.SendPaste();
        }

        if (sent == SendResult.Sent)
        {
            var read = await offer.WaitForReadAsync(PasteReadTimeoutMs).ConfigureAwait(false);
            if (read == PasteRead.Replaced) return ClipboardChanged;
            if (read == PasteRead.NotRead) sent = SendResult.Partial;
            else
                await _delay(read == PasteRead.Read ? Math.Clamp(options.ClipboardRestoreDelayMs, 50, 1000)
                    : UnseenPasteRestoreMs).ConfigureAwait(false);
        }

        // The offer owns the clipboard. Retain it in place, never rewrite over a newer copy.
        bool interrupted = sent == SendResult.KeysHeld;
        bool recover = !interrupted && sent != SendResult.Sent;
        if (!recover)
        {
            var restored = await offer.ReplaceWithAsync(previous?.Text).ConfigureAwait(false);
            if (restored != ReplaceResult.Failed)
            {
                if (underneath)
                {
                    if (!retry && restored == ReplaceResult.Replaced && offer.WrittenSequence is long written)
                        _recoverySequence = written;
                    else ForgetRecovery();
                }
                if (interrupted && restored == ReplaceResult.LeftAlone) return ClipboardChanged;
                return new InsertResult(interrupted ? InsertOutcome.KeysHeld : InsertOutcome.Inserted);
            }
        }

        bool kept = await offer.KeepAsync().ConfigureAwait(false);
        // A reader can hold the clipboard open after rendering. Its lock may block both
        // restoration and KeepAsync, but we still owe cleanup for that exact copy.
        long? published = offer.WrittenSequence;
        long retained = published ?? offered;
        bool ours = (kept || published.HasValue) && offer.IsCurrent != false && _target.ClipboardSequence == retained;
        if (ours) TrackRecovery(text, retained, original, protect: recover, retry: !recover);
        else if (!kept && !published.HasValue && (offer.IsCurrent ?? _target.ClipboardSequence == offered))
        {
            // A busy reader may have prevented both keep and restore. Retry while
            // the owner is alive. Windows also defers withdrawal if still locked.
            var withdrawn = await offer.ReplaceWithAsync(original?.Text).ConfigureAwait(false);
            if (withdrawn != ReplaceResult.LeftAlone)
            {
                if (interrupted) return new InsertResult(InsertOutcome.KeysHeld);
                if (!recover) return new InsertResult(InsertOutcome.Inserted,
                    ClipboardNotRestored: withdrawn == ReplaceResult.Failed);
                return new InsertResult(InsertOutcome.Lost, Reason: sent == SendResult.Partial
                    ? RecoveryReason.MaybePasted : RecoveryReason.NotDelivered);
            }
        }
        if (!recover && !interrupted)
            return new InsertResult(InsertOutcome.Inserted, OnClipboard: ours, ClipboardNotRestored: true);
        if (!ours) return ClipboardChanged;
        if (interrupted) return new InsertResult(InsertOutcome.KeysHeld, OnClipboard: true);
        return Copied(sent switch
        {
            SendResult.TargetChanged => RecoveryReason.TargetChanged,
            SendResult.Partial => RecoveryReason.MaybePasted,
            _ => RecoveryReason.NotDelivered
        });
    }

    // A failed rollback leaves no transcript, just an outstanding original copy.
    private void RetryOriginal(long sequence, ClipboardSnapshot? before)
    {
        ForgetRecovery();
        _beforeRecovery = before is { CanRestore: true } ? before : null;
        _retryRestore = true;
        _recoverySequence = sequence;
    }

    private bool HasRecovery => _recoveryText != null || _retryRestore;
    private bool IsOurRecoveryOnClipboard() => HasRecovery && _target.ClipboardSequence == _recoverySequence;

    /// <summary>
    /// Whether undelivered text is on the clipboard and must not be replaced by a
    /// dictation started at <paramref name="startedAt"/> that is being handled now.
    /// </summary>
    private bool RecoveryIsProtected(long startedAt)
    {
        if (_recoveryText == null) return false;
        if (!IsOurRecoveryOnClipboard())
        {
            ForgetRecovery(); // the user has copied something since: they have dealt with it
            return false;
        }
        if (!_protected) return false;
        long told = Math.Max(_recoveredAt, Volatile.Read(ref _announcedAt));
        // Spoken before the user was told: they have had no chance to paste yet,
        // however long this dictation waited in the queue.
        if (startedAt <= told) return true;
        if (_clock() - told < _protectMs) return true;
        // The user has had their time to paste it. The text stays on the clipboard
        // until it is cleared, but later dictations no longer work around it.
        _protected = false;
        return false;
    }

    private void ForgetRecovery()
    {
        _recoveryText = null;
        _recoveryCount = 0;
        _beforeRecovery = null;
        _retryRestore = false;
        _protected = false;
    }

    private static string Join(string earlier, string next) =>
        earlier.Length == 0 || char.IsWhiteSpace(earlier[^1]) ? earlier + next : earlier + " " + next;
}
