using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>Regression tests for runtime log rotation and privacy-safe error logging (M4).</summary>
[Collection("DataDir")]
public sealed class LoggerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WinDictate.Tests", "log-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousOverride;

    public LoggerTests()
    {
        Directory.CreateDirectory(_dir);
        _previousOverride = AppSettings.DataDirOverride;
        AppSettings.DataDirOverride = _dir;
    }

    public void Dispose()
    {
        AppSettings.DataDirOverride = _previousOverride;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Logger_RotatesDuringRuntimeWrites_WhenExceedingMaxBytes()
    {
        Assert.Equal(Path.Combine(_dir, "windictate.log"), Logger.LogPath);
        // Seed windictate.log past the 1 MB threshold, then write a normal runtime line without calling Init().
        File.WriteAllText(Logger.LogPath, new string('x', (int)Logger.MaxBytes + 64));

        Logger.Info("after-threshold");

        Assert.True(File.Exists(Logger.LogPath + ".old"), "existing oversized log should rotate to .old during runtime");
        Assert.True(new FileInfo(Logger.LogPath + ".old").Length > Logger.MaxBytes);
        string fresh = File.ReadAllText(Logger.LogPath);
        Assert.Contains("after-threshold", fresh);
        Assert.True(fresh.Length < 1024, "fresh log should contain only new entries after rotation");
    }

    [Fact]
    public void Logger_ErrorSummary_LogsTypeAndHResult_NeverExceptionMessage()
    {
        const string secret = "CONFIDENTIAL_CLIPBOARD_SNIPPET_9911";
        var ex = new InvalidOperationException(secret) { HResult = unchecked((int)0x800401D0) };

        Logger.ErrorSummary("Clipboard operation failed", ex);

        string text = File.ReadAllText(Logger.LogPath);
        Assert.Contains("Clipboard operation failed: InvalidOperationException 0x800401D0", text);
        Assert.DoesNotContain(secret, text);
    }
}
