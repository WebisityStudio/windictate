using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using WinDictate.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace WinDictate.UiSmoke;

/// <summary>
/// Run a second copy of the smoke executable with a single WPF editor.
/// The child checks what arrived and exits on stdin closure or timeout.
/// No global lookup, shell activation, or process termination is needed.
/// </summary>
internal static class PasteReceiver
{
    internal const string Text = "Pasted across processes by WinDictate. ";
    private const string Mode = "--paste-receiver";

    internal static Process Start() =>
        Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "WinDictate.UiSmoke.exe"), Mode)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true
        }) ?? throw new InvalidOperationException("Could not start the test editor.");

    internal static InsertionTarget Focus(Process child)
    {
        var clock = Stopwatch.StartNew();
        IntPtr hwnd = IntPtr.Zero;
        while (!child.HasExited && clock.ElapsedMilliseconds < 15000)
        {
            child.Refresh();
            hwnd = child.MainWindowHandle;
            if (hwnd != IntPtr.Zero && Win32.GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == child.Id)
            {
                Win32.SetForegroundWindow(hwnd);
                Ui.Pump(250);
                break;
            }
            Ui.Pump(100);
        }
        return Ui.RequireFocus(hwnd, child.Id, "paste-into-another-program");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not [Mode] || !SmokeEnvironment.Disposable || !Console.IsInputRedirected) return 2;
        var box = new TextBox();
        var editor = new Window { Title = "WinDictate smoke receiver", Content = box, Width = 460, Height = 120 };
        try
        {
            editor.Activated += (_, _) => Keyboard.Focus(box);
            editor.Show();
            Keyboard.Focus(box);
            var stop = Task.Run(Console.ReadLine);
            var clock = Stopwatch.StartNew();
            while (editor.IsVisible && !stop.IsCompleted && clock.ElapsedMilliseconds < 30000)
                Ui.Pump(50);
            return box.Text == Text ? 0 : 1;
        }
        finally
        {
            editor.Close();
        }
    }
}
