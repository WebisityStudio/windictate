namespace WinDictate.Core;

/// <summary>Why a dictation session ended.</summary>
public enum SessionEndReason
{
    /// <summary>The user let go of the hotkey, or pressed it again to end a hands-free
    /// dictation: transcribe and insert.</summary>
    Released,

    /// <summary>Ended by the app (recording time limit, or paused from the tray): transcribe and insert.</summary>
    Stopped,

    /// <summary>Another key was pressed, the hotkey changed, or the workstation locked or is
    /// suspending: discard the audio.</summary>
    Cancelled,

    /// <summary>The hotkey is no longer physically held but its release never reached the hook
    /// (secure desktop, UAC prompt, elevated window, a dropped hook): discard the audio.</summary>
    KeysLost
}

public static class SessionEndReasonExtensions
{
    /// <summary>True when the recording should be transcribed and inserted.</summary>
    public static bool KeepsAudio(this SessionEndReason reason) =>
        reason is SessionEndReason.Released or SessionEndReason.Stopped;
}

/// <summary>
/// Hold-to-dictate state machine over raw key events.
/// A session starts when every configured modifier is held and ends when any
/// of them is released. Pressing any other key during a session cancels it and
/// poisons the combo until fully released, so AltGr-style typing (Ctrl+Alt+letter
/// on many European layouts) never produces an accidental dictation.
///
/// Hands-free (only when <see cref="HandsFreeAllowed"/>, off by default): letting go
/// within <see cref="TapLimitMs"/> keeps the session going instead of ending it.
/// Pressing the hotkey again ends it; Esc cancels it; other keys are ignored, so a
/// stray key press does not lose a long dictation. The app's recording time limit,
/// a lock and a suspend end it like any other session.
///
/// Key state: <see cref="OnKeyEvent"/> is called from inside the WH_KEYBOARD_LL
/// callback, and Windows updates the asynchronous key state only after that
/// callback returns. During an event, <see cref="PhysicalKeyCheck"/> therefore
/// still reports the event's own key in its previous state, so that key is always
/// taken from the event; every other key's probe is current. Methods called off
/// the hook thread (<see cref="Reset"/>, <see cref="StopSession"/>,
/// <see cref="WatchdogTick"/>) can probe any key.
///
/// Threading: OnKeyEvent runs on the keyboard-hook thread, WatchdogTick on a
/// timer thread, the rest on the UI or timer threads. One lock guards all state
/// and events are raised while it is held, so subscribers always see a session
/// start and end in order, whichever thread caused the change. Handlers must
/// return quickly and must not block, wait on another thread or write to disk
/// (they may run on the hook thread). They may call back into the monitor.
/// </summary>
public sealed class HotkeyMonitor
{
    /// <summary>A session started; the argument is its id.</summary>
    public event Action<long>? SessionStarted;

    /// <summary>The session with this id ended, for this reason.</summary>
    public event Action<long, SessionEndReason>? SessionEnded;

    /// <summary>The session with this id goes on without the hotkey being held.</summary>
    public event Action<long>? SessionHandsFree;

    /// <summary>A session started or the combo was poisoned: <see cref="WatchdogTick"/>
    /// must run until it returns false.</summary>
    public event Action? WatchdogNeeded;
    internal event Action? DesktopInterrupted;
    internal Func<bool> InputDesktopActive { get; set; } = NativeMethods.IsInputDesktop;

    // Toggled from the UI thread, read on the keyboard-hook thread.
    private volatile bool _enabled = true;

    /// <summary>Pausing stops any recording. On resume, a shortcut that is still
    /// held must be fully released before it can start another session.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            lock (_sync)
            {
                if (_enabled == value) return;
                _enabled = value;
                _down.Clear();
                SetPoisonedLocked(value && AnyRequiredPhysicallyDown());
                if (!value) EndSessionLocked(SessionEndReason.Stopped);
            }
        }
    }

    /// <summary>True when a tap starts a hands-free session; false (the default) is push-to-talk only.</summary>
    public bool HandsFreeAllowed { get => _handsFreeAllowed; set => _handsFreeAllowed = value; }
    private volatile bool _handsFreeAllowed;

    /// <summary>Letting go sooner than this is a tap; anything longer is hold-to-talk.</summary>
    public int TapLimitMs { get => _tapLimitMs; set => _tapLimitMs = value; }
    private volatile int _tapLimitMs = MinimumTapMs;

    /// <summary>A comfortable tap, for when quick taps are otherwise not ignored at all.</summary>
    public const int MinimumTapMs = 400;

    /// <summary>Milliseconds on a steady clock. Replaceable in tests.</summary>
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    public string ActiveHotkeyText { get; private set; } = "";

    /// <summary>
    /// Probe for the OS-level key state, used to self-heal when key-up events
    /// were swallowed (secure desktop, UAC prompt, workstation lock, RDP focus
    /// loss). Replaceable in tests.
    /// </summary>
    public Func<int, bool> PhysicalKeyCheck { get; set; } =
        vk => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Watchdog checks in a row that must find the hotkey released before an
    /// active session is cancelled. More than one tolerates a single stale read
    /// (Windows updates a key's state just after the hook sees it).
    /// </summary>
    public int WatchdogMissesToCancel { get; set; } = 2;

    private readonly object _sync = new();
    private List<int[]> _required = new();
    private readonly HashSet<int> _down = new();
    private bool _session;
    private long _sessionStartedAt;
    private bool _handsFree;         // the session goes on although the hotkey was let go
    private bool _handsFreeReleased; // ...and the watchdog has since seen the hotkey up
    private bool _poisoned;
    private long _sessionId;
    private int _watchdogMisses;

    public HotkeyMonitor(string hotkey)
    {
        Reconfigure(hotkey);
    }

    /// <summary>True while a session is active or the combo is poisoned.</summary>
    public bool NeedsWatchdog
    {
        get { lock (_sync) return _session || _poisoned; }
    }

    internal const string DefaultHotkey = "Ctrl+Alt";

    /// <summary>Validates the entire shortcut. A malformed chord must never
    /// silently become a single modifier that starts the microphone.</summary>
    public static bool TryParse(string? hotkey, out string effective) =>
        TryParse(hotkey, out effective, out _);

    private static bool TryParse(string? hotkey, out string effective, out List<int[]> required)
    {
        required = new List<int[]>();
        var names = new List<string>();
        var used = new HashSet<int>();
        foreach (var raw in (hotkey ?? "").Split('+', StringSplitOptions.TrimEntries))
        {
            (string name, int[] vks) = raw.ToLowerInvariant() switch
            {
                "ctrl" or "control" => ("Ctrl", new[] { 0xA2, 0xA3 }),
                "alt" => ("Alt", new[] { 0xA4, 0xA5 }),
                "shift" => ("Shift", new[] { 0xA0, 0xA1 }),
                "win" or "windows" => ("Win", new[] { 0x5B, 0x5C }),
                "lctrl" => ("LCtrl", new[] { 0xA2 }),
                "rctrl" => ("RCtrl", new[] { 0xA3 }),
                "right ctrl" => ("Right Ctrl", new[] { 0xA3 }),
                "lalt" => ("LAlt", new[] { 0xA4 }),
                "ralt" or "altgr" => ("RAlt", new[] { 0xA5 }),
                "lshift" => ("LShift", new[] { 0xA0 }),
                "rshift" => ("RShift", new[] { 0xA1 }),
                _ => ("", Array.Empty<int>())
            };
            if (vks.Length == 0 || vks.Any(vk => !used.Add(vk)))
            {
                effective = DefaultHotkey;
                required = [[0xA2, 0xA3], [0xA4, 0xA5]];
                return false;
            }
            required.Add(vks);
            names.Add(name);
        }
        effective = string.Join("+", names);
        return true;
    }

    public void Reconfigure(string hotkey)
    {
        if (!TryParse(hotkey, out string effective, out var required))
            Logger.Warn("Invalid shortcut. Using " + DefaultHotkey + ".");

        lock (_sync)
        {
            // End any in-progress dictation that was started under the old config. A
            // hands-free one can be minutes long and is complete so far, so it is kept.
            EndSessionLocked(_handsFree ? SessionEndReason.Stopped : SessionEndReason.Cancelled);
            _required = required;
            _down.Clear();
            _poisoned = false;
            ActiveHotkeyText = effective;
        }
    }

    private const int EscapeKey = 0x1B;

    /// <summary>The scan code Windows gives the left-Ctrl event it adds when AltGr is pressed.</summary>
    public const int AltGrControlScanCode = 0x21D;

    /// <summary>
    /// True for the left-Ctrl event Windows adds whenever AltGr is pressed on a
    /// keyboard layout that has AltGr (UK and most European layouts): to Windows,
    /// AltGr is Ctrl+Alt. That added event carries scan code 0x21D, while a real
    /// left Ctrl key has 0x1D. It is not the user holding Ctrl, so typing an AltGr
    /// character (for example € with AltGr+4) must never start a dictation.
    /// </summary>
    public static bool IsAltGrControl(int vk, int scanCode) => vk == 0xA2 && scanCode == AltGrControlScanCode;

    /// <summary>A key went down or up. Called on the hook thread, inside the hook callback.</summary>
    /// <param name="scanCode">The event's scan code, when known; used to recognise AltGr.</param>
    public void OnKeyEvent(int vk, bool down, int scanCode = 0)
    {
        // AltGr's added Ctrl is ignored entirely, so AltGr alone is just "right Alt".
        if (IsAltGrControl(vk, scanCode)) return;

        lock (_sync)
        {
            if (!_enabled) return;
            bool relevant = _required.Any(t => t.Contains(vk));

            if (down && !relevant)
            {
                if (_session && (!_handsFree || vk == EscapeKey))
                {
                    // Any non-hotkey key (Esc, AltGr letters, Ctrl+Alt+Del, ...) cancels;
                    // hands-free, only Esc does.
                    EndSessionLocked(SessionEndReason.Cancelled);
                    SetPoisonedLocked(true);
                }
            }
            else if (relevant)
            {
                if (down)
                {
                    // Self-heal: forget keys whose release we never saw. Only other
                    // keys are probed; the event's own key would read stale here.
                    int forgotten = _down.RemoveWhere(k => k != vk && !PhysicalKeyCheck(k));
                    _down.Add(vk);
                    if (forgotten > 0 && _session && !_handsFree && !ComboDownLocked())
                    {
                        // The hotkey was let go where the hook could not see it, so
                        // what was recorded since then is not a deliberate dictation.
                        EndSessionLocked(SessionEndReason.KeysLost);
                    }
                }
                else
                {
                    _down.Remove(vk);
                }
            }

            bool comboDown = ComboDownLocked();
            if (!_session && down && relevant && comboDown && !_poisoned)
                StartSessionLocked();
            else if (_handsFree)
            {
                if (comboDown) // pressed again: finish, and ignore the keys until they are up
                {
                    EndSessionLocked(SessionEndReason.Released);
                    SetPoisonedLocked(true);
                }
            }
            else if (_session && !comboDown)
            {
                if (!down && _handsFreeAllowed && Clock() - _sessionStartedAt < _tapLimitMs)
                    GoHandsFreeLocked();
                else
                    EndSessionLocked(SessionEndReason.Released);
            }

            // Fully released: lift the poison. Probing the key being released
            // would still report it as down (its async state is updated after
            // this callback), which used to keep the hotkey dead after a cancel
            // until some unrelated key was typed.
            if (_poisoned && _down.Count == 0 && !AnyRequiredDown(vk, down) && InputDesktopActive())
                _poisoned = false;
        }
    }

    /// <summary>
    /// Ends any active session as <see cref="SessionEndReason.Cancelled"/> and
    /// forgets all key state: workstation lock, suspend, unlock, resume. If a
    /// hotkey key is still physically held the combo stays poisoned until fully
    /// released. Never call from inside the hook callback.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            EndSessionLocked(SessionEndReason.Cancelled);
            _down.Clear();
            SetPoisonedLocked(AnyRequiredPhysicallyDown());
        }
    }

    internal void OnDesktopSwitch()
    {
        lock (_sync)
        {
            Raise(DesktopInterrupted);
            EndSessionLocked(SessionEndReason.Cancelled);
            _down.Clear();
            // Windows may hide held keys until the input desktop returns.
            SetPoisonedLocked(true);
        }
    }

    /// <summary>
    /// Ends session <paramref name="sessionId"/> as <see cref="SessionEndReason.Stopped"/>
    /// if it is still the active one (recording time limit). Keys still held keep
    /// the combo poisoned so they do not start another dictation straight away.
    /// Returns false if that session had already ended.
    /// </summary>
    public bool StopSession(long sessionId)
    {
        lock (_sync)
        {
            if (!_session || _sessionId != sessionId) return false;
            EndSessionLocked(SessionEndReason.Stopped);
            _down.Clear();
            SetPoisonedLocked(AnyRequiredPhysicallyDown());
            return true;
        }
    }

    /// <summary>
    /// One check of the physical key state, run off the hook thread (where probes
    /// are current) for as long as it returns true; see <see cref="HotkeyWatchdog"/>.
    /// During a session it ends the session as <see cref="SessionEndReason.KeysLost"/>
    /// once <see cref="WatchdogMissesToCancel"/> checks in a row find the hotkey no
    /// longer held: the release never reached the hook, and the microphone would
    /// otherwise stay open. A hands-free session is not held, so there it does the
    /// opposite: it ends the session if the hotkey is pressed without the hook seeing
    /// it, so the shortcut still stops the microphone. While poisoned it lifts the poison as soon as every
    /// hotkey key is up, even if those key-ups were never delivered.
    /// </summary>
    public bool WatchdogTick()
    {
        lock (_sync)
        {
            if ((_session || _poisoned) && !InputDesktopActive())
            {
                if (_session) OnDesktopSwitch();
                return true;
            }
            if (_handsFree)
            {
                if (!ComboPhysicallyDown())
                {
                    _handsFreeReleased = true;
                    return true;
                }
                if (!_handsFreeReleased) return true; // still the tap that started it
                EndSessionLocked(SessionEndReason.Released);
                _down.RemoveWhere(k => !PhysicalKeyCheck(k));
                SetPoisonedLocked(true);
                return true;
            }
            if (_session)
            {
                if (_required.All(t => t.Any(v => PhysicalKeyCheck(v))))
                {
                    _watchdogMisses = 0;
                    return true;
                }
                if (++_watchdogMisses < Math.Max(1, WatchdogMissesToCancel)) return true;

                EndSessionLocked(SessionEndReason.KeysLost);
                _down.RemoveWhere(k => !PhysicalKeyCheck(k));
                SetPoisonedLocked(AnyRequiredPhysicallyDown());
                return _poisoned;
            }
            if (_poisoned)
            {
                if (AnyRequiredPhysicallyDown()) return true;
                _down.Clear();
                _poisoned = false;
            }
            return false;
        }
    }

    private void StartSessionLocked()
    {
        if (!InputDesktopActive()) { OnDesktopSwitch(); return; }
        _session = true;
        _sessionStartedAt = Clock();
        _handsFree = false;
        _sessionId++;
        _watchdogMisses = 0;
        Raise(SessionStarted, _sessionId);
        Raise(WatchdogNeeded);
    }

    private void GoHandsFreeLocked()
    {
        if (!InputDesktopActive()) { OnDesktopSwitch(); return; }
        _handsFree = true;
        _handsFreeReleased = false;
        Raise(SessionHandsFree, _sessionId);
    }

    private void EndSessionLocked(SessionEndReason reason)
    {
        if (!_session) return;
        if (reason.KeepsAudio() && !InputDesktopActive())
        {
            Raise(DesktopInterrupted);
            reason = SessionEndReason.Cancelled;
        }
        _session = false;
        _handsFree = false;
        _watchdogMisses = 0;
        Raise(SessionEnded, _sessionId, reason);
    }

    private void SetPoisonedLocked(bool poisoned)
    {
        bool newlyPoisoned = poisoned && !_poisoned;
        _poisoned = poisoned;
        if (newlyPoisoned) Raise(WatchdogNeeded);
    }

    private bool ComboDownLocked() => _required.All(t => t.Any(v => _down.Contains(v)));

    /// <summary>The whole hotkey is physically held, not counting AltGr, which Windows
    /// reports as left Ctrl + right Alt (see <see cref="IsAltGrControl"/>).</summary>
    private bool ComboPhysicallyDown()
    {
        bool altGr = PhysicalKeyCheck(0xA2) && PhysicalKeyCheck(0xA5);
        return _required.All(t => t.Any(v => !(altGr && v == 0xA2) && PhysicalKeyCheck(v)));
    }

    private bool AnyRequiredPhysicallyDown() =>
        _required.Any(t => t.Any(v => PhysicalKeyCheck(v)));

    /// <summary>Like <see cref="AnyRequiredPhysicallyDown"/>, but inside a key event:
    /// the event's own key comes from the event, the rest from probes.</summary>
    private bool AnyRequiredDown(int eventVk, bool eventDown) =>
        _required.Any(t => t.Any(v => v == eventVk ? eventDown : PhysicalKeyCheck(v)));

    // A throwing handler must neither leave the state machine half-updated nor
    // escape into the hook callback. The failure is logged from the thread pool
    // because handlers may be running on the hook thread.
    private static void Raise(Action? handler)
    {
        try { handler?.Invoke(); } catch (Exception ex) { ReportHandlerFailure(ex); }
    }

    private static void Raise<T>(Action<T>? handler, T arg)
    {
        try { handler?.Invoke(arg); } catch (Exception ex) { ReportHandlerFailure(ex); }
    }

    private static void Raise<T1, T2>(Action<T1, T2>? handler, T1 arg1, T2 arg2)
    {
        try { handler?.Invoke(arg1, arg2); } catch (Exception ex) { ReportHandlerFailure(ex); }
    }

    private static void ReportHandlerFailure(Exception ex) =>
        ThreadPool.QueueUserWorkItem(_ => Logger.Error("Hotkey event handler failed", ex));
}
