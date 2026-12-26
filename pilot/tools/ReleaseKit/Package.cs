using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ReleaseKit;

/// <summary>
/// Lays out the submission folder exactly as the brief specifies, fills the
/// document templates from pilot/ with this release's facts, and writes the
/// SBOM, licences, manifest and source record.
/// </summary>
public static class Package
{
    public static void Assemble(ReleaseContext ctx, string publish, string modelDir, string sourceZip)
    {
        string top = ctx.SubmissionDir;
        string runtime = Path.Combine(top, "01-Runtime", "win-x64");
        string source = Path.Combine(top, "02-Source");
        string docs = Path.Combine(top, "03-Documentation");
        string compliance = Path.Combine(top, "04-Compliance");
        string licences = Path.Combine(compliance, "LICENCES");
        string release = Path.Combine(top, "05-Release");
        foreach (string dir in new[] { runtime, source, docs, licences, release }) Directory.CreateDirectory(dir);

        ctx.Say("Assembling 01-Runtime: the published program, the verified model files and the install scripts");
        CopyTree(publish, runtime);
        string modelsTarget = Path.Combine(runtime, "models");
        Directory.CreateDirectory(modelsTarget);
        foreach (ModelFileRecord item in ctx.Model.Files)
            File.Copy(Path.Combine(modelDir, item.FileName), Path.Combine(modelsTarget, item.FileName));

        string scripts = Path.Combine(ctx.Root, "pilot", "scripts");
        foreach (string script in Directory.GetFiles(scripts, "*.ps1"))
            File.Copy(script, Path.Combine(top, "01-Runtime", Path.GetFileName(script)));

        ctx.Say("Assembling 02-Source: the source snapshot and how to rebuild from it");
        File.Copy(sourceZip, Path.Combine(source, ctx.SourceZipName));
        Json.WriteUtf8Lf(Path.Combine(source, "SOURCE_COMMIT.txt"),
            $"Repository: {ctx.RepositoryUrl}\n" +
            $"Commit: {ctx.Commit}\n" +
            $"Commit date: {ctx.CommitDate.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC\n" +
            $"Branch: {ctx.BranchName}\n" +
            $"Version: {ctx.Version}\n" +
            $"Source archive: {ctx.SourceZipName} (git archive of the commit: tracked files only, no .git history)\n" +
            (ctx.Dirty ? "WARNING: built from a working tree with uncommitted changes. Not a release.\n" : ""));

        var facts = Facts(ctx, runtime);
        ctx.Say("Filling the documents with this release's facts");
        Template(ctx, facts, "pilot/docs/START-HERE.md", Path.Combine(top, "START-HERE.md"));
        Template(ctx, facts, "pilot/docs/BUILD_INSTRUCTIONS.md", Path.Combine(source, "BUILD_INSTRUCTIONS.md"));
        foreach (string doc in new[]
                 {
                     "README-PILOT.md", "INSTALLATION-INSTRUCTIONS.md", "UNINSTALL-INSTRUCTIONS.md", "TECHNICAL-ARCHITECTURE.md",
                     "DATA-FLOW-AND-PRIVACY.md", "SECURITY-CONTROLS.md", "USER-GUIDE.md", "UAT-TEST-PLAN.md",
                     "KNOWN-LIMITATIONS.md", "SUPPORT-AND-OWNERSHIP-TEMPLATE.md"
                 })
            Template(ctx, facts, $"pilot/docs/{doc}", Path.Combine(docs, doc));
        Template(ctx, facts, "pilot/compliance/OPERATIONAL-AI-FACTSHEET.md", Path.Combine(compliance, "OPERATIONAL-AI-FACTSHEET.md"));
        Template(ctx, facts, "pilot/compliance/MODEL-SOURCE-LICENCE-AND-HASH.md", Path.Combine(compliance, "MODEL-SOURCE-LICENCE-AND-HASH.md"));
        Template(ctx, facts, "pilot/release/RELEASE-CHECKLIST.md", Path.Combine(release, "RELEASE-CHECKLIST.md"));
        Template(ctx, facts, "pilot/release/CHANGELOG.md", Path.Combine(release, "CHANGELOG.md"));

        ctx.Say("Assembling 04-Compliance: SBOM, licences and notices");
        string licenceSource = Path.Combine(ctx.Root, "pilot", "compliance", "licences");
        foreach (string licence in Directory.GetFiles(licenceSource, "*.txt"))
            File.Copy(licence, Path.Combine(licences, Path.GetFileName(licence)));

        var modelLicenceHeader = new StringBuilder();
        modelLicenceHeader.AppendLine($"Model: {ctx.Model.DisplayName} ({ctx.Model.Name})");
        modelLicenceHeader.AppendLine($"Upstream weights: NVIDIA ({ctx.Model.UpstreamRepository}, revision {ctx.Model.UpstreamRevision})");
        modelLicenceHeader.AppendLine("Weights licence: Creative Commons Attribution 4.0 International (CC-BY-4.0, https://creativecommons.org/licenses/by/4.0/)");
        modelLicenceHeader.AppendLine($"Changes made: exported to ONNX and dynamically quantised to INT8 for CPU execution (revision {ctx.Model.Revision} at {ctx.Model.Repository}).");
        modelLicenceHeader.AppendLine("ONNX export and nemo128.onnx preprocessor: onnx-asr (Ilya Stupakov), MIT License (see OnnxAsr-LICENCE.txt).");
        modelLicenceHeader.AppendLine("Pinned files and SHA-256 checksums:");
        foreach (ModelFileRecord f in ctx.Model.Files)
            modelLicenceHeader.AppendLine($"  {f.Sha256}  {f.FileName} ({f.SizeBytes:N0} bytes)");
        modelLicenceHeader.AppendLine();
        modelLicenceHeader.Append(File.ReadAllText(Path.Combine(licenceSource, "NVIDIA-Parakeet-CC-BY-4.0-LICENCE.txt")));
        Json.WriteUtf8Lf(Path.Combine(licences, "Model-LICENCE.txt"), modelLicenceHeader.ToString());

        File.Copy(Path.Combine(ctx.Root, "pilot", "compliance", "THIRD-PARTY-NOTICES.txt"), Path.Combine(compliance, "THIRD-PARTY-NOTICES.txt"));

        List<Component> components = Sbom.Collect(ctx, runtime);
        Sbom.WriteCycloneDx(components, ctx, Path.Combine(compliance, "SBOM.cdx.json"));
        Sbom.WriteCsv(components, Path.Combine(compliance, "SBOM.csv"));
        Sbom.WriteInventory(components, ctx, runtime, Path.Combine(compliance, "COMPONENT-INVENTORY.md"));
        int shipped = components.Count(c => c.Shipped);
        ctx.Say($"SBOM: {components.Count} components ({shipped} shipped), all {Hashing.Files(runtime).Count} program files accounted for");

        WriteManifest(ctx, runtime, Path.Combine(release, "RELEASE-MANIFEST.json"));
    }

    /// <summary>The values the document templates refer to as {{NAME}}.</summary>
    private static Dictionary<string, string> Facts(ReleaseContext ctx, string runtime)
    {
        var files = Hashing.Files(runtime);
        long runtimeBytes = files.Sum(f => new FileInfo(Path.Combine(runtime, f)).Length);

        var fileTable = new StringBuilder();
        fileTable.AppendLine("| File | Role | Size (bytes) | SHA-256 |");
        fileTable.AppendLine("|---|---|---|---|");
        foreach (ModelFileRecord f in ctx.Model.Files)
            fileTable.AppendLine($"| `{f.FileName}` | {f.Role} | {f.SizeBytes.ToString("N0", CultureInfo.InvariantCulture)} | `{f.Sha256}` |");

        var verifyPs = new StringBuilder();
        foreach (ModelFileRecord f in ctx.Model.Files)
            verifyPs.AppendLine($"(Get-FileHash -Algorithm SHA256 '.\\01-Runtime\\win-x64\\models\\{f.FileName}').Hash");

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VERSION"] = ctx.Version,
            ["COMMIT"] = ctx.Commit,
            ["COMMIT_SHORT"] = ctx.ShortCommit,
            ["COMMIT_DATE"] = ctx.CommitDate.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'"),
            ["BUILD_DATE"] = ctx.BuildDate.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'"),
            ["SDK_VERSION"] = ctx.SdkVersion,
            ["RUNTIME_VERSION"] = ctx.RuntimeVersion,
            ["ONNXRUNTIME_VERSION"] = ctx.OnnxRuntimeVersion,
            ["REPO_URL"] = ctx.RepositoryUrl,
            ["PACKAGE_NAME"] = ctx.PackageName,
            ["ZIP_NAME"] = ctx.PackageName + ".zip",
            ["SOURCE_ZIP"] = ctx.SourceZipName,
            ["MODEL_NAME"] = ctx.Model.Name,
            ["MODEL_DISPLAY_NAME"] = ctx.Model.DisplayName,
            ["MODEL_FILE"] = ctx.Model.FileName,
            ["MODEL_FILE_COUNT"] = ctx.Model.Files.Count.ToString(),
            ["MODEL_SIZE"] = ctx.Model.SizeBytes.ToString("N0", CultureInfo.InvariantCulture),
            ["MODEL_SIZE_MB"] = (ctx.Model.SizeBytes / 1024 / 1024).ToString(),
            ["MODEL_SHA256"] = ctx.Model.Sha256,
            ["MODEL_REPOSITORY"] = ctx.Model.Repository,
            ["MODEL_REVISION"] = ctx.Model.Revision,
            ["MODEL_UPSTREAM_REPOSITORY"] = ctx.Model.UpstreamRepository,
            ["MODEL_UPSTREAM_REVISION"] = ctx.Model.UpstreamRevision,
            ["MODEL_FILES_TABLE"] = fileTable.ToString().TrimEnd(),
            ["MODEL_VERIFY_POWERSHELL"] = verifyPs.ToString().TrimEnd(),
            ["RUNTIME_FILE_COUNT"] = files.Count.ToString(),
            ["RUNTIME_SIZE_MB"] = (runtimeBytes / 1024 / 1024).ToString(),
            ["UNIT_TEST_STATUS"] = ctx.UnitTestsPassed ? "Passed" : "Skipped",
            ["DIRTY_WARNING"] =
                (ctx.Dirty ? "\n> **Dry run only. The build includes uncommitted changes. Do not submit.**\n" : "") +
                (ctx.UnitTestsPassed ? "" : "\n> **Dry run only. Unit tests and source guards were skipped. Do not submit.**\n")
        };
    }

    private static void Template(ReleaseContext ctx, Dictionary<string, string> facts, string relativeSource, string destination)
    {
        string path = Path.Combine(ctx.Root, relativeSource.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) throw new ReleaseException($"Template {relativeSource} is missing.");
        string text = Regex.Replace(File.ReadAllText(path), @"\{\{([A-Z0-9_]+)\}\}", m =>
            facts.TryGetValue(m.Groups[1].Value, out string? value)
                ? value
                : throw new ReleaseException($"{relativeSource}: unknown placeholder {m.Value}."));
        Json.WriteUtf8Lf(destination, text);
    }

    private static void WriteManifest(ReleaseContext ctx, string runtime, string path)
    {
        string exe = Path.Combine(runtime, "WinDictate.exe");
        var modelFiles = new JsonArray();
        foreach (ModelFileRecord f in ctx.Model.Files)
        {
            modelFiles.Add(new JsonObject
            {
                ["fileName"] = f.FileName,
                ["sizeBytes"] = f.SizeBytes,
                ["sha256"] = f.Sha256,
                ["role"] = f.Role,
                ["url"] = f.Url
            });
        }

        var manifest = new JsonObject
        {
            ["product"] = "WinDictate Restricted Pilot",
            ["version"] = ctx.Version,
            ["sourceRepository"] = ctx.RepositoryUrl,
            ["sourceCommit"] = ctx.Commit,
            ["sourceBranch"] = ctx.BranchName,
            ["sourceTreeClean"] = !ctx.Dirty,
            ["unitTestsPassed"] = ctx.UnitTestsPassed,
            ["releaseCandidate"] = ctx.ReleaseCandidate,
            ["targetRuntime"] = "win-x64",
            ["selfContained"] = true,
            ["dotnetSdk"] = ctx.SdkVersion,
            ["dotnetRuntime"] = ctx.RuntimeVersion,
            ["networkAccess"] = false,
            ["externalCleanup"] = false,
            ["transcriptHistory"] = false,
            ["audioWrittenToDisk"] = false,
            ["startsWithWindows"] = false,
            ["clipboard"] = "restored after each paste; undelivered text removed after 120 seconds or on exit; marked to stay out of clipboard history and cloud clipboard",
            ["speechEngine"] = $"Microsoft.ML.OnnxRuntime {ctx.OnnxRuntimeVersion} (CPU, telemetry disabled)",
            ["modelName"] = ctx.Model.Name,
            ["modelDisplayName"] = ctx.Model.DisplayName,
            ["modelFile"] = ctx.Model.FileName,
            ["modelSha256"] = ctx.Model.Sha256,
            ["modelSizeBytes"] = ctx.Model.SizeBytes,
            ["modelSource"] = ctx.Model.Url,
            ["modelUpstream"] = $"{ctx.Model.UpstreamRepository} (revision {ctx.Model.UpstreamRevision})",
            ["modelFiles"] = modelFiles,
            ["executableSha256"] = Hashing.Sha256Of(exe),
            ["programDllSha256"] = Hashing.Sha256Of(Path.Combine(runtime, "WinDictate.dll")),
            ["prerequisites"] = new JsonArray("Windows 11 x64", "CPU with AVX, AVX2 and FMA", "Microsoft Visual C++ 2015-2022 Redistributable (x64)"),
            ["buildDateUtc"] = ctx.BuildDate.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["buildTool"] = "pilot/tools/ReleaseKit (build-release.ps1)"
        };
        Json.WriteUtf8Lf(path, manifest.ToJsonString(Json.Readable) + "\n");
    }

    private static void CopyTree(string from, string to)
    {
        foreach (string file in Hashing.Files(from))
        {
            string target = Path.Combine(to, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(from, file.Replace('/', Path.DirectorySeparatorChar)), target);
        }
    }
}
