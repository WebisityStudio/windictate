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
        var written = Ui.Wait(target.ChangeClipboardAsync(target.ClipboardSequence, "original"));
        Assert.Equal<long?>(target.ClipboardSequence, written);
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
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
}
