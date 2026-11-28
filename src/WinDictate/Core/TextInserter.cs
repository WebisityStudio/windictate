namespace WinDictate.Core;

/// <summary>
/// Where a dictation was meant to go: the foreground window and, when Windows
/// exposes one, its focused control, captured when the hotkey was pressed.
/// Browsers and other single-window apps report one control for all their
/// fields, so a move between fields inside such an app cannot be detected.
/// </summary>
public readonly record struct InsertionTarget(IntPtr Window, IntPtr Focus)
{
    /// <summary>True when <paramref name="current"/> is still the same place. Parts that were not known are not compared.</summary>
    public bool Matches(InsertionTarget current)
    {
        if (Window == IntPtr.Zero) return true;
        if (current.Window != Window) return false;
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
    bool TypedToSpareClipboard = false); // typed because the clipboard held something that could not be put back exactly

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

    /// <summary>Waits up to <paramref name="timeoutMs"/> for the paste to read the text.</summary>
    Task<PasteRead> WaitForReadAsync(int timeoutMs);

    /// <summary>Puts <paramref name="text"/> (null: nothing) on the clipboard instead of the offer,
    /// unless another program has put something new there meanwhile.</summary>
    Task<ReplaceResult> ReplaceWithAsync(string? text);

    /// <summary>Leaves the offered text on the clipboard as ordinary text.</summary>
    Task<bool> KeepAsync();
}

/// <summary>Operating-system primitives for inserting text (Windows: WindowsTextTarget).
/// Clipboard calls may take a while; they are only made from worker threads.</summary>
public interface ITextTarget
{
    /// <summary>Offers text on the clipboard for one paste (see <see cref="IPasteOffer"/>);
    /// null if the clipboard cannot be taken.</summary>
    Task<IPasteOffer?> OfferForPasteAsync(string text);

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
/// clipboard is never used. Clipboard contents are held in memory only and never
/// logged; everything WinDictate puts on the clipboard is marked so that Windows
/// clipboard history and cloud clipboard leave it out.
///
/// Nothing is sent unless keyboard focus is still where the dictation was
/// started. No transcript is dropped silently: when it cannot be delivered it
/// is left on the clipboard and the caller tells the user.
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

    // The user's own clipboard, captured before a paste that was refused because a
    // key went down. A retry restores this if the clipboard still holds the
    // transcript, rather than mistaking the transcript for the user's content.
    private (string ForText, ClipboardSnapshot Previous)? _savedPrevious;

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
    public async Task<InsertResult> InsertAsync(string text, InsertOptions options, InsertionTarget target,
        long startedAt = long.MaxValue)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool protect = RecoveryIsProtected(startedAt);
            // While an undelivered dictation waits on the clipboard, type: a paste
            // would briefly replace it, and putting it back races with apps that
            // read the clipboard late.
            return options.TypeMode || protect
                ? await TypeAsync(text, target, protect, spareClipboard: false).ConfigureAwait(false)
                : await PasteAsync(text, options, target).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Insertion is impossible (keys held too long, input blocked, workstation
    /// locked since the dictation): leave the text on the clipboard. An earlier
    /// undelivered dictation that is still protected there is kept and this one appended.
    /// </summary>
    public async Task<InsertResult> KeepForRecoveryAsync(string text, RecoveryReason reason = RecoveryReason.NotDelivered,
        long startedAt = long.MaxValue)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool append = RecoveryIsProtected(startedAt);
            ClipboardSnapshot? before = append ? null : await _target.ReadClipboardAsync().ConfigureAwait(false);
            // A paste refused because a key went down can leave this transcript on the clipboard
            // (when putting the user's content back failed): what goes back later is the user's
            // copy saved then, not the transcript.
            if (before != null && _savedPrevious is { } saved && saved.ForText == text && (!before.Readable || before.Text == text))
                before = saved.Previous;
            return await KeepForRecoveryAsync(text, append, reason, before).ConfigureAwait(false);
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
    public async Task<bool> OfferAsync(string text)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ClipboardSnapshot before = await _target.ReadClipboardAsync().ConfigureAwait(false);
            var result = await KeepForRecoveryAsync(text, false, RecoveryReason.Requested, before).ConfigureAwait(false);
            if (result.Outcome != InsertOutcome.CopiedOnly) return false;
            RecoveryAnnounced();
            return true;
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
            if (_recoveryText == null) return false;
            if (!IsOurRecoveryOnClipboard())
            {
                ForgetRecovery(); // the user has copied something since: theirs now
                return false;
            }
            long told = Math.Max(_recoveredAt, Volatile.Read(ref _announcedAt));
            if (onlyIfExpired && _clock() - told < _clearMs) return false;

            ClipboardSnapshot? before = _beforeRecovery;
            ForgetRecovery();
            bool done = before is { CanRestore: true, Text: not null }
                ? await _target.SetClipboardTextAsync(before.Text).ConfigureAwait(false)
                : await _target.ClearClipboardAsync().ConfigureAwait(false);
            if (!done) Logger.Warn("Could not remove an undelivered dictation from the clipboard");
            return done;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="appendToRecovery">Whether the protected text is still on the clipboard,
    /// decided before this insertion's own clipboard write (which changes the sequence number).</param>
    /// <param name="before">What the clipboard held before this insertion touched it, if known.</param>
    private async Task<InsertResult> KeepForRecoveryAsync(string text, bool appendToRecovery, RecoveryReason reason,
        ClipboardSnapshot? before)
    {
        _savedPrevious = null;
        string combined = text;
        int count = 1;
        ClipboardSnapshot? restoreLater = before;
        if (appendToRecovery && _recoveryText != null)
        {
            combined = Join(_recoveryText, text);
            count = _recoveryCount + 1;
            restoreLater = _beforeRecovery;
        }
        else if (before != null && _recoveryText != null && IsOurRecoveryOnClipboard())
        {
            // Replacing our own older recovery text: what goes back later is what preceded it.
            restoreLater = _beforeRecovery;
        }

        if (!await _target.SetClipboardTextAsync(combined).ConfigureAwait(false))
            return new InsertResult(InsertOutcome.Lost, Reason: reason);

        _recoveryText = combined;
        _recoveryCount = count;
        _recoverySequence = _target.ClipboardSequence;
        _recoveredAt = _clock();
        _beforeRecovery = restoreLater is { CanRestore: true } ? restoreLater : null;
        _protected = true;
        return new InsertResult(InsertOutcome.CopiedOnly, OnClipboard: true, RecoveryCount: count, Reason: reason);
    }

    private async Task<InsertResult> TypeAsync(string text, InsertionTarget target, bool protect, bool spareClipboard)
    {
        if (!target.Matches(_target.CurrentTarget()))
            return await KeepForRecoveryAsync(text, protect, RecoveryReason.TargetChanged, await BeforeAsync(protect)).ConfigureAwait(false);

        switch (_target.TypeText(text, target))
        {
            case SendResult.TargetChanged:
                return await KeepForRecoveryAsync(text, protect, RecoveryReason.TargetChanged, await BeforeAsync(protect)).ConfigureAwait(false);
            case SendResult.KeysHeld:
                return new InsertResult(InsertOutcome.KeysHeld);
            case SendResult.Failed:
                return await KeepForRecoveryAsync(text, protect, RecoveryReason.NotDelivered, await BeforeAsync(protect)).ConfigureAwait(false);
            case SendResult.Partial:
                return await KeepForRecoveryAsync(text, protect, RecoveryReason.PartlyTyped, await BeforeAsync(protect)).ConfigureAwait(false);
        }

        _savedPrevious = null;
        return new InsertResult(InsertOutcome.Inserted, Typed: true, EarlierTextKept: protect,
            TypedToSpareClipboard: spareClipboard);
    }

    /// <summary>The clipboard before a recovery write, unless the recovery text is appended to.</summary>
    private async Task<ClipboardSnapshot?> BeforeAsync(bool appending) =>
        appending ? null : await _target.ReadClipboardAsync().ConfigureAwait(false);

    private async Task<InsertResult> PasteAsync(string text, InsertOptions options, InsertionTarget target)
    {
        ClipboardSnapshot current = await _target.ReadClipboardAsync().ConfigureAwait(false);
        ClipboardSnapshot previous = current;
        // A retry after a key was held: if the clipboard still holds the transcript
        // (putting the user's content back failed) or cannot be read, the user's
        // content is the copy saved the first time. If it holds anything else, the
        // user has copied something new since, and that is what goes back.
        if (_savedPrevious is { } saved && saved.ForText == text && (!current.Readable || current.Text == text))
            previous = saved.Previous;
        _savedPrevious = (text, previous);

        if (!previous.CanRestore)
        {
            // Pasting would lose what is on the clipboard (or it cannot even be read):
            // type the text instead and leave the clipboard exactly as it is.
            return await TypeAsync(text, target, protect: false, spareClipboard: true).ConfigureAwait(false);
        }

        bool recoveryUnderneath = IsOurRecoveryOnClipboard();
        // If this paste fails, what goes back on the clipboard later is the user's own
        // content: when older undelivered text is underneath, what preceded that.
        ClipboardSnapshot? usersContent = recoveryUnderneath ? _beforeRecovery : previous;

        using IPasteOffer? offer = await _target.OfferForPasteAsync(text).ConfigureAwait(false);
        if (offer == null)
        {
            // Ctrl+V would paste whatever is on the clipboard now: type the text instead.
            return await TypeAsync(text, target, protect: false, spareClipboard: false).ConfigureAwait(false);
        }

        if (!target.Matches(_target.CurrentTarget()))
            return await KeepForRecoveryAsync(text, false, RecoveryReason.TargetChanged, usersContent).ConfigureAwait(false);

        offer.PasteSent();
        var sent = _target.SendPaste();
        if (sent == SendResult.KeysHeld)
        {
            // Nothing was pasted. Put the user's content back now; if this restore
            // fails, the retry still has the saved copy.
            ReplaceResult back = await offer.ReplaceWithAsync(previous.Text).ConfigureAwait(false);
            AfterRestore(back, recoveryUnderneath);
            return new InsertResult(InsertOutcome.KeysHeld);
        }
        if (sent == SendResult.Partial)
            return await KeepForRecoveryAsync(text, false, RecoveryReason.MaybePasted, usersContent).ConfigureAwait(false);
        if (sent != SendResult.Sent)
            return await KeepForRecoveryAsync(text, false, RecoveryReason.NotDelivered, usersContent).ConfigureAwait(false);
        _savedPrevious = null;

        // Put the user's clipboard back only once the application has taken the text:
        // a busy application that reads the clipboard late must never paste the
        // user's earlier content instead of the dictation.
        PasteRead read = await offer.WaitForReadAsync(PasteReadTimeoutMs).ConfigureAwait(false);
        if (read == PasteRead.Replaced)
        {
            // Something new was put on the clipboard before the paste read the text: the paste
            // cannot have taken the dictation, and what is there now must not be overwritten.
            // The caller offers the dictation another way (Copy last dictation).
            AfterRestore(ReplaceResult.LeftAlone, recoveryUnderneath);
            return new InsertResult(InsertOutcome.Lost, Reason: RecoveryReason.ClipboardChanged);
        }
        if (read == PasteRead.NotRead)
        {
            // Nothing took the text: most likely no text field had the cursor. It stays on
            // the clipboard like any undelivered dictation (removed after its time).
            return await KeepForRecoveryAsync(text, false, RecoveryReason.MaybePasted, usersContent).ConfigureAwait(false);
        }
        // A moment more, for applications that read several formats one after another.
        await _delay(read == PasteRead.Read ? Math.Clamp(options.ClipboardRestoreDelayMs, 50, 1000) : UnseenPasteRestoreMs).ConfigureAwait(false);
        ReplaceResult restore = await offer.ReplaceWithAsync(previous.Text).ConfigureAwait(false);
        AfterRestore(restore, recoveryUnderneath);
        bool restored = restore != ReplaceResult.Failed;
        if (!restored)
        {
            // The transcript is still on the clipboard (it has been read, so it is ordinary
            // text there). Treat it like undelivered text so that it is removed (and the
            // user's text put back) when its time is up, but do not make later dictations
            // work around it. If something else replaces it first, that is left alone.
            await offer.KeepAsync().ConfigureAwait(false);
            _recoveryText = text;
            _recoveryCount = 1;
            _recoverySequence = _target.ClipboardSequence;
            _recoveredAt = _clock();
            _beforeRecovery = usersContent;
            _protected = false;
        }
        return new InsertResult(InsertOutcome.Inserted, OnClipboard: !restored, ClipboardNotRestored: !restored);
    }

    /// <summary>Keeps track of older undelivered text that a paste put back (or lost).</summary>
    private void AfterRestore(ReplaceResult result, bool recoveryUnderneath)
    {
        if (!recoveryUnderneath) return;
        if (result == ReplaceResult.Replaced) _recoverySequence = _target.ClipboardSequence; // back where it was
        else ForgetRecovery(); // replaced by someone else's content, or lost
    }

    private bool IsOurRecoveryOnClipboard() => _recoveryText != null && _target.ClipboardSequence == _recoverySequence;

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
        _protected = false;
    }

    private static string Join(string earlier, string next) =>
        earlier.Length == 0 || char.IsWhiteSpace(earlier[^1]) ? earlier + next : earlier + " " + next;
}
