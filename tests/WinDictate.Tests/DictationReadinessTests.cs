using WinDictate.Core;
using WinDictate.UI;
using Xunit;

namespace WinDictate.Tests;

public sealed class DictationReadinessTests
{
    [Theory]
    [InlineData(false, "Loading speech model…", "Checking the speech model")]
    [InlineData(true, "Model not ready, check log", "could not load")]
    public void ResumeAndIdle_PreserveTheModelState(bool failed, string tray, string settings)
    {
        var state = new DictationReadiness(null, ModelLoadFailed: failed);
        var paused = state with { Enabled = false };
        Assert.Equal("Paused", paused.TrayText(tray));
        Assert.False(paused.SettingsLine.AllGood);
        Assert.Contains("Paused", paused.SettingsLine.Text);

        var resumed = paused with { Enabled = true };
        Assert.Equal(tray, resumed.TrayText(tray));
        Assert.Equal(tray, resumed.TrayText("Ready"));
        Assert.Contains(settings, resumed.SettingsLine.Text);
        Assert.Equal(!failed, resumed.SettingsLine.AllGood);
    }

    [Fact]
    public void ModelLoaded_CannotHideAHookFailureOrPause()
    {
        var ready = new DictationReadiness(ModelCheck.Ok);
        var unavailable = ready with { ShortcutWorks = false };
        Assert.False(unavailable.SettingsLine.AllGood);
        Assert.Contains("Shortcut unavailable", unavailable.SettingsLine.Text);
        Assert.Equal("Shortcut unavailable", unavailable.TrayText("Ready"));
        var paused = ready with { Enabled = false };
        Assert.False(paused.SettingsLine.AllGood);
        Assert.Equal("Paused", paused.TrayText("Ready"));
        Assert.Equal("Transcribing…", paused.TrayText("Transcribing…"));
        Assert.Equal("Ready", ready.TrayText("Ready"));
        Assert.True(ready.SettingsLine.AllGood);
    }

    [Fact]
    public void Startup_RequiresTheWorkingShortcutAndVerifiedModelInEitherOrder()
    {
        var initial = new DictationReadiness(null, ShortcutWorks: false);
        var hookFirst = initial with { ShortcutWorks = true };
        var modelFirst = initial with { Model = ModelCheck.Ok };
        Assert.False(initial.CanDictate);
        Assert.False(hookFirst.CanDictate);
        Assert.False(modelFirst.CanDictate);
        Assert.True((hookFirst with { Model = ModelCheck.Ok }).CanDictate);
        Assert.True((modelFirst with { ShortcutWorks = true }).CanDictate);
    }

    [Fact]
    public void Startup_DoesNotClaimReadinessAfterFailureOrWhilePaused()
    {
        foreach (var state in new[] { new DictationReadiness(ModelCheck.Missing),
            new DictationReadiness(ModelCheck.WrongHash), new DictationReadiness(null, ModelLoadFailed: true),
            new DictationReadiness(ModelCheck.Ok, Enabled: false), new DictationReadiness(ModelCheck.Ok, ModelLoadFailed: true) })
        {
            Assert.False(state.CanDictate);
            Assert.NotEqual("Ready", state.TrayText("Ready"));
            Assert.False(state.SettingsLine.AllGood);
        }
    }

    [Fact]
    public void AFailedCheck_IsNeverReady()
    {
        var state = new DictationReadiness(ModelCheck.WrongHash);
        Assert.Equal("Speech model problem", state.TrayText("Ready"));
        Assert.False(state.SettingsLine.AllGood);
    }

    [Theory]
    [InlineData("Foo", "Ctrl+Alt")]
    [InlineData("Ctrl+Foo", "Ctrl+Alt")]
    [InlineData("Ctrl+", "Ctrl+Alt")]
    [InlineData(" RCtrl ", "RCtrl")]
    [InlineData("right ctrl", "Right Ctrl")]
    public void Keycaps_MatchTheActivatedShortcut(string configured, string expected)
    {
        Assert.Equal(expected, string.Join("+", SettingsLogic.HotkeyKeys(configured)));
        Assert.Equal(expected, new HotkeyMonitor(configured).ActiveHotkeyText);
    }

    [Fact]
    public void CopyLast_ExplainsAnExpiredPhraseSeparatelyFromAClipboardFailure()
    {
        Assert.Contains("expired", SettingsLogic.CopyFailure(CopyLastResult.Expired));
        Assert.Contains("clipboard", SettingsLogic.CopyFailure(CopyLastResult.Failed));
        Assert.Null(SettingsLogic.CopyFailure(CopyLastResult.Copied));
    }
}
