using System.Diagnostics;
using System.IO;
using System.Windows;
using WinDictate.Core;
using WinDictate.UI;
using WinDictate.UI.Indicators;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace WinDictate;

public partial class App : Application
{
    /// <summary>A second copy started with this argument asks the running one to exit (for uninstall and IT scripts).</summary>
    internal const string ExitArgument = "--exit";

    private const string SingleInstanceName = "WinDictate.SingleInstance.9b1f";
    private const string ExitSignalName = @"Local\WinDictate.Exit.9b1f";

    private Mutex? _singleInstance;
    private EventWaitHandle? _exitSignal;
    private RegisteredWaitHandle? _exitWait;
    private KeyboardHook? _hook;
    private HotkeyMonitor? _hotkeys;
    private HotkeyWatchdog? _watchdog;
    private DictationController? _controller;
    private Transcriber? _transcriber;
    private IndicatorPresenter? _indicators;
    private NotifyIcon? _tray;
    private AppSettings _settings = new();
    private Icon? _idleIcon;
    private Icon? _busyIcon;
    private ModelCheck? _modelProblem; // UI thread only
    private bool _hookInstalled; // UI thread only
    private bool _startupReadyLogged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, ExitArgument, StringComparison.OrdinalIgnoreCase)))
        {
            Quit(AskRunningCopyToExit() ? 0 : 1);
            return;
        }

        _singleInstance = new Mutex(true, SingleInstanceName, out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("WinDictate is already running (look for the tray icon).", "WinDictate",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Logger.Error("Unhandled UI exception", ex.Exception);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            Logger.Error("Unhandled domain exception", ex.ExceptionObject as Exception);

        Logger.Init();
        // The first-run notice runs a nested dispatcher. IT must be able to exit
        // the app there without anyone having to acknowledge the notice.
        ListenForExitRequests();

        // Can this PC run the speech engine at all? Checked before anything native loads.
        string? problem = SystemCheck.Problem(SystemCheck.CpuSupported(), SystemCheck.MissingRuntimeLibraries());
        if (problem != null)
        {
            Logger.Error("Cannot start: " + problem);
            MessageBox.Show(problem, "WinDictate", MessageBoxButton.OK, MessageBoxImage.Error);
            Quit(2);
            return;
        }

        _settings = AppSettings.Load();
        if (_settings.SaveBlocked)
        {
            MessageBox.Show("WinDictate cannot safely save settings. It will use defaults and keep your acknowledgement " +
                "for this session only. Ask IT to check file permissions and any settings.json.bad backup, then restart WinDictate.",
                "WinDictate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (_settings.InvalidHotkey)
        {
            MessageBox.Show($"The shortcut in settings.json is invalid. WinDictate will use {_settings.Hotkey}. " +
                "Choose a different shortcut in Settings under Advanced.",
                "WinDictate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // The pilot-use notice: dictation only starts once it has been acknowledged.
        if (!PilotNotice.IsAcknowledged(_settings))
        {
            if (!PilotNoticeWindow.AskOnFirstRun(_settings.Hotkey))
            {
                Logger.Info("Pilot notice not acknowledged; exiting");
                Shutdown();
                return;
            }
            _settings.NoticeAcknowledged = PilotNotice.Version;
            if (AppSettings.Save(_settings))
                Logger.Info($"Pilot notice version {PilotNotice.Version} acknowledged");
            else
            {
                Logger.Warn($"Pilot notice version {PilotNotice.Version} acknowledged for this session only");
                if (!_settings.SaveBlocked)
                    MessageBox.Show("Your acknowledgement applies to this session. WinDictate could not save it " +
                        "and will ask again next time.", "WinDictate", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // The listening indicator (glass pill or edge glow); its windows are only
        // created on screen the first time something is shown.
        _indicators = new IndicatorPresenter(Dispatcher, IndicatorFactory.ParseStyle(_settings.Indicator));

        _transcriber = new Transcriber(configuredThreads: _settings.Threads);
        _controller = new DictationController(_settings, _indicators,
            new WindowsDictationPlatform(), _transcriber, new WindowsTextTarget());
        _controller.StatusChanged += OnStatus;
        _controller.ModelStateChanged += () => Dispatcher.BeginInvoke(RefreshStatus);
        _controller.ModelUnavailable += (check, message) => Dispatcher.BeginInvoke(() => OnModelUnavailable(check, message));
        _controller.Start();

        _hotkeys = new HotkeyMonitor(_settings.Hotkey);
        _hotkeys.DesktopInterrupted += _controller.OnDesktopInterrupted;
        ApplyHandsFree();
        _hotkeys.SessionStarted += id => _controller!.OnSessionStarted(id);
        _hotkeys.SessionHandsFree += id => _controller!.OnSessionHandsFree(id, _hotkeys!.ActiveHotkeyText);
        _hotkeys.SessionEnded += (id, reason) =>
        {
            _controller!.OnSessionEnded(id, reason);
            // A release that never arrived may mean Windows dropped the hook.
            if (reason == SessionEndReason.KeysLost) _hook?.Reinstall();
        };
        // Time limit reached or microphone lost: the monitor ends the session and
        // ignores the still-held keys until they are released.
        _controller.SessionStopRequested += id => _hotkeys!.StopSession(id);

        // Ends a session whose key-up never arrives (Ctrl+Alt+Del, UAC prompt,
        // elevated window) so the microphone cannot stay open; off the hook thread.
        _watchdog = new HotkeyWatchdog(_hotkeys);

        // The hook runs on its own thread and calls the hotkey state machine
        // directly from the hook callback (see KeyboardHook and HotkeyMonitor).
        _hook = new KeyboardHook();
        _hook.DesktopSwitched += _hotkeys.OnDesktopSwitch;
        _hook.KeyEvent += (vk, down, scanCode) => _hotkeys!.OnKeyEvent(vk, down, scanCode);

        // Stop recording if the workstation locks or disconnects — the key-up
        // events land on the secure desktop and are never delivered, so without
        // this the mic would keep capturing the room until MaxRecordSeconds.
        // Unlock and resume re-install the hook, which Windows may have dropped.
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        try
        {
            _hook.Start();
            _hookInstalled = true;
            Logger.Info($"Keyboard hook installed. Hotkey = {_hotkeys.ActiveHotkeyText}");
        }
        catch (Exception ex)
        {
            _hookInstalled = false;
            Logger.Error("Keyboard hook failed to install", ex);
            MessageBox.Show("WinDictate could not register its keyboard shortcut, so dictation will not start. " +
                "Security software or a group policy may block low-level keyboard hooks.\n\n" + ex.Message,
                "WinDictate", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        SetupTray();
    }

    /// <summary>
    /// Ends the app with this process exit code (0 normal, 1 a copy did not exit
    /// in time, 2 this PC cannot run the speech engine, 3 speech model problem).
    /// WPF's generated Main ignores Shutdown's code, so it is set explicitly.
    /// </summary>
    private void Quit(int exitCode)
    {
        Environment.ExitCode = exitCode;
        Shutdown(exitCode);
    }

    /// <summary>
    /// Run as <c>WinDictate.exe --exit</c>: asks a running copy to exit cleanly
    /// and waits up to 10 seconds for it to finish.
    /// </summary>
    /// <returns>True when no copy is running any more.</returns>
    internal static bool AskRunningCopyToExit(string instanceName = SingleInstanceName, string signalName = ExitSignalName)
    {
        bool sent = false;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (!Mutex.TryOpenExisting(instanceName, out Mutex? running)) return true;
            running.Dispose();
            // The first process can own the mutex for a moment before registering the event.
            if (!sent && EventWaitHandle.TryOpenExisting(signalName, out EventWaitHandle? signal))
            {
                using (signal) sent = signal.Set();
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private void ListenForExitRequests()
    {
        try
        {
            _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitSignalName);
            _exitWait = RegisterExitHandler(_exitSignal, Dispatcher, () =>
            {
                Logger.Info($"Exit requested ({ExitArgument})");
                Shutdown();
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not listen for exit requests: {ex.GetType().Name}");
        }
    }

    internal static RegisteredWaitHandle RegisterExitHandler(EventWaitHandle signal,
        System.Windows.Threading.Dispatcher dispatcher, Action shutdown) =>
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => dispatcher.BeginInvoke(shutdown),
            null, Timeout.Infinite, executeOnlyOnce: true);

    /// <summary>The model is missing or not the approved file: nothing can work, so say so and exit.</summary>
    private void OnModelUnavailable(ModelCheck check, string message)
    {
        _modelProblem = check;
        RefreshStatus();
        MessageBox.Show("WinDictate cannot start dictation.\n\n" + message +
            "\n\nAsk IT to reinstall WinDictate Restricted Pilot. Expected model: " + PilotModel.DisplayName +
            " in models\\ (encoder SHA-256 " + PilotModel.Sha256 + ").", "WinDictate", MessageBoxButton.OK, MessageBoxImage.Error);
        Quit(3);
    }

    private DictationReadiness Readiness => new(
        _modelProblem ?? (_transcriber?.IsReady == true ? ModelCheck.Ok : null),
        _hookInstalled, _hotkeys?.Enabled ?? true, _controller?.ModelLoadFailed == true);

    private void SetupTray()
    {
        _idleIcon = IconFactory.Create(false);
        _busyIcon = IconFactory.Create(true);

        var menu = new ContextMenuStrip();
        var header = new ToolStripMenuItem($"{BuildInfo.Product} {BuildInfo.Version}") { Enabled = false };
        menu.Items.Add(header);
        menu.Items.Add(new ToolStripSeparator());

        var hotkeyInfo = new ToolStripMenuItem(HotkeyHint()) { Enabled = false };
        menu.Items.Add(hotkeyInfo);

        var enabledItem = new ToolStripMenuItem("Enabled") { Checked = true, CheckOnClick = true };
        enabledItem.CheckedChanged += (_, _) =>
        {
            _hotkeys!.Enabled = enabledItem.Checked;
            RefreshStatus();
        };
        menu.Items.Add(enabledItem);

        // For a paste that went nowhere (the cursor was not in a text box): the last
        // dictation stays in memory for two minutes and can be copied from here.
        var copyLastItem = new ToolStripMenuItem("Copy last dictation");
        copyLastItem.Click += async (_, _) =>
        {
            if (_controller == null) return;
            var result = await _controller.CopyLastDictationResultAsync();
            if (SettingsLogic.CopyFailure(result) is string message)
                _tray?.ShowBalloonTip(3000, "WinDictate", message, ToolTipIcon.Warning);
        };
        menu.Items.Add(copyLastItem);
        menu.Opening += (_, _) => copyLastItem.Enabled = _controller?.CanCopyLastDictation == true;

        menu.Items.Add(new ToolStripSeparator());

        var settingsItem = new ToolStripMenuItem("Settings…");
        settingsItem.Click += (_, _) => OpenSettings(hotkeyInfo);
        menu.Items.Add(settingsItem);

        var aboutItem = new ToolStripMenuItem("About…");
        aboutItem.Click += (_, _) => AboutWindow.ShowSingle(Readiness, _hotkeys!.ActiveHotkeyText);
        menu.Items.Add(aboutItem);

        var logItem = new ToolStripMenuItem("Open log");
        logItem.Click += (_, _) => OpenFile(Logger.LogPath);
        menu.Items.Add(logItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(exitItem);

        _tray = new NotifyIcon
        {
            Icon = _idleIcon,
            Visible = true,
            Text = "WinDictate",
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => OpenSettings(hotkeyInfo);
        RefreshStatus();
    }

    private string HotkeyHint() => SettingsLogic.TrayHint(_hotkeys!.ActiveHotkeyText, _settings.HandsFree);

    /// <summary>Hands-free is off unless the user has switched it on. A hands-free tap has a minimum threshold of 400 ms.</summary>
    private void ApplyHandsFree()
    {
        _hotkeys!.TapLimitMs = Math.Max(_settings.MinHoldMs, HotkeyMonitor.MinimumTapMs);
        _hotkeys.HandsFreeAllowed = _settings.HandsFree;
    }

    private void OpenSettings(ToolStripMenuItem hotkeyInfo)
    {
        var existing = Windows.OfType<SettingsWindow>().FirstOrDefault();
        if (existing != null) { existing.UpdateReadiness(Readiness); existing.Activate(); return; }

        var win = new SettingsWindow(_settings);
        win.UpdateReadiness(Readiness);
        win.Saved += settings =>
        {
            _settings = settings;
            _hotkeys!.Reconfigure(_settings.Hotkey);
            ApplyHandsFree();
            hotkeyInfo.Text = HotkeyHint();
            _controller!.UpdateSettings(_settings);
            _indicators!.UseStyle(IndicatorFactory.ParseStyle(_settings.Indicator));
            RefreshStatus();
            Logger.Info($"Settings updated. Hotkey = {_hotkeys.ActiveHotkeyText}, insert = {_settings.InsertMode}, indicator = {_settings.Indicator}, hands-free = {(_settings.HandsFree ? "on" : "off")}");
        };
        win.Show();
        win.Activate();
    }

    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock
                     or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect
                     or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect)
        {
            // Finished dictations wait, and are then kept on the clipboard rather
            // than typed into whatever has focus after the unlock.
            _controller?.SetWorkstationLocked(true);
            _hotkeys?.Reset(); // cancels any active dictation (audio discarded)
        }
        else if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock
                          or Microsoft.Win32.SessionSwitchReason.SessionLogon
                          or Microsoft.Win32.SessionSwitchReason.RemoteConnect
                          or Microsoft.Win32.SessionSwitchReason.ConsoleConnect)
        {
            _controller?.SetWorkstationLocked(false);
            RefreshHook($"session {e.Reason}");
        }
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            Logger.Info("Suspending: cancelling any dictation in progress");
            _controller?.SetSuspended(true);
            _hotkeys?.Reset(); // cancels any active dictation (audio discarded)
        }
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            _controller?.SetSuspended(false);
            RefreshHook("resume");
        }
    }

    /// <summary>
    /// Windows silently drops a low-level hook that once ran too long, and gives
    /// no notice, so re-register it whenever it may have been lost. Key state
    /// from before is stale, so forget it as well.
    /// </summary>
    private void RefreshHook(string reason)
    {
        Logger.Info($"Re-installing keyboard hook after {reason}");
        _hook?.Reinstall();
        _hotkeys?.Reset();
    }

    private string _lastStatus = "Starting…"; // unmodified controller status, UI thread only

    private void OnStatus(string status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _lastStatus = status;
            RefreshStatus();
        });
    }

    private void RefreshStatus()
    {
        if (_tray == null || _hotkeys == null) return;
        var readiness = Readiness;
        if (!_startupReadyLogged && readiness.CanDictate && !Dispatcher.HasShutdownStarted)
        {
            _startupReadyLogged = true;
            Logger.Info($"Ready. Hotkey = {_hotkeys.ActiveHotkeyText}, hook installed");
        }
        string status = readiness.TrayText(_lastStatus);
        var text = $"WinDictate - {status}";
        _tray.Text = text.Length > 63 ? text[..63] : text;
        bool busy = status is "Listening…" or "Transcribing…" or "Inserting…" or "Loading speech model…";
        _tray.Icon = busy ? _busyIcon : _idleIcon;
        foreach (Window window in Windows)
        {
            if (window is SettingsWindow settings) settings.UpdateReadiness(readiness);
            if (window is AboutWindow about) about.UpdateDetails(readiness, _hotkeys.ActiveHotkeyText);
            if (window is PilotNoticeWindow notice) notice.UpdateHotkey(_hotkeys.ActiveHotkeyText);
        }
    }

    private static void OpenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) { File.WriteAllText(path, ""); }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not open file: " + ex.GetType().Name);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstance != null) Logger.Info("Shutting down");
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _exitWait?.Unregister(null);
        _exitSignal?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _watchdog?.Dispose();
        _hook?.Dispose();
        _controller?.Dispose(); // also removes undelivered text from the clipboard
        _indicators?.Dispose();
        _idleIcon?.Dispose();
        _busyIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Draws a simple microphone tray icon at runtime so no asset file is needed.</summary>
internal static class IconFactory
{
    public static Icon Create(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var body = active ? Color.FromArgb(0xFF, 0x4D, 0x6D) : Color.FromArgb(0x2E, 0x9A, 0xFF);
            using var brush = new SolidBrush(body);
            using var pen = new Pen(body, 2.4f);
            g.FillRoundedRectangle(brush, 12, 5, 8, 14, 4);   // capsule
            g.DrawArc(pen, 8, 8, 16, 16, 20, 140);            // cradle
            g.DrawLine(pen, 16, 24, 16, 28);                  // stem
            g.DrawLine(pen, 12, 28, 20, 28);                  // base
        }
        IntPtr hIcon = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
        finally { NativeMethods.DestroyIcon(hIcon); }
    }

    private static void FillRoundedRectangle(this Graphics g, Brush brush, float x, float y, float w, float h, float r)
    {
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }
}
