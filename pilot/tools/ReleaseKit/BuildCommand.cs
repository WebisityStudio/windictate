using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReleaseKit;

/// <summary>One pinned file in the speech model bundle.</summary>
public sealed record ModelFileRecord(string FileName, long SizeBytes, string Sha256, string Role, string Url);

/// <summary>The pinned speech model bundle, as recorded in pilot/model.json.</summary>
public sealed record ModelRecord(
    string Name,
    string DisplayName,
    string FileName,
    long SizeBytes,
    string Sha256,
    string Url,
    string Repository,
    string Revision,
    string UpstreamRepository,
    string UpstreamRevision,
    IReadOnlyList<ModelFileRecord> Files)
{
    public static ModelRecord Load(string root)
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(root, "pilot", "model.json"), new UTF8Encoding(false, true));
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Read(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
                                   or FormatException or DecoderFallbackException)
        {
            throw new ReleaseException("Invalid pilot/model.json. Check the JSON syntax and required model fields.");
        }
    }

    private static ModelRecord Read(JsonElement m)
    {
        static string Text(JsonElement obj, string field) =>
            obj.GetProperty(field).GetString() ?? throw new ReleaseException($"Missing {field} in pilot/model.json.");

        var source = m.GetProperty("source");
        var files = new List<ModelFileRecord>();
        foreach (var item in m.GetProperty("files").EnumerateArray())
        {
            files.Add(new ModelFileRecord(
                Text(item, "fileName"),
                item.GetProperty("sizeBytes").GetInt64(),
                Text(item, "sha256"),
                Text(item, "role"),
                Text(item, "url")));
        }

        if (files.Count == 0)
            throw new ReleaseException("No model files in pilot/model.json.");
        return new ModelRecord(
            Text(m, "name"),
            Text(m, "displayName"),
            Text(m, "fileName"),
            m.GetProperty("sizeBytes").GetInt64(),
            Text(m, "sha256"),
            Text(source, "url"),
            Text(source, "repository"),
            Text(source, "revision"),
            Text(source, "upstreamRepository"),
            Text(source, "upstreamRevision"),
            files);
    }
}

/// <summary>JSON written for people to read: indented, and "C++" rather than "C\u002B\u002B".</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Readable = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteUtf8Lf(string path, string text) =>
        File.WriteAllText(path, text.Replace("\r\n", "\n"), Utf8NoBom);
}

/// <summary>Everything the later steps need to know about this release.</summary>
public sealed class ReleaseContext
{
    public required string Root { get; init; }
    public required string Version { get; init; }
    public required string Commit { get; init; }
    public required DateTimeOffset CommitDate { get; init; }
    public required DateTimeOffset BuildDate { get; init; }
    public required string SdkVersion { get; init; }
    public required bool Dirty { get; init; }
    public bool UnitTestsPassed { get; set; }
    public bool ReleaseCandidate => !Dirty && UnitTestsPassed;
    public required string OutputRoot { get; init; }
    public required ModelRecord Model { get; init; }
    public required string BranchName { get; init; }
    public string RepositoryUrl { get; init; } = "https://github.com/WebisityStudio/windictate";
    public string RuntimeVersion { get; set; } = "";
    public string OnnxRuntimeVersion { get; set; } = "";
    // A different checkout may have left files the SDK's publish ledger cannot clean.
    private readonly string _workId = Guid.NewGuid().ToString("N");
    public string WorkDir => Path.Combine(OutputRoot, "_work", _workId);
    public string PackageName => $"WinDictate-Restricted-Pilot-{Version}-Submission";
    public string SubmissionDir => Path.Combine(OutputRoot, PackageName);
    public string ZipPath => Path.Combine(OutputRoot, PackageName + ".zip");
    public string SourceZipName => $"WinDictate-Restricted-Pilot-{Version}-source.zip";
    public string ShortCommit => Commit[..12];
    public List<string> Log { get; } = new();

    /// <summary>Allow different versions in one output root, with only one writer per package.</summary>
    public IDisposable ReserveOutput()
    {
        string work = Path.Combine(OutputRoot, "_work");
        Directory.CreateDirectory(work);
        FileStream reservation;
        try
        {
            reservation = File.Open(Path.Combine(work, PackageName + ".lock"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (IOException)
        {
            throw new ReleaseException($"Cannot reserve the output for {PackageName}. Check for a concurrent build.");
        }
        if (Path.Exists(SubmissionDir) || Path.Exists(ZipPath) || Path.Exists(ZipPath + ".sha256"))
        {
            reservation.Dispose();
            throw new ReleaseException($"{PackageName} already exists in {OutputRoot}. A frozen package is never overwritten: use an empty output folder.");
        }
        return reservation;
    }

    public void Say(string line)
    {
        string stamped = $"{DateTime.UtcNow:HH:mm:ss} {line}";
        Console.WriteLine(stamped);
        Log.Add(stamped);
    }

    /// <summary>
    /// The build log as it goes into the package: without clock times (so repeated
    /// builds of the same commit produce the same log) and with the build machine's
    /// folders replaced by placeholders.
    /// </summary>
    public IEnumerable<string> LogForPackage()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string line in Log)
        {
            string untimed = Regex.Replace(line, @"^\d\d:\d\d:\d\d ", "");
            string clean = untimed.Replace(WorkDir, "<output>/_work", StringComparison.OrdinalIgnoreCase)
                               .Replace(OutputRoot, "<output>", StringComparison.OrdinalIgnoreCase)
                               .Replace(Root, "<repo>", StringComparison.OrdinalIgnoreCase)
                               .Replace('\\', '/');
            if (home.Length > 3)
            {
                string homeSlash = home.Replace('\\', '/');
                clean = clean.Replace(homeSlash, "<home>", StringComparison.OrdinalIgnoreCase);
            }
            yield return clean;
        }
    }
}

/// <summary>
/// The whole release, in order: clean commit, pinned SDK, locked restore,
/// tests, self-contained publish, fixed model, source snapshot, package
/// structure, SBOM, manifest, sanitisation, hashes, final ZIP.
/// </summary>
public static class BuildCommand
{
    public static async Task<int> RunAsync(Options options)
    {
        string[] privateTerms = Sanitiser.ReadPrivateTerms(options.Get("deny-file"));
        string root = FindRoot();
        string output = Path.GetFullPath(options.Required("out"));
        bool allowDirty = options.Flag("allow-dirty");

        string status = Run(root, "git", "status --porcelain --untracked-files=normal").Trim();
        bool dirty = status.Length > 0;
        if (dirty && !allowDirty)
            throw new ReleaseException("The working tree has uncommitted changes. A release is built from a commit only:\n" + status);

        string commit = Run(root, "git", "rev-parse HEAD").Trim();
        var commitDate = DateTimeOffset.Parse(Run(root, "git", "log -1 --format=%cI HEAD").Trim(), CultureInfo.InvariantCulture);
        string branch = ResolveBranch(root, options.Get("branch"));
        DateTimeOffset buildDate = ResolveBuildDate(options.Get("build-date"), commitDate);
        string pinnedSdk = PinnedSdk(root);
        string sdk = Run(root, "dotnet", "--version").Trim();
        if (sdk != pinnedSdk)
            throw new ReleaseException($"The .NET SDK in use is {sdk}, but global.json pins {pinnedSdk}.");

        var ctx = new ReleaseContext
        {
            Root = root,
            Version = ProjectVersion(root),
            Commit = commit,
            CommitDate = commitDate,
            BuildDate = buildDate,
            SdkVersion = sdk,
            Dirty = dirty,
            OutputRoot = output,
            Model = ModelRecord.Load(root),
            BranchName = branch
        };

        ctx.Say($"WinDictate Restricted Pilot {ctx.Version} ({ctx.Model.DisplayName}) from commit {commit}{(dirty ? " (UNCOMMITTED CHANGES: dry run only)" : "")}");
        ctx.Say($".NET SDK {sdk}; branch {branch}; build timestamp {buildDate.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}; output {output}");

        using var outputLock = ctx.ReserveOutput();
        Directory.CreateDirectory(ctx.WorkDir);

        ctx.Say("Restoring packages in locked mode (fails if any version differs from packages.lock.json)");
        Run(root, "dotnet", "restore WinDictate.sln --locked-mode", ctx);
        Run(root, "dotnet", "restore tests/WinDictate.UiSmoke/WinDictate.UiSmoke.csproj --locked-mode", ctx);

        if (!options.Flag("skip-tests"))
        {
            ctx.Say("Running the unit tests (includes the guards against network code, cleanup endpoints, history and audio files)");
            Run(root, "dotnet", "test tests/WinDictate.Tests/WinDictate.Tests.csproj -c Release --no-restore " +
                $"--logger \"trx;LogFileName=WinDictate.Tests.trx\" --results-directory \"{ctx.WorkDir}\"", ctx);
            RequireUnitResults(Path.Combine(ctx.WorkDir, "WinDictate.Tests.trx"));
            ctx.UnitTestsPassed = true;
        }
        else ctx.Say("Unit tests SKIPPED (--skip-tests): this package is not a release candidate");

        string publish = Path.Combine(ctx.WorkDir, "publish");
        ctx.Say("Publishing the self-contained win-x64 program");
        Run(root, "dotnet",
            "publish src/WinDictate/WinDictate.csproj -c Release -r win-x64 --self-contained true --no-restore " +
            "-p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true " +
            "-p:Deterministic=true -p:RestoreLockedMode=true " +
            $"-p:SourceRevisionId={commit} -p:BuildDateUtc={ctx.BuildDate.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ} " +
            $"-o \"{publish}\"", ctx);
        ctx.RuntimeVersion = PackageVersionFromDeps(publish, "runtimepack.Microsoft.NETCore.App.Runtime.win-x64");
        ctx.OnnxRuntimeVersion = PackageVersionFromDeps(publish, "Microsoft.ML.OnnxRuntime");
        CheckPublishOutput(publish, ctx);

        string modelDir = await ModelFile.ObtainAllAsync(ctx, options.Get("model"));

        string sourceZip = Path.Combine(ctx.WorkDir, ctx.SourceZipName);
        ctx.Say("Archiving the exact source of the commit (tracked files only, no .git history)");
        Run(root, "git", $"archive --format=zip --prefix=WinDictate-Restricted-Pilot-{ctx.Version}-source/ -o \"{sourceZip}\" {commit}", ctx);

        Package.Assemble(ctx, publish, modelDir, sourceZip);

        ctx.Say("Sanitisation scan of the whole package");
        Json.WriteUtf8Lf(Path.Combine(ctx.SubmissionDir, "05-Release", "BUILD-LOG.txt"),
            string.Join("\n", ctx.LogForPackage()) + "\n");
        var verifiedModelBinaries = ctx.Model.Files
            .Where(f => f.FileName.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            .Select(f => $"01-Runtime/win-x64/models/{f.FileName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var findings = Sanitiser.ScanWithTerms(ctx.SubmissionDir, privateTerms, verifiedModelBinaries);
        Sanitiser.WriteReport(findings, Path.Combine(ctx.SubmissionDir, "05-Release", "SANITISATION-REPORT.md"), ctx);
        int blocking = findings.Count(f => f.Blocking);
        if (blocking > 0)
            throw new ReleaseException($"Sanitisation found {blocking} blocking item(s); see 05-Release/SANITISATION-REPORT.md.");

        ctx.Say("Hashing every file (05-Release/SHA256SUMS.txt)");
        Hashing.WriteSums(ctx.SubmissionDir);
        Hashing.Verify(ctx.SubmissionDir);

        ctx.Say("Creating the final ZIP");
        Hashing.CreateZip(ctx.SubmissionDir, ctx.ZipPath, ctx.CommitDate);
        string zipHash = Hashing.Sha256Of(ctx.ZipPath);
        Json.WriteUtf8Lf(ctx.ZipPath + ".sha256", $"{zipHash}  {Path.GetFileName(ctx.ZipPath)}\n");
        ctx.Say($"{Path.GetFileName(ctx.ZipPath)}  SHA-256 {zipHash}  ({new FileInfo(ctx.ZipPath).Length / 1024 / 1024} MB)");
        if (!ctx.ReleaseCandidate) ctx.Say("REMINDER: dry run only. Do not submit this package.");
        return 0;
    }

    /// <summary>The repository root: the folder holding global.json and WinDictate.sln.</summary>
    public static string FindRoot()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "global.json")) && File.Exists(Path.Combine(dir.FullName, "WinDictate.sln")))
                return dir.FullName;
        }
        throw new ReleaseException("Run from inside the WinDictate repository (global.json and WinDictate.sln not found).");
    }

    public static string PinnedSdk(string root)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")));
        return doc.RootElement.GetProperty("sdk").GetProperty("version").GetString()!;
    }

    public static string ProjectVersion(string root)
    {
        string csproj = File.ReadAllText(Path.Combine(root, "src", "WinDictate", "WinDictate.csproj"));
        Match m = Regex.Match(csproj, @"<Version>([0-9]+\.[0-9]+\.[0-9]+)</Version>");
        return m.Success ? m.Groups[1].Value : throw new ReleaseException("No <Version> in WinDictate.csproj.");
    }

    private static DateTimeOffset ResolveBuildDate(string? explicitDate, DateTimeOffset commitDate)
    {
        if (!string.IsNullOrWhiteSpace(explicitDate))
            return DateTimeOffset.TryParse(explicitDate, CultureInfo.InvariantCulture, out var date)
                ? date
                : throw new ReleaseException("--build-date requires a valid ISO 8601 date.");

        string? epoch = Environment.GetEnvironmentVariable("SOURCE_DATE_EPOCH");
        if (!string.IsNullOrWhiteSpace(epoch) &&
            long.TryParse(epoch.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds))
            return DateTimeOffset.FromUnixTimeSeconds(seconds);

        return commitDate;
    }

    private static string ResolveBranch(string root, string? explicitBranch)
    {
        if (!string.IsNullOrWhiteSpace(explicitBranch)) return explicitBranch.Trim();
        string gitBranch = Run(root, "git", "rev-parse --abbrev-ref HEAD").Trim();
        if (!string.IsNullOrWhiteSpace(gitBranch) && gitBranch != "HEAD") return gitBranch;
        string? ciRef = Environment.GetEnvironmentVariable("GITHUB_REF_NAME");
        return !string.IsNullOrWhiteSpace(ciRef) ? ciRef.Trim() : "detached";
    }

    /// <summary>The resolved version of a package or runtime pack in WinDictate.deps.json.</summary>
    private static string PackageVersionFromDeps(string publish, string packageId)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(publish, "WinDictate.deps.json")));
        string prefix = packageId + "/";
        foreach (var library in doc.RootElement.GetProperty("libraries").EnumerateObject())
        {
            if (library.Name.StartsWith(prefix, StringComparison.Ordinal))
                return library.Name[prefix.Length..];
        }
        throw new ReleaseException($"The publish output does not record {packageId} in WinDictate.deps.json.");
    }

    /// <summary>The program folder must hold exactly what the pilot ships, and nothing that was ruled out.</summary>
    private static void CheckPublishOutput(string publish, ReleaseContext ctx)
    {
        string[] required = { "WinDictate.exe", "WinDictate.dll", "LICENSE.txt", "THIRD-PARTY-NOTICES.txt",
                              "Microsoft.ML.OnnxRuntime.dll", "onnxruntime.dll", "onnxruntime_providers_shared.dll" };
        foreach (string file in required)
            if (!File.Exists(Path.Combine(publish, file))) throw new ReleaseException($"The publish output is missing {file}.");
        foreach (string unwanted in new[] { Path.Combine("runtimes", "win-x86"), Path.Combine("runtimes", "win-arm64"),
                                            Path.Combine("runtimes", "osx-arm64"), Path.Combine("runtimes", "linux-x64") })
            if (Directory.Exists(Path.Combine(publish, unwanted))) throw new ReleaseException($"The publish output still has {unwanted}.");
        string[] libs = Directory.GetFiles(publish, "*.lib", SearchOption.AllDirectories);
        if (libs.Length > 0) throw new ReleaseException("Static import libraries (.lib) are in the publish output: " + string.Join(", ", libs.Select(Path.GetFileName)));
        string[] pdbs = Directory.GetFiles(publish, "*.pdb", SearchOption.AllDirectories);
        if (pdbs.Length > 0) throw new ReleaseException("Debug symbol files are in the publish output: " + string.Join(", ", pdbs.Select(Path.GetFileName)));

        string notices = File.ReadAllText(Path.Combine(publish, "THIRD-PARTY-NOTICES.txt"));
        if (!notices.Contains($"Microsoft.ML.OnnxRuntime {ctx.OnnxRuntimeVersion}", StringComparison.Ordinal))
            throw new ReleaseException($"THIRD-PARTY-NOTICES.txt does not list Microsoft.ML.OnnxRuntime {ctx.OnnxRuntimeVersion}.");
        if (!notices.Contains($".NET {ctx.RuntimeVersion}", StringComparison.Ordinal))
            throw new ReleaseException($"THIRD-PARTY-NOTICES.txt does not list .NET {ctx.RuntimeVersion}.");

        int files = Directory.GetFiles(publish, "*", SearchOption.AllDirectories).Length;
        ctx.Say($"Program folder: {files} files, .NET runtime {ctx.RuntimeVersion}, ONNX Runtime {ctx.OnnxRuntimeVersion}");
    }

    public static void RequireUnitResults(string path)
    {
        var run = XElement.Load(path);
        XNamespace ns = run.Name.Namespace;
        var counters = run.Element(ns + "ResultSummary")?.Element(ns + "Counters");
        var results = run.Element(ns + "Results")?.Elements(ns + "UnitTestResult").ToArray() ?? [];
        var names = results.Select(r => (string?)r.Attribute("testName") ?? "").ToHashSet(StringComparer.Ordinal);
        const string guard = "WinDictate.Tests.PilotGuardTests.";
        // Review this floor when deliberately retiring tests. dotnet test can exit 0 on empty discovery.
        if (results.Length < 448 || names.Count != results.Length || names.Any(string.IsNullOrWhiteSpace)
            || !int.TryParse((string?)counters?.Attribute("total"), out int total) || total != results.Length
            || !int.TryParse((string?)counters?.Attribute("passed"), out int passed) || passed != results.Length
            || results.Any(r => (string?)r.Attribute("outcome") != "Passed")
            || names.Count(n => n.StartsWith(guard, StringComparison.Ordinal)) < 19
            || !names.Contains(guard + "NoNetworkCode") || !names.Contains(guard + "NoTranscriptHistory")
            || !names.Contains(guard + "FilesAreWrittenOnlyForSettingsAndTheLog")
            || !names.Contains(guard + "ThePackageVersionsAreLocked")
            || !names.Contains(guard + "GitHubWorkflows_PinActionsRunnersAndLockedRestore"))
            throw new ReleaseException("Unit test evidence is missing, incomplete or contains skipped tests.");
    }

    /// <summary>Runs a command in <paramref name="workingDir"/>; throws if it fails. Returns its standard output.</summary>
    public static string Run(string workingDir, string file, string arguments, ReleaseContext? ctx = null)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        ctx?.Log.Add($"$ {file} {arguments}");
        using var process = Process.Start(start) ?? throw new ReleaseException($"Could not start {file}.");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) { stdout.AppendLine(e.Data); if (ctx != null) Echo(e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) { stderr.AppendLine(e.Data); if (ctx != null) Echo(e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        if (ctx != null) ctx.Log.Add($"  exit code {process.ExitCode}");
        if (process.ExitCode != 0)
            throw new ReleaseException($"'{file} {arguments}' failed with exit code {process.ExitCode}.\n{Tail(stderr)}{Tail(stdout)}");
        return stdout.ToString();

        static void Echo(string line)
        {
            if (line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("warning", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Passed!", StringComparison.Ordinal) || line.Contains("Failed!", StringComparison.Ordinal))
                Console.WriteLine("    " + line.Trim());
        }

        static string Tail(StringBuilder text)
        {
            string[] lines = text.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 25))) + "\n";
        }
    }
}

/// <summary>The pinned model bundle: a given local folder, the build cache, or fresh downloads; every file checked.</summary>
public static class ModelFile
{
    public static async Task<string> ObtainAllAsync(ReleaseContext ctx, string? given)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        return await ObtainAllAsync(ctx, given, http);
    }

    public static async Task<string> ObtainAllAsync(ReleaseContext ctx, string? given, HttpClient http)
    {
        ModelRecord model = ctx.Model;
        ValidateName(model.Name);
        string dir = given != null
            ? Path.GetFullPath(given)
            : Path.Combine(ctx.Root, ".model-cache", model.Name);

        if (given != null && !Directory.Exists(dir))
            throw new ReleaseException($"--model must be a folder containing all {model.Files.Count} pinned model files.");
        if (given == null) Directory.CreateDirectory(dir);

        foreach (ModelFileRecord item in model.Files)
        {
            ValidateName(item.FileName);
            string path = Path.Combine(dir, item.FileName);
            if (File.Exists(path))
            {
                string? error = Check(path, item);
                if (error == null)
                {
                    ctx.Say($"Verified {item.FileName}: SHA-256 {item.Sha256}");
                    continue;
                }
                if (given != null) throw new ReleaseException(error);
                ctx.Say($"Cached {item.FileName} failed verification. Fetching a replacement.");
            }
            else if (given != null)
                throw new ReleaseException($"--model folder is missing {item.FileName}.");

            ctx.Say($"Downloading {item.FileName} ({item.SizeBytes} bytes) from pinned revision {model.Revision}…");
            await DownloadAsync(http, path, item);
            ctx.Say($"Verified {item.FileName}: SHA-256 {item.Sha256}");
        }
        return dir;
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ReleaseException("Model and file names in pilot/model.json must be single path components.");
    }

    private static string? Check(string path, ModelFileRecord item)
    {
        long size = new FileInfo(path).Length;
        if (size != item.SizeBytes)
            return $"{item.FileName} is {size} bytes; the pinned file is {item.SizeBytes} bytes.";
        string hash = Hashing.Sha256Of(path);
        return string.Equals(hash, item.Sha256, StringComparison.OrdinalIgnoreCase) ? null
            : $"{item.FileName} has SHA-256 {hash}; the pinned file is {item.Sha256}.";
    }

    private static async Task DownloadAsync(HttpClient http, string path, ModelFileRecord item)
    {
        try
        {
            using var response = await http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
                throw new ReleaseException(
                    $"Could not download {item.FileName} (HTTP {(int)response.StatusCode}). " +
                    "Supply a pre-verified local folder with --model <folder> for offline builds.");

            // Only publish a complete, verified file. Each concurrent download owns its own temporary file.
            string partial = $"{path}.{Guid.NewGuid():N}.part";
            var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                await using (target)
                    await response.Content.CopyToAsync(target);
                if (Check(partial, item) is string error)
                    throw new ReleaseException(error);
                File.Move(partial, path, overwrite: true);
            }
            finally
            {
                File.Delete(partial);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new ReleaseException($"Download failed for {item.FileName}. Retry or supply --model <folder>.");
        }
    }
}
