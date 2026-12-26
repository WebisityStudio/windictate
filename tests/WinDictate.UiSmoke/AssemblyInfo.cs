using System.IO;
using System.Runtime.CompilerServices;
using WinDictate.Core;
using Xunit;

// The desktop, clipboard, keyboard focus and IndicatorTheme switches are shared.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WinDictate.UiSmoke;

internal static class SmokeEnvironment
{
    // Do not infer isolation from CI, a desktop session, or an output folder.
    internal static bool Disposable => Environment.GetEnvironmentVariable("WINDICTATE_UI_SMOKE_DISPOSABLE") == "1";
    internal const string DesktopRequired =
        "Requires WINDICTATE_UI_SMOKE_DISPOSABLE=1 on a disposable Windows VM with clipboard sharing disabled.";

#pragma warning disable CA2255 // Redirect settings and logs before any tests or background workers start.
    [ModuleInitializer]
    internal static void IsolateAppData()
#pragma warning restore CA2255
    {
        var data = Directory.CreateTempSubdirectory("WinDictate.UiSmoke-");
        AppSettings.DataDirOverride = data.FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { data.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

internal sealed class DesktopFactAttribute : FactAttribute
{
    public DesktopFactAttribute()
    {
        if (!SmokeEnvironment.Disposable) Skip = SmokeEnvironment.DesktopRequired;
    }
}

internal sealed class DesktopTheoryAttribute : TheoryAttribute
{
    public DesktopTheoryAttribute()
    {
        if (!SmokeEnvironment.Disposable) Skip = SmokeEnvironment.DesktopRequired;
    }
}
