using System.Diagnostics;
using System.IO;
using System.Threading.Channels;

namespace WinDictate.Core;

public enum CopyLastResult { Copied, Expired, Failed }

/// <summary>Timing knobs. The defaults are the app's; tests shorten them.</summary>
public sealed record DictationTimings
{
    /// <summary>The listening overlay waits this long, so accidental taps show nothing.</summary>
    public int OverlayDelayMs { get; init; } = 180;

    /// <summary>If the microphone is still not capturing by then, say it is opening.</summary>
    public int SlowMicNoticeMs { get; init; } = 700;

    /// <summary>When modifier keys stay held this long after a dictation, stop waiting
    /// and leave the text on the clipboard instead of inserting it.</summary>
    public int ModifierWaitLimitMs { get; init; } = 4000;

    /// <summary>How often a waiting insertion re-checks recording and key state.</summary>
    public int InsertPollMs { get; init; } = 25;

    /// <summary>A hands-free recording says so this long before the recording limit ends it.</summary>
    public int EndingSoonMs { get; init; } = 30_000;

    /// <summary>Give up on a microphone that has still not opened this long after the
    /// hotkey was released, so one hung device cannot hold up later dictations.</summary>
    public int MicOpenTimeoutMs { get; init; } = 10_000;

    /// <summary>After the user is told that a dictation is waiting on the clipboard,
    /// later dictations leave the clipboard alone for this long (see <see cref="TextInserter"/>).</summary>
    public int RecoveryProtectMs { get; init; } = TextInserter.DefaultProtectMs;

    /// <summary>...and it is removed from the clipboard this long after the user was told.</summary>
    public int RecoveryClearMs { get; init; } = TextInserter.DefaultClearMs;

    /// <summary>How long the last dictation can still be copied from the tray
    /// menu (it is kept in memory only, then forgotten).</summary>
    public int LastDictationKeepMs { get; init; } = 120_000;

    /// <summary>How long ordinary results stay up, and notices the user must read.</summary>
    public int FlashHoldMs { get; init; } = 700;
    public int NoticeHoldMs { get; init; } = 2500;
}

/// <summary>
/// Orchestrates dictation: hotkey held (or tapped, hands-free) -> record -> transcribe
/// locally -> insert. Nothing is sent anywhere: there is no cleanup service and
/// no transcript history in this build, and audio lives in memory only (the
/// buffers are zeroed once a dictation is finished with).
///
/// Recording is decoupled from processing, so a new recording can start while
/// earlier ones are still being transcribed. Finished recordings enter a
/// two-stage queue (transcription, then insertion); each stage handles one
/// dictation at a time in the order spoken, so results are inserted in that
/// order while a later one can be transcribed as an earlier one waits. Nothing
/// is inserted while a recording is in progress or a modifier key is held
/// (Ctrl+V would become Ctrl+Alt+V), and nothing is inserted unless keyboard
/// focus is still in the window (and, where Windows exposes it, the control)
/// where the dictation was started. A transcript that cannot be inserted is
/// left on the clipboard and the overlay says so; none is dropped silently.
///
/// Threading: OnSessionStarted/OnSessionEnded come from the hotkey monitor,
/// usually on the keyboard-hook thread while the monitor's lock is held, so they
/// only record state and hand work to the thread pool. All slow work (opening
/// the microphone, speech recognition, clipboard, SendInput) runs on worker threads.
/// Overlay calls only post to the UI thread; they are made under this class's
/// lock so they reach the screen in the order decided.
/// </summary>
public sealed class DictationController : IDisposable
{
    /// <summary>Tray status text; raised on any thread.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>This hotkey session must end now (the recording time limit was reached,
    /// or the microphone was lost); the app asks the hotkey monitor to stop it.</summary>
    public event Action<long>? SessionStopRequested;

    /// <summary>The speech model cannot be used (missing, damaged or not the approved file).
    /// Raised once, on a worker thread, with what the check found and a message for the user.</summary>
    public event Action<ModelCheck, string>? ModelUnavailable;

    /// <summary>Raised from a worker after a load attempt, even while a recording owns the tray.</summary>
    internal event Action? ModelStateChanged;
    private volatile bool _modelLoadFailed;
    internal bool ModelLoadFailed => _modelLoadFailed && !_speech.IsReady;

    private const int OverlayFadeMs = 350; // the indicator's fade-out after a notice

    private readonly IDictationOverlay _overlay;
    private readonly IDictationPlatform _platform;
    private readonly ISpeechToText _speech;
    private readonly TextInserter _inserter;
    private readonly DictationTimings _timings;
    private volatile AppSettings _settings; // private snapshot; replaced, never mutated

    private readonly object _lock = new();
    private bool _disposed;
    private Session? _recording;      // the session being recorded, if any
    private int _inFlight;            // ended sessions not yet fully processed
    private string? _pipelineStatus;  // latest status of the queue while it is busy
    private string? _deferredNotice;  // notice that arrived during a recording
    private long? _deferredRecoverySequence;
    private long _noticeUntil;        // a notice owns the overlay until this tick count
    private int _contextEpoch;        // automatic delivery requires an uninterrupted desktop
    private int _desktopEpoch;        // includes the interval while the recorder is stopping
    private bool _locked;
    private bool _suspended;
    private string? _lastText;        // the last dictation, memory only, for "Copy last dictation"
    private long? _lastRecoverySequence;
    private long _lastTextUntil;      // ...available until this tick count
    private int _modelProblemRaised;

    // Stage one receives each ended session's "finish recording" task in the
    // order spoken; stage two receives transcribed dictations in the same order.
    private readonly Channel<Task<Job?>> _recorded =
        Channel.CreateUnbounded<Task<Job?>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<Job> _transcribed =
        Channel.CreateUnbounded<Job>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _transcribeLoop;
    private readonly Task _insertLoop;

    public DictationController(
        AppSettings settings,
        IDictationOverlay overlay,
        IDictationPlatform platform,
        ISpeechToText speech,
        ITextTarget textTarget,
        DictationTimings? timings = null)
    {
        _settings = settings.Clone();
        _overlay = overlay;
        _platform = platform;
        _speech = speech;
        _timings = timings ?? new DictationTimings();
        _inserter = new TextInserter(textTarget, protectMs: _timings.RecoveryProtectMs, clearMs: _timings.RecoveryClearMs);
        _transcribeLoop = Task.Run(() => TranscribeLoopAsync(_shutdown.Token));
        _insertLoop = Task.Run(() => InsertLoopAsync(_shutdown.Token));
    }

    /// <summary>Starts loading the model in the background. Call after subscribing to <see cref="StatusChanged"/>.</summary>
    public void Start() => _ = Task.Run(WarmUpModelAsync);

    public void UpdateSettings(AppSettings settings) => _settings = settings.Clone();

    internal void OnDesktopInterrupted()
    {
        lock (_lock)
        {
            _desktopEpoch++;
            _contextEpoch++;
        }
    }

    /// <summary>
    /// The workstation locked or disconnected (true), or is back (false). While
    /// away, finished dictations wait; any dictation finished before the lock is
    /// put on the clipboard with a notice instead of being typed into whatever
    /// has focus afterwards.
    /// </summary>
    public void SetWorkstationLocked(bool locked)
    {
        lock (_lock)
        {
            if (locked && !_locked) _contextEpoch++;
            _locked = locked;
            // An unlock means the system is running, even if a resume event was missed.
            if (!locked) _suspended = false;
        }
    }

    /// <summary>The system is suspending (true) or has resumed (false); see <see cref="SetWorkstationLocked"/>.</summary>
    public void SetSuspended(bool suspended)
    {
        lock (_lock)
        {
            if (suspended && !_suspended) _contextEpoch++;
            _suspended = suspended;
        }
    }

    // ----- Model warm-up (thread pool: the UI thread must never wait for it) -----

    private async Task WarmUpModelAsync()
    {
        try
        {
            var progress = new InlineProgress(s => StatusChanged?.Invoke(s));
            await EnsureModelReadyAsync(progress, _shutdown.Token).ConfigureAwait(false);
            if (IsIdle()) StatusChanged?.Invoke("Ready");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (ModelUnavailableException ex)
        {
            StatusChanged?.Invoke("Speech model problem");
            if (Interlocked.Exchange(ref _modelProblemRaised, 1) == 0) ModelUnavailable?.Invoke(ex.Check, ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Error("Model warm-up failed", ex);
            StatusChanged?.Invoke("Model not ready, check log");
        }
    }

    private async Task EnsureModelReadyAsync(IProgress<string> progress, CancellationToken ct)
    {
        try
        {
            await _speech.EnsureReadyAsync(progress, ct).ConfigureAwait(false);
            _modelLoadFailed = false;
        }
        catch (Exception ex) when (ex is not ModelUnavailableException && !ct.IsCancellationRequested)
        {
            _modelLoadFailed = true;
            throw;
        }
        finally
        {
            if (!ct.IsCancellationRequested) ModelStateChanged?.Invoke();
        }
    }

    // ----- Hotkey held (hook thread, under the hotkey monitor's lock) -----

    public void OnSessionStarted(long hotkeyId)
    {
        var settings = _settings;
        var session = new Session(hotkeyId, settings, _platform.CurrentTarget());
        Session? stale;
        lock (_lock)
        {
            if (_disposed) return;
            stale = _recording; // the monitor always ends a session before the next starts
            session.DesktopEpoch = _desktopEpoch;
            _recording = session;
            // Someone is dictating, so the system is awake and unlocked (the hotkey
            // cannot be seen on the lock screen) even if a resume or unlock event was
            // missed; otherwise every finished dictation would wait forever.
            _suspended = false;
            _locked = false;
        }
        if (stale != null) Abandon(stale);

        session.MicTask = Task.Run(() => OpenMicrophone(session));
        int maxMs = Math.Max(5, settings.MaxRecordSeconds) * 1000;
        session.MaxTimer = new System.Threading.Timer(_ => OnMaxDuration(session), null, maxMs, Timeout.Infinite);
        session.OverlayTimer = new System.Threading.Timer(_ => OnOverlayDue(session), null, _timings.OverlayDelayMs, Timeout.Infinite);
        session.SlowMicTimer = new System.Threading.Timer(_ => OnSlowMicrophone(session), null, _timings.SlowMicNoticeMs, Timeout.Infinite);
    }

    /// <summary>
    /// The hotkey was tapped, so this session goes on without being held. From here the
    /// indicator always says in words how to stop it, whichever style is chosen.
    /// </summary>
    /// <param name="hotkeyText">The hotkey as shown to the user, for example "Ctrl+Alt".</param>
    public void OnSessionHandsFree(long hotkeyId, string hotkeyText)
    {
        Session session;
        bool micFailed;
        lock (_lock)
        {
            if (_recording == null || _recording.HotkeyId != hotkeyId) return;
            session = _recording;
            micFailed = session.MicFailed;
            session.HandsFree = true;
            session.OverlayDue = true;
            SetHintLocked(session, $"{hotkeyText} to stop");
            long dueMs = Math.Max(5, session.Settings.MaxRecordSeconds) * 1000L - _timings.EndingSoonMs - session.Held.ElapsedMilliseconds;
            if (dueMs > 0)
                session.EndingSoonTimer = new System.Threading.Timer(_ => OnEndingSoon(session), null, dueMs, Timeout.Infinite);
        }
        // Nobody is holding a key, so a session without a microphone would never end.
        if (micFailed) _ = Task.Run(() => SessionStopRequested?.Invoke(hotkeyId));
    }

    private void OnEndingSoon(Session session)
    {
        lock (_lock)
        {
            if (!session.Ended) SetHintLocked(session, $"Stops in {_timings.EndingSoonMs / 1000} seconds", endingSoon: true);
        }
    }

    private void SetHintLocked(Session session, string hint, bool endingSoon = false)
    {
        session.Hint = hint;
        if (session.ListeningShown) _overlay.UpdateListeningHint(session.Target.Window, hint, endingSoon);
        else ShowListeningIfDueLocked(session);
    }

    private IAudioCapture? OpenMicrophone(Session session)
    {
        IAudioCapture? recorder = null;
        try
        {
            // The desktop can change after the key event but before this worker runs.
            bool interrupted;
            lock (_lock) interrupted = session.DesktopEpoch != _desktopEpoch || !_platform.IsInputDesktop();
            if (interrupted)
            {
                SessionStopRequested?.Invoke(session.HotkeyId);
                return null;
            }
            recorder = _platform.CreateRecorder();
            recorder.LevelChanged += peak => OnLevel(session, peak);
            recorder.CaptureStarted += () => OnCaptureStarted(session);
            recorder.CaptureLost += () => OnCaptureLost(session);
            recorder.Start(_platform.ResolveMicrophone(session.Settings));
            return recorder; // stopped by FinishRecordingAsync (or Abandon), whenever the session ends
        }
        catch (Exception ex)
        {
            Logger.Error("Could not start microphone", ex);
            try { recorder?.Dispose(); } catch { }
            bool endIt;
            lock (_lock)
            {
                session.MicFailed = true;
                endIt = session.HandsFree && !session.Ended;
                if (ReferenceEquals(_recording, session))
                {
                    session.MicFailureShown = true;
                    _overlay.Flash("No microphone", false, _timings.FlashHoldMs);
                }
            }
            if (endIt) SessionStopRequested?.Invoke(session.HotkeyId);
            return null;
        }
    }

    // "Listening…" appears only once the microphone really delivers audio (a
    // Bluetooth headset can take a second or more) and never for a quick tap.
    private void OnCaptureStarted(Session session)
    {
        lock (_lock)
        {
            if (session.Ended || session.CaptureStarted) return;
            session.CaptureStarted = true;
            ShowListeningIfDueLocked(session);
        }
        StatusChanged?.Invoke("Listening…");
    }

    private void OnOverlayDue(Session session)
    {
        lock (_lock)
        {
            if (session.Ended) return;
            session.OverlayDue = true;
            ShowListeningIfDueLocked(session);
        }
    }

    private void ShowListeningIfDueLocked(Session session)
    {
        if (!session.OverlayDue || !session.CaptureStarted || session.ListeningShown) return;
        // A new indicator replaces the previous notice. Its clipboard deadline is separate.
        _noticeUntil = 0;
        session.ListeningShown = true;
        _overlay.ShowListening(session.Target.Window, session.Hint);
    }

    private void OnSlowMicrophone(Session session)
    {
        lock (_lock)
        {
            if (session.Ended || session.CaptureStarted || session.MicFailed) return;
            _noticeUntil = 0; // Opening replaces a previous notice, just like listening.
            _overlay.ShowStatus("Opening microphone…");
        }
    }

    private void OnLevel(Session session, float peak)
    {
        if (session.ListeningShown && !session.Ended) _overlay.SetLevel(peak);
    }

    private void OnMaxDuration(Session session)
    {
        lock (_lock)
        {
            if (session.Ended) return;
        }
        Logger.Warn($"Recording hit the {session.Settings.MaxRecordSeconds}s limit, stopping");
        // The hotkey monitor ends the session (Stopped) and ignores the still-held
        // keys; its SessionEnded event then finishes this session as usual.
        SessionStopRequested?.Invoke(session.HotkeyId);
    }

    /// <summary>
    /// The microphone was unplugged or stopped delivering audio mid-recording.
    /// The session ends straight away, so the indicator never shows "listening"
    /// for a microphone that is no longer capturing; its audio is discarded.
    /// </summary>
    private void OnCaptureLost(Session session)
    {
        lock (_lock)
        {
            if (session.Ended) return;
            session.MicLost = true;
        }
        SessionStopRequested?.Invoke(session.HotkeyId);
    }

    // ----- Hotkey released or cancelled (hook, watchdog, timer or UI thread) -----

    public void OnSessionEnded(long hotkeyId, SessionEndReason reason)
    {
        Session session;
        lock (_lock)
        {
            if (_recording == null || _recording.HotkeyId != hotkeyId) return;
            session = _recording;
            _recording = null;
            session.Ended = true;
            session.EndReason = reason;
            session.HeldMs = session.Held.ElapsedMilliseconds;
            session.Epoch = _contextEpoch;
            _inFlight++;
            // Queued here, under the lock, so the queue order is the order spoken.
            // The microphone is stopped straight away on the thread pool.
            _recorded.Writer.TryWrite(Task.Run(() => FinishRecordingAsync(session)));
            if (_deferredNotice != null)
            {
                ShowNoticeLocked(_deferredNotice, _deferredRecoverySequence);
                _deferredNotice = null;
                _deferredRecoverySequence = null;
            }
        }
        session.DisposeTimers();
    }

    private async Task<Job?> FinishRecordingAsync(Session session)
    {
        var settings = session.Settings;
        Task opened;
        using (var giveUp = new CancellationTokenSource())
        {
            opened = await Task.WhenAny(session.MicTask, Task.Delay(_timings.MicOpenTimeoutMs, giveUp.Token)).ConfigureAwait(false);
            giveUp.Cancel(); // the microphone answered (or not): stop the timer either way
        }
        if (opened != session.MicTask)
        {
            // A hung driver must not hold up every later dictation in the queue.
            Logger.Warn($"Microphone did not open within {_timings.MicOpenTimeoutMs / 1000} s; dictation discarded");
            CloseWhenOpened(session.MicTask);
            SessionFeedback("Microphone not responding");
            return null;
        }
        IAudioCapture? recorder;
        try { recorder = await session.MicTask.ConfigureAwait(false); }
        catch (Exception ex)
        {
            Logger.Error("Opening the microphone failed", ex);
            recorder = null;
        }

        bool micFailed, micFailureShown;
        lock (_lock)
        {
            micFailed = session.MicFailed;
            micFailureShown = session.MicFailureShown;
        }

        // The hotkey monitor already accepted the tap that latched hands-free.
        // The hold threshold is only for filtering accidental hold-to-talk taps.
        bool deliberate = session.HandsFree || session.HeldMs >= settings.MinHoldMs;
        if (recorder == null)
        {
            if (micFailed && !micFailureShown && deliberate) SessionFeedback("No microphone");
            else if (!micFailureShown) SessionDone();
            return null;
        }

        RecordingResult rec;
        try { rec = recorder.Stop(); }
        catch (Exception ex)
        {
            Logger.Error($"Stopping the microphone failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            SessionFeedback("Microphone disconnected");
            return null;
        }
        finally { recorder.Dispose(); }

        bool micLost;
        lock (_lock)
        {
            micLost = session.MicLost;
            if (session.EndReason.KeepsAudio() &&
                (session.DesktopEpoch != _desktopEpoch || !_platform.IsInputDesktop()))
                session.EndReason = SessionEndReason.Cancelled;
        }
        if (micLost)
        {
            // Unplugged or silent mid-sentence: the audio is incomplete, so it is not used.
            Forget(rec);
            SessionFeedback("Microphone disconnected");
            return null;
        }
        if (session.EndReason == SessionEndReason.KeysLost)
        {
            // The release never reached the hook (secure desktop, UAC prompt,
            // elevated window): nothing heard since then is meant for insertion.
            Logger.Warn("Dictation cancelled: the hotkey was no longer held but its release never arrived");
            Forget(rec);
            SessionFeedback("Cancelled · hotkey interrupted");
            return null;
        }
        if (!session.CaptureStarted && session.EndReason.KeepsAudio())
        {
            // Released before the microphone delivered any audio (a slow Bluetooth
            // headset): there is nothing to transcribe, so say why.
            Forget(rec);
            if (deliberate) SessionFeedback("Microphone not ready");
            else SessionDone();
            return null;
        }
        if (session.EndReason == SessionEndReason.Cancelled || !deliberate)
        {
            // Quick taps and AltGr-style cancels vanish silently; a deliberate
            // cancel, including Esc before the first hands-free buffer, gets feedback.
            Forget(rec);
            if (session.EndReason == SessionEndReason.Cancelled && deliberate) SessionFeedback("Cancelled");
            else SessionDone();
            return null;
        }
        // Reject only clips without real voiced audio; a quiet microphone or a
        // long clip with pauses used to fail the old whole-clip average.
        if (rec.DurationSeconds < 0.3 || !SpeechGate.HasVoice(rec, settings))
        {
            Forget(rec);
            SessionFeedback("No speech detected");
            return null;
        }

        PipelineStatus("Transcribing…");
        return new Job(rec, settings, session.Epoch, session.Target, session.StartedAt);
    }

    /// <summary>Overwrites a recording's audio with zeros once it is no longer needed.</summary>
    private static void Forget(RecordingResult recording) => Array.Clear(recording.WavBytes);

    // ----- Stage one: transcription, one at a time, in order -----

    private async Task TranscribeLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var finishing in _recorded.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Job? job = null;
                try
                {
                    job = await finishing.ConfigureAwait(false);
                    if (job != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        job.Text = await TranscribeAsync(job, ct).ConfigureAwait(false);
                        if (job.Text.Length == 0)
                        {
                            PipelineFlash("No speech detected", false);
                            job = null;
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (ModelUnavailableException ex)
                {
                    PipelineNotice("Speech model problem");
                    if (Interlocked.Exchange(ref _modelProblemRaised, 1) == 0) ModelUnavailable?.Invoke(ex.Check, ex.Message);
                    job = null;
                }
                catch (Exception ex)
                {
                    Logger.Error("Dictation pipeline failed", ex);
                    PipelineNotice("Error, see log");
                    job = null;
                }
                finally
                {
                    // The audio has been transcribed (or failed): it is not needed again.
                    if (finishing.IsCompletedSuccessfully && finishing.Result is { } done) Forget(done.Recording);
                }

                if (job == null || !_transcribed.Writer.TryWrite(job))
                    ItemDone();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            // Shutdown can interrupt the reader with completed or still-closing recordings queued.
            while (_recorded.Reader.TryRead(out var pending))
            {
                try
                {
                    if (await pending.ConfigureAwait(false) is { } abandoned) Forget(abandoned.Recording);
                }
                catch (Exception ex) { Logger.ErrorSummary("Discarding queued recording failed", ex); }
            }
        }
    }

    private async Task<string> TranscribeAsync(Job job, CancellationToken ct)
    {
        if (!_speech.IsReady)
        {
            // The warm-up has not finished yet (or it failed): load here, with progress.
            PipelineStatus("Loading speech model…");
            await EnsureModelReadyAsync(new InlineProgress(PipelineStatus), ct).ConfigureAwait(false);
        }
        PipelineStatus("Transcribing…");

        string text;
        using (var wav = new MemoryStream(job.Recording.WavBytes, 0, job.Recording.WavBytes.Length, writable: false, publiclyVisible: true))
            text = await _speech.TranscribeAsync(wav, job.Settings, ct).ConfigureAwait(false);
        // The raw local transcript is used directly: there is no cleanup step in this build.
        return TranscriptText.ForInsertion(text, job.Settings.AddTrailingSpace);
    }

    // ----- Stage two: insertion, one at a time, in order -----

    private async Task InsertLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _transcribed.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await DeliverAsync(job, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Type and code only: an exception message on an insertion path could quote text.
                    Logger.ErrorSummary("Text insertion failed", ex);
                    await KeepForRecoveryAsync(job).ConfigureAwait(false);
                }
                finally
                {
                    ItemDone();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task DeliverAsync(Job job, CancellationToken ct)
    {
        Stopwatch? keysHeld = null;
        while (true)
        {
            var readiness = CheckReadiness(job);
            if (readiness == Readiness.Ready)
            {
                PipelineStatus("Inserting…");
                var result = await _inserter.InsertAsync(job.Text, InsertOptions.From(job.Settings), job.Target,
                    job.StartedAt, () => !ct.IsCancellationRequested && CheckReadiness(job) == Readiness.Ready).ConfigureAwait(false);
                if (result.Outcome != InsertOutcome.KeysHeld)
                {
                    Report(job, result);
                    return;
                }
                if (result.OnClipboard) ScheduleRecoveryClear();
                ct.ThrowIfCancellationRequested();
                readiness = CheckReadiness(job);
                if (readiness == Readiness.Ready) readiness = Readiness.KeysHeld;
            }

            if (readiness == Readiness.ContextChanged)
            {
                Logger.Info("Desktop or session changed since this dictation: keeping it on the clipboard instead of inserting");
                await KeepForRecoveryAsync(job).ConfigureAwait(false);
                return;
            }

            if (readiness == Readiness.KeysHeld)
            {
                keysHeld ??= Stopwatch.StartNew();
                if (keysHeld.ElapsedMilliseconds >= _timings.ModifierWaitLimitMs)
                {
                    Logger.Warn("Modifier keys stayed held after a dictation: keeping it on the clipboard instead of inserting");
                    await KeepForRecoveryAsync(job).ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                keysHeld = null; // recording or away: the user is busy, so no deadline
            }

            await Task.Delay(_timings.InsertPollMs, ct).ConfigureAwait(false);
        }
    }

    private Readiness CheckReadiness(Job job)
    {
        lock (_lock)
        {
            if (_locked || _suspended) return Readiness.Away;
            if (!_platform.IsInputDesktop())
            {
                if (job.Epoch == _contextEpoch) _contextEpoch++;
                return Readiness.Away;
            }
            if (job.Epoch != _contextEpoch) return Readiness.ContextChanged;
            if (_recording != null) return Readiness.Recording;
        }
        return _platform.ModifierKeysHeld() ? Readiness.KeysHeld : Readiness.Ready;
    }

    private async Task KeepForRecoveryAsync(Job job)
    {
        InsertResult result;
        try { result = await _inserter.KeepForRecoveryAsync(job.Text, startedAt: job.StartedAt).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // Type and code only: an exception message on a clipboard path could quote content.
            Logger.ErrorSummary("Could not leave the dictation on the clipboard", ex);
            result = new InsertResult(InsertOutcome.Lost);
        }
        Report(job, result);
    }

    private void Report(Job job, InsertResult result)
    {
        // Counts and durations only: the text itself is never logged or stored.
        int words = job.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        string counted = words == 1 ? "1 word" : $"{words} words";
        double seconds = job.Recording.DurationSeconds;
        RememberLast(job.Text, result.RecoverySequence);
        if (result.ClipboardNotRestored)
            ScheduleRecoveryClear(immediate: result.Outcome == InsertOutcome.Lost);

        switch (result.Outcome)
        {
            case InsertOutcome.Inserted:
                bool typedInstead = result.Typed && !InsertOptions.From(job.Settings).TypeMode;
                Logger.Info($"Dictated {seconds:F1}s of audio into {words} words" +
                            (result.TypedToSpareClipboard ? " (typed: the clipboard held other content)"
                             : typedInstead ? " (typed instead of pasted)" : "") +
                            (result.ClipboardNotRestored ? "; the previous clipboard could not be restored" : ""));
                PipelineFlash(result.EarlierTextKept ? $"Inserted {counted} · earlier dictation still in clipboard"
                            : result.ClipboardNotRestored ? $"Inserted {counted} · clipboard not restored"
                            : $"Inserted {counted}", true);
                break;
            case InsertOutcome.CopiedOnly:
                Logger.Warn($"Could not insert {words} words ({result.Reason}); left them on the clipboard");
                bool several = result.RecoveryCount > 1; // the clipboard also holds earlier undelivered text
                string held = several ? $"{result.RecoveryCount} dictations" : counted;
                string whole = several ? held : "full text";
                PipelineNotice(result.Reason switch
                {
                    RecoveryReason.TargetChanged => $"Focus moved · {held} in clipboard — press Ctrl+V",
                    RecoveryReason.PartlyTyped => $"Partly typed · {whole} in clipboard — check, then Ctrl+V",
                    RecoveryReason.MaybePasted => $"May have been inserted · {held} in clipboard — check, then Ctrl+V",
                    _ => $"Not inserted · {held} in clipboard — press Ctrl+V"
                }, result.RecoverySequence);
                break;
            case InsertOutcome.Lost when result.Reason == RecoveryReason.ClipboardChanged:
                // Another program put something on the clipboard just before the paste read the
                // dictation. That was left alone; the dictation can still be copied from the tray.
                Logger.Warn($"Did not insert {words} words: the clipboard changed before the paste read them; left the clipboard alone");
                PipelineNotice("Clipboard changed · not pasted — use Copy last dictation in the tray menu");
                break;
            case InsertOutcome.Lost when result.Reason == RecoveryReason.PartlyTyped:
                Logger.Warn("Typing stopped part-way and the full dictation could not be placed on the clipboard");
                PipelineNotice("Partly typed · check the text and use Copy last dictation");
                break;
            case InsertOutcome.Lost when result.Reason == RecoveryReason.MaybePasted:
                Logger.Warn("Paste unconfirmed and the dictation could not be kept on the clipboard");
                PipelineNotice("May have been inserted · check before using Copy last dictation");
                break;
            default:
                Logger.Warn("Could not complete insertion or automatic clipboard recovery");
                PipelineNotice("Couldn't insert · use Copy last dictation");
                break;
        }
    }


    private void ItemDone()
    {
        bool idle;
        lock (_lock)
        {
            _inFlight = Math.Max(0, _inFlight - 1);
            idle = _inFlight == 0;
            if (idle) _pipelineStatus = null;
            idle &= _recording == null;
        }
        if (idle) StatusChanged?.Invoke("Ready");
    }

    private bool IsIdle()
    {
        lock (_lock) return _recording == null && _inFlight == 0;
    }

    // ----- Overlay arbitration -----
    // A recording owns the overlay. Results of earlier dictations wait their
    // turn: statuses and ordinary results are skipped while a recording or a
    // notice is showing; a notice (something the user must act on) that arrives
    // during a recording is shown as soon as that recording ends.

    private bool NoticeShowingLocked => Environment.TickCount64 < _noticeUntil;

    private void PipelineStatus(string text)
    {
        bool tray;
        lock (_lock)
        {
            _pipelineStatus = text;
            tray = _recording == null;
            if (tray && !NoticeShowingLocked) _overlay.ShowStatus(text);
        }
        if (tray) StatusChanged?.Invoke(text);
    }

    private void PipelineFlash(string text, bool success)
    {
        lock (_lock)
        {
            if (_recording != null || NoticeShowingLocked) return;
            _overlay.Flash(text, success, _timings.FlashHoldMs);
        }
    }

    private void PipelineNotice(string text, long? recoverySequence = null)
    {
        lock (_lock)
        {
            if (_recording != null)
            {
                // Only one notice is kept for when the recording ends. Text waiting on
                // the clipboard is the one the user must act on, so another problem
                // does not replace it.
                if (recoverySequence.HasValue || !_deferredRecoverySequence.HasValue)
                {
                    _deferredNotice = text;
                    _deferredRecoverySequence = recoverySequence;
                }
                return;
            }
            ShowNoticeLocked(text, recoverySequence);
        }
    }

    private void ShowNoticeLocked(string text, long? recoverySequence)
    {
        if (recoverySequence is long expected)
        {
            if (_inserter.ClipboardSequence == expected)
                _inserter.RecoveryAnnounced();
            else
                text = expected == _lastRecoverySequence && CanCopyLastDictation
                    ? "Clipboard replaced · check before using Copy last dictation"
                    : "Clipboard replaced · check the destination";
            ScheduleRecoveryClear();
        }
        _overlay.Flash(text, false, _timings.NoticeHoldMs);
        _noticeUntil = Environment.TickCount64 + _timings.NoticeHoldMs + OverlayFadeMs;
    }

    // ----- Undelivered text and the last dictation (memory only, time-limited) -----

    /// <summary>Removes undelivered text from the clipboard once its time is up (the inserter decides whether it is).</summary>
    private void ScheduleRecoveryClear(bool immediate = false)
    {
        _ = Task.Delay(immediate ? 50 : _timings.RecoveryClearMs + 50, _shutdown.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) await Task.Delay(500, _shutdown.Token).ConfigureAwait(false);
                    if (await _inserter.ClearExpiredRecoveryAsync().ConfigureAwait(false)) break;
                }
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
            catch (Exception ex) { Logger.Warn($"Clearing an undelivered dictation failed: {ex.GetType().Name}"); }
        }, TaskScheduler.Default);
    }

    /// <summary>Keeps the last dictation in memory for a short while, for "Copy last dictation".</summary>
    private void RememberLast(string text, long? recoverySequence)
    {
        long until = Environment.TickCount64 + _timings.LastDictationKeepMs;
        lock (_lock)
        {
            _lastText = text;
            _lastRecoverySequence = recoverySequence;
            _lastTextUntil = until;
        }
        _ = Task.Delay(_timings.LastDictationKeepMs + 50, _shutdown.Token).ContinueWith(_ =>
        {
            lock (_lock)
            {
                if (_lastText != null && Environment.TickCount64 >= _lastTextUntil) _lastText = null;
            }
        }, TaskScheduler.Default);
    }

    /// <summary>True while the last dictation can still be copied.</summary>
    public bool CanCopyLastDictation
    {
        get
        {
            lock (_lock) return _lastText != null && Environment.TickCount64 < _lastTextUntil;
        }
    }

    /// <summary>
    /// Puts the last dictation on the clipboard (for when a paste went
    /// nowhere, for example because the cursor was not in a text box). It is
    /// removed again like undelivered text.
    /// </summary>
    public async Task<bool> CopyLastDictationAsync() =>
        await CopyLastDictationResultAsync().ConfigureAwait(false) == CopyLastResult.Copied;

    /// <summary>Distinguishes a stale menu selection from a clipboard failure that can be retried.</summary>
    public async Task<CopyLastResult> CopyLastDictationResultAsync()
    {
        string text;
        long? retained, written;
        lock (_lock)
        {
            if (_lastText == null || Environment.TickCount64 >= _lastTextUntil) return CopyLastResult.Expired;
            text = _lastText;
            retained = _lastRecoverySequence;
        }
        try
        {
            var result = await _inserter.OfferLastAsync(text, retained).ConfigureAwait(false);
            if (result.ClipboardNotRestored) ScheduleRecoveryClear(immediate: true);
            written = result.RecoverySequence;
            if (written == null) return CopyLastResult.Failed;
        }
        catch (Exception ex)
        {
            Logger.ErrorSummary("Copy last dictation failed", ex);
            return CopyLastResult.Failed;
        }
        lock (_lock)
        {
            if (_recording == null) ShowNoticeLocked("Copied · last dictation in clipboard — press Ctrl+V", written);
            else ScheduleRecoveryClear();
            if (_inserter.ClipboardSequence != written) return CopyLastResult.Failed;
        }
        return CopyLastResult.Copied;
    }

    /// <summary>Feedback about a session that just ended; dropped if a newer recording already owns the overlay.</summary>
    private void SessionFeedback(string text) => PipelineFlash(text, false);

    /// <summary>A session ended with nothing to say (quick tap): go back to the queue's status, or hide.</summary>
    private void SessionDone()
    {
        lock (_lock)
        {
            if (_recording != null || NoticeShowingLocked) return;
            if (_pipelineStatus != null) _overlay.ShowStatus(_pipelineStatus);
            else _overlay.Hide();
        }
    }

    private void Abandon(Session session)
    {
        lock (_lock)
        {
            session.Ended = true;
        }
        session.DisposeTimers();
        CloseWhenOpened(session.MicTask);
    }

    /// <summary>Stops and frees a microphone whenever its (possibly slow) open finishes.</summary>
    private static void CloseWhenOpened(Task<IAudioCapture?> micTask) =>
        _ = micTask.ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
            try { Forget(t.Result.Stop()); } catch (Exception ex) { Logger.ErrorSummary("Closing microphone failed", ex); }
            t.Result.Dispose();
        }, TaskScheduler.Default);

    public void Dispose()
    {
        Session? session;
        int unfinished;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            session = _recording;
            _recording = null;
            unfinished = _inFlight;
        }
        if (session != null) Abandon(session);
        if (unfinished > 0)
            Logger.Warn($"Quitting with {unfinished} dictation(s) not yet inserted; they are discarded");

        _shutdown.Cancel();
        _recorded.Writer.TryComplete();
        _transcribed.Writer.TryComplete();
        bool stopped;
        try { stopped = Task.WaitAll(new[] { _transcribeLoop, _insertLoop }, TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { stopped = true; }
        // Free the model only when no transcription can still be using it.
        if (stopped) _speech.Dispose();

        // Nothing dictated outlives the app: undelivered text still on the
        // clipboard is removed (briefly waited for, so quitting never hangs),
        // and the last dictation is forgotten.
        try { _inserter.ClearRecoveryNowAsync().Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { }
        lock (_lock) _lastText = null;
    }

    private enum Readiness { Ready, Recording, KeysHeld, Away, ContextChanged }

    private sealed class Session
    {
        public Session(long hotkeyId, AppSettings settings, InsertionTarget target)
        {
            HotkeyId = hotkeyId;
            Settings = settings;
            Target = target;
        }

        public long HotkeyId { get; }
        public AppSettings Settings { get; }
        public InsertionTarget Target { get; } // where the user was typing when the hotkey went down
        public long StartedAt { get; } = Environment.TickCount64; // the text inserter's clock
        public Stopwatch Held { get; } = Stopwatch.StartNew();
        public Task<IAudioCapture?> MicTask { get; set; } = Task.FromResult<IAudioCapture?>(null);
        public System.Threading.Timer? MaxTimer { get; set; }
        public System.Threading.Timer? OverlayTimer { get; set; }
        public System.Threading.Timer? SlowMicTimer { get; set; }
        public System.Threading.Timer? EndingSoonTimer { get; set; }

        // Guarded by the controller's lock (OnLevel reads two of them without it).
        public volatile bool Ended;
        public volatile bool ListeningShown;
        public bool CaptureStarted;
        public bool OverlayDue;
        public bool MicFailed;
        public bool MicFailureShown;
        public SessionEndReason EndReason;
        public long HeldMs;
        public int Epoch;
        public int DesktopEpoch;
        public bool MicLost;     // the microphone stopped on its own mid-recording
        public bool HandsFree;   // goes on although the hotkey was let go
        public string Hint = ""; // words shown while listening (hands-free only)

        public void DisposeTimers()
        {
            MaxTimer?.Dispose();
            OverlayTimer?.Dispose();
            SlowMicTimer?.Dispose();
            EndingSoonTimer?.Dispose();
        }
    }

    private sealed class Job
    {
        public Job(RecordingResult recording, AppSettings settings, int epoch, InsertionTarget target, long startedAt)
        {
            Recording = recording;
            Settings = settings;
            Epoch = epoch;
            Target = target;
            StartedAt = startedAt;
        }

        public RecordingResult Recording { get; }
        public AppSettings Settings { get; }
        public int Epoch { get; }
        public InsertionTarget Target { get; }
        public long StartedAt { get; } // when the hotkey went down (Environment.TickCount64)
        public string Text { get; set; } = "";
    }

    /// <summary>IProgress that reports on the calling thread (Progress&lt;T&gt; would post, reordering updates).</summary>
    private sealed class InlineProgress : IProgress<string>
    {
        private readonly Action<string> _report;
        public InlineProgress(Action<string> report) => _report = report;
        public void Report(string value) => _report(value);
    }
}
