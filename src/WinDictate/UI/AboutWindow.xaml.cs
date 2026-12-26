using System.Diagnostics;
using System.IO;
using System.Windows;
using WinDictate.Core;

namespace WinDictate.UI;

/// <summary>
/// Product, version, build date, source commit, the speech model and what this
/// build deliberately leaves out. The licence texts open from the program
/// folder (no network). Only one is open at a time.
/// </summary>
public partial class AboutWindow : Window
{
    private static AboutWindow? _open;
    private string _hotkey = "";

    public AboutWindow(ModelCheck? modelState, string hotkey = "Ctrl+Alt")
    {
        InitializeComponent();
        ProductText.Text = BuildInfo.Product;
        VersionValue.Text = BuildInfo.Version;
        BuiltValue.Text = BuildInfo.BuildDateUtc.Length > 0 ? BuildInfo.BuildDateUtc : "Developer build (not a release)";
        CommitValue.Text = BuildInfo.Commit.Length > 0 ? BuildInfo.Commit : "not recorded";
        CommitValue.ToolTip = CommitValue.Text;
        UpdateDetails(new DictationReadiness(modelState), hotkey);

        NoticeButton.Click += (_, _) => PilotNoticeWindow.ShowForReading(_hotkey, this);
        LicenceButton.Click += (_, _) => OpenBesideProgram("LICENSE.txt");
        NoticesButton.Click += (_, _) => OpenBesideProgram("THIRD-PARTY-NOTICES.txt");
        CopyButton.Click += (_, _) => CopyDetails();
        CloseButton.Click += (_, _) => Close();
        SourceInitialized += (_, _) => WindowBackdrop.TryUseGlass(this);
        Closed += (_, _) => { if (ReferenceEquals(_open, this)) _open = null; };
    }

    /// <summary>Opens About, or brings the open one to the front.</summary>
    public static void ShowSingle(ModelCheck? modelState, string hotkey = "Ctrl+Alt") =>
        ShowSingle(new DictationReadiness(modelState), hotkey);

    internal static AboutWindow ShowSingle(DictationReadiness readiness, string hotkey)
    {
        var window = _open ??= new AboutWindow(readiness.Model, hotkey);
        window.UpdateDetails(readiness, hotkey);
        if (!window.IsVisible) window.Show();
        window.Activate();
        return window;
    }

    internal void UpdateDetails(DictationReadiness readiness, string hotkey)
    {
        HotkeyMonitor.TryParse(hotkey, out _hotkey);
        ModelValue.Text = DescribeModel(readiness.Model, readiness.ModelLoadFailed);
    }

    internal static string DescribeModel(ModelCheck? state, bool loadFailed = false)
    {
        string file = $"{PilotModel.DisplayName} ({PilotModel.Files.Count} files, encoder SHA-256 {PilotModel.ShortHash}…)";
        return state switch
        {
            ModelCheck.Ok => file + ", checksum verified",
            null when loadFailed => file + ", could not load. Check the log.",
            null => file + ", being checked",
            _ => file + ", failed its check: " + PilotModel.Explain(state.Value)
        };
    }

    private string Details() => string.Join(Environment.NewLine,
        $"{BuildInfo.Product} {BuildInfo.Version}",
        $"Built: {BuiltValue.Text}",
        $"Source commit: {CommitValue.Text}",
        $"Speech model: {ModelValue.Text}",
        "Speech recognition: on this PC only",
        "Transcript history: disabled",
        "External AI cleanup: not included",
        $"Windows: {Environment.OSVersion.VersionString}");

    private void CopyDetails()
    {
        try { System.Windows.Clipboard.SetDataObject(ClipboardAccess.PrivateText(Details()), true); }
        catch (Exception ex) { Logger.Warn($"Could not copy the About details: {ex.GetType().Name}"); }
    }

    private static void OpenBesideProgram(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        try
        {
            if (!File.Exists(path))
            {
                Logger.Warn($"{fileName} is missing from the program folder");
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open {fileName}: {ex.GetType().Name}");
        }
    }
}
