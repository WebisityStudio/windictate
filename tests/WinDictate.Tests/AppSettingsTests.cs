using System.Text.Json;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

[Collection("DataDir")]
public class AppSettingsTests
{
    // Keep each recovery case independent, including any existing .bad backup.
    private sealed class SettingsFolder : IDisposable
    {
        private readonly string? _previous = AppSettings.DataDirOverride;
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("WinDictate.Settings-");
        public SettingsFolder() => AppSettings.DataDirOverride = _folder.FullName;

        public void Dispose()
        {
            AppSettings.DataDirOverride = _previous;
            _folder.Delete(recursive: true);
        }
    }

    // A settings.json as written by v0.1.3 (AppSettings.Save writes every property).
    private const string V013SettingsJson = """
        {
          "Hotkey": "Ctrl+Alt",
          "MinHoldMs": 500,
          "MaxRecordSeconds": 300,
          "Model": "small.en",
          "Language": "en",
          "VocabularyHint": "",
          "InsertMode": "paste",
          "KeepInClipboard": true,
          "ClipboardRestoreDelayMs": 300,
          "MicDeviceIndex": 2,
          "Threads": 0,
          "SilenceThreshold": 0.006,
          "LogTranscripts": false,
          "Cleanup": {
            "Enabled": false,
            "BaseUrl": "https://cleanup.example.com/v1",
            "ApiKey": "",
            "Model": "gpt-4o-mini",
            "TimeoutSeconds": 12,
            "SystemPrompt": "x"
          }
        }
        """;

    [Fact]
    public void V013File_KeepsItsValues_AndGetsDefaultsForNewSettings()
    {
        var settings = AppSettings.Parse(V013SettingsJson);

        Assert.Equal(0.006, settings.SilenceThreshold);   // user's value survives
        Assert.Equal(2, settings.MicDeviceIndex);
        Assert.Equal(new AppSettings().MinVoicedMs, settings.MinVoicedMs);
        Assert.Equal("", settings.MicDeviceName);
        Assert.True(settings.AddTrailingSpace);            // new setting is on for existing users too
    }

    [Fact]
    public void Defaults_AddTrailingSpace() => Assert.True(new AppSettings().AddTrailingSpace);

    [Fact]
    public void SettingsLockedDuringLoad_AreNotOverwrittenEvenAfterAccessReturns()
    {
        using var folder = new SettingsFolder();
        string file = AppSettings.SettingsPath;
        const string original = """{ "Hotkey": "Right Ctrl", "HandsFree": true }""";
        File.WriteAllText(file, original);
        AppSettings temporary;
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            temporary = AppSettings.Load();

        // The first-run notice and a Settings draft can try to save after the lock clears.
        temporary.NoticeAcknowledged = PilotNotice.Version;
        Assert.True(temporary.SaveBlocked);
        Assert.False(AppSettings.Save(temporary));
        Assert.False(AppSettings.Save(temporary.Clone()));
        Assert.Equal(original, File.ReadAllText(file));
        Assert.False(File.Exists(file + ".bad"));
        Assert.True(AppSettings.Load().HandsFree);
    }

    [Fact]
    public void MalformedSettings_ArePreservedBeforeWritingDefaults()
    {
        using var folder = new SettingsFolder();
        string file = AppSettings.SettingsPath;
        File.WriteAllText(file, "{invalid");
        var defaults = AppSettings.Load();
        Assert.Equal("{invalid", File.ReadAllText(file + ".bad"));
        Assert.Equal(AppSettings.Serialize(defaults), File.ReadAllText(file));
    }

    [Fact]
    public void MalformedSettings_WithUnavailableBackup_KeepOriginal()
    {
        using var folder = new SettingsFolder();
        string file = AppSettings.SettingsPath;
        File.WriteAllText(file, "{invalid");
        Directory.CreateDirectory(file + ".bad");
        var temporary = AppSettings.Load();
        Assert.True(temporary.SaveBlocked);
        Assert.False(AppSettings.Save(temporary.Clone()));
        Assert.Equal("{invalid", File.ReadAllText(file));
    }

    [Fact]
    public void MalformedSettings_PreviousBackupIsPreserved()
    {
        using var folder = new SettingsFolder();
        string file = AppSettings.SettingsPath;
        File.WriteAllText(file, "{invalid");
        File.WriteAllText(file + ".bad", "previous backup");
        Assert.True(AppSettings.Load().SaveBlocked);
        Assert.Equal("{invalid", File.ReadAllText(file));
        Assert.Equal("previous backup", File.ReadAllText(file + ".bad"));
    }

    [Fact]
    public void ReadOnlySettings_SaveReportsFailureAndCanRetry()
    {
        using var folder = new SettingsFolder();
        var original = AppSettings.Load();
        string file = AppSettings.SettingsPath;
        var draft = original.Clone();
        draft.HandsFree = true;
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Assert.False(AppSettings.Save(draft));
            Assert.False(AppSettings.Load().HandsFree);
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        Assert.True(AppSettings.Save(draft));
        Assert.True(AppSettings.Load().HandsFree);
    }

    [Fact]
    public void FailedRename_RemovesOnlyTheStagedSettings()
    {
        using var folder = new SettingsFolder();
        Directory.CreateDirectory(AppSettings.SettingsPath);
        string otherFile = AppSettings.SettingsPath + ".untouched.tmp";
        File.WriteAllText(otherFile, "unrelated");
        Assert.False(AppSettings.Save(new AppSettings()));
        Assert.True(Directory.Exists(AppSettings.SettingsPath));
        Assert.Equal(otherFile, Assert.Single(Directory.GetFiles(AppSettings.DataDir, "*.tmp")));
        Assert.Equal("unrelated", File.ReadAllText(otherFile));
    }

    [Fact]
    public void FailedSerialization_PreservesTheCompleteFileAndCleansUpPartialWrite()
    {
        using var folder = new SettingsFolder();
        var settings = AppSettings.Load();
        string original = File.ReadAllText(AppSettings.SettingsPath);
        settings.SilenceThreshold = double.NaN; // JSON cannot represent this value
        Assert.False(AppSettings.Save(settings));
        Assert.Equal(original, File.ReadAllText(AppSettings.SettingsPath));
        Assert.Empty(Directory.GetFiles(AppSettings.DataDir, "*.tmp"));
    }

    [Theory]
    [InlineData(null, "Ctrl+Alt", false)]
    [InlineData("", "Ctrl+Alt", false)]
    [InlineData("Invalid", "Ctrl+Alt", false)]
    [InlineData("Ctrl+Invalid", "Ctrl+Alt", false)]
    [InlineData("Right Ctrl", "Right Ctrl", true)]
    [InlineData("RCtrl", "RCtrl", true)]
    [InlineData(" control + WINDOWS ", "Ctrl+Win", true)]
    [InlineData("LShift+RShift", "LShift+RShift", true)]
    public void Hotkey_DisplaysExactlyWhatTheMonitorWillUse(string? input, string expected, bool valid)
    {
        var settings = AppSettings.Parse(JsonSerializer.Serialize(new { Hotkey = input }));
        Assert.Equal(!valid, settings.InvalidHotkey);
        Assert.Equal(expected, settings.Hotkey);
        Assert.Equal(expected, new HotkeyMonitor(input ?? "").ActiveHotkeyText);
        Assert.False(settings.Clone().InvalidHotkey);
    }

    [Fact]
    public void SettingsFromAnotherBuild_DropCleanupAndHistory_WhenSaved()
    {
        // A file written by a build that had AI cleanup, history and a model choice,
        // including an API key: the pilot ignores those settings and does not write them back.
        string json = V013SettingsJson.Replace("\"ApiKey\": \"\"", "\"ApiKey\": \"example-key-value\"");
        var settings = AppSettings.Parse(json);
        string saved = AppSettings.Serialize(settings);

        foreach (string gone in new[] { "Cleanup", "ApiKey", "example-key-value", "LogTranscripts", "KeepInClipboard", "\"Model\"", "Language" })
            Assert.DoesNotContain(gone, saved);
        Assert.Equal(2, settings.MicDeviceIndex); // everything else is kept
    }

    [Fact]
    public void Settings_SaveOnlyExpectedFields_AndRoundTripNoticeAcknowledgement()
    {
        var settings = new AppSettings { NoticeAcknowledged = PilotNotice.Version };
        string path = Path.Combine(TestEnvironment.DataDir, "settings.json");
        Assert.Equal(path, AppSettings.SettingsPath);
        Assert.True(AppSettings.Save(settings));

        string saved = File.ReadAllText(path);
        Assert.Equal(AppSettings.Serialize(settings), saved);
        using var json = JsonDocument.Parse(saved);
        string[] expected =
        {
            "Hotkey", "MinHoldMs", "HandsFree", "MaxRecordSeconds", "VocabularyHint", "InsertMode",
            "AddTrailingSpace", "Indicator", "ClipboardRestoreDelayMs", "MicDeviceIndex", "MicDeviceName",
            "Threads", "SilenceThreshold", "MinVoicedMs", "NoticeAcknowledged"
        };
        Assert.Equal(expected.Order(), json.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.True(PilotNotice.IsAcknowledged(AppSettings.Load()));
        Assert.False(PilotNotice.IsAcknowledged(new AppSettings()));
    }

    [Fact]
    public void DataFolder_IsLocalNotRoaming()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "WinDictate"), AppSettings.DefaultDataDir);
        Assert.Equal(TestEnvironment.DataDir, AppSettings.DataDir);
    }

    [Fact]
    public void HandEditedValues_CannotLiftTheRecordingLimit_OrBreakTheApp()
    {
        var high = AppSettings.Parse("""{ "MaxRecordSeconds": 3000000, "MinHoldMs": 99999, "Threads": 100000 }""");
        Assert.Equal(300, high.MaxRecordSeconds);
        Assert.Equal(5000, high.MinHoldMs);
        Assert.Equal(64, high.Threads);

        var low = AppSettings.Parse("""{ "MaxRecordSeconds": -1, "Hotkey": null, "InsertMode": null, "VocabularyHint": null, "Indicator": null, "MicDeviceName": null }""");
        Assert.Equal(5, low.MaxRecordSeconds);
        Assert.Equal("Ctrl+Alt", low.Hotkey);
        Assert.Equal("paste", low.InsertMode);
        Assert.Equal("", low.VocabularyHint);
        Assert.Equal("pill", low.Indicator);
        Assert.Equal("", low.MicDeviceName);
    }

    [Fact]
    public void HandsFree_IsOff_UntilTheUserSwitchesItOn()
    {
        Assert.False(new AppSettings().HandsFree);
        Assert.False(AppSettings.Parse("""{ "Hotkey": "Ctrl+Alt" }""").HandsFree); // settings from an earlier version
        Assert.True(new AppSettings { HandsFree = true }.Clone().HandsFree);
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var original = new AppSettings { SilenceThreshold = 0.002, MinVoicedMs = 200, Hotkey = "Ctrl+Shift" };
        var copy = AppSettings.Parse(AppSettings.Serialize(original));
        Assert.Equal(0.002, copy.SilenceThreshold);
        Assert.Equal(200, copy.MinVoicedMs);
        Assert.Equal("Ctrl+Shift", copy.Hotkey);
    }
}
