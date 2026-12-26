"""Offline ReleaseKit checks using the pinned SDK and the restored, package-free tool."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import zipfile

from tools import preflight


ROOT = Path(__file__).resolve().parents[2]
KIT = Path("pilot/tools/ReleaseKit")
MARKER = "FixtureCanary6548"

# Exercise the real report and document writers without running the build pipeline.
PROBE = """
using ReleaseKit;
var ctx = new ReleaseContext {
    Root = Directory.GetCurrentDirectory(), Version = "0.0.1", Commit = new string('a', 40),
    CommitDate = DateTimeOffset.UnixEpoch, BuildDate = DateTimeOffset.UnixEpoch,
    SdkVersion = "fixture", BranchName = "fixture", Model = ModelRecord.Load("."),
    OutputRoot = args[0], Dirty = args[1] == "dirty", UnitTestsPassed = args[2] == "passed"
};
if (args[1] == "report")
    Sanitiser.WriteReport(Sanitiser.Scan(args[0], args[2]), args[3], ctx);
else
    Package.Assemble(ctx, "binaries", "models", "snapshot.zip");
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
             f"-p:ProjectAssetsFile={assets}", "-p:UseSharedCompilation=false", "-v:q"],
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

    def test_generated_documents_distinguish_clean_source_from_passing_tests(self):
        for name in ("docs", "compliance", "release", "scripts"):
            shutil.copytree(ROOT / "pilot" / name, self.root / "pilot" / name)
        for name in ("src/WinDictate", "tests/WinDictate.Tests", "tests/WinDictate.UiSmoke"):
            project = self.root / name
            project.mkdir(parents=True)
            (project / "packages.lock.json").write_text('{"dependencies":{}}')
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
            self.invoke(out, "dirty" if dirty else "clean", "passed" if passed else "skipped", probe=True, code=0)
            top = out / "WinDictate-Restricted-Pilot-0.0.1-Submission"
            release = top / "05-Release"
            manifest = json.loads((release / "RELEASE-MANIFEST.json").read_bytes())
            self.assertIs(manifest["sourceTreeClean"], not dirty)
            self.assertIs(manifest["unitTestsPassed"], passed)
            self.assertIs(manifest["releaseCandidate"], passed and not dirty)
            checklist = (release / "RELEASE-CHECKLIST.md").read_text(encoding="utf-8")
            self.assertIn("— Passed" if passed else "— Skipped", checklist)
            for text in (checklist, (top / "START-HERE.md").read_text(encoding="utf-8")):
                self.assertEqual("Do not submit" in text, dirty or not passed)
                self.assertEqual("source guards were skipped" in text, not passed)
