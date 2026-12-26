using System.Runtime.InteropServices;
using WinDictate.Core;
using Xunit;

namespace WinDictate.UiSmoke;

public sealed class ClipboardLifecycleTests
{
    [DesktopFact]
    public void PublishedSequencesMatchWindowsAfterCloseAndDisposal() => Ui.Run(() =>
    {
        var target = new WindowsTextTarget();
        var written = Ui.Wait(target.ChangeClipboardAsync(target.ClipboardSequence, "original", null));
        Assert.Equal(ClipboardWriteStatus.Published, written.Status);
        Assert.Equal<long?>(target.ClipboardSequence, written.Sequence);
        foreach (bool keep in new[] { true, false })
        {
            using var offer = Ui.Wait(target.OfferForPasteAsync("phrase", target.ClipboardSequence, "original"));
            Assert.NotNull(offer);
            if (keep) Assert.True(Ui.Wait(offer.KeepAsync()));
            else Assert.Equal(ReplaceResult.Replaced, Ui.Wait(offer.ReplaceWithAsync("original")));
            offer.Dispose();
            Ui.Pump(150);
            Assert.Equal<long?>(target.ClipboardSequence, offer.WrittenSequence);
            Assert.Equal(keep ? "phrase" : "original", Ui.Wait(target.ReadClipboardAsync()).Text);
        }
    });

    [DesktopFact]
    public void FailedMarkerOrTextPublication_RestoresPlainTextWithPrivacyFlags() => Ui.Run(() =>
    {
        // Let Windows manage the clipboard, memory, sequence and ownership.
        // Refuse one SetClipboardData call, returning the handle to the caller.
        foreach (int failAt in new[] { 1, 2, 3, 4 })
        {
            int calls = 0;
            var target = new WindowsTextTarget((format, memory) =>
                ++calls == failAt ? IntPtr.Zero : SetClipboardData(format, memory));
            var inserter = new TextInserter(target);
            Assert.True(Ui.Wait(target.SetClipboardTextAsync("original")));
            var result = Ui.Wait(inserter.KeepForRecoveryAsync("private"));
            Assert.Equal(InsertOutcome.Lost, result.Outcome);
            Assert.Equal(RecoveryReason.NotDelivered, result.Reason);
            Assert.Equal(failAt + 4, calls);
            Assert.Equal("original", Ui.Wait(target.ReadClipboardAsync()).Text);
            var formats = Ui.Wait(ClipboardAccess.TryGetFormatsAsync());
            Assert.Contains(ClipboardAccess.ExcludeFromMonitoring, formats);
            Assert.Contains(ClipboardAccess.CanIncludeInHistory, formats);
            Assert.Contains(ClipboardAccess.CanUploadToCloud, formats);
            Assert.False(Ui.Wait(inserter.ClearRecoveryNowAsync()));
        }
    });

    [DesktopFact]
    public void FailedClipboardRollback_RetriesOnlyItsOwnEmptySequence() => Ui.Run(() =>
    {
        foreach (bool cleanup in new[] { false, true })
        foreach (bool replaced in new[] { false, true })
        {
            bool fail = false;
            var target = new WindowsTextTarget((format, memory) =>
                fail && format == 13 ? IntPtr.Zero : SetClipboardData(format, memory));
            var inserter = new TextInserter(target);
            Assert.True(Ui.Wait(target.SetClipboardTextAsync("original")));
            if (cleanup) Assert.True(Ui.Wait(inserter.KeepForRecoveryAsync("private")).OnClipboard);
            fail = true;
            if (cleanup) Assert.False(Ui.Wait(inserter.ClearRecoveryNowAsync()));
            else Assert.True(Ui.Wait(inserter.KeepForRecoveryAsync("private")).ClipboardNotRestored);
            fail = false;
            if (replaced) Assert.True(Ui.Wait(target.SetClipboardTextAsync("newer")));
            Assert.Equal(!replaced, Ui.Wait(inserter.ClearExpiredRecoveryAsync()));
            Assert.Equal(replaced ? "newer" : "original", Ui.Wait(target.ReadClipboardAsync()).Text);
        }
    });

    [DesktopFact]
    public void FailedAppend_PreservesGroupAndOriginalUntilCleanup() => Ui.Run(() =>
    {
        bool fail = false;
        var target = new WindowsTextTarget((format, memory) =>
        {
            if (!fail || format != 13) return SetClipboardData(format, memory);
            fail = false;
            return IntPtr.Zero;
        });
        var inserter = new TextInserter(target);
        Assert.True(Ui.Wait(target.SetClipboardTextAsync("original")));
        Assert.True(Ui.Wait(inserter.KeepForRecoveryAsync("one")).OnClipboard);
        Assert.Equal(2, Ui.Wait(inserter.KeepForRecoveryAsync("two")).RecoveryCount);
        fail = true;
        Assert.Equal(InsertOutcome.Lost, Ui.Wait(inserter.KeepForRecoveryAsync("three")).Outcome);
        Assert.Equal("one two", Ui.Wait(target.ReadClipboardAsync()).Text);
        Assert.True(Ui.Wait(inserter.ClearRecoveryNowAsync()));
        Assert.Equal("original", Ui.Wait(target.ReadClipboardAsync()).Text);
    });

    [DesktopFact]
    public void AppendingAndExitCleanupRespectANewerUserCopy() => Ui.Run(() =>
    {
        var target = new WindowsTextTarget();
        var inserter = new TextInserter(target);
        Assert.True(Ui.Wait(target.SetClipboardTextAsync("original")));
        Assert.True(Ui.Wait(inserter.KeepForRecoveryAsync("one")).OnClipboard);
        Assert.Equal(2, Ui.Wait(inserter.KeepForRecoveryAsync("two")).RecoveryCount);
        Assert.Equal("one two", Ui.Wait(target.ReadClipboardAsync()).Text);
        Assert.True(Ui.Wait(inserter.ClearRecoveryNowAsync()));
        Assert.Equal("original", Ui.Wait(target.ReadClipboardAsync()).Text);
        Assert.True(Ui.Wait(inserter.OfferAsync("three")));
        Assert.True(Ui.Wait(target.SetClipboardTextAsync("newer")));
        Assert.False(Ui.Wait(inserter.ClearRecoveryNowAsync()));
        Assert.Equal("newer", Ui.Wait(target.ReadClipboardAsync()).Text);
    });

    [DesktopFact]
    public void FailedKeepWhileLocked_WithdrawsOnlyWhenTheReaderReleasesTheClipboard() =>
        CheckLockedWithdrawal(render: false);

    [DesktopFact]
    public void BusyReaderOfRenderedText_NextRecoveryRestoresTheOriginalCopy() =>
        CheckLockedWithdrawal(render: true);

    private static void CheckLockedWithdrawal(bool render) => Ui.Run(() =>
    {
        var target = new WindowsTextTarget();
        Assert.True(Ui.Wait(target.SetClipboardTextAsync("original")));
        using var offer = Ui.Wait(target.OfferForPasteAsync("private", target.ClipboardSequence, "original"));
        Assert.NotNull(offer);
        IntPtr owner = Win32.GetClipboardOwner();
        Assert.NotEqual(IntPtr.Zero, owner);
        Assert.True(OpenClipboard(IntPtr.Zero));
        try
        {
            if (render) Assert.NotEqual(IntPtr.Zero, GetClipboardData(13)); // CF_UNICODETEXT
            Assert.False(Ui.Wait(offer.KeepAsync()));
            Assert.Null(offer.WrittenSequence);
            offer.Dispose();
            Ui.Pump(200);
            Assert.Equal(owner, Win32.GetClipboardOwner());
        }
        finally { Assert.True(CloseClipboard()); }
        var next = new TextInserter(target);
        if (render)
        {
            Assert.True(Ui.Wait(next.KeepForRecoveryAsync("next")).OnClipboard);
            Assert.True(Ui.Wait(next.ClearRecoveryNowAsync()));
        }
        else Assert.False(Ui.Wait(next.ClearRecoveryNowAsync()));
        Assert.NotEqual(owner, Win32.GetClipboardOwner());
        Assert.Equal("original", Ui.Wait(target.ReadClipboardAsync()).Text);
        Assert.False(Ui.Wait(offer.KeepAsync()));
        Assert.Equal(ReplaceResult.Failed, Ui.Wait(offer.ReplaceWithAsync("late")));
        Assert.Equal("original", Ui.Wait(target.ReadClipboardAsync()).Text);
    });

    [DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
}
