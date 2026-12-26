using WinDictate.Core;

namespace WinDictate.UI;

/// <summary>What the line at the top of Settings says, and whether it is all good news.</summary>
internal readonly record struct SettingsStatus(bool AllGood, string Text);

/// <summary>One live snapshot for the tray, Settings and About, independent of unsaved edits.</summary>
internal readonly record struct DictationReadiness(
    ModelCheck? Model, bool ShortcutWorks = true, bool Enabled = true, bool ModelLoadFailed = false)
{
    public SettingsStatus SettingsLine => this switch
    {
        { ShortcutWorks: false } => new(false, "Shortcut unavailable. Dictation cannot start."),
        { Enabled: false } => new(false, "Paused. Enable dictation in the tray menu."),
        { Model: null, ModelLoadFailed: true } => new(false, "Speech model could not load. Check the log."),
        _ => SettingsLogic.StatusLine(Model)
    };

    public string TrayText(string status)
    {
        // An empty queue can report Ready before warm-up has finished, or after it failed.
        if (status == "Ready" && Model != ModelCheck.Ok)
            status = Model != null ? "Speech model problem"
                : ModelLoadFailed ? "Model not ready, check log" : "Loading speech model…";
        return SettingsLogic.TrayStatus(status, ShortcutWorks, Enabled);
    }
}

/// <summary>
/// The wording and small decisions behind the Settings window, kept apart from
/// the window so they can be unit-tested on any OS.
/// </summary>
internal static class SettingsLogic
{
    /// <summary>The keys to draw as keycaps for a shortcut such as "Ctrl+Alt".</summary>
    public static string[] HotkeyKeys(string? hotkey)
    {
        HotkeyMonitor.TryParse(hotkey, out string effective);
        return effective.Split('+');
    }

    /// <summary>The line in the tray menu that says how to dictate.</summary>
    public static string TrayHint(string hotkey, bool handsFree) =>
        handsFree ? $"Hold {hotkey}, or tap to start and stop · Esc cancels" : $"Hold {hotkey} to dictate · Esc cancels";

    /// <summary>
    /// The model summary when the shortcut is installed and dictation is enabled.
    /// </summary>
    /// <param name="model">The result of the model check, or null while it is still running.</param>
    public static SettingsStatus StatusLine(ModelCheck? model) => model switch
    {
        ModelCheck.Ok => new SettingsStatus(true, "Ready. Everything stays on this PC."),
        null => new SettingsStatus(true, "Checking the speech model. Everything stays on this PC."),
        ModelCheck.Missing => new SettingsStatus(false, "Speech model missing: reinstall WinDictate"),
        _ => new SettingsStatus(false, "Speech model failed its check: reinstall WinDictate")
    };

    /// <summary>
    /// What the tray says for a status. "Ready" is only true when the shortcut works and
    /// dictation is switched on; the model finishing its load must not hide either problem.
    /// </summary>
    public static string TrayStatus(string status, bool shortcutWorks, bool enabled) => status switch
    {
        // Work already in flight can finish while paused.
        "Listening…" or "Transcribing…" or "Inserting…" => status,
        _ when !shortcutWorks => "Shortcut unavailable",
        _ when !enabled => "Paused",
        _ => status
    };

    public static string? CopyFailure(CopyLastResult result) => result switch
    {
        CopyLastResult.Copied => null,
        CopyLastResult.Expired => "The last dictation has expired. Please dictate it again.",
        _ => "Could not copy the last dictation to the clipboard. Please try again."
    };

    /// <summary>How full the microphone test bar is (0 to 1) for a peak level (0 to 1); follows loudness as the ear hears it.</summary>
    public static double MeterLevel(float peak)
    {
        const double quietDb = -52, loudDb = -8;
        if (float.IsNaN(peak) || peak <= 0) return 0;
        double db = 20 * Math.Log10(Math.Min(1f, peak));
        return Math.Clamp((db - quietDb) / (loudDb - quietDb), 0, 1);
    }

    /// <summary>A sound this loud during the microphone test counts as "it hears you".</summary>
    public const float HeardPeak = 0.02f;
}
