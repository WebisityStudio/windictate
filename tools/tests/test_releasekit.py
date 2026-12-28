"""Offline ReleaseKit checks using the pinned SDK and the restored, package-free tool."""

import csv
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zipfile

from tools import preflight


ROOT = Path(__file__).resolve().parents[2]
KIT = Path("pilot/tools/ReleaseKit")
MARKER = "FixtureCanary6548"

# Exercise the real writers and cache with local fixtures only.
PROBE = """
using ReleaseKit;
var model = ModelRecord.Load(".");
if (args[1] == "model")
    model = model with { Name = "tiny", Files = [new ModelFileRecord(
        "tiny.bin", 4, args[2], "fixture", "https://fixture.invalid/model")] };
var ctx = new ReleaseContext {
    Root = args[1] is "model" or "sbom" ? args[0] : Directory.GetCurrentDirectory(),
    Version = "0.0.1", Commit = new string('a', 40),
    CommitDate = DateTimeOffset.UnixEpoch, BuildDate = DateTimeOffset.UnixEpoch,
    SdkVersion = "fixture", BranchName = "fixture", Model = model,
    OutputRoot = args[0], Dirty = args[1] == "dirty", UnitTestsPassed = args[2] == "passed"
};
try {
    if (args[1] == "trx") {
        BuildCommand.RequireUnitResults(args[0]);
    } else if (args[1] == "collision") {
        using var first = ctx.ReserveOutput();
        using var second = ctx.ReserveOutput();
    } else if (args[1] == "model") {
        using var http = new HttpClient(new FixtureHandler(args[3]));
        await ModelFile.ObtainAllAsync(ctx, args.Length > 4 ? args[4] : null, http);
    } else if (args[1] == "report") {
        Sanitiser.WriteReport(Sanitiser.Scan(args[0], args[2]), args[3], ctx);
    } else if (args[1] == "sbom") {
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(ctx.Root, "packages"));
        var components = Sbom.Collect(ctx, Path.Combine(ctx.Root, "runtime"));
        Sbom.WriteCycloneDx(components, ctx, Path.Combine(ctx.Root, "bom.json"));
        Sbom.WriteCsv(components, Path.Combine(ctx.Root, "bom.csv"));
    } else {
        using var reservation = ctx.ReserveOutput();
        string publish = Path.Combine(ctx.WorkDir, "publish");
        Directory.CreateDirectory(publish);
        foreach (string file in Directory.GetFiles("binaries"))
            File.Copy(file, Path.Combine(publish, Path.GetFileName(file)));
        ctx.Log.Add("publish " + publish);
        Console.WriteLine("Packaged log: " + ctx.LogForPackage().Single());
        Package.Assemble(ctx, publish, "models", "snapshot.zip");
    }
} catch (ReleaseException ex) {
    Console.Error.WriteLine(ex.Message);
    return 1;
}
return 0;

sealed class FixtureHandler(string value) : HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
        Console.WriteLine("Fixture request");
        return Task.FromResult(new HttpResponseMessage(value == "error"
            ? System.Net.HttpStatusCode.BadGateway : System.Net.HttpStatusCode.OK) {
            Content = new StringContent(value)
        });
    }
}
"""


class ReleaseKitTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        sdk = preflight.sdk(ROOT)
        assets = ROOT / KIT / "obj/project.assets.json"
        if not sdk.get("exact_present") or not assets.exists():
            raise unittest.SkipTest("Requires the pinned SDK and a locked restore of pilot/tools/ReleaseKit")
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.root = Path(tmp.name).resolve()
        cls.env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
                       DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1", NUGET_PACKAGES=str(cls.root / "packages"))
        if "PATH" not in sdk["exact_sources"]:
            folder = Path.home() / ".dotnet"
            if "home" not in sdk["exact_sources"]:
                folder = Path.home() / ".cache" / "windictate" / ("dotnet-" + sdk["requested"])
            cls.env["PATH"] = str(folder) + os.pathsep + cls.env["PATH"]
        for name in ("global.json", "Directory.Build.props", "Directory.Packages.props", "WinDictate.sln"):
            shutil.copy(ROOT / name, cls.root)
        shutil.copytree(ROOT / KIT, cls.root / KIT, ignore=shutil.ignore_patterns("bin", "obj"))
        for name in ("model.json", "sanitise-allowed-hosts.txt"):
            shutil.copy(ROOT / "pilot" / name, cls.root / "pilot")
        # Both projects live outside Git. Supply the root that the SDK would
        # otherwise discover from the checkout for deterministic CI paths.
        (cls.root / "Directory.Build.targets").write_text(
            '<Project><ItemGroup><SourceRoot Include="$(MSBuildThisFileDirectory)" /></ItemGroup></Project>'
        )
        # Both projects use only the .NET base library. Reuse the existing assets offline.
        (cls.root / "Probe.cs").write_text(PROBE)
        (cls.root / "Probe.csproj").write_text("""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Probe.cs" />
    <ProjectReference Include="pilot/tools/ReleaseKit/ReleaseKit.csproj" />
  </ItemGroup>
</Project>
""")
        subprocess.run(
            ["dotnet", "build", "Probe.csproj", "--no-restore", "-c", "Release", "-o", "compiled",
             f"-p:ProjectAssetsFile={assets}", "-p:ContinuousIntegrationBuild=true",
             "-p:UseSharedCompilation=false", "-v:q"],
            cwd=cls.root, env=cls.env, check=True, timeout=90,
        )

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.work = Path(tmp.name).resolve()
        self.folder = self.work / "scan this"
        self.folder.mkdir()
        self.deny = self.work / "terms.txt"
        self.deny.write_text(f"# test terms\n{MARKER.lower()}\n")
        self.scan = ("sanitise", "--path", self.folder, "--deny-file")

    def invoke(self, *args, code=1, probe=False):
        # Invalid build options run outside any checkout even if parsing regresses.
        result = subprocess.run(
            ["dotnet", self.root / "compiled" / ("Probe.dll" if probe else "ReleaseKit.dll"), *args],
            cwd=self.work if args[0] == "build" else self.root, env=self.env,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=20,
        )
        self.assertNotIn(MARKER.lower(), result.stdout.lower())
        self.assertEqual(result.returncode, code, result.stdout)
        return result.stdout

    def test_complete_test_report_requires_passed_cases_and_pilot_guards(self):
        report = self.work / "tests.trx"

        def check(total=472, passed=472, outcome="Passed", prefix="WinDictate.Tests.PilotGuardTests.",
                  repeated=False, guards=19, code=1):
            critical = ["NoNetworkCode", "NoTranscriptHistory", "FilesAreWrittenOnlyForSettingsAndTheLog",
                        "ThePackageVersionsAreLocked", "GitHubWorkflows_PinActionsRunnersAndLockedRestore"]
            names = [prefix + (critical[i] if i < len(critical) else str(i)) if i < guards
                     else f"Fixture.Other.{0 if repeated else i}" for i in range(total)]
            results = "".join(f'<UnitTestResult testName="{name}" outcome="{outcome}"/>' for name in names)
            report.write_text(f'<TestRun xmlns="urn:fixture"><Results>{results}</Results>'
                              f'<ResultSummary><Counters total="{total}" passed="{passed}"/>'
                              '</ResultSummary></TestRun>')
            self.invoke(report, "trx", "unused", code=code, probe=True)

        check(code=0)
        check(total=0, passed=0)
        check(total=471, passed=471)
        check(prefix="OtherPilotGuardTests.")
        check(guards=18)
        check(repeated=True)
        check(passed=471)
        check(outcome="NotExecuted")

    def test_optional_list_and_unusable_requested_list(self):
        (self.folder / "note.md").write_text("clean")
        self.invoke("sanitize", "--path", self.folder, code=0)
        self.invoke(*self.scan, self.deny, code=0)
        for values in ((), ("",), ("  ",), (self.folder,), (self.work / MARKER,)):
            with self.subTest(values=values):
                self.assertIn("--deny-file", self.invoke(*self.scan, *values))
        for data in (b"", b"# comment\n", b"a", b"\xff"):
            self.deny.write_bytes(data)
            self.assertIn("--deny-file", self.invoke(*self.scan, self.deny))
        self.assertIn("--deny-file", self.invoke("build", "--out", self.folder, "--deny-file", self.deny))

    def test_unknown_duplicate_or_malformed_options_stop_before_build(self):
        for flags, reason in (
            (("--skip-tests", "false"), "takes no value"),
            (("--allow-dirty", "true"), "takes no value"),
            (("--model", "--allow-dirty"), "requires a value"),
            (("--deny-file",), "requires a value"),
            (("--deny-fiel", self.deny), "Unknown option"),
            (("--OUT", self.folder), "Duplicate option"),
        ):
            with self.subTest(flags=flags):
                self.assertIn(reason, self.invoke("build", "--out", self.folder, *flags))
        self.assertIn("Unknown option", self.invoke("verify", "--path", self.folder, "--skip-tests"))

    def test_archived_source_and_empty_entry_names(self):
        for name, body, reason in (
            ("src/probe.py", MARKER, "Private term"),
            ("src/probe.cs", MARKER, "Private term"),
            ("src/global.json", MARKER, "Private term"),
            (f"src/{MARKER}.bin", "", "Private term in path"),
            (f"src/{MARKER}/", "", "Private term in path"),
            ("src/empty.PFX", "", "Sensitive file name"),
        ):
            with self.subTest(entry=name):
                with zipfile.ZipFile(self.folder / "source.zip", "w") as archive:
                    archive.writestr(name, body)
                self.assertIn("BLOCKING " + reason, self.invoke(*self.scan, self.deny))

    def test_archive_rejects_excess_entries_even_if_empty(self):
        with zipfile.ZipFile(self.folder / "many.zip", "w") as archive:
            for index in range(4097):
                archive.writestr(f"{index}.bin", b"")
        self.assertIn("Scan incomplete", self.invoke(*self.scan, self.deny))

    def test_archive_expanded_budget_includes_nontext_members(self):
        block = b" " * (1024 * 1024)
        with zipfile.ZipFile(self.folder / "data.zip", "w", compression=zipfile.ZIP_DEFLATED) as archive:
            for index in range(96):
                archive.writestr(f"{index}.bin", block)
            archive.writestr("last.txt", "x")
        self.assertIn("Scan incomplete", self.invoke(*self.scan, self.deny))

    def test_archive_bom_line_numbers_and_final_unterminated_line(self):
        with zipfile.ZipFile(self.folder / "snapshot.zip", "w", compression=zipfile.ZIP_DEFLATED) as archive:
            archive.comment = b"0123456789abcdef" * 2 + b"01234567"
            archive.writestr("src/source.cs", ("\r\n" * 3000 + MARKER).encode("utf-16"))
        output = self.invoke(*self.scan, self.deny)
        self.assertIn("Private term", output)
        self.assertIn("source.cs:3001:", output)

    def test_archive_stops_at_finding_budget(self):
        with zipfile.ZipFile(self.folder / "findings.zip", "w") as archive:
            archive.writestr("review.md", "token\n" * 8193)
        self.assertIn("Scan incomplete", self.invoke(*self.scan, self.deny))

    def test_archive_rejects_large_text_entry_without_disclosing_its_path(self):
        with zipfile.ZipFile(self.folder / "large.zip", "w") as archive:
            archive.writestr(f"{MARKER}.txt", b" " * (8 * 1024 * 1024 + 1))
        self.assertIn("Scan incomplete", self.invoke(*self.scan, self.deny))

    def test_archive_rejects_long_line_and_reports_terms_across_read_boundaries(self):
        for length, expected in ((65536, "Private term"), (65537, "Scan incomplete")):
            with self.subTest(length=length):
                with zipfile.ZipFile(self.folder / "lines.zip", "w") as archive:
                    archive.writestr("note.txt", " " * length + "\n" + " " * 4090 + MARKER)
                result = self.invoke(*self.scan, self.deny)
                self.assertIn(expected, result)
                if length == 65536:
                    self.assertIn("note.txt:2:", result)

    def test_private_paths_and_keyword_excerpts_are_withheld_everywhere(self):
        private = self.folder / (MARKER + ".md")
        private.touch()
        self.assertIn("Private term in path", self.invoke(*self.scan, self.deny))
        private.write_text("token for a review")
        (self.folder / "note.txt").write_text("token " + MARKER + "@" + "fixture.invalid\ntoken prefix" + MARKER)
        with zipfile.ZipFile(self.folder / (MARKER + ".zip"), "w") as archive:
            archive.writestr("src/data.PY", MARKER)
        self.assertIn("[term withheld]", self.invoke(*self.scan, self.deny))
        report = self.work / "report.md"
        self.invoke(self.folder, "report", self.deny, report, probe=True, code=0)
        text = report.read_text(encoding="utf-8")
        self.assertNotIn(MARKER.lower(), text.lower())
        self.assertIn("[path withheld]", text)
        self.assertIn("[term withheld]", text)
        self.assertIn("token for a review", text)

    def submission(self, version):
        root = self.work / f"WinDictate-Restricted-Pilot-{version}-Submission"
        (root / "05-Release").mkdir(parents=True)
        data = b"original"
        (root / "note.txt").write_bytes(data)
        (root / "05-Release/SHA256SUMS.txt").write_text(hashlib.sha256(data).hexdigest() + "  note.txt\n")
        return root

    def test_parent_must_identify_one_submission(self):
        good = self.submission("0.1.0")
        self.invoke("verify", "--path", self.work, code=0)
        bad = self.submission("0.1.1")
        (bad / "note.txt").write_bytes(b"changed")
        self.invoke("verify", "--path", good, code=0)
        self.assertIn("SHA-256", self.invoke("verify", "--path", bad))
        self.assertIn("one submission", self.invoke("verify", "--path", self.work))

    def test_inventory_must_be_nonempty_unique_and_complete(self):
        root = self.submission("0.2.0")
        sums = root / "05-Release/SHA256SUMS.txt"
        line = sums.read_text()
        sums.write_text(line * 2)
        self.assertIn("duplicate", self.invoke("verify", "--path", root))
        sums.write_text(line)
        (root / "extra").touch()
        self.assertIn("not covered", self.invoke("verify", "--path", root))
        (root / "extra").unlink()
        (root / "note.txt").unlink()
        self.assertIn("Missing", self.invoke("verify", "--path", root))
        sums.write_text("")
        self.assertIn("lists no files", self.invoke("verify", "--path", root))

    def test_publish_filter_uses_runtime_metadata_instead_of_checkout_path(self):
        project = ET.parse(ROOT / "src/WinDictate/WinDictate.csproj")
        target = project.find("./Target[@Name='KeepOnlyX64SpeechEngine']")
        self.assertIsNotNone(target)
        fixture = ET.Element("Project")
        group = ET.SubElement(fixture, "ItemGroup")
        for name, package, relative in [
            ("WinDictate.exe", "", "WinDictate.exe"),
            ("onnx.dll", "runtimes/win-x64/native/onnx.dll", "onnx.dll"),
            ("libonnx.so", "runtimes/linux-x64/native/libonnx.so", "libonnx.so"),
            ("arm.dll", "", r"runtimes\win-arm64\native\arm.dll"),
            ("onnx.lib", "", "onnx.lib"),
        ]:
            item = ET.SubElement(group, "ResolvedFileToPublish", Include="linux-build-win-arm64/" + name)
            ET.SubElement(item, "PathInPackage").text = package
            ET.SubElement(item, "RelativePath").text = relative
        fixture.append(target)
        shutil.copy(ROOT / "global.json", self.folder)
        ET.ElementTree(fixture).write(self.folder / "publish.proj")
        output = subprocess.check_output(
            ["dotnet", "msbuild", "publish.proj", "-nologo", "-t:KeepOnlyX64SpeechEngine",
             "-getItem:ResolvedFileToPublish"], cwd=self.folder, env=self.env, text=True, timeout=30)
        kept = json.loads(output)["Items"]["ResolvedFileToPublish"]
        self.assertEqual([item["RelativePath"] for item in kept], ["WinDictate.exe", "onnx.dll"])

    def test_direct_model_generation_rejects_malformed_json(self):
        shutil.copy(ROOT / "global.json", self.work)
        shutil.copy(ROOT / "pilot/GeneratePilotModel.targets", self.work)
        project = self.work / "generate.proj"
        project.write_text("""
<Project>
  <PropertyGroup><IntermediateOutputPath>generated/</IntermediateOutputPath></PropertyGroup>
  <Import Project="GeneratePilotModel.targets" />
</Project>
""")
        manifest = self.work / "model.json"
        valid = (ROOT / "pilot/model.json").read_text(encoding="utf-8")
        generated = self.work / "generated/PilotModel.g.cs"

        def generate(text):
            manifest.write_text(text, encoding="utf-8")
            return subprocess.run(
                ["dotnet", "msbuild", project, "-nologo", "-v:q", "-t:GeneratePilotModelMetadata"],
                cwd=self.work, env=self.env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=30,
            )

        result = generate(valid)
        self.assertEqual(result.returncode, 0, result.stdout)
        expected = generated.read_text(encoding="utf-8")
        self.assertIn(json.loads(valid)["sha256"], expected)
        self.assertNotIn("https://", expected)
        invalid = [valid + "junk", '{"name":"duplicate",' + valid[1:]]
        invalid.extend('{"unused":' + item + "," + valid[1:] for item in ("truX", "01", r'"\q"', "[1,]"))
        for bad in invalid:
            with self.subTest(prefix=bad[:17]):
                result = generate(bad)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn("model.json", result.stdout)
                self.assertEqual(generated.read_text(encoding="utf-8"), expected)

    def test_model_download_checks_before_cache_commit_and_preserves_local_files(self):
        cache = self.work / ".model-cache/tiny/tiny.bin"
        cache.parent.mkdir(parents=True)
        foreign = cache.with_suffix(".bin.part")
        foreign.write_bytes(b"another download")

        def obtain(body, *folder, code=1):
            return self.invoke(self.work, "model", hashlib.sha256(b"good").hexdigest(), body, *folder,
                               probe=True, code=code)

        for body, error in (("error", "HTTP 502"), ("short", "bytes"), ("oops", "SHA-256")):
            with self.subTest(body=body):
                self.assertIn(error, obtain(body))
                self.assertEqual(list(cache.parent.iterdir()), [foreign])
                self.assertEqual(foreign.read_bytes(), b"another download")
        self.assertIn("Fixture request", obtain("good", code=0))
        self.assertEqual(cache.read_bytes(), b"good")
        self.assertNotIn("Fixture request", obtain("error", code=0))
        cache.write_bytes(b"bad!")
        self.assertNotIn("Fixture request", obtain("good", cache.parent))
        self.assertEqual(cache.read_bytes(), b"bad!")
        self.assertIn("SHA-256", obtain("oops"))
        self.assertEqual(cache.read_bytes(), b"bad!")
        self.assertIn("Fixture request", obtain("good", code=0))
        self.assertEqual(cache.read_bytes(), b"good")

    @staticmethod
    def empty_locks(root):
        for name in ("src/WinDictate", "tests/WinDictate.Tests", "tests/WinDictate.UiSmoke"):
            project = root / name
            project.mkdir(parents=True)
            (project / "packages.lock.json").write_text('{"dependencies":{}}')

    def test_sbom_requires_metadata_and_preserves_the_licence_expression(self):
        self.empty_locks(self.work)
        runtime = self.work / "runtime"
        runtime.mkdir()
        (runtime / "WinDictate.deps.json").write_text(json.dumps({
            "targets": {"test/win-x64": {"Fixture/1.0.0": {}}},
            "libraries": {"Fixture/1.0.0": {"type": "package"}},
        }))
        nuspec = self.work / "packages/fixture/1.0.0/fixture.nuspec"
        nuspec.parent.mkdir(parents=True)
        args = (self.work, "sbom", "passed")
        self.assertIn(".nuspec", self.invoke(*args, probe=True))
        for metadata in ("", "<license>", '<license type="expression"></license>',
                         '<license type="expression">MIT</license>' * 2, '<license type="file">missing</license>'):
            nuspec.write_text(f"<package><metadata>{metadata}</metadata></package>")
            self.invoke(*args, probe=True)
        for expression in ("MIT", "MIT OR Apache-2.0", "(MIT OR BSD-2-Clause) AND Apache-2.0"):
            with self.subTest(expression=expression):
                nuspec.write_text(f'<package><metadata><license type="expression">{expression}</license></metadata></package>')
                self.invoke(*args, probe=True, code=0)
                components = json.loads((self.work / "bom.json").read_bytes())["components"]
                fixture = next(c for c in components if c["name"] == "Fixture")
                self.assertEqual(fixture["licenses"], [{"license": {"id": "MIT"}}] if expression == "MIT"
                                 else [{"expression": expression}])
                with (self.work / "bom.csv").open(encoding="utf-8", newline="") as f:
                    self.assertEqual(next(row for row in csv.DictReader(f) if row["Name"] == "Fixture")["Licence"],
                                     expression)
        (runtime / "WinDictate.stale.txt").touch()
        self.assertIn("no known component", self.invoke(*args, probe=True))

    def test_sbom_excludes_test_dependencies_and_preserves_their_licence_and_purpose(self):
        self.empty_locks(self.work)
        runtime = self.work / "runtime"
        runtime.mkdir()
        (runtime / "WinDictate.deps.json").write_text(json.dumps({
            "targets": {"test/win-x64": {}}, "libraries": {},
        }))
        locked = {"dependencies": {"net10.0": {"TestFixture": {"type": "Direct", "resolved": "1.0.0"}}}}
        for project in ("WinDictate.Tests", "WinDictate.UiSmoke"):
            (self.work / "tests" / project / "packages.lock.json").write_text(json.dumps(locked))
        spec = self.work / "packages/testfixture/1.0.0/testfixture.nuspec"
        spec.parent.mkdir(parents=True)
        spec.write_text('<package><metadata><license type="expression">MIT OR BSD-2-Clause</license>'
                        '<description>Generic package</description></metadata></package>')
        self.invoke(self.work, "sbom", "passed", probe=True, code=0)
        components = json.loads((self.work / "bom.json").read_bytes())["components"]
        component, = (c for c in components if c["name"] == "TestFixture")
        self.assertEqual(component["scope"], "excluded")
        self.assertEqual(component["licenses"], [{"expression": "MIT OR BSD-2-Clause"}])
        purpose = "Unit and Windows smoke tests; never shipped"
        self.assertEqual(component["description"], purpose)
        with (self.work / "bom.csv").open(encoding="utf-8", newline="") as f:
            row, = (r for r in csv.DictReader(f) if r["Name"] == "TestFixture")
        self.assertEqual((row["Runtime or build-only"], row["Purpose"], row["Licence"]),
                         ("Build-only (tests)", purpose, "MIT OR BSD-2-Clause"))

    def test_same_version_cannot_race_or_overwrite_a_frozen_package(self):
        args = (self.work, "collision", "passed")
        self.assertIn("concurrent build", self.invoke(*args, probe=True))
        sidecar = self.work / "WinDictate-Restricted-Pilot-0.0.1-Submission.zip.sha256"
        sidecar.write_bytes(b"preserve")
        self.assertIn("already exists", self.invoke(*args, probe=True))
        self.assertEqual(sidecar.read_bytes(), b"preserve")

    def test_generated_documents_distinguish_clean_source_from_passing_tests(self):
        for name in ("docs", "compliance", "release", "scripts"):
            shutil.copytree(ROOT / "pilot" / name, self.root / "pilot" / name)
        self.empty_locks(self.root)
        binaries = self.root / "binaries"
        binaries.mkdir()
        (binaries / "WinDictate.exe").touch()
        (binaries / "WinDictate.dll").touch()
        (binaries / "WinDictate.deps.json").write_text('{"targets":{"test/win-x64":{}},"libraries":{}}')
        models = self.root / "models"
        models.mkdir()
        for item in json.loads((self.root / "pilot/model.json").read_text())["files"]:
            (models / item["fileName"]).touch()
        with zipfile.ZipFile(self.root / "snapshot.zip", "w"):
            pass
        for dirty, passed in ((False, True), (False, False), (True, True), (True, False)):
            out = self.work / f"out-{dirty}-{passed}"
            stale = out / "_work/publish/WinDictate.stale.txt"
            stale.parent.mkdir(parents=True)
            stale.write_text("other checkout")
            log = self.invoke(out, "dirty" if dirty else "clean", "passed" if passed else "skipped", probe=True, code=0)
            top = out / "WinDictate-Restricted-Pilot-0.0.1-Submission"
            self.assertIn("Packaged log: publish <output>/_work/publish", log)
            self.assertFalse((top / "01-Runtime/win-x64" / stale.name).exists())
            self.assertEqual(stale.read_text(), "other checkout")
            for script in ("Install-WinDictate.ps1", "Uninstall-WinDictate.ps1", "Pilot-Install.ps1"):
                self.assertEqual((top / "01-Runtime" / script).read_bytes(),
                                 (ROOT / "pilot/scripts" / script).read_bytes())
            release = top / "05-Release"
            manifest = json.loads((release / "RELEASE-MANIFEST.json").read_bytes())
            self.assertEqual(manifest["buildTool"], "pilot/tools/ReleaseKit")
            self.assertIs(manifest["sourceTreeClean"], not dirty)
            self.assertIs(manifest["unitTestsPassed"], passed)
            self.assertIs(manifest["releaseCandidate"], passed and not dirty)
            checklist = (release / "RELEASE-CHECKLIST.md").read_text(encoding="utf-8")
            self.assertIn("— Passed" if passed else "— Skipped", checklist)
            for text in (checklist, (top / "START-HERE.md").read_text(encoding="utf-8")):
                self.assertEqual("Do not submit" in text, dirty or not passed)
                self.assertEqual("source guards were skipped" in text, not passed)
