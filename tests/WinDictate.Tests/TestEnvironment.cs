using System.Runtime.CompilerServices;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

// The override is process-wide. Even unrelated hotkey tests can write to
// the log while a settings test is removing its temporary directory.
[CollectionDefinition("DataDir", DisableParallelization = true)]
public sealed class DataDirCollection { }

/// <summary>
/// Points the app's data folder (settings, log, models) at a throwaway temp
/// folder before any test runs, so the suite never reads or writes the real
/// user profile on any OS.
/// </summary>
internal static class TestEnvironment
{
    public static string DataDir { get; } =
        Directory.CreateTempSubdirectory("WinDictate.Tests-").FullName;

#pragma warning disable CA2255 // Module initializer in a test assembly is intentional: it must run before any test.
    [ModuleInitializer]
    internal static void Init()
#pragma warning restore CA2255
    {
        AppSettings.DataDirOverride = DataDir;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(DataDir, recursive: true); } catch { }
        };
    }

    /// <summary>
    /// Locates the repository root without relying on [CallerFilePath], which
    /// ContinuousIntegrationBuild=true remaps to deterministic /_/... paths.
    /// </summary>
    internal static string FindRepoRoot([CallerFilePath] string thisFile = "")
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "WinDictate.sln")) &&
                    File.Exists(Path.Combine(dir.FullName, "global.json")))
                    return dir.FullName;
            }
        }
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
    }
}
