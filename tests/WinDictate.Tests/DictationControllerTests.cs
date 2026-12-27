using System.Diagnostics;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>
/// Drives the real DictationController with fakes for the microphone, speech engine,
/// the clipboard/focused app and the overlay. Utterance "A" is transcribed as
/// "Text A." and, with the default trailing space, inserted as "Text A. ".
/// </summary>
[Collection("DataDir")]
public sealed class DictationControllerTests : IDisposable
{
    // Short, but with slack for a busy CI runner: tests that check something does
    // NOT happen only assert inside windows well below these limits.
    private static readonly DictationTimings Fast = new()
    {
        OverlayDelayMs = 30,
        SlowMicNoticeMs = 120,
        ModifierWaitLimitMs = 1500,
        InsertPollMs = 5,
        MicOpenTimeoutMs = 1000
    };

    private static readonly InsertionTarget Field2SameWindow = new(new IntPtr(42), new IntPtr(8));
    private static readonly InsertionTarget OtherWindow = new(new IntPtr(43), new IntPtr(9));

    private readonly FakeOverlay _overlay = new();
    private readonly FakePlatform _platform = new();
    private readonly FakeSpeech _speech = new();
    private readonly FakeTextTarget _target = new();
    private readonly AppSettings _settings = new() { MinHoldMs = 0, ClipboardRestoreDelayMs = 100 };
    private DictationController? _controller;
    private long _lastId;

    private DictationTimings _timings = Fast;

    // Created on first use, so a test can adjust _settings and _timings first.
    private DictationController Controller =>
        _controller ??= new DictationController(_settings, _overlay, _platform, _speech, _target, timings: _timings);

    public DictationControllerTests()
    {
        _target.Current = () => _platform.Target; // one simulated keyboard focus for both fakes
    }

    public void Dispose() => _controller?.Dispose();

    /// <summary>Holds the hotkey for a recording of <paramref name="utterance"/> and waits until the microphone is capturing.</summary>
    private async Task<long> BeginAsync(string utterance, bool voiced = true)
    {
        var recorder = _platform.Expect(utterance, voiced);
        long id = ++_lastId;
        Controller.OnSessionStarted(id);
        await WaitFor(() => recorder.Started, $"the microphone for {utterance}");
        return id;
    }

    private void End(long id, SessionEndReason reason = SessionEndReason.Released) =>
        Controller.OnSessionEnded(id, reason);

    private async Task DictateAsync(string utterance) => End(await BeginAsync(utterance));

    private async Task DictateAAndWaitForDeliveryAsync()
    {
        await DictateAsync("A");
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion");
    }

    // The transient paste offer already contains A. Only the notice confirms recovery.
    private async Task WaitForARecoveryAsync()
    {
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "A's recovery notice");
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    private static async Task WaitFor(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) Assert.Fail($"Timed out waiting for {what}");
            await Task.Delay(5);
        }
    }

    /// <summary>Gives the controller time to do something it must not do.</summary>
    private static Task Settle(int ms = 150) => Task.Delay(ms);

    private bool OverlayShowed(string call) => _overlay.Calls.Contains(call);

    // ----- Bug 3: back-to-back dictations -----

    [Fact]
    public async Task Dictation_IsPasted_WithTrailingSpace_AndNotLeftOnTheClipboard()
    {
        _target.UserCopies("my own text");
        await DictateAAndWaitForDeliveryAsync();

        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "the result");
        Assert.Equal("my own text", _target.Clipboard); // the user's clipboard is put back
    }

    [Fact]
    public async Task EmptyClipboard_IsEmptyAgainAfterThePaste()
    {
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "the result");
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
        Assert.Null(_target.Clipboard);
    }

    [Fact]
    public async Task PictureOnTheClipboard_IsLeftAlone_AndTheTextIsTypedInstead()
    {
        _target.UserCopiesPicture();
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "type:Text A. " }, _target.Delivered);
        Assert.True(_target.ClipboardHasOtherContent, "the picture must still be on the clipboard");
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "the result");
    }

    [Fact]
    public async Task FormattedTextOnTheClipboard_IsLeftAlone_AndTheTextIsTypedInstead()
    {
        _target.UserCopiesFormatted("a table from Word");
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "type:Text A. " }, _target.Delivered);
        Assert.Equal("a table from Word", _target.Clipboard);
        Assert.True(_target.ClipboardHasOtherContent, "the formatting must survive too");
    }

    [Fact]
    public async Task NewRecording_StartsWhileTheLastOneIsStillBeingTranscribed()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("status:Transcribing…"), "transcription of A");

        long b = await BeginAsync("B"); // used to be ignored while busy
        Assert.Equal(2, _platform.Created.Length);
        End(b);

        a.SetResult();
        await WaitFor(() => _target.Delivered.Length == 2, "both insertions");
        Assert.Equal(new[] { "paste:Text A. ", "paste:Text B. " }, _target.Delivered);
    }

    [Fact]
    public async Task Results_AreInsertedInTheOrderSpoken()
    {
        var a = _speech.Hold("A"); // A is slow to transcribe, B and C are instant
        await DictateAsync("A");
        await DictateAsync("B");
        await DictateAsync("C");
        await Settle();
        Assert.Empty(_target.Delivered);

        a.SetResult();
        await WaitFor(() => _target.Delivered.Length == 3, "three insertions");
        Assert.Equal(new[] { "paste:Text A. ", "paste:Text B. ", "paste:Text C. " }, _target.Delivered);
    }

    [Fact]
    public async Task NothingIsInserted_WhileARecordingIsInProgress()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        long b = await BeginAsync("B");
        a.SetResult();
        await WaitFor(() => _speech.Transcribed.Contains("A"), "transcription of A");
        await Settle();
        Assert.Empty(_target.Delivered); // would have become Ctrl+Alt+V in the app being dictated into

        End(b);
        await WaitFor(() => _target.Delivered.Length == 2, "both insertions");
        Assert.Equal(new[] { "paste:Text A. ", "paste:Text B. " }, _target.Delivered);
    }

    [Fact]
    public async Task NothingIsInserted_WhileModifierKeysAreHeld()
    {
        _platform.ModifiersHeld = true;
        await DictateAsync("A");
        await WaitFor(() => _speech.Transcribed.Contains("A"), "transcription of A");
        await Settle(100);
        Assert.Empty(_target.Delivered);

        _platform.ModifiersHeld = false;
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion");
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
    }

    [Fact]
    public async Task KeyPressedJustBeforeSending_WaitsAndRetries_AndRestoresTheUsersClipboard()
    {
        _target.UserCopies("my own text");
        int checks = 0;
        _target.KeysHeld = () => Interlocked.Increment(ref checks) <= 3; // a key goes down right at the last moment

        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
        await WaitFor(() => _target.Clipboard == "my own text", "the clipboard restore");
    }

    [Fact]
    public async Task ModifiersHeldTooLong_TextStaysOnClipboard_ForTheUserToPaste()
    {
        _target.UserCopies("my own text");
        _platform.ModifiersHeld = true;

        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Empty(_target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task ClipboardUnavailable_InPasteMode_FallsBackToTyping()
    {
        _target.ClipboardFails = true;
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "type:Text A. " }, _target.Delivered);
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "the result");
    }

    [Fact]
    public async Task InputBlocked_TextStaysOnClipboard_AndOverlaySaysSo()
    {
        _target.InputBlocked = true; // e.g. an elevated window has focus
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Empty(_target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task TwoUndeliverableDictations_AreBothKeptOnClipboard()
    {
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();
        await DictateAsync("B");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 dictations in clipboard — press Ctrl+V"), "the notice");
        Assert.Equal("Text A. Text B. ", _target.Clipboard);
    }

    [Fact]
    public async Task LaterSuccess_DoesNotOverwriteAnUndeliveredDictation()
    {
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();

        _target.InputBlocked = false;
        await DictateAsync("B");
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        // B is typed, not pasted, so A is never replaced (no clipboard swap to race with).
        Assert.Equal(new[] { "type:Text B. " }, _target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task UndeliveredDictation_StopsBeingProtected_OnceTheUserCopiesSomethingElse()
    {
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();

        _target.InputBlocked = false;
        _target.UserCopies("something else");
        await DictateAsync("B");
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "paste:Text B. " }, _target.Delivered); // pasted as usual again...
        await WaitFor(() => _target.Clipboard == "something else", "the user's clipboard back"); // ...and put back
    }

    [Fact]
    public async Task UndeliveredDictation_StopsBeingProtected_OnceTheUserHasHadTimeToPasteIt()
    {
        _timings = Fast with { RecoveryProtectMs = 200 };
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");

        _target.InputBlocked = false;
        await Task.Delay(400); // longer than the protection
        await DictateAsync("B");
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        // Pasted as usual again; the undelivered A is put back on the clipboard afterwards.
        Assert.Equal(new[] { "paste:Text B. " }, _target.Delivered);
        await WaitFor(() => _target.Clipboard == "Text A. ", "A back on the clipboard");
    }

    [Fact]
    public async Task DictationSpokenBeforeTheFailure_NeverReplacesTheUndeliveredOne_HoweverLongItWaited()
    {
        _timings = Fast with { RecoveryProtectMs = 100 };
        var a = _speech.Hold("A");
        var b = _speech.Hold("B");
        _target.InputBlocked = true;
        await DictateAsync("A");
        await DictateAsync("B"); // spoken before anyone knew A would fail
        a.SetResult();
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");

        _target.InputBlocked = false;
        await Task.Delay(300); // the protection time has long passed while B waited
        b.SetResult();
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "type:Text B. " }, _target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard); // the user was told to press Ctrl+V for A: it is still there
    }

    [Fact]
    public async Task PartlyTyped_WhileEarlierTextWaits_SaysTheClipboardHoldsBoth()
    {
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();

        _target.InputBlocked = false;
        _target.TypingStopsPartWay = true;
        await DictateAsync("B"); // typed, because A is waiting on the clipboard
        await WaitFor(() => OverlayShowed("notice:Partly typed · 2 dictations in clipboard — check, then Ctrl+V"), "the notice");
        Assert.Equal("Text A. Text B. ", _target.Clipboard);
    }

    [Fact]
    public async Task HalfSentPaste_SaysToCheck_RatherThanNotInserted()
    {
        _target.PasteStopsPartWay = true; // Windows took Ctrl and V down, then refused the rest
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:May have been inserted · 2 words in clipboard — check, then Ctrl+V"), "the notice");
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task ClipboardRecovery_FirstUnreadDictationCanBeCopiedAgain()
    {
        _target.PasteGoesNowhere = true;
        await DictateAsync("B");
        await WaitFor(() => _overlay.Calls.Any(c => c.StartsWith("notice:May have been inserted")), "B retained");
        Assert.True(Controller.CanCopyLastDictation);
        _target.UserCopies("my newer copy");
        Assert.Equal(CopyLastResult.Copied, await Controller.CopyLastDictationResultAsync());
        Assert.Equal("Text B. ", _target.Clipboard);
        Controller.Dispose();
        Assert.Equal("my newer copy", _target.Clipboard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClipboardRecovery_TrayPreservesLatestCopyAndAccumulatedText(bool append)
    {
        _target.UserCopies("original");
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "A inserted");
        _target.PasteGoesNowhere = true;
        await DictateAsync("B");
        await WaitFor(() => _overlay.Calls.Any(c => c.StartsWith("notice:May have been inserted")), "B retained");
        if (append)
        {
            _target.InputBlocked = true;
            await DictateAsync("C");
            await WaitFor(() => _overlay.Calls.Any(c => c.Contains("2 dictations in clipboard")), "B+C retained");
        }
        long retained = _target.ClipboardSequence;
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal(append ? "Text B. Text C. " : "Text B. ", _target.Clipboard);
        Assert.Equal(retained, _target.ClipboardSequence);
        Controller.Dispose();
        Assert.Equal("original", _target.Clipboard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClipboardRecovery_RechecksDeferredAdviceAfterAnotherCopy(bool expired)
    {
        if (expired) _timings = Fast with { LastDictationKeepMs = 300 };
        var a = _speech.Hold("A");
        await DictateAsync("A");
        long c = await BeginAsync("C");
        Controller.SetWorkstationLocked(true);
        Controller.SetWorkstationLocked(false);
        a.SetResult();
        await WaitFor(() => Controller.CanCopyLastDictation, "A retained while recording C");
        Assert.Equal("Text A. ", _target.Clipboard);
        _target.UserCopies("unrelated");
        if (expired)
            await WaitFor(() => !Controller.CanCopyLastDictation, "A expired");
        End(c, SessionEndReason.Cancelled);
        await WaitFor(() => _overlay.Calls.Any(m => m.StartsWith("notice:Clipboard replaced")), "updated advice");
        string message = Assert.Single(_overlay.Calls, m => m.StartsWith("notice:") && !m.Contains("Cancelled"));
        string cue = UI.Indicators.IndicatorCues.ForResult(message["notice:".Length..], false).Text;
        Assert.DoesNotContain("Ctrl+V", cue);
        Assert.Equal(!expired, cue.Contains("Copy last dictation"));
        Assert.Equal("unrelated", _target.Clipboard);
        if (!expired)
        {
            Assert.True(await Controller.CopyLastDictationAsync());
            Assert.Equal("Text A. ", _target.Clipboard);
        }
        Controller.Dispose();
        Assert.Equal("unrelated", _target.Clipboard);
    }

    [Fact]
    public async Task ClipboardNotice_IsNotReplaced_ByALaterProblem_WhileRecording()
    {
        var a = _speech.Hold("A");
        lock (_speech.Failing) _speech.Failing.Add("B");
        await DictateAsync("A");
        await DictateAsync("B");
        long c = await BeginAsync("C"); // still talking while A and B are dealt with
        Controller.SetWorkstationLocked(true);
        Controller.SetWorkstationLocked(false);
        a.SetResult();
        await WaitFor(() => _target.Clipboard == "Text A. ", "A on the clipboard"); // locked since: not typed
        await Settle(250); // B's transcription fails straight after A's: both notices wait for C to end

        End(c, SessionEndReason.Cancelled);
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.DoesNotContain("notice:Error, see log", _overlay.Calls);
    }

    [Fact]
    public async Task InsertionAndClipboardBothImpossible_OverlaySaysSo()
    {
        _target.InputBlocked = true;
        _target.ClipboardFails = true;
        await DictateAsync("A");
        await WaitFor(() => _overlay.Calls.Any(line => line.Contains("Copy last dictation")),
            "manual recovery while the clipboard is unavailable");
        Assert.True(Controller.CanCopyLastDictation);
        Assert.Empty(_target.Delivered);
        _target.ClipboardFails = false;
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task PartialTypingAndConcurrentCopy_WarnsWithoutOverwritingTheNewCopy()
    {
        _settings.InsertMode = "type";
        _target.TypingStopsPartWay = true;
        _target.SomeoneCopiesDuringTyping = true;
        await DictateAsync("A");
        await WaitFor(() => _overlay.Calls.Any(line => line.Contains("Copy last dictation")),
            "manual recovery notice");
        Assert.True(OverlayShowed("notice:Partly typed · check the text and use Copy last dictation"));
        Assert.Equal(new[] { "type:Tex" }, _target.Delivered);
        Assert.Equal("copied meanwhile", _target.Clipboard);
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task PartialTypingWithFormatting_OffersManualRecoveryWithoutReplacingTheCopy()
    {
        _target.UserCopiesFormatted("keep me");
        _target.TypingStopsPartWay = true;
        await DictateAsync("A");
        await WaitFor(() => _overlay.Calls.Any(line => line.Contains("Partly typed") &&
            line.Contains("Copy last dictation")), "warning about partial delivery and manual recovery");
        Assert.True(_target.ClipboardHasOtherContent);
        Assert.Equal("keep me", _target.Clipboard);
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task TranscriptionFailure_IsReported_AndLaterDictationsStillWork()
    {
        lock (_speech.Failing) _speech.Failing.Add("A");
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Error, see log"), "the error notice");

        await DictateAsync("B");
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "paste:Text B. " }, _target.Delivered);
    }

    [Fact]
    public async Task DesktopInterrupted_BeforeMicrophoneWorkerStartsDoesNotOpenDevice()
    {
        _platform.DesktopActive = false;
        var stop = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.SessionStopRequested += id => stop.TrySetResult(id);
        Controller.OnSessionStarted(1);
        Assert.Equal(1, await stop.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Controller.OnSessionEnded(1, SessionEndReason.Stopped);
        Assert.Empty(_platform.Created);
        Assert.Empty(_speech.Started);
    }

    [Fact]
    public async Task HandsFree_DesktopSwitchDiscardsAudioEvenAfterImmediateReturn()
    {
        _target.UserCopies("original");
        var recorder = _platform.Expect("private", voiced: true);
        var keys = new HashSet<int>();
        var monitor = new HotkeyMonitor("Ctrl+Alt")
        {
            HandsFreeAllowed = true, Clock = () => 100, PhysicalKeyCheck = keys.Contains,
            InputDesktopActive = _platform.IsInputDesktop
        };
        monitor.SessionStarted += Controller.OnSessionStarted;
        monitor.SessionHandsFree += id => Controller.OnSessionHandsFree(id, monitor.ActiveHotkeyText);
        monitor.SessionEnded += Controller.OnSessionEnded;
        monitor.DesktopInterrupted += Controller.OnDesktopInterrupted;
        foreach (int key in new[] { 0xA2, 0xA4 }) { monitor.OnKeyEvent(key, true); keys.Add(key); }
        foreach (int key in new[] { 0xA4, 0xA2 }) { monitor.OnKeyEvent(key, false); keys.Remove(key); }
        await WaitFor(() => recorder.Started, "hands-free capture");
        // The switch notification may arrive after the normal desktop is back.
        monitor.OnDesktopSwitch();
        await WaitFor(() => recorder.Disposed && recorder.Result.WavBytes.All(b => b == 0), "audio erased");
        Assert.Empty(_speech.Started);
        Assert.Empty(_target.Delivered);
        Assert.False(Controller.CanCopyLastDictation);
        Assert.Equal("original", _target.Clipboard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopInterrupted_RecorderFinishingCannotSaveAudio(bool returned)
    {
        long id = await BeginAsync("private");
        Controller.OnSessionHandsFree(id, "Ctrl+Alt");
        var recorder = Assert.Single(_platform.Created);
        if (returned) Controller.OnDesktopInterrupted();
        else _platform.DesktopActive = false;
        End(id, SessionEndReason.Stopped);
        await WaitFor(() => OverlayShowed("flash:Cancelled"), "discard notice");
        Assert.All(recorder.Result.WavBytes, b => Assert.Equal(0, b));
        Assert.Empty(_speech.Started);
        Assert.False(Controller.CanCopyLastDictation);
        Assert.Empty(_target.Delivered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopInterrupted_FinishedSpeechWaitsThenGoesToRecoveryOnly(bool notification)
    {
        _target.UserCopies("original");
        var speech = _speech.Hold("A");
        await DictateAsync("A");
        await WaitFor(() => _speech.Started.Contains("A"), "completed audio at recognizer");
        _platform.DesktopActive = false;
        if (notification) Controller.OnDesktopInterrupted();
        speech.SetResult();
        await WaitFor(() => _platform.InactiveObserved, "delivery paused");
        Assert.Empty(_target.Delivered);
        Assert.Equal("original", _target.Clipboard);
        _platform.DesktopActive = true;
        await WaitForARecoveryAsync();
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task WorkstationLockedAfterADictation_ItIsKeptOnClipboard_NotTypedAfterUnlock()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        Controller.SetWorkstationLocked(true);
        a.SetResult();
        await WaitFor(() => _speech.Transcribed.Contains("A"), "transcription of A");
        await Settle();
        Assert.Empty(_target.Delivered);

        Controller.SetWorkstationLocked(false);
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Empty(_target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);

        await DictateAsync("B"); // dictations made after the unlock are inserted as usual...
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "type:Text B. " }, _target.Delivered); // ...typed, so A stays on the clipboard
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task LockAndUnlockDuringPaste_WithUnchangedFocus_PreventsDispatch()
    {
        _target.UserCopies("my own text");
        int checks = 0;
        _target.Current = () =>
        {
            if (Interlocked.Increment(ref checks) == 1)
            {
                Controller.SetWorkstationLocked(true);
                Controller.SetWorkstationLocked(false);
            }
            return _platform.Target;
        };

        await DictateAsync("A");
        const string notice = "notice:Not inserted · 2 words in clipboard — press Ctrl+V";
        await WaitFor(() => OverlayShowed(notice) || _target.Delivered.Length != 0, "the paste outcome");
        Assert.True(checks > 0);
        Assert.Empty(_target.Delivered);
        Assert.True(OverlayShowed(notice));
        Assert.Equal("Text A. ", _target.Clipboard);
        Controller.Dispose();
        Assert.Equal("my own text", _target.Clipboard);
    }

    [Fact]
    public async Task WhileRecording_EarlierResultsDoNotTakeOverTheOverlay()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        int listeningBefore = _overlay.Calls.Count(c => c == "listening");
        long b = await BeginAsync("B");
        await WaitFor(() => _overlay.Calls.Count(c => c == "listening") == listeningBefore + 1, "B's listening overlay");
        int shown = _overlay.Calls.Length;

        a.SetResult();
        await WaitFor(() => _speech.Transcribed.Contains("A"), "transcription of A");
        await Settle();
        Assert.Equal(shown, _overlay.Calls.Length); // "Listening…" stays up while B records

        End(b);
        await WaitFor(() => _target.Delivered.Length == 2, "both insertions");
    }

    // ----- Discarded sessions -----

    [Fact]
    public async Task CancelledDictation_IsDiscarded()
    {
        End(await BeginAsync("A"), SessionEndReason.Cancelled);
        await WaitFor(() => OverlayShowed("flash:Cancelled"), "the cancel feedback");
        await Settle();
        Assert.Empty(_speech.Transcribed);
        Assert.Empty(_target.Delivered);
        Assert.True(_platform.Created[0].Stopped && _platform.Created[0].Disposed, "microphone closed");
    }

    [Fact]
    public async Task KeysLost_DiscardsTheAudio_WithANotice()
    {
        End(await BeginAsync("A"), SessionEndReason.KeysLost);
        await WaitFor(() => OverlayShowed("flash:Cancelled · hotkey interrupted"), "the notice");
        await Settle();
        Assert.Empty(_speech.Transcribed);
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task TimeLimitStop_IsStillTranscribedAndInserted()
    {
        End(await BeginAsync("A"), SessionEndReason.Stopped);
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion");
    }

    [Fact]
    public async Task QuickTap_VanishesSilently()
    {
        _settings.MinHoldMs = 10_000;
        End(await BeginAsync("A"));
        await WaitFor(() => _overlay.Calls.LastOrDefault() == "hide", "the overlay to hide");
        await Settle();
        Assert.Empty(_speech.Transcribed);
        Assert.Empty(_target.Delivered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuickTapAfterRecoveryNotice_HidesIndicatorAndPreservesTheWaitingText(bool capturing)
    {
        _timings = Fast with { NoticeHoldMs = 10_000 };
        _target.InputBlocked = true;
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.StatusChanged += status => { if (status == "Ready") idle.TrySetResult(); };
        await DictateAsync("A");
        await WaitForARecoveryAsync();
        await idle.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _settings.MinHoldMs = 5_000;
        Controller.UpdateSettings(_settings);
        _platform.Expect("B").StartCapturingImmediately = capturing;
        long id = ++_lastId;
        Controller.OnSessionStarted(id);
        string indicator = capturing ? "listening" : "status:Opening microphone…";
        await WaitFor(() => _overlay.Calls.LastOrDefault() == indicator, "the new microphone indicator");
        End(id);
        await WaitFor(() => _overlay.Calls.LastOrDefault() == "hide", "the second recording to hide");
        Assert.Equal(new[] { "A" }, _speech.Transcribed);
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task SilentClip_SaysNoSpeechDetected_WithoutTranscribing()
    {
        End(await BeginAsync("A", voiced: false));
        await WaitFor(() => OverlayShowed("flash:No speech detected"), "the feedback");
        Assert.Empty(_speech.Transcribed);
    }

    // ----- Bug 7: trailing space setting -----

    [Fact]
    public async Task TrailingSpaceOff_InsertsTheTextAsIs()
    {
        _settings.AddTrailingSpace = false;
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "paste:Text A." }, _target.Delivered);
    }

    [Fact]
    public async Task TypeMode_TypesTheText_AndNeverTouchesTheClipboard()
    {
        _settings.InsertMode = "type";
        _target.UserCopies("my own text");
        long before = _target.ClipboardSequence;
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "type:Text A. " }, _target.Delivered);
        await Settle();
        Assert.Equal(before, _target.ClipboardSequence); // not even briefly replaced
        Assert.Equal("my own text", _target.Clipboard);
    }

    // ----- Bug 10: "Listening…" only once the microphone is really capturing -----

    [Fact]
    public async Task Listening_IsShownOnlyOnceTheMicrophoneCaptures()
    {
        var recorder = _platform.Expect("A");
        recorder.StartCapturingImmediately = false; // device open, no audio yet
        Controller.OnSessionStarted(1);
        await WaitFor(() => recorder.Started, "the device to open");
        await Task.Delay(Fast.OverlayDelayMs * 4);
        Assert.DoesNotContain("listening", _overlay.Calls);

        recorder.BeginCapture();
        await WaitFor(() => OverlayShowed("listening"), "the listening overlay");
    }

    [Fact]
    public async Task SlowMicrophone_SaysItIsOpening_ThenListening()
    {
        var recorder = _platform.Expect("A");
        recorder.OpenGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.OnSessionStarted(1);
        await WaitFor(() => OverlayShowed("status:Opening microphone…"), "the opening notice");
        Assert.DoesNotContain("listening", _overlay.Calls);

        recorder.OpenGate.SetResult();
        await WaitFor(() => OverlayShowed("listening"), "the listening overlay");
        var calls = _overlay.Calls.ToList();
        Assert.True(calls.IndexOf("status:Opening microphone…") < calls.IndexOf("listening"));
    }

    [Fact]
    public async Task ReleasedBeforeTheMicrophoneCaptured_SaysSo_AndClosesIt()
    {
        var recorder = _platform.Expect("A");
        recorder.OpenGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.OnSessionStarted(1);
        End(1);
        recorder.OpenGate.SetResult();

        await WaitFor(() => OverlayShowed("flash:Microphone not ready"), "the feedback");
        await WaitFor(() => recorder.Stopped && recorder.Disposed, "the microphone to close");
        Assert.Empty(_speech.Transcribed);
        Assert.DoesNotContain("listening", _overlay.Calls);
    }

    [Fact]
    public async Task MicrophoneFailure_SaysNoMicrophone()
    {
        var recorder = _platform.Expect("A");
        recorder.ThrowOnStart = true;
        Controller.OnSessionStarted(1);
        await WaitFor(() => OverlayShowed("flash:No microphone"), "the feedback");
        End(1);
        await Settle();
        Assert.Empty(_speech.Transcribed);
        Assert.Single(_overlay.Calls, c => c == "flash:No microphone");
    }

    [Fact]
    public async Task ReleasedBeforeTheOverlayDelay_NeverShowsListening()
    {
        var recorder = _platform.Expect("A");
        recorder.StartCapturingImmediately = false;
        var timings = Fast with { OverlayDelayMs = 5000 }; // the tap must end long before this
        _controller = new DictationController(_settings, _overlay, _platform, _speech, _target, timings: timings);
        Controller.OnSessionStarted(1);
        await WaitFor(() => recorder.Started, "the device to open");
        recorder.BeginCapture();
        End(1);                                  // released before the overlay delay
        await WaitFor(() => _target.Delivered.Length == 1, "the dictation to finish");
        Assert.DoesNotContain("listening", _overlay.Calls);
    }

    // ----- Review follow-ups: target check, model, stalls, partial delivery -----

    [Fact]
    public async Task FocusMovedToAnotherWindow_TextIsKeptOnClipboard_NotPastedThere()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        _platform.Target = OtherWindow; // the user clicks into another app while A transcribes
        a.SetResult();
        await WaitFor(() => OverlayShowed("notice:Focus moved · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Empty(_target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task FocusMovedToAnotherField_TextIsKeptOnClipboard()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        _platform.Target = Field2SameWindow; // same window, different control
        a.SetResult();
        await WaitFor(() => OverlayShowed("notice:Focus moved · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task BackToBack_InDifferentWindows_EachGoesOnlyWhereItWasDictated()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");          // dictated into the initial field
        _platform.Target = OtherWindow;   // user moves on and dictates B elsewhere
        await DictateAsync("B");
        a.SetResult();

        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "type:Text B. " }, _target.Delivered); // typed: A is waiting on the clipboard
        Assert.Equal("Text A. ", _target.Clipboard);                 // A is not lost and not misplaced
    }

    [Fact]
    public async Task ModelFailingItsCheck_IsReportedOnce_AndNothingIsInserted()
    {
        _speech.Ready = false;
        _speech.FailEnsure = true; // the model file is not the approved one
        var problems = new List<(ModelCheck Check, string Message)>();
        Controller.ModelUnavailable += (check, message) => { lock (problems) problems.Add((check, message)); };
        Controller.Start(); // the warm-up checks the model

        await DictateAsync("A"); // and so does the first dictation
        await WaitFor(() => OverlayShowed("notice:Speech model problem"), "the notice");
        await Settle();
        Assert.Empty(_target.Delivered);
        Assert.Empty(_speech.Transcribed);
        lock (problems)
        {
            var only = Assert.Single(problems);
            Assert.Equal(ModelCheck.WrongHash, only.Check);
            Assert.Contains("checksum", only.Message);
        }
    }

    [Fact]
    public async Task ModelLoadFailure_UpdatesSettingsWhileRecordingAndClearsOnRetry()
    {
        _speech.Ready = false;
        _speech.FailLoad = true;
        long id = await BeginAsync("A");
        var loads = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        Controller.ModelStateChanged += () => loads.Enqueue(Controller.ModelLoadFailed);

        Controller.Start();
        await WaitFor(() => !loads.IsEmpty, "warm-up failure");
        Assert.True(Controller.ModelLoadFailed);
        Assert.False(_speech.Ready);
        _speech.FailLoad = false;
        End(id);
        await WaitFor(() => _target.Delivered.Length == 1, "successful model load on the next dictation");
        Assert.Equal(new[] { true, false }, loads.ToArray());
        Assert.False(Controller.ModelLoadFailed);
    }

    [Fact]
    public async Task NoModelLoadedYet_TheFirstDictationLoadsIt()
    {
        _speech.Ready = false;
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(1, _speech.EnsureCalls);
    }

    [Fact]
    public async Task MissedResumeEvent_DoesNotStallLaterDictations()
    {
        Controller.SetSuspended(true); // the matching resume never arrives
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
    }

    [Fact]
    public async Task MissedUnlockEvent_DoesNotStallLaterDictations()
    {
        Controller.SetWorkstationLocked(true); // the matching unlock never arrives
        await DictateAAndWaitForDeliveryAsync(); // ...but the user is plainly back at the keyboard
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
    }

    [Fact]
    public async Task UnlockAfterAMissedResume_ReleasesTheWaitingDictation()
    {
        var a = _speech.Hold("A");
        await DictateAsync("A");
        Controller.SetSuspended(true);
        Controller.SetWorkstationLocked(true);
        a.SetResult();
        await WaitFor(() => _speech.Transcribed.Contains("A"), "transcription of A");
        Controller.SetWorkstationLocked(false); // no resume event, just the unlock

        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task HungMicrophone_DoesNotHoldUpLaterDictations()
    {
        var hung = _platform.Expect("A");
        hung.OpenGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Controller.OnSessionStarted(++_lastId);
        End(_lastId);
        await WaitFor(() => OverlayShowed("flash:Microphone not responding"), "the feedback");

        await DictateAsync("B");
        await WaitFor(() => _target.Delivered.Length == 1, "B's insertion");
        Assert.Equal(new[] { "paste:Text B. " }, _target.Delivered);

        hung.OpenGate.SetResult(); // the driver finally returns: the device is closed
        await WaitFor(() => hung.Stopped && hung.Disposed, "the late microphone to close");
        Assert.All(hung.Result.WavBytes, b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task TypingStoppedPartWay_SaysSo_AndKeepsTheFullText()
    {
        _settings.InsertMode = "type";
        _target.TypingStopsPartWay = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Partly typed · full text in clipboard — check, then Ctrl+V"), "the notice");
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task ClipboardRestoreFailure_IsReported()
    {
        _target.UserCopies("my own text");
        _target.RejectWrite = text => text == "my own text";
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words · clipboard not restored"), "the result");
    }

    [Fact]
    public async Task InterruptedOffer_ExpiresEvenWhenRetryHadToType()
    {
        _timings = Fast with { RecoveryClearMs = 300 };
        _target.UserCopies("old");
        int sends = 0;
        _target.KeysHeld = () => Interlocked.Increment(ref sends) == 1;
        _target.RejectWrite = text => text == "old";
        _target.BeforeKeep = () => _target.RejectWrite = _ => true;
        await DictateAAndWaitForDeliveryAsync();
        Assert.Equal(new[] { "type:Text A. " }, _target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
        _target.RejectWrite = _ => false;
        _target.ClipboardFails = false;
        await WaitFor(() => _target.Clipboard == "old", "the overdue clipboard restore");
    }

    [Fact]
    public async Task KeyPressedJustBeforeSending_UsersClipboardSurvivesAFailedRestore()
    {
        _target.UserCopies("my own text");
        int sends = 0;
        _target.KeysHeld = () => Interlocked.Increment(ref sends) == 1; // first paste attempt refused
        int restores = 0;
        _target.RejectWrite = text => text == "my own text" && Interlocked.Increment(ref restores) == 1;

        await DictateAAndWaitForDeliveryAsync();
        // The retry must not mistake the transcript for the user's own clipboard text.
        await WaitFor(() => _target.Clipboard == "my own text", "the user's clipboard back");
    }

    // ----- Restricted pilot: microphone loss, memory-only audio, nothing left behind -----

    /// <summary>Wires the controller's stop requests the way the app wires them to the hotkey monitor.</summary>
    private void StopRequestsEndTheSession() =>
        Controller.SessionStopRequested += id => Controller.OnSessionEnded(id, SessionEndReason.Stopped);

    [Fact]
    public void NoFirstBuffer_ReportsLoss()
    {
        using var recorder = new AudioRecorder();
        int losses = 0;
        recorder.CaptureLost += () => losses++;
        recorder.CheckForStall(7000, 11999);
        Assert.Equal(0, losses);
        recorder.CheckForStall(7000, 12000);
        recorder.CheckForStall(7000, 12500);
        Assert.Equal(1, losses);
    }

    [Fact]
    public void FirstBufferSwitchesToTheShorterStallLimit()
    {
        using var recorder = new AudioRecorder { MeasureOnly = true };
        int starts = 0, losses = 0;
        recorder.CaptureStarted += () => starts++;
        recorder.CaptureLost += () => losses++;
        long before = Environment.TickCount64;
        recorder.OnData([1, 0], 2);
        recorder.OnData([2, 0], 2);
        long after = Environment.TickCount64;
        Assert.Equal(1, starts);
        recorder.CheckForStall(before - 5000, before + 1999);
        Assert.Equal(0, losses);
        recorder.CheckForStall(before, after + 2000);
        Assert.Equal(1, losses);
    }

    [Fact]
    public void DisposedRecorderIgnoresALateTimerTick()
    {
        var recorder = new AudioRecorder();
        recorder.CaptureLost += () => Assert.Fail("Unexpected loss after shutdown");
        recorder.Dispose();
        recorder.CheckForStall(0, 6000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MicrophoneUnplugged_EndsTheDictationAtOnce_AndDiscardsItsAudio(bool receivedAudio)
    {
        StopRequestsEndTheSession();
        var recorder = _platform.Expect("A");
        recorder.StartCapturingImmediately = receivedAudio;
        Controller.OnSessionStarted(++_lastId);
        await WaitFor(() => recorder.Started, "the microphone");
        if (receivedAudio) await WaitFor(() => OverlayShowed("listening"), "the indicator");

        recorder.Disconnect();
        await WaitFor(() => OverlayShowed("flash:Microphone disconnected"), "the notice");
        await WaitFor(() => recorder.Stopped && recorder.Disposed, "the device to be closed");
        await Settle();
        Assert.Empty(_speech.Transcribed);   // half a sentence is not inserted anywhere
        Assert.Empty(_target.Delivered);
        Assert.All(recorder.Result.WavBytes, b => Assert.Equal(0, b)); // and its audio is overwritten
    }

    [Fact]
    public async Task Audio_IsOverwritten_OnceItHasBeenTranscribed()
    {
        var recorder = _platform.Expect("A");
        Controller.OnSessionStarted(++_lastId);
        await WaitFor(() => recorder.Started, "the microphone");
        End(_lastId);
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion");
        await WaitFor(() => recorder.Result.WavBytes.All(b => b == 0), "the audio to be overwritten");
    }

    [Fact]
    public async Task Shutdown_OverwritesBothTheActiveAndQueuedRecordings()
    {
        _speech.Hold("A");
        await DictateAsync("A");
        await WaitFor(() => _speech.Started.Contains("A"), "A to enter transcription");
        await DictateAsync("B");
        var recorders = _platform.Created;
        Assert.Equal(2, recorders.Length);
        await WaitFor(() => recorders[1].Stopped && recorders[1].Disposed, "B to finish recording");
        Assert.All(recorders, r => Assert.Contains(r.Result.WavBytes, b => b != 0));

        Controller.Dispose();

        await WaitFor(() => recorders.All(r => r.Result.WavBytes.All(b => b == 0)), "both recordings to be overwritten");
        Assert.Equal(new[] { "A" }, _speech.Started);
        Assert.Empty(_speech.Transcribed);
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task Audio_IsOverwritten_WhenADictationIsCancelled()
    {
        var recorder = _platform.Expect("A");
        Controller.OnSessionStarted(++_lastId);
        await WaitFor(() => recorder.Started, "the microphone");
        End(_lastId, SessionEndReason.Cancelled);
        await WaitFor(() => OverlayShowed("flash:Cancelled"), "the feedback");
        await WaitFor(() => recorder.Result.WavBytes.All(b => b == 0), "the audio to be overwritten");
        Assert.Empty(_speech.Transcribed);
    }

    [Fact]
    public async Task DictationWithNoTextFieldUnderTheCursor_SaysCheckItArrived_AndKeepsTheText()
    {
        _target.UserCopies("my own text");
        _target.PasteGoesNowhere = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:May have been inserted · 2 words in clipboard — check, then Ctrl+V"), "the notice");
        Assert.Equal("Text A. ", _target.Clipboard);
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task UnreadOfferAndBusyKeep_RestoresOriginalAndWarnsBeforeManualCopy()
    {
        _target.UserCopies("original");
        _target.PasteGoesNowhere = _target.RejectKeep = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:May have been inserted · check before using Copy last dictation"),
            "the unconfirmed paste warning");
        Assert.Equal("original", _target.Clipboard);
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task SomethingCopiedJustAsADictationIsPasted_IsLeftAlone_AndTheDictationCanStillBeCopied()
    {
        _target.UserCopies("my own text");
        _target.PasteGoesNowhere = true;
        _target.SomeoneCopiesDuringPaste = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Clipboard changed · not pasted — use Copy last dictation in the tray menu"), "the notice");
        Assert.Equal("copied meanwhile", _target.Clipboard);
        Assert.Empty(_target.Delivered);

        Assert.True(Controller.CanCopyLastDictation);
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task UndeliveredText_IsRemovedFromTheClipboard_WhenItsTimeIsUp()
    {
        _timings = Fast with { RecoveryClearMs = 300 };
        _target.UserCopies("my own text");
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 2 words in clipboard — press Ctrl+V"), "the notice");
        Assert.Equal("Text A. ", _target.Clipboard);

        // Two minutes in the app; a fraction of a second here. The user's text comes back.
        await WaitFor(() => _target.Clipboard == "my own text", "the undelivered text to be removed");
    }

    [Fact]
    public async Task ExpiredRecovery_RetriesATransientRestoreFailure()
    {
        _timings = Fast with { RecoveryClearMs = 300 };
        _target.UserCopies("my own text");
        _target.InputBlocked = true;
        int attempts = 0;
        _target.RejectWrite = text => text == "my own text" && Interlocked.Increment(ref attempts) == 1;

        await DictateAsync("A");
        await WaitForARecoveryAsync();
        await WaitFor(() => _target.Clipboard == "my own text", "the retry to restore the clipboard");
        Assert.Equal(2, attempts);
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task UndeliveredText_IsNotTouched_OnceTheUserHasCopiedSomethingElse()
    {
        _timings = Fast with { RecoveryClearMs = 300 };
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();

        _target.UserCopies("copied after the notice");
        await Task.Delay(600);
        Assert.Equal("copied after the notice", _target.Clipboard);
    }

    [Fact]
    public async Task UndeliveredText_IsRemovedWhenWinDictateExits()
    {
        _target.UserCopies("my own text");
        _target.InputBlocked = true;
        await DictateAsync("A");
        await WaitForARecoveryAsync();

        Controller.Dispose();
        Assert.Equal("my own text", _target.Clipboard);
    }

    [Fact]
    public async Task LastDictation_CanBeCopiedForAShortWhile_ThenItIsRemovedAgain()
    {
        _timings = Fast with { RecoveryClearMs = 300 };
        _target.UserCopies("my own text");
        await DictateAAndWaitForDeliveryAsync();
        await WaitFor(() => _target.Clipboard == "my own text", "the clipboard restore");

        // It is remembered just after the clipboard is put back, so allow for that moment.
        await WaitFor(() => Controller.CanCopyLastDictation, "the last dictation to be remembered");
        Assert.True(await Controller.CopyLastDictationAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
        await WaitFor(() => OverlayShowed("notice:Copied · last dictation in clipboard — press Ctrl+V"), "the notice");

        await WaitFor(() => _target.Clipboard == "my own text", "the copy to be removed again");
    }

    [Fact]
    public async Task LastDictation_CopyFailureKeepsTextForRetryAndShowsNoFalseSuccess()
    {
        await DictateAsync("A");
        await WaitFor(() => Controller.CanCopyLastDictation, "the last dictation to be remembered");
        _target.ClipboardFails = true;
        Assert.Equal(CopyLastResult.Failed, await Controller.CopyLastDictationResultAsync());
        _target.ClipboardFails = false;
        _target.RejectWrite = _ => throw new InvalidOperationException("simulated clipboard failure");
        Assert.Equal(CopyLastResult.Failed, await Controller.CopyLastDictationResultAsync());
        Assert.DoesNotContain(_overlay.Calls, line => line.StartsWith("notice:Copied"));
        Assert.True(Controller.CanCopyLastDictation);
        _target.RejectWrite = _ => false;
        Assert.Equal(CopyLastResult.Copied, await Controller.CopyLastDictationResultAsync());
        Assert.Equal("Text A. ", _target.Clipboard);
    }

    [Fact]
    public async Task LastDictation_IsForgotten_AfterAShortWhile()
    {
        _timings = Fast with { LastDictationKeepMs = 600 };
        await DictateAsync("A");
        await WaitFor(() => OverlayShowed("flash:Inserted 2 words"), "the result");
        Assert.True(Controller.CanCopyLastDictation);

        await WaitFor(() => !Controller.CanCopyLastDictation, "the last dictation to be forgotten", timeoutMs: 3000);
        Assert.Equal(CopyLastResult.Expired, await Controller.CopyLastDictationResultAsync());
        Assert.False(await Controller.CopyLastDictationAsync());
    }

    [Fact]
    public async Task NothingDictated_IsWrittenToDisk_NorToTheLog()
    {
        const string secret = "Quartz zebra invoice forty four seventy one.";
        Directory.CreateDirectory(AppSettings.DataDir);
        string marker = $"privacy-test-{Guid.NewGuid():N}";
        Logger.Info(marker);
        _speech.Texts["A"] = secret;
        _speech.Texts["B"] = secret;
        await DictateAsync("A");
        await WaitFor(() => _target.Delivered.Length == 1, "A's insertion");
        _target.InputBlocked = true;          // and one that cannot be delivered
        await DictateAsync("B");
        await WaitFor(() => OverlayShowed("notice:Not inserted · 7 words in clipboard — press Ctrl+V"), "B's notice");
        Controller.Dispose();

        bool markerFound = false;
        foreach (string file in Directory.EnumerateFiles(AppSettings.DataDir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            Assert.True(name is "windictate.log" or "windictate.log.old" or "settings.json",
                $"unexpected file in the data folder: {name}");
            string content;
            using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                content = reader.ReadToEnd();
            if (name is "windictate.log" or "windictate.log.old")
                markerFound |= content.Contains(marker, StringComparison.Ordinal);
            Assert.DoesNotContain("Quartz", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("zebra", content, StringComparison.OrdinalIgnoreCase);
        }
        Assert.True(markerFound, "This run's start marker was missing from both logs.");
    }

    // ----- Hands-free -----

    [Fact]
    public async Task HandsFree_CancelBeforeFirstBuffer_StillConfirmsTheCancellation()
    {
        _settings.MinHoldMs = 5_000;
        _settings.HandsFree = true;
        var recorder = _platform.Expect("A");
        recorder.StartCapturingImmediately = false;
        Controller.OnSessionStarted(1);
        await WaitFor(() => recorder.Started, "the device to open");
        Controller.OnSessionHandsFree(1, "Ctrl+Alt");
        End(1, SessionEndReason.Cancelled);
        await WaitFor(() => OverlayShowed("flash:Cancelled") || OverlayShowed("hide"), "the session to finish");
        Assert.True(OverlayShowed("flash:Cancelled"));
        Assert.True(recorder.Disposed);
        Assert.Empty(_speech.Transcribed);
    }

    [Theory]
    [InlineData(SessionEndReason.Released)]
    [InlineData(SessionEndReason.Cancelled)]
    public async Task HandsFree_IgnoresHoldThresholdOnceLatched(SessionEndReason reason)
    {
        _settings.HandsFree = true;
        _settings.MinHoldMs = 5_000;
        long id = await BeginAsync("A");
        Controller.OnSessionHandsFree(id, "Ctrl+Alt");
        End(id, reason);

        await WaitFor(() => _overlay.Calls.Any(c => c.StartsWith("flash:")) || OverlayShowed("hide"),
            "feedback after the short hands-free recording");
        if (reason == SessionEndReason.Cancelled)
        {
            Assert.True(OverlayShowed("flash:Cancelled"));
            Assert.Empty(_speech.Transcribed);
        }
        else
        {
            Assert.True(OverlayShowed("flash:Inserted 2 words"));
            Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
        }
    }

    [Fact]
    public async Task HandsFree_SaysHowToStop_AndIsInsertedWhenStopped()
    {
        long id = await BeginAsync("A");
        await WaitFor(() => OverlayShowed("listening"), "the initial recording indicator");
        Controller.OnSessionHandsFree(id, "Ctrl+Alt");
        await WaitFor(() => OverlayShowed("listening:Ctrl+Alt to stop"), "the words on screen");
        Assert.Equal(1, _overlay.HintUpdates); // changing a hint does not start another indicator
        Assert.False(OverlayShowed("ending:Stops in 30 seconds"));
        End(id);
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion");
        Assert.Equal(new[] { "paste:Text A. " }, _target.Delivered);
    }

    [Fact]
    public async Task HandsFree_WarnsBeforeTheTimeLimit()
    {
        _settings.MaxRecordSeconds = 5;
        _timings = Fast with { EndingSoonMs = 4000 };
        long id = await BeginAsync("A");
        Controller.OnSessionHandsFree(id, "Ctrl+Alt");
        await WaitFor(() => OverlayShowed("ending:Stops in 4 seconds"), "the warning");
        End(id, SessionEndReason.Stopped);
        await WaitFor(() => _target.Delivered.Length == 1, "the insertion"); // what was said is kept
    }

    [Fact]
    public async Task HandsFree_WhenTheMicrophoneCannotOpen_EndsTheSession()
    {
        var recorder = _platform.Expect("A");
        recorder.ThrowOnStart = true;
        var stopped = new System.Collections.Concurrent.ConcurrentQueue<long>();
        Controller.SessionStopRequested += id => { stopped.Enqueue(id); Controller.OnSessionEnded(id, SessionEndReason.Stopped); };
        Controller.OnSessionStarted(1);
        Controller.OnSessionHandsFree(1, "Ctrl+Alt"); // before or after the failure: either way it must end
        await WaitFor(() => stopped.Contains(1), "the session to be ended");
        Assert.Empty(_target.Delivered);
    }

    [Fact]
    public async Task HandsFree_WindowChangedMeanwhile_KeepsTheTextOnTheClipboard()
    {
        long id = await BeginAsync("A");
        Controller.OnSessionHandsFree(id, "Ctrl+Alt");
        _platform.Target = OtherWindow;
        End(id);
        await WaitFor(() => _overlay.Calls.Any(c => c.StartsWith("notice:Focus moved")), "the notice");
        Assert.Empty(_target.Delivered);
        Assert.Equal("Text A. ", _target.Clipboard);
    }
}
