using System.IO;
using System.Windows;
using WinDictate.Core;

namespace WinDictate.UI;

internal partial class LicenceWindow : Window
{
    internal LicenceWindow(string heading, string fileName)
    {
        InitializeComponent();
        Title = $"{heading} — WinDictate";
        Heading.Text = heading;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        CloseButton.Click += (_, _) => Close();
        Loaded += (_, _) => DocumentText.Focus();

        try
        {
            DocumentText.Text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, fileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.ErrorSummary($"Could not read {fileName}", ex);
            DocumentText.Text = $"WinDictate could not read {fileName} in the program folder. " +
                "Check the installation or ask IT to reinstall the pilot.";
        }
    }
}
