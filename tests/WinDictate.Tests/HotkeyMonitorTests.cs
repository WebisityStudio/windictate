using System.Collections.Concurrent;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

public class HotkeyMonitorTests
{
    private const int LCtrl = 0xA2;
    private const int RCtrl = 0xA3;
    private const int LAlt = 0xA4;
    private const int RAlt = 0xA5;
    private const int KeyE = 0x45;
    private const int Esc = 0x1B;
    private const int Del = 0x2E;

    private readonly HotkeyMonitor _monitor;
    private readonly List<string> _events = new();
    private readonly HashSet<int> _physicallyDown = new();

    public HotkeyMonitorTests()
    {
        _monitor = new HotkeyMonitor("Ctrl+Alt") { InputDesktopActive = () => true };
        _monitor.PhysicalKeyCheck = vk => _physicallyDown.Contains(vk);
        _monitor.SessionStarted += _ => _events.Add("start");
        _monitor.SessionEnded += (_, reason) => _events.Add(Name(reason));
    }

    private static string Name(SessionEndReason reason) => reason switch
    {
        SessionEndReason.Released => "end",
        SessionEndReason.Stopped => "stop",
        SessionEndReason.Cancelled => "cancel",
        SessionEndReason.KeysLost => "lost",
        _ => reason.ToString()
    };

    [Fact]
    public void RightCtrlPreset_OnlyRecordsWithTheRightControlKey()
    {
        _monitor.Reconfigure("Right Ctrl");
        Press(LCtrl);
        Release(LCtrl);
        PressAltGr();
        ReleaseAltGr();
        Assert.Empty(_events);
        Press(RCtrl);
        Release(RCtrl);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    // These helpers model Windows: the low-level hook callback runs *before*
    // the asynchronous key state is updated, so while OnKeyEvent runs the probe
    // still reports the event's own key in its previous state. The physical
    // state only changes after the callback returns.
    private void Press(int vk)
    {
        _monitor.OnKeyEvent(vk, true);
        _physicallyDown.Add(vk);
    }

    private void PressLeftCtrlThenLeftAlt()
    {
        Press(LCtrl);
        Press(LAlt);
    }

    private void Release(int vk)
    {
        _monitor.OnKeyEvent(vk, false);
        _physicallyDown.Remove(vk);
    }

    /// <summary>The key goes up where the hook never sees it (secure desktop, UAC, elevated window).</summary>
    private void ReleaseUnseen(int vk) => _physicallyDown.Remove(vk);

    // AltGr on UK and European layouts, as the hook sees it: Windows adds a left
    // Ctrl (scan code 0x21D) just before right Alt, and releases both together.
    private void PressAltGr()
    {
        _monitor.OnKeyEvent(LCtrl, true, HotkeyMonitor.AltGrControlScanCode);
        _physicallyDown.Add(LCtrl);
        _monitor.OnKeyEvent(RAlt, true, 0x38);
        _physicallyDown.Add(RAlt);
    }

    private void ReleaseAltGr()
    {
        _monitor.OnKeyEvent(LCtrl, false, HotkeyMonitor.AltGrControlScanCode);
        _physicallyDown.Remove(LCtrl);
        _monitor.OnKeyEvent(RAlt, false, 0x38);
        _physicallyDown.Remove(RAlt);
    }

    [Fact]
    public void TypingWithAltGr_NeverStartsADictation()
    {
        // € on a UK keyboard: AltGr+4, twice.
        for (int i = 0; i < 2; i++)
        {
            PressAltGr();
            Press(0x34);
            Release(0x34);
            ReleaseAltGr();
        }
        Assert.Empty(_events); // the microphone was never opened
    }

    [Fact]
    public void RealCtrl_WithAltGr_StillCounts()
    {
        Press(LCtrl);   // the left Ctrl key itself (scan code 0x1D)
        PressAltGr();   // then AltGr: right Alt plus the added Ctrl, which is ignored
        Assert.Equal(new[] { "start" }, _events);
        ReleaseAltGr();
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void RightCtrlAndRightAlt_OnLayoutsWithoutAltGr_StillWork()
    {
        Press(RCtrl);
        Press(RAlt);
        Release(RAlt);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Theory]
    [InlineData(0xA2, 0x21D, true)]   // AltGr's added left Ctrl
    [InlineData(0xA2, 0x1D, false)]   // the real left Ctrl key
    [InlineData(0xA3, 0x1D, false)]   // right Ctrl
    [InlineData(0xA5, 0x38, false)]   // right Alt itself
    [InlineData(0xA2, 0, false)]      // scan code unknown
    public void AltGrsAddedCtrl_IsRecognisedByItsScanCode(int vk, int scanCode, bool expected) =>
        Assert.Equal(expected, HotkeyMonitor.IsAltGrControl(vk, scanCode));

    [Fact]
    public void HoldAndRelease_StartsThenEnds()
    {
        Press(LCtrl);
        Press(LAlt);
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void EitherSideOfModifier_Counts()
    {
        Press(RCtrl);
        Press(RAlt);
        Release(RCtrl);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void SessionIds_IncreaseAndMatch()
    {
        var ids = new List<string>();
        _monitor.SessionStarted += id => ids.Add($"start {id}");
        _monitor.SessionEnded += (id, _) => ids.Add($"end {id}");
        for (int i = 0; i < 2; i++)
        {
            PressLeftCtrlThenLeftAlt();
            Release(LAlt);
            Release(LCtrl);
        }
        Assert.Equal(new[] { "start 1", "end 1", "start 2", "end 2" }, ids);
    }

    [Fact]
    public void OtherKey_CancelsSession()
    {
        PressLeftCtrlThenLeftAlt();
        Press(KeyE);
        Release(KeyE);
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "cancel" }, _events);
    }

    [Fact]
    public void AltGrTyping_ProducesNoExtraSessions()
    {
        // AltGr on European layouts arrives as LCtrl+RAlt; typing letters with it
        // must cancel once and stay quiet until the combo is fully released.
        Press(LCtrl);
        Press(RAlt);
        Press(KeyE);
        Release(KeyE);
        Press(KeyE);
        Release(KeyE);
        Release(RAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "cancel" }, _events);
    }

    [Fact]
    public void PoisonedCombo_DoesNotRestart_UntilFullyReleased()
    {
        PressLeftCtrlThenLeftAlt();
        Press(KeyE);              // cancel + poison
        Release(KeyE);
        Release(LAlt);
        Press(LAlt);              // still poisoned: Ctrl never released
        Release(LAlt);
        Release(LCtrl);           // fully released: poison clears
        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start", "cancel", "start" }, _events);
    }

    [Theory]
    [InlineData(LAlt, LCtrl)]
    [InlineData(LCtrl, LAlt)]
    public void CancelThenFullRelease_NextHoldStartsAgain_EveryTime(int releasedFirst, int releasedLast)
    {
        // Regression: the final key-up probed the key being released, which the
        // OS still reports as down inside the hook, so the poison never cleared
        // and every later hold did nothing until an unrelated key was typed.
        for (int round = 0; round < 3; round++)
        {
            PressLeftCtrlThenLeftAlt();
            Press(Esc);
            Release(Esc);
            Release(releasedFirst);
            Release(releasedLast);
            if (round == 0)
                Assert.Equal(new[] { "start", "cancel" }, _events);
        }
        Assert.Equal(new[] { "start", "cancel", "start", "cancel", "start", "cancel" }, _events);
    }

    [Fact]
    public void Disabled_ProducesNothing()
    {
        _monitor.Enabled = false;
        PressLeftCtrlThenLeftAlt();
        Release(LAlt);
        Release(LCtrl);
        Assert.Empty(_events);
    }

    [Fact]
    public void Pause_StopsAHeldSessionImmediately_AndRequiresFullReleaseAfterResume()
    {
        PressLeftCtrlThenLeftAlt();
        _monitor.Enabled = false;
        Assert.Equal(new[] { "start", "stop" }, _events);

        _monitor.Enabled = true;
        PressLeftCtrlThenLeftAlt(); // repeats while the shortcut is still held
        Release(LAlt);
        Press(LAlt);                // Ctrl never came up
        Release(LCtrl);
        Release(LAlt);
        Assert.Equal(new[] { "start", "stop" }, _events);

        PressLeftCtrlThenLeftAlt();
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "stop", "start", "end" }, _events);
    }

    [Fact]
    public void Resume_AfterMissedReleasesWhilePaused_RequiresAFreshShortcut()
    {
        _monitor.Enabled = false;
        PressLeftCtrlThenLeftAlt();
        ReleaseUnseen(LAlt);
        ReleaseUnseen(LCtrl);
        _monitor.Enabled = true;

        Press(KeyE);
        Release(KeyE);
        Assert.Empty(_events);
        PressAltGr();
        ReleaseAltGr();
        Assert.Empty(_events);

        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start" }, _events);
    }

    [Fact]
    public void Resume_WithAPartialShortcutHeld_WaitsForReleaseEvenWhenTheHookMissesIt()
    {
        _monitor.Enabled = false;
        Press(LCtrl);
        _monitor.Enabled = true;
        Press(LAlt);
        Assert.Empty(_events);
        Assert.True(_monitor.NeedsWatchdog);
        ReleaseUnseen(LCtrl);
        Assert.True(_monitor.WatchdogTick());
        ReleaseUnseen(LAlt);
        Assert.False(_monitor.WatchdogTick());

        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start" }, _events);
    }

    [Fact]
    public void StaleKey_IsPrunedOnNextKeyDown()
    {
        // Simulates a key-up swallowed by a secure desktop (Ctrl+Alt+Del, UAC):
        // the monitor saw Ctrl go down, never saw it come up, and the OS now
        // reports it as released. The next key event must not start a session.
        Press(LCtrl);
        ReleaseUnseen(LCtrl);
        Press(LAlt);
        Assert.Empty(_events);
    }

    [Fact]
    public void SwallowedRelease_NoticedOnNextKeyDown_EndsAsKeysLost()
    {
        // Both key-ups went to a secure desktop; the next Ctrl press reveals it.
        // The session must not end normally (that would insert what was heard).
        PressLeftCtrlThenLeftAlt();
        ReleaseUnseen(LAlt);
        ReleaseUnseen(LCtrl);
        Press(LCtrl);
        Assert.Equal(new[] { "start", "lost" }, _events);

        Press(LAlt);                      // a fresh hold works straight away
        Assert.Equal(new[] { "start", "lost", "start" }, _events);
    }

    [Fact]
    public void Reset_CancelsSession_AndPoisonsWhileStillHeld()
    {
        PressLeftCtrlThenLeftAlt();
        _monitor.Reset();                 // e.g. workstation locked or suspending
        Assert.Equal(new[] { "start", "cancel" }, _events);

        _monitor.OnKeyEvent(LCtrl, true); // auto-repeat of the still-held keys
        _monitor.OnKeyEvent(LAlt, true);
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "cancel" }, _events); // no restart, no spurious end

        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start", "cancel", "start" }, _events);
    }

    [Fact]
    public void Reset_WithKeysUp_DoesNotPoison()
    {
        _monitor.Reset();
        Assert.False(_monitor.NeedsWatchdog);
        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start" }, _events);
    }

    [Fact]
    public void StopSession_EndsAsStopped_AndRearmsAfterFullRelease()
    {
        long id = 0;
        _monitor.SessionStarted += started => id = started;
        PressLeftCtrlThenLeftAlt();

        Assert.True(_monitor.StopSession(id)); // recording time limit
        Assert.Equal(new[] { "start", "stop" }, _events);

        Release(LCtrl);                        // no auto-repeat: last key-up must lift the poison
        Release(LAlt);
        Assert.Equal(new[] { "start", "stop" }, _events);

        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start", "stop", "start" }, _events);
    }

    [Fact]
    public void StopSession_IgnoresSessionsThatAlreadyEnded()
    {
        long first = 0;
        _monitor.SessionStarted += started => first = first == 0 ? started : first;
        PressLeftCtrlThenLeftAlt();
        Release(LAlt);                         // session 1 ended normally
        Press(LAlt);                           // session 2 is running

        Assert.False(_monitor.StopSession(first)); // a late time-limit timer for session 1
        Assert.Equal(new[] { "start", "end", "start" }, _events);
    }

    [Fact]
    public void Reconfigure_CancelsActiveSession()
    {
        PressLeftCtrlThenLeftAlt();
        _monitor.Reconfigure("Ctrl+Shift");
        Assert.Equal(new[] { "start", "cancel" }, _events);
        Assert.Equal("Ctrl+Shift", _monitor.ActiveHotkeyText);
    }

    [Fact]
    public void InvalidHotkey_FallsBackToCtrlAlt()
    {
        var monitor = new HotkeyMonitor("Foo+Bar");
        Assert.Equal("Ctrl+Alt", monitor.ActiveHotkeyText);
    }

    [Theory]
    [InlineData("Foo")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Foo+Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+  +Shift")]
    [InlineData("Ctrl+Control")]
    [InlineData("Ctrl+RCtrl")]
    public void InvalidChord_NeverRecordsWithJustTheSurvivingModifier(string hotkey)
    {
        _monitor.Reconfigure(hotkey);
        Press(RCtrl);
        Assert.Empty(_events);
        Assert.Equal("Ctrl+Alt", _monitor.ActiveHotkeyText);
        Press(LAlt);
        Assert.Equal(new[] { "start" }, _events);
    }

    [Fact]
    public void SingleSidedToken_Works()
    {
        var events = new List<string>();
        var monitor = new HotkeyMonitor("RCtrl") { InputDesktopActive = () => true };
        monitor.PhysicalKeyCheck = _physicallyDown.Contains;
        monitor.SessionStarted += _ => events.Add("start");
        monitor.SessionEnded += (_, reason) => events.Add(Name(reason));

        monitor.OnKeyEvent(RCtrl, true);
        _physicallyDown.Add(RCtrl);
        monitor.OnKeyEvent(RCtrl, false);
        _physicallyDown.Remove(RCtrl);
        Assert.Equal(new[] { "start", "end" }, events);
    }

    [Fact]
    public void ThrowingHandler_DoesNotBreakTheStateMachine()
    {
        _monitor.SessionStarted += _ => throw new InvalidOperationException("handler bug");
        PressLeftCtrlThenLeftAlt();
        Release(LAlt);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    // ----- Watchdog (bug 5): key-ups that never reach the hook -----

    [Fact]
    public void Watchdog_EndsSession_WhenReleaseIsNeverDelivered()
    {
        PressLeftCtrlThenLeftAlt();
        ReleaseUnseen(LAlt);              // e.g. Ctrl+Alt+Del screen or a UAC prompt
        ReleaseUnseen(LCtrl);

        Assert.True(_monitor.WatchdogTick());  // one stale read is tolerated
        Assert.Equal(new[] { "start" }, _events);
        Assert.False(_monitor.WatchdogTick()); // second miss: cancel, nothing left to watch
        Assert.Equal(new[] { "start", "lost" }, _events);

        PressLeftCtrlThenLeftAlt();       // the next hold is a normal new session
        Assert.Equal(new[] { "start", "lost", "start" }, _events);
    }

    [Fact]
    public void Watchdog_KeepsSession_WhileTheHotkeyIsHeld()
    {
        PressLeftCtrlThenLeftAlt();
        for (int i = 0; i < 50; i++)
            Assert.True(_monitor.WatchdogTick());
        Release(LAlt);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void Watchdog_ToleratesASingleStaleRead()
    {
        PressLeftCtrlThenLeftAlt();
        ReleaseUnseen(LAlt);              // one probe reads the key as up...
        Assert.True(_monitor.WatchdogTick());
        _physicallyDown.Add(LAlt);        // ...then it reads down again
        Assert.True(_monitor.WatchdogTick());
        ReleaseUnseen(LAlt);
        Assert.True(_monitor.WatchdogTick()); // the miss count started over
        Assert.Equal(new[] { "start" }, _events);
    }

    [Fact]
    public void Watchdog_PartialRelease_CancelsAndWaitsForTheRest()
    {
        PressLeftCtrlThenLeftAlt();
        ReleaseUnseen(LAlt);              // Alt released on the secure desktop, Ctrl still held
        _monitor.WatchdogTick();
        Assert.True(_monitor.WatchdogTick()); // cancelled, but poisoned while Ctrl is held
        Assert.Equal(new[] { "start", "lost" }, _events);

        Press(LAlt);                      // Ctrl never released: no new session yet
        Release(LAlt);
        Release(LCtrl);
        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start", "lost", "start" }, _events);
    }

    [Fact]
    public void Watchdog_LiftsPoison_WhenTheKeyUpsWereSwallowed()
    {
        // Ctrl+Alt+Del: the Del press reaches the hook (cancel + poison), then the
        // secure desktop takes the key-ups. Without the watchdog the next hold failed.
        PressLeftCtrlThenLeftAlt();
        Press(Del);
        ReleaseUnseen(Del);
        ReleaseUnseen(LAlt);
        ReleaseUnseen(LCtrl);
        Assert.Equal(new[] { "start", "cancel" }, _events);
        Assert.True(_monitor.NeedsWatchdog);

        Assert.False(_monitor.WatchdogTick()); // everything is up: poison lifted
        Assert.False(_monitor.NeedsWatchdog);

        PressLeftCtrlThenLeftAlt();
        Assert.Equal(new[] { "start", "cancel", "start" }, _events);
    }

    [Fact]
    public void Watchdog_StaysQuiet_AfterANormalRelease()
    {
        PressLeftCtrlThenLeftAlt();
        Release(LAlt);
        Release(LCtrl);
        Assert.False(_monitor.WatchdogTick());
        Assert.False(_monitor.NeedsWatchdog);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void WatchdogNeeded_IsRaisedForSessionsAndPoison()
    {
        int needed = 0;
        _monitor.WatchdogNeeded += () => needed++;
        Press(LCtrl);
        Press(LAlt);                      // session starts
        Assert.Equal(1, needed);
        Press(Esc);                       // cancel + poison
        Assert.Equal(2, needed);
    }

    [Fact]
    public async Task Events_StayInOrder_WhenHookAndWatchdogThreadsRace()
    {
        var keyboard = new ConcurrentDictionary<int, byte>();
        var monitor = new HotkeyMonitor("Ctrl+Alt")
        {
            InputDesktopActive = () => true,
            PhysicalKeyCheck = keyboard.ContainsKey,
            WatchdogMissesToCancel = 1
        };
        var log = new List<(string Kind, long Id)>(); // handlers run under the monitor's lock
        var firstEnd = new TaskCompletionSource<SessionEndReason>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.SessionStarted += id => log.Add(("start", id));
        monitor.SessionEnded += (id, reason) =>
        {
            log.Add(("end", id));
            if (id == 1) firstEnd.SetResult(reason);
        };

        using var stop = new CancellationTokenSource();
        var watchdog = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested) monitor.WatchdogTick();
        });
        try
        {
            for (int i = 0; i < 20_000; i++)
            {
                monitor.OnKeyEvent(LCtrl, true); keyboard[LCtrl] = 0;
                monitor.OnKeyEvent(LAlt, true); keyboard[LAlt] = 0;
                if (i % 3 == 0)
                {
                    keyboard.TryRemove(LAlt, out _);   // releases the hook never sees
                    keyboard.TryRemove(LCtrl, out _);
                    // Before another key arrives, only the watchdog can discover this loss.
                    if (i == 0)
                        Assert.Equal(SessionEndReason.KeysLost, await firstEnd.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                }
                else
                {
                    monitor.OnKeyEvent(LAlt, false); keyboard.TryRemove(LAlt, out _);
                    monitor.OnKeyEvent(LCtrl, false); keyboard.TryRemove(LCtrl, out _);
                }
            }
        }
        finally
        {
            stop.Cancel();
            await watchdog;
        }
        monitor.Reset();

        Assert.NotEmpty(log);
        Assert.True(log.Count % 2 == 0, "every session that started also ended");
        long previous = 0;
        for (int i = 0; i < log.Count; i += 2)
        {
            Assert.Equal("start", log[i].Kind);
            Assert.Equal("end", log[i + 1].Kind);
            Assert.Equal(log[i].Id, log[i + 1].Id);
            Assert.True(log[i].Id > previous);
            previous = log[i].Id;
        }
    }

    // ----- Hands-free (off by default) -----

    private long _now = 1000;

    private void AllowHandsFree(string hotkey = "Ctrl+Alt")
    {
        _monitor.Reconfigure(hotkey);
        _monitor.HandsFreeAllowed = true;
        _monitor.TapLimitMs = 500;
        _monitor.Clock = () => _now;
        _monitor.SessionHandsFree += _ => _events.Add("hands-free");
    }

    private void Tap()
    {
        Press(LCtrl);
        Press(LAlt);
        _now += 150;
        Release(LAlt);
        Release(LCtrl);
    }

    [Fact]
    public void HandsFree_IsOffByDefault_SoATapJustEnds()
    {
        _monitor.SessionHandsFree += _ => _events.Add("hands-free");
        Tap();
        Assert.False(_monitor.HandsFreeAllowed);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void HandsFree_TapStarts_NextPressStops_AndLettingGoDoesNotStartAnother()
    {
        AllowHandsFree();
        Tap();
        Assert.Equal(new[] { "start", "hands-free" }, _events);
        _now += 90_000;
        Press(LCtrl);
        Press(LAlt);
        Assert.Equal(new[] { "start", "hands-free", "end" }, _events); // at once, on the press
        Press(LAlt); // auto-repeat
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(3, _events.Count);
        Assert.False(_monitor.NeedsWatchdog);

        Tap(); // and it can be used again
        Assert.Equal(new[] { "start", "hands-free" }, _events.Skip(3));
    }

    [Fact]
    public void HandsFree_WorksWithASingleKey()
    {
        AllowHandsFree("Right Ctrl");
        Press(RCtrl);
        _now += 100;
        Release(RCtrl);
        _now += 5000;
        Press(RCtrl);
        Release(RCtrl);
        Assert.Equal(new[] { "start", "hands-free", "end" }, _events);
    }

    [Theory]
    [InlineData(399, true, "hands-free")]
    [InlineData(400, true, "end")]
    [InlineData(399, false, "end")]
    public void HandsFree_DefaultTapLimit_Excludes400ms(int heldMs, bool allowed, string expected)
    {
        _monitor.HandsFreeAllowed = allowed;
        _monitor.Clock = () => _now;
        _monitor.SessionHandsFree += _ => _events.Add("hands-free");
        PressLeftCtrlThenLeftAlt();
        _now += heldMs;
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", expected }, _events);
        Assert.Equal(expected == "hands-free", _monitor.NeedsWatchdog);
    }

    [Fact]
    public void HandsFree_HoldingStillEndsOnRelease()
    {
        AllowHandsFree();
        Press(LCtrl);
        Press(LAlt);
        _now += 500; // the limit itself is a hold
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "end" }, _events);
    }

    [Fact]
    public void HandsFree_TypingDoesNotLoseTheDictation_ButEscCancelsIt()
    {
        AllowHandsFree();
        Tap();
        Press(KeyE); Release(KeyE);
        Press(LCtrl); Release(LCtrl);                 // part of the shortcut only
        PressAltGr(); Press(0x34); Release(0x34); ReleaseAltGr(); // €
        Assert.Equal(new[] { "start", "hands-free" }, _events);
        Press(Esc); Release(Esc);
        Assert.Equal(new[] { "start", "hands-free", "cancel" }, _events);
        Tap();
        Assert.Equal("hands-free", _events[^1]); // Esc leaves the shortcut working
    }

    [Fact]
    public void HandsFree_AShortcutOfAnotherProgram_NeverStartsIt()
    {
        AllowHandsFree();
        Press(LCtrl);
        Press(LAlt);
        _now += 50;
        Press(KeyE); // Ctrl+Alt+E
        Release(KeyE);
        Release(LAlt);
        Release(LCtrl);
        Assert.Equal(new[] { "start", "cancel" }, _events);
    }

    [Fact]
    public void HandsFree_DesktopLossCancelsAndRequiresFreshShortcut()
    {
        AllowHandsFree();
        Tap();
        Assert.True(_monitor.WatchdogTick());
        _monitor.InputDesktopActive = () => false;
        _monitor.WatchdogTick();
        Assert.Equal(new[] { "start", "hands-free", "cancel" }, _events);
        Tap();
        Assert.Equal(3, _events.Count);
        _monitor.InputDesktopActive = () => true;
        Assert.False(_monitor.WatchdogTick());
        Assert.Equal(3, _events.Count);
        Tap();
        Assert.Equal(new[] { "start", "hands-free" }, _events.Skip(3));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("pause")]
    [InlineData("tap")]
    [InlineData("release")]
    public void DesktopLoss_BeforeNextWatchdogTickCannotKeepAudio(string stop)
    {
        AllowHandsFree();
        if (stop == "release") PressLeftCtrlThenLeftAlt();
        else Tap();
        _monitor.InputDesktopActive = () => false;
        switch (stop)
        {
            case "timeout": Assert.True(_monitor.StopSession(1)); break;
            case "pause": _monitor.Enabled = false; break;
            case "tap": Tap(); break;
            case "release": _now += 600; Release(LAlt); break;
        }
        Assert.Equal("cancel", _events.Last());
        Assert.DoesNotContain("stop", _events);
        Assert.DoesNotContain("end", _events);
    }

    [Fact]
    public void DesktopLoss_RejectsAnUnverifiedStart()
    {
        AllowHandsFree();
        _monitor.InputDesktopActive = () => false;
        Tap();
        Assert.Empty(_events);
    }

    [Fact]
    public void HandsFree_LockOrSleepCancels()
    {
        AllowHandsFree();
        Tap();
        _monitor.Reset();
        Assert.Equal(new[] { "start", "hands-free", "cancel" }, _events);
    }

    [Fact]
    public void HandsFree_PausingOrChangingTheShortcut_StopsTheMicrophone_AndKeepsWhatWasSaid()
    {
        AllowHandsFree();
        Tap();
        _monitor.Enabled = false;
        Assert.Equal(new[] { "start", "hands-free", "stop" }, _events);
        Tap(); // paused: nothing starts
        Assert.Equal(3, _events.Count);
        _monitor.Enabled = true;
        Tap();
        _monitor.Reconfigure("Right Ctrl");
        Assert.Equal(new[] { "start", "hands-free", "stop" }, _events.Skip(3));
    }

    [Fact]
    public void HandsFree_TheTimeLimitEndsIt()
    {
        long id = 0;
        _monitor.SessionStarted += started => id = started;
        AllowHandsFree();
        Tap();
        Assert.True(_monitor.StopSession(id));
        Assert.Equal(new[] { "start", "hands-free", "stop" }, _events);
    }

    [Fact]
    public void HandsFree_WatchdogLeavesItRunning_ButSeesAPressTheHookMissed()
    {
        AllowHandsFree();
        Tap();
        for (int i = 0; i < 20; i++) Assert.True(_monitor.WatchdogTick());
        PressAltGr(); // Windows reports AltGr as Ctrl+Alt; it must not count
        Assert.True(_monitor.WatchdogTick());
        ReleaseAltGr();
        Assert.Equal(new[] { "start", "hands-free" }, _events);

        _physicallyDown.Add(LCtrl); // pressed, but the hook never delivers it
        _physicallyDown.Add(LAlt);
        Assert.True(_monitor.WatchdogTick());
        Assert.Equal(new[] { "start", "hands-free", "end" }, _events);
        _physicallyDown.Clear();
        Assert.False(_monitor.WatchdogTick());
    }

    [Fact]
    public void HandsFree_WatchdogIgnoresTheTapThatStartedIt()
    {
        AllowHandsFree();
        Press(LCtrl);
        Press(LAlt);
        _now += 100;
        _monitor.OnKeyEvent(LAlt, false); // Windows updates its key state only after the hook returns
        Assert.True(_monitor.WatchdogTick());
        Assert.Equal(new[] { "start", "hands-free" }, _events);
    }
}
