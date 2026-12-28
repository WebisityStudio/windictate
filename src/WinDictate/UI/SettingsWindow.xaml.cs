using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinDictate.Core;
using WinDictate.UI.Indicators;
using MessageBox = System.Windows.MessageBox;

namespace WinDictate.UI;

/// <summary>
/// Settings: the everyday choices up front in plain words, the rest under
/// Advanced. In the restricted pilot the privacy behaviour (no history, the
/// clipboard recovery rules, no network) and the speech model are fixed and
/// only shown here. Nothing changes until Save.
/// </summary>
public partial class SettingsWindow : Window
{
    private const int MicTestSeconds = 6;
    private const double MicBarWidth = 64;

    private readonly AppSettings _settings;
    private DictationReadiness _readiness;
    private readonly List<string> _micNames = new(); // current waveIn devices, by index
    private int _missingMicItem = -1;                // combo index of a "(not connected)" entry
    private IDictationIndicator? _preview;           // the indicator shown by the Preview button

    // Microphone test: listens briefly to move the bar. Nothing is kept.
    private AudioRecorder? _micTest;
    private Task _micOpening = Task.CompletedTask; // the test device being opened; it is closed only after this
    private DispatcherTimer? _micTestTimer;
    private bool _micHeard;
    private double _micLevel;

    public event Action<AppSettings>? Saved;

    public SettingsWindow(AppSettings settings, ModelCheck? modelState = null)
        : this(settings, modelState, AudioRecorder.DeviceNames) { }

    internal SettingsWindow(AppSettings settings, ModelCheck? modelState, Func<IReadOnlyList<string>> microphones)
    {
        InitializeComponent();
        _settings = settings;
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 24);
        VersionText.Text = $"{BuildInfo.Product} {BuildInfo.Version}";

        LoadInto();
        PopulateMics(microphones);
        MicRow.Tag = MicLine();
        UpdateReadiness(new DictationReadiness(modelState));
        if (_settings.SaveBlocked)
        {
            SaveButton.IsEnabled = false;
            ShowSaveError("Settings could not be read or backed up. Check file permissions and any " +
                "settings.json.bad backup, then restart WinDictate.");
        }

        SaveButton.Click += (_, _) => Save();
        CloseButton.Click += (_, _) => Close();
        OpenDataButton.Click += (_, _) => OpenDataFolder();
        AboutButton.Click += (_, _) => AboutWindow.ShowSingle(_readiness, _settings.Hotkey);
        IndicatorPreviewButton.Click += (_, _) => PreviewIndicator();
        MicTestButton.Click += (_, _) => ToggleMicTest();
        MicBox.SelectionChanged += (_, _) => OnMicChosen();
        HotkeyBox.SelectionChanged += (_, _) => ShowShortcutKeys();
        AdvancedToggle.Checked += (_, _) => ShowAdvanced(true);
        AdvancedToggle.Unchecked += (_, _) => ShowAdvanced(false);
        SizeChanged += (_, _) => KeepOnScreen();
        SourceInitialized += (_, _) => WindowBackdrop.TryUseGlass(this);
        Activated += (_, _) => WindowBackdrop.TryUseGlass(this); // the theme may have put its own background back
        Closed += (_, _) =>
        {
            StopMicTest(null);
            _preview?.Dispose();
            _preview = null;
        };
    }

    // ----- Loading -----

    private void LoadInto()
    {
        HotkeyMonitor.TryParse(_settings.Hotkey, out string shortcut);
        SelectCombo(HotkeyBox, shortcut);
        ShowShortcutKeys();
        MinHoldBox.Text = _settings.MinHoldMs.ToString();
        VocabBox.Text = _settings.VocabularyHint;
        bool type = _settings.InsertMode.Equals("type", StringComparison.OrdinalIgnoreCase);
        TypeRadio.IsChecked = type;
        PasteRadio.IsChecked = !type;
        TrailingSpaceBox.IsChecked = _settings.AddTrailingSpace;
        HandsFreeBox.IsChecked = _settings.HandsFree;
        bool glow = IndicatorFactory.ParseStyle(_settings.Indicator) == IndicatorStyle.Glow;
        IndicatorGlowRadio.IsChecked = glow;
        IndicatorPillRadio.IsChecked = !glow;
    }

    private void ShowShortcutKeys() =>
        ShortcutKeys.ItemsSource = SettingsLogic.HotkeyKeys((HotkeyBox.SelectedItem as ComboBoxItem)?.Content?.ToString());

    /// <summary>The line at the top: where things stand.</summary>
    internal void UpdateReadiness(DictationReadiness readiness)
    {
        _readiness = readiness;
        SettingsStatus status = readiness.SettingsLine;
        StatusText.Text = status.Text;
        StatusText.ToolTip = status.Text;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            status.AllGood ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
    }

    // ----- Advanced -----

    private void ShowAdvanced(bool show)
    {
        AdvancedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        // Once the window has grown (or started scrolling), bring the new part into view.
        Dispatcher.InvokeAsync(() => AdvancedPanel.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>The window grows downwards when Advanced opens; keep its bottom edge on the screen.</summary>
    private void KeepOnScreen()
    {
        if (!IsLoaded || double.IsNaN(Top)) return;
        Rect area = SystemParameters.WorkArea;
        if (Top + ActualHeight > area.Bottom)
            Top = Math.Max(area.Top, area.Bottom - ActualHeight);
    }

    // ----- Indicator preview -----

    private IndicatorStyle SelectedIndicator() =>
        IndicatorGlowRadio.IsChecked == true ? IndicatorStyle.Glow : IndicatorStyle.Pill;

    /// <summary>Plays a pretend dictation on the chosen indicator. Records nothing, inserts nothing.</summary>
    private void PreviewIndicator()
    {
        try
        {
            _preview?.Dispose();
            _preview = IndicatorFactory.Create(SelectedIndicator());
            IndicatorDemo.Play(_preview);
        }
        catch (Exception ex)
        {
            Logger.Error("Indicator preview failed", ex);
        }
    }

    // ----- Microphone -----

    private void PopulateMics(Func<IReadOnlyList<string>> microphones)
    {
        MicBox.Items.Add("System default");
        try { _micNames.AddRange(microphones()); }
        catch (Exception ex) { Logger.Warn("Could not list microphones: " + ex.Message); }
        for (int i = 0; i < _micNames.Count; i++)
            MicBox.Items.Add($"{i}: {_micNames[i]}");

        int idx = MicrophoneSelector.Resolve(_settings.MicDeviceName, _settings.MicDeviceIndex, _micNames);
        if (idx == MicrophoneSelector.SystemDefault && !string.IsNullOrWhiteSpace(_settings.MicDeviceName))
        {
            // Keep the choice while the device is unplugged, so saving other
            // settings does not quietly switch it to the system default.
            var reason = MicrophoneSelector.IsMissing(_settings.MicDeviceName, _micNames)
                ? "not connected" : "choose again";
            _missingMicItem = MicBox.Items.Add($"{_settings.MicDeviceName} ({reason})");
            MicBox.SelectedIndex = _missingMicItem;
            return;
        }
        MicBox.SelectedIndex = idx >= 0 ? idx + 1 : 0;
    }

    /// <summary>The everyday row names the microphone in use; it is chosen under Advanced.</summary>
    private string MicLine()
    {
        int item = MicBox.SelectedIndex;
        if (_missingMicItem >= 0 && item == _missingMicItem)
            return $"{MicBox.SelectedItem}. Using the system default";
        return item > 0 && item - 1 < _micNames.Count ? _micNames[item - 1] : "System default";
    }

    private void OnMicChosen()
    {
        StopMicTest(null);
        MicRow.Tag = MicLine();
    }

    private void SaveMicChoice(AppSettings draft)
    {
        int item = MicBox.SelectedIndex;
        if (_missingMicItem >= 0 && item == _missingMicItem)
            return; // chosen microphone is unplugged: keep it as saved
        if (item <= 0 || item - 1 >= _micNames.Count)
        {
            draft.MicDeviceIndex = MicrophoneSelector.SystemDefault;
            draft.MicDeviceName = "";
        }
        else
        {
            draft.MicDeviceIndex = item - 1;
            draft.MicDeviceName = _micNames[item - 1];
        }
    }

    /// <summary>
    /// Starts or stops the microphone test: listens for a few seconds so the bar
    /// can show that the chosen microphone hears something. The sound is only
    /// measured; nothing is transcribed, stored or sent anywhere.
    /// </summary>
    private void ToggleMicTest()
    {
        if (_micTest != null)
        {
            StopMicTest(_micHeard ? "It hears you" : null);
            return;
        }

        int item = MicBox.SelectedIndex;
        if (_missingMicItem >= 0 && item == _missingMicItem)
        {
            MicRow.Tag = "Choose an available microphone under Advanced";
            return;
        }
        int device = item > 0 && item - 1 < _micNames.Count ? item - 1 : MicrophoneSelector.SystemDefault;

        string[] originalDevices = _micNames.ToArray();
        var recorder = new AudioRecorder { MeasureOnly = true };
        _micTest = recorder;
        _micHeard = false;
        _micLevel = 0;
        MicTestButton.Content = "Stop";
        MicRow.Tag = "Say something: the bar should move";
        recorder.LevelChanged += peak => Dispatcher.InvokeAsync(() => OnMicTestLevel(recorder, peak));

        // Opening a device can take a moment (Bluetooth headsets), so not on the UI thread.
        recorder.CaptureLost += () => Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(_micTest, recorder)) StopMicTest("Microphone disconnected");
        });
        Task opening = Task.Run(() =>
        {
            if (device >= 0)
            {
                var devices = AudioRecorder.DeviceNames();
                if (!MicrophoneSelector.MatchesSelection(originalDevices[device], device, devices, originalDevices))
                    throw new InvalidOperationException("Microphone selection changed");
            }
            recorder.Start(device);
        });
        opening.ContinueWith(t =>
        {
            Logger.Warn("Microphone test could not start: " + t.Exception?.GetBaseException().Message);
            Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_micTest, recorder)) StopMicTest("Could not open this microphone");
            });
        }, TaskContinuationOptions.OnlyOnFaulted);
        _micOpening = opening; // whenever the test ends, the device is closed once this has finished

        _micTestTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(MicTestSeconds) };
        _micTestTimer.Tick += (_, _) =>
            StopMicTest(_micHeard ? "It hears you" : "No sound heard. Check it, or pick another under Advanced");
        _micTestTimer.Start();
    }

    private void OnMicTestLevel(AudioRecorder recorder, float peak)
    {
        if (!ReferenceEquals(_micTest, recorder)) return;
        if (peak >= SettingsLogic.HeardPeak) _micHeard = true;
        // Rise at once, fall gently, so the bar is easy to read.
        _micLevel = Math.Max(SettingsLogic.MeterLevel(peak), _micLevel * 0.85);
        MicLevelBar.Width = MicBarWidth * _micLevel;
    }

    /// <param name="line">What to say about the test; null to go back to naming the microphone.</param>
    private void StopMicTest(string? line)
    {
        _micTestTimer?.Stop();
        _micTestTimer = null;
        AudioRecorder? recorder = _micTest;
        _micTest = null;
        if (recorder == null) return;

        MicTestButton.Content = "Test";
        MicLevelBar.Width = 0;
        MicRow.Tag = line ?? MicLine();
        _micOpening.ContinueWith(_ => recorder.Dispose(), TaskScheduler.Default);
        _micOpening = Task.CompletedTask;
    }

    // ----- Saving -----

    private void Save()
    {
        if (!int.TryParse(MinHoldBox.Text, out int minHold) || minHold < 0 || minHold > 5000)
        {
            AdvancedToggle.IsChecked = true; // show the field the message is about
            MessageBox.Show(this, "\"Quick taps\" must be a number between 0 and 5000.", "WinDictate",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!HotkeyMonitor.TryParse((HotkeyBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out string shortcut))
        {
            AdvancedToggle.IsChecked = true;
            ShowSaveError("Choose a valid shortcut before saving.");
            return;
        }
        var draft = _settings.Clone();
        draft.Hotkey = shortcut;
        draft.MinHoldMs = minHold;
        draft.VocabularyHint = VocabBox.Text.Trim();
        draft.InsertMode = TypeRadio.IsChecked == true ? "type" : "paste";
        draft.AddTrailingSpace = TrailingSpaceBox.IsChecked == true;
        draft.HandsFree = HandsFreeBox.IsChecked == true;
        draft.Indicator = SelectedIndicator() == IndicatorStyle.Glow ? "glow" : "pill";
        SaveMicChoice(draft);

        if (!AppSettings.Save(draft))
        {
            ShowSaveError("Could not save your changes. Your previous settings are still active. " +
                "Check file permissions and free disk space, then try again.");
            return;
        }
        Saved?.Invoke(draft);
        Close();
    }

    private void ShowSaveError(string message)
    {
        SaveErrorText.Text = message;
        SaveErrorText.Visibility = Visibility.Visible;
    }

    private static void SelectCombo(System.Windows.Controls.ComboBox box, string value)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if ((item.Content?.ToString() ?? "").Equals(value, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
        // Keep hand-edited combos from settings.json (e.g. "RCtrl") instead of
        // silently clobbering them with the first preset on save.
        var custom = new ComboBoxItem { Content = value };
        box.Items.Add(custom);
        box.SelectedItem = custom;
    }

    private static void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            Process.Start(new ProcessStartInfo { FileName = AppSettings.DataDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not open data folder: " + ex.Message);
        }
    }
}
