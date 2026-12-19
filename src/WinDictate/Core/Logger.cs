using System.IO;

namespace WinDictate.Core;

/// <summary>
/// Minimal event log (windictate.log in the data folder, rotated at 1 MB with
/// one older copy kept). It records operational events only: versions, model
/// checks, microphone and hotkey problems, durations, word counts and error
/// types. It never records audio, transcripts, clipboard contents, text sent
/// to other applications, or window titles.
/// </summary>
public static class Logger
{
    internal const long MaxBytes = 1_000_000;

    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(AppSettings.DataDir, "windictate.log");

    public static string AppVersion => BuildInfo.Version;

    public static void Init()
    {
        lock (Sync)
        {
            RotateIfNeededLocked();
        }
        string build = BuildInfo.IsReleaseBuild ? "commit " + BuildInfo.ShortCommit : "developer build";
        Info($"{BuildInfo.Product} {AppVersion} ({build}) starting on {Environment.OSVersion.VersionString}, " +
             $"{Environment.ProcessorCount} logical processors");
    }

    public static void Info(string message) => WriteLine("INFO ", message);
    public static void Warn(string message) => WriteLine("WARN ", message);

    public static void Error(string message, Exception? ex = null) =>
        WriteLine("ERROR", ex == null ? message : message + " :: " + ex);

    /// <summary>Logs only exception type and HRESULT (never the message), for text or clipboard paths.</summary>
    public static void ErrorSummary(string message, Exception ex) =>
        WriteLine("ERROR", $"{message}: {ex.GetType().Name} 0x{ex.HResult:X8}");

    private static void WriteLine(string level, string message)
    {
        lock (Sync)
        {
            try
            {
                RotateIfNeededLocked();
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
            catch { }
        }
    }

    private static void RotateIfNeededLocked()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length > MaxBytes)
            {
                File.Copy(LogPath, LogPath + ".old", true);
                File.Delete(LogPath);
            }
        }
        catch { }
    }
}
