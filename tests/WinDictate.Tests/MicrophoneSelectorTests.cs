using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

public class MicrophoneSelectorTests
{
    private const string Laptop = "Microphone (Realtek(R) Audio)";
    private const string Headset = "Headset (Jabra Evolve2 65)";
    private const string DockMic = "Microphone (USB Audio Device)";

    private const string SharedPrefix = "Microphone (Steam Streaming Mic";

    [Fact]
    public void LongLabel_UsesTheSpecificWaveIndexWithoutMixingUpSimilarNames()
    {
        string[] inputs = [SharedPrefix + "rophone A)", SharedPrefix + "rophone B)"];
        Assert.Equal(inputs[1], WaveInDevice.DisplayName(1, SharedPrefix, i => inputs[i]));
        Assert.Equal(inputs[0], WaveInDevice.DisplayName(0, SharedPrefix, i => inputs[i]));
    }

    [Fact]
    public void LongLabel_PreservesShortNamesAndSurvivesEndpointLossOrReordering()
    {
        Assert.Equal(Laptop, WaveInDevice.DisplayName(0, Laptop, _ => throw new Exception()));
        Assert.Equal(SharedPrefix, WaveInDevice.DisplayName(1, SharedPrefix, _ => null));
        Assert.Equal(SharedPrefix, WaveInDevice.DisplayName(1, SharedPrefix, _ => "A different microphone"));
    }

    [Fact]
    public void Upgrade_ResolvesSavedShortNameAtItsIndexThenTracksTheFullName()
    {
        string left = SharedPrefix + "rophone A)";
        string right = SharedPrefix + "rophone B)";
        Assert.False(MicrophoneSelector.IsMissing(SharedPrefix, [left, right]));
        Assert.Equal(1, MicrophoneSelector.Resolve(SharedPrefix, 1, [left, right]));
        Assert.Equal(0, MicrophoneSelector.Resolve(right, 1, [right, left]));
        Assert.True(MicrophoneSelector.IsMissing(right, [left]));
        Assert.False(MicrophoneSelector.MatchesSelection(right, 1, [right, left], [left, right]));
    }

    [Fact]
    public void Upgrade_RejectsAmbiguousMovedAndPartialNameMatches()
    {
        string[] inputs = [Laptop, SharedPrefix + "rophone A)", SharedPrefix + "rophone B)"];
        Assert.Equal(MicrophoneSelector.SystemDefault, MicrophoneSelector.Resolve(SharedPrefix, 0, inputs));
        Assert.Equal(1, MicrophoneSelector.Resolve(SharedPrefix, 0, inputs[..2]));
        Assert.True(MicrophoneSelector.IsMissing("Microphone (Steam", inputs));
    }

    [Fact]
    public void SettingsTest_RequiresSameNameAtSelectedIndex()
    {
        Assert.True(MicrophoneSelector.MatchesSelection(Headset, 1, [Laptop, Headset]));
        Assert.False(MicrophoneSelector.MatchesSelection(Headset, 1, [Headset, Laptop]));
        Assert.False(MicrophoneSelector.MatchesSelection(Headset, 1, [Laptop]));
        Assert.False(MicrophoneSelector.MatchesSelection("", 0, [""]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SettingsTest_TruncatedNamesUseTheSelectedIndex(int index)
    {
        const string sameName = "Microphone (Steam Streaming Mic";
        string[] devices = [sameName, sameName, Laptop];
        Assert.Equal(31, sameName.Length);
        Assert.Equal(index, MicrophoneSelector.Resolve(sameName, index, devices));
        Assert.True(MicrophoneSelector.MatchesSelection(sameName, index, devices));
        Assert.True(MicrophoneSelector.MatchesSelection(sameName, index, devices, devices.ToArray()));
    }

    [Fact]
    public void SettingsTest_RejectsAnAmbiguousChangeAfterSelectingAMicrophone()
    {
        string[] selected = [Headset, Headset, Laptop];
        Assert.False(MicrophoneSelector.MatchesSelection(Headset, 0, [Headset, Laptop], selected));
        Assert.False(MicrophoneSelector.MatchesSelection(Headset, 0, [Headset, Laptop, Headset], selected));
        Assert.False(MicrophoneSelector.MatchesSelection(Headset, 0, [Headset, Headset, Headset], selected));
        Assert.True(MicrophoneSelector.MatchesSelection(Headset, 0, [Headset, Headset, Laptop, DockMic], selected));
    }

    [Fact]
    public void ChosenMicrophone_IsFound_AfterIndexesShift()
    {
        // Chosen while undocked as index 1; docking inserts a device before it.
        var undocked = new[] { Laptop, Headset };
        var docked = new[] { Laptop, DockMic, Headset };
        Assert.Equal(1, MicrophoneSelector.Resolve(Headset, 1, undocked));
        Assert.Equal(2, MicrophoneSelector.Resolve(Headset, 1, docked));
    }

    [Fact]
    public void ChosenMicrophone_Missing_FallsBackToSystemDefault()
    {
        var devices = new[] { Laptop, DockMic };
        Assert.Equal(MicrophoneSelector.SystemDefault, MicrophoneSelector.Resolve(Headset, 1, devices));
        Assert.True(MicrophoneSelector.IsMissing(Headset, devices));
    }

    [Fact]
    public void IdenticalNames_PreferTheSavedIndex()
    {
        var devices = new[] { Laptop, Headset, Headset };
        Assert.Equal(2, MicrophoneSelector.Resolve(Headset, 2, devices));
        Assert.Equal(1, MicrophoneSelector.Resolve(Headset, 0, devices)); // index moved: first match
    }

    [Fact]
    public void NameMatch_IgnoresCaseAndSurroundingSpaces() =>
        Assert.Equal(1, MicrophoneSelector.Resolve("  headset (JABRA Evolve2 65) ", 0, new[] { Laptop, Headset }));

    [Fact]
    public void SystemDefault_StaysDefault()
    {
        Assert.Equal(MicrophoneSelector.SystemDefault, MicrophoneSelector.Resolve("", -1, new[] { Laptop, Headset }));
        Assert.False(MicrophoneSelector.IsMissing("", new[] { Laptop }));
    }

    [Fact]
    public void IndexOnlySettings_KeepWorking()
    {
        // settings.json from v0.1.3 holds only MicDeviceIndex.
        var settings = AppSettings.Parse("""{ "MicDeviceIndex": 1 }""");
        Assert.Equal("", settings.MicDeviceName);
        Assert.Equal(1, MicrophoneSelector.Resolve(settings.MicDeviceName, settings.MicDeviceIndex, new[] { Laptop, Headset }));
        // ...and an index that no longer exists falls back to the default instead of failing.
        Assert.Equal(MicrophoneSelector.SystemDefault,
            MicrophoneSelector.Resolve(settings.MicDeviceName, settings.MicDeviceIndex, new[] { Laptop }));
    }

    [Fact]
    public void NoDevices_UsesSystemDefault() =>
        Assert.Equal(MicrophoneSelector.SystemDefault, MicrophoneSelector.Resolve(Headset, 0, Array.Empty<string>()));
}
