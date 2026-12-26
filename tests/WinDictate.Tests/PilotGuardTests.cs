using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>
/// Static checks on the application's source that fail the build if anything
/// the restricted pilot leaves out comes back: network code (a cleanup service,
/// a model download), endpoint or key settings, transcript history, audio
/// files, or a start-with-Windows registry entry. They read the source files
/// under src/WinDictate, so they run on any OS as part of every build.
/// The Windows smoke tests check the compiled program the same way.
/// </summary>
public sealed class PilotGuardTests
{
    private static readonly string Root = TestEnvironment.FindRepoRoot();
    private static readonly string AppSource = Path.Combine(Root, "src", "WinDictate");

    private static IEnumerable<(string Path, string Text)> SourceFiles() =>
        Directory.EnumerateFiles(AppSource, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith(".csproj") || f.EndsWith(".manifest") || f.EndsWith(".json"))
            .Select(f => (Path.GetRelativePath(Root, f), File.ReadAllText(f)));

    private static void AssertAbsent(string what, Regex pattern)
    {
        var hits = new List<string>();
        foreach (var (path, text) in SourceFiles())
        {
            foreach (Match match in pattern.Matches(text))
            {
                int line = text[..match.Index].Count(c => c == '\n') + 1;
                hits.Add($"{path}:{line}: {match.Value}");
            }
        }
        Assert.True(hits.Count == 0, $"{what} must not be in the restricted pilot:\n" + string.Join("\n", hits));
    }

    private static Regex Words(params string[] words) =>
        new(string.Join("|", words.Select(Regex.Escape)), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void WindowMessage_HasNativeOffsetsForTheMessagePump()
    {
        bool x64 = IntPtr.Size == 8;
        Assert.Equal(x64 ? 16 : 8, Marshal.OffsetOf<NativeMethods.MSG>(nameof(NativeMethods.MSG.wParam)).ToInt32());
        Assert.Equal(x64 ? 24 : 12, Marshal.OffsetOf<NativeMethods.MSG>(nameof(NativeMethods.MSG.lParam)).ToInt32());
        Assert.Equal(x64 ? 36 : 20, Marshal.OffsetOf<NativeMethods.MSG>(nameof(NativeMethods.MSG.pt)).ToInt32());
        if (x64) Assert.Equal(48, Marshal.SizeOf<NativeMethods.MSG>());
    }

    [Fact]
    public void SourceIsFound() =>
        Assert.True(SourceFiles().Count() > 20, $"expected the app's source under {AppSource}");

    [Fact]
    public void NoNetworkCode() =>
        AssertAbsent("Network code", Words(
            "HttpClient", "HttpRequestMessage", "HttpWebRequest", "WebClient", "WebRequest", "System.Net.Http",
            "System.Net.Sockets", "TcpClient", "UdpClient", "ClientWebSocket", "new Socket(", "Dns.Get",
            "WhisperGgmlDownloader", "SmtpClient", "FtpWebRequest"));

    [Fact]
    public void NoRemoteCleanupEndpointOrKeys() =>
        AssertAbsent("A remote AI cleanup endpoint or API key", Words(
            "chat/completions", "openai", "api.openai", "ApiKey", "api_key", "Bearer ", "Authorization",
            "CleanupService", "CleanupSettings", "BaseUrl"));

    [Fact]
    public void NoWebAddresses_ExceptXamlAndManifestSchemas() =>
        AssertAbsent("A web address", new Regex(@"https?://(?!schemas\.microsoft\.com/)[^\s""'<>]+", RegexOptions.IgnoreCase));

    [Fact]
    public void NoModelDownload() =>
        AssertAbsent("Model download code", Words("huggingface", "resolve/main", "DownloadModel", ".part\""));

    [Fact]
    public void NoTranscriptHistory() =>
        AssertAbsent("Transcript history", Words("transcription-history", "LogTranscripts", "AppendHistory", "History.tsv"));

    [Fact]
    public void NoStartWithWindowsEntry() =>
        AssertAbsent("A start-with-Windows entry", Words(@"CurrentVersion\Run", "StartupApproved", "AutoStart"));

    [Fact]
    public void NoAudioFiles() =>
        AssertAbsent("Writing audio to a file", Words(".wav\"", ".pcm\"", "WaveFileWriter(\"", "CreateWaveFile", "WaveFileWriter.Create"));

    /// <summary>Source guard for the file APIs used by the app. The settings and log tests check their actual paths.</summary>
    [Fact]
    public void FilesAreWrittenOnlyForSettingsAndTheLog()
    {
        var writes = new Regex(@"\bFile\s*\.\s*(Write|Append|Create|Copy|Move|Open|Delete|Replace)\w*\s*\(|new\s+(?:FileStream|StreamWriter)\s*\(");
        var allowed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Path.Combine("src", "WinDictate", "Core", "AppSettings.cs")] =
                ["File.Copy(SettingsPath, SettingsPath + \".bad\", overwrite: false)",
                 "new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)",
                 "File.Move(pending, SettingsPath, overwrite)", "File.Delete(pending)"],
            [Path.Combine("src", "WinDictate", "Core", "Logger.cs")] =
                ["File.AppendAllText(LogPath,", "File.Copy(LogPath, LogPath + \".old\",", "File.Delete(LogPath)"],
            [Path.Combine("src", "WinDictate", "Core", "PilotModel.cs")] =
                ["new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,"],
            [Path.Combine("src", "WinDictate", "App.xaml.cs")] = ["File.WriteAllText(path, \"\")"],
        };
        var problems = new List<string>();
        foreach (var (path, text) in SourceFiles())
        {
            var remaining = allowed.GetValueOrDefault(path, []).ToList();
            foreach (Match op in writes.Matches(text))
            {
                int index = remaining.FindIndex(prefix => text.AsSpan(op.Index).StartsWith(prefix, StringComparison.Ordinal));
                if (index < 0) problems.Add($"{path}: unapproved operation or destination at {op.Index}: {op.Value}");
                else remaining.RemoveAt(index);
            }
        }
        Assert.True(problems.Count == 0, "Unexpected file writing:\n" + string.Join("\n", problems));
        // Atomic saves can write and clean up only a unique sibling of settings.json.
        string settings = File.ReadAllText(Path.Combine(AppSource, "Core", "AppSettings.cs"));
        var pending = Assert.Single(Regex.Matches(settings, @"\bpending\s*[+?]*=\s*([^;]+);"));
        Assert.Equal("SettingsPath + \".\" + Guid.NewGuid().ToString(\"N\") + \".tmp\"", pending.Groups[1].Value);
        Assert.Contains("FileAccess.Read", File.ReadAllText(Path.Combine(AppSource, "Core", "PilotModel.cs")));
        string app = File.ReadAllText(Path.Combine(AppSource, "App.xaml.cs"));
        var open = Assert.Single(Regex.Matches(app, @"\bOpenFile\s*\((?!string\b)([^)]*)\)"));
        Assert.Equal("Logger.LogPath", open.Groups[1].Value);
    }

    [Fact]
    public void TheModelPinnedInTheApp_MatchesTheReleaseRecord()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "pilot", "model.json")));
        var model = doc.RootElement;
        Assert.Equal(PilotModel.FileName, model.GetProperty("fileName").GetString());
        Assert.Equal(PilotModel.SizeBytes, model.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(PilotModel.Sha256, model.GetProperty("sha256").GetString());
        Assert.Equal(PilotModel.Name, model.GetProperty("name").GetString());

        var encoder = PilotModel.GetFileRecord(PilotModel.EncoderFileName);
        Assert.Equal(PilotModel.FileName, encoder.FileName);
        Assert.Equal(PilotModel.Sha256, encoder.Sha256);
        var source = model.GetProperty("source");
        string repository = source.GetProperty("repository").GetString()!;
        string revision = source.GetProperty("revision").GetString()!;
        Assert.Matches(@"\A[0-9a-f]{40}\z", revision);
        Assert.Matches(@"\Ahttps://huggingface\.co/[\w.-]+/[\w.-]+\z", repository);
        Assert.Equal($"{repository}/tree/{revision}", source.GetProperty("url").GetString());
        var files = model.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(PilotModel.Files.Count, files.Length);

        long totalSize = 0;
        for (int i = 0; i < PilotModel.Files.Count; i++)
        {
            PilotModelFile expected = PilotModel.Files[i];
            JsonElement actual = files[i];
            Assert.Equal(expected.FileName, actual.GetProperty("fileName").GetString());
            Assert.Equal(expected.SizeBytes, actual.GetProperty("sizeBytes").GetInt64());
            Assert.Equal(expected.Sha256, actual.GetProperty("sha256").GetString());
            string url = actual.GetProperty("url").GetString()!;
            Assert.Equal($"{repository}/resolve/{revision}/{expected.FileName}", url);
            totalSize += expected.SizeBytes;
        }
        Assert.Equal(PilotModel.SizeBytes, totalSize);
    }

    [Fact]
    public void ThePackageVersionsAreLocked()
    {
        foreach (string lockFile in new[]
                 {
                     Path.Combine(AppSource, "packages.lock.json"),
                     Path.Combine(Root, "tests", "WinDictate.Tests", "packages.lock.json"),
                     Path.Combine(Root, "tests", "WinDictate.UiSmoke", "packages.lock.json"),
                     Path.Combine(Root, "pilot", "tools", "ReleaseKit", "packages.lock.json")
                 })
            Assert.True(File.Exists(lockFile), $"{lockFile} must be committed");

        string csproj = File.ReadAllText(Path.Combine(AppSource, "WinDictate.csproj"));
        Assert.DoesNotContain("Version=\"*", csproj);

        string cpm = File.ReadAllText(Path.Combine(Root, "Directory.Packages.props"));
        Assert.Contains("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", cpm);
        Assert.DoesNotContain("Version=\"*", cpm);

        string nugetConfig = File.ReadAllText(Path.Combine(Root, "NuGet.config"));
        Assert.Contains("<clear />", nugetConfig);
        Assert.Contains("<packageSourceMapping>", nugetConfig);

        string buildProps = File.ReadAllText(Path.Combine(Root, "Directory.Build.props"));
        Assert.Contains("<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>", buildProps);
        Assert.Contains("<Deterministic>true</Deterministic>", buildProps);

        Assert.Contains("\"version\": \"10.0.405\"", File.ReadAllText(Path.Combine(Root, "global.json")));
    }

    [Fact]
    public void NoWindowTitleReadingCode() =>
        AssertAbsent("Window title reading API", Words("GetWindowTextW", "GetWindowTitle"));

    [Fact]
    public void FirstPartyWin32Imports_AreRestrictedToSystem32()
    {
        string hooks = File.ReadAllText(Path.Combine(AppSource, "UI", "Indicators", "AssemblyHooks.cs"));
        Assert.Contains("DefaultDllImportSearchPaths(DllImportSearchPath.System32)", hooks);
    }

    [Fact]
    public void ModelHashes_HaveSingleSourceOfTruthInModelJson()
    {
        string pilotModelCs = File.ReadAllText(Path.Combine(AppSource, "Core", "PilotModel.cs"));
        Assert.DoesNotContain(PilotModel.Sha256, pilotModelCs, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(Root, "pilot", "GeneratePilotModel.targets")));
    }

    [Fact]
    public void ThirdPartyNotices_MatchCentralPackageVersions()
    {
        string cpm = File.ReadAllText(Path.Combine(Root, "Directory.Packages.props"));
        string notices = File.ReadAllText(Path.Combine(Root, "pilot", "compliance", "THIRD-PARTY-NOTICES.txt"));

        string ortVersion = Regex.Match(cpm, @"Include=""Microsoft\.ML\.OnnxRuntime""\s+Version=""([^""]+)""").Groups[1].Value;

        Assert.False(string.IsNullOrWhiteSpace(ortVersion));
        Assert.Contains($"Microsoft.ML.OnnxRuntime {ortVersion}", notices);
    }

    /// <summary>Everything that ships, apart from WinDictate itself, comes from Microsoft (the lock file lists indirect packages too).</summary>
    [Fact]
    public void OnlyMicrosoftPackagesShip()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppSource, "packages.lock.json")));
        string[] packages = doc.RootElement.GetProperty("dependencies").EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject()).Select(p => p.Name).Distinct().ToArray();
        Assert.NotEmpty(packages);
        Assert.All(packages, p => Assert.True(
            p.StartsWith("Microsoft.", StringComparison.Ordinal) || p.StartsWith("System.", StringComparison.Ordinal),
            $"{p} is not a Microsoft package"));
    }

    [Fact]
    public void GitHubWorkflows_PinActionsRunnersAndLockedRestore()
    {
        string workflowsDir = Path.Combine(Root, ".github", "workflows");
        string[] files = Directory.GetFiles(workflowsDir)
            .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".yml" or ".yaml").ToArray();
        Assert.NotEmpty(files);

        // The pilot uses literal runner and action selectors. A matrix or an expression needs separate review.
        var selector = new Regex(@"(?:^|[,{])[ \t]*-?[ \t]*['""]?(runs-on|uses)['""]?[ \t]*:[ \t]*([^,}\r\n]*)", RegexOptions.Multiline);
        var restoreLine = new Regex(@"\bdotnet\s+restore\b[^\r\n]*", RegexOptions.IgnoreCase);

        foreach (string file in files)
        {
            string text = Regex.Replace(File.ReadAllText(file), @"#[^\r\n]*", "");
            string rel = Path.GetRelativePath(Root, file);
            var selectors = selector.Matches(text);
            Assert.True(selectors.Any(m => m.Groups[1].Value == "runs-on"), $"{rel}: missing runner selection");
            foreach (Match m in selectors)
            {
                string value = m.Groups[2].Value.Trim().Trim('\'', '"');
                if (m.Groups[1].Value == "runs-on")
                    Assert.True(value == "windows-2025", $"{rel}: unexpected pilot runner '{value}'");
                else
                    Assert.True(Regex.IsMatch(value, @"@[0-9a-f]{40}$"), $"{rel}: action '{value}' must be pinned to a 40-char commit SHA");
            }

            var restores = restoreLine.Matches(text);
            if (Path.GetFileNameWithoutExtension(file) == "pilot-release")
                Assert.Contains("./pilot/build-release.ps1", text);
            else if (Regex.IsMatch(text, @"\bdotnet\s+(build|test|publish)\b", RegexOptions.IgnoreCase))
                Assert.NotEmpty(restores);
            foreach (Match m in restores)
                Assert.Matches(@"\s--locked-mode(?:\s|$)", m.Value);
        }

        // The release workflow delegates restore to PowerShell and the ReleaseKit build command.
        string script = File.ReadAllText(Path.Combine(Root, "pilot", "build-release.ps1"));
        Assert.Matches(@"(?m)^\s*& dotnet restore \$kitProject --locked-mode\s*$", script);
        string build = File.ReadAllText(Path.Combine(Root, "pilot", "tools", "ReleaseKit", "BuildCommand.cs"));
        Assert.Contains("Run(root, \"dotnet\", \"restore WinDictate.sln --locked-mode\"", build);
        Assert.Contains("Run(root, \"dotnet\", \"restore tests/WinDictate.UiSmoke/WinDictate.UiSmoke.csproj --locked-mode\"", build);
    }

    [Fact]
    public void ReleaseKit_AndInstallScript_IncludeHardeningGuards()
    {
        string sbomCs = File.ReadAllText(Path.Combine(Root, "pilot", "tools", "ReleaseKit", "Sbom.cs"));
        Assert.DoesNotContain("MIT (licence file in package)", sbomCs);
        Assert.Contains("DetectLicenceFromText", sbomCs);

        string hashingCs = File.ReadAllText(Path.Combine(Root, "pilot", "tools", "ReleaseKit", "Hashing.cs"));
        Assert.Contains(".onnx", hashingCs);

        string packageCs = File.ReadAllText(Path.Combine(Root, "pilot", "tools", "ReleaseKit", "Package.cs"));
        Assert.DoesNotContain("buildHost", packageCs);
        Assert.Contains("ONNXRUNTIME_VERSION", packageCs);

        string sanitiserCs = File.ReadAllText(Path.Combine(Root, "pilot", "tools", "ReleaseKit", "Sanitiser.cs"));
        Assert.Contains("IsVerifiedModelBinary", sanitiserCs);

        string installPs1 = File.ReadAllText(Path.Combine(Root, "pilot", "scripts", "Install-WinDictate.ps1"));
        Assert.Contains("Unexpected file(s) in win-x64", installPs1);
        Assert.Contains("ExitCode -ne 0", installPs1);
        Assert.Contains(".staging", installPs1);
    }
}
