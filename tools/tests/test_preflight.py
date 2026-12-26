"""Run against disposable checkouts. External repository and SDK access are unnecessary."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from tools import preflight


class PreflightTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.home = Path(temporary.name).resolve()
        self.root = self.home / "source with spaces"
        self.root.mkdir()
        self.hosts = self.home / "hosts"
        self.hosts.mkdir()
        self.exe = shutil.which("git")
        self.assertIsNotNone(self.exe, "Git is required for the disposable checkout")
        env = patch.dict(
            os.environ,
            {
                "HOME": str(self.home),
                "USERPROFILE": str(self.home),
                "PATH": os.pathsep.join((str(self.hosts), str(Path(self.exe).parent))),
                "GIT_CONFIG_GLOBAL": os.devnull,
                "GIT_CONFIG_NOSYSTEM": "1",
            },
        )
        env.start()
        self.addCleanup(env.stop)

    def repo(self, *args):
        return subprocess.check_output(
            [
                self.exe,
                "-c",
                "user.name=Fixture",
                "-c",
                "user.email=fixture@example.com",
                "-c",
                "core.hooksPath=" + os.devnull,
                *args,
            ],
            cwd=self.root,
            env={k: os.environ[k] for k in ("PATH", "SYSTEMROOT", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_NOSYSTEM")
                 if k in os.environ},
            stderr=subprocess.DEVNULL,
            text=True,
        ).strip()

    def seed(self):
        self.repo("init", "-q", "-b", "main")
        (self.root / "tracked.txt").write_text("line\n")
        self.repo("add", "tracked.txt")
        self.repo("commit", "-q", "-m", "baseline")
        return self.repo("rev-parse", "HEAD")

    def check(self, expected=None):
        result, code = preflight.inspect(str(self.root), expected)
        self.assertNotIn(str(self.home), json.dumps(result))
        return result, code

    def test_fixture_git_ignores_parent_repository_and_index(self):
        parent_index = self.home / "unrelated-index"
        with patch.dict(os.environ, GIT_DIR=str(self.home / "foreign.git"),
                        GIT_WORK_TREE=str(self.home), GIT_INDEX_FILE=str(parent_index)):
            self.seed()
        self.assertFalse(parent_index.exists())
        self.assertFalse((self.home / "foreign.git").exists())
        self.assertEqual(self.repo("status", "--porcelain"), "")

    def test_explicit_path_and_stale_empty_roots(self):
        for bad in ("", "  ", str(self.home / "stale")):
            data, code = preflight.inspect(bad)
            self.assertEqual(code, 2)
            self.assertNotIn(str(self.home), json.dumps(data))
        empty, _ = self.check()
        self.assertEqual(empty["git"]["state"], "no_checkout")
        self.assertEqual(empty["tests"]["candidate_projects"], 0)
        self.seed()
        child = self.root / "empty"
        child.mkdir()
        self.assertEqual(
            preflight.inspect(str(child))[0]["git"]["state"], "no_checkout"
        )

    def test_unborn_detached_and_mismatch(self):
        self.repo("init", "-q", "-b", "main")
        self.assertEqual(self.check()[0]["git"]["state"], "unborn")
        sha = self.seed()
        self.assertEqual(self.check("0" * 40)[1], 1)
        self.assertEqual(self.check("short")[1], 2)
        self.assertEqual(self.check("")[1], 2)
        self.repo("checkout", "--detach", sha)
        data, code = self.check(sha)
        self.assertEqual(code, 0)
        self.assertTrue(data["git"]["detached"])
        self.assertIsNone(data["git"]["upstream"])

    def test_bidirectional_commit_distance(self):
        base = self.seed()
        self.repo("commit", "--allow-empty", "-qm", "branch tip")
        tip = self.repo("rev-parse", "HEAD")

        def distance(expected):
            return self.check(expected)[0]["git"]["relative_to_expected"]

        self.assertEqual(distance(base), dict(state="ahead", ahead=1, behind=0))
        self.assertEqual(distance(tip), dict(state="equal", ahead=0, behind=0))
        self.repo("checkout", "-b", "side", base)
        self.assertEqual(distance(tip), dict(state="behind", ahead=0, behind=1))
        self.repo("commit", "--allow-empty", "-qm", "other work")
        self.repo("commit", "--allow-empty", "-qm", "more work")
        self.assertEqual(distance(tip), dict(state="diverged", ahead=2, behind=1))
        self.assertEqual(distance("0" * 40), dict(state="unknown_or_unrelated"))
        self.assertEqual(
            distance(self.repo("rev-parse", "HEAD^{tree}")), dict(state="not_a_commit")
        )
        (self.root / ".git" / "shallow").write_text(base + "\n")
        self.assertEqual(distance(tip), dict(state="incomplete_history"))

    def test_cached_upstream_and_changes(self):
        sha = self.seed()
        self.repo("branch", "base")
        self.repo("branch", "--set-upstream-to=base", "main")
        self.repo("commit", "--allow-empty", "-qm", "new head")
        result, code = self.check()
        self.assertEqual(code, 0)
        self.assertEqual(result["git"]["cached_refs"]["heads/base"], sha)
        self.assertEqual(result["git"]["upstream"]["ahead"], 1)
        self.assertEqual(result["git"]["upstream"]["behind"], 0)
        (self.root / "private fixture.txt").write_text("x")
        (self.root / "tracked.txt").write_text("changed")
        self.repo("add", "tracked.txt")
        (self.root / "tracked.txt").write_text("changed again")
        data, code = self.check(self.repo("rev-parse", "HEAD"))
        self.assertEqual(code, 1)
        self.assertTrue(data["git"]["matches_expected"])
        self.assertEqual(
            data["git"]["changes"], dict(staged=1, unstaged=1, untracked=1, conflicts=0)
        )
        self.assertNotIn("private fixture", json.dumps(data))

    def test_ignores_ambient_git_and_does_not_write_index(self):
        sha = self.seed()
        index = self.root / ".git" / "index"
        before = (index.stat().st_mtime_ns, index.read_bytes())
        with patch.dict(os.environ, {"GIT_DIR": str(self.home / "wrong")}):
            d, code = self.check(sha)
            self.assertEqual(code, 0)
            self.assertEqual(d["git"]["head"], sha)
        self.assertEqual(before, (index.stat().st_mtime_ns, index.read_bytes()))

    def test_annotated_and_lightweight_tags_resolve_to_commits(self):
        sha = self.seed()
        self.repo("tag", "-a", "pilot-v0.3.2", "-m", "fixture")
        self.assertNotEqual(self.repo("rev-parse", "refs/tags/pilot-v0.3.2"), sha)
        self.repo("tag", "lightweight")
        self.repo("tag", "treeonly", "HEAD^{tree}")
        self.repo("commit", "--allow-empty", "-qm", "new head")
        result, code = self.check()
        self.assertEqual(code, 0)
        refs = result["git"]["cached_refs"]
        self.assertEqual(refs["tags/pilot-v0.3.2"], sha)
        self.assertEqual(refs["tags/lightweight"], sha)
        self.assertNotIn("tags/treeonly", refs)
        self.assertEqual(refs["heads/main"], self.repo("rev-parse", "HEAD"))

    def test_invalid_dotnet_pin_and_untrusted_project_paths(self):
        (self.root / "global.json").write_text('{"sdk":{"version":"../../outside"}}')
        (self.root / "Credentials.csproj").write_text("<Project/>")
        (self.root / "Broken.csproj").write_text("<Project>")
        link = self.root / "Link.csproj"
        try:
            link.symlink_to(self.root / "Credentials.csproj")
        except OSError as exc:
            if getattr(exc, "winerror", None) != 1314:
                raise
            # Standard Windows accounts may lack Create symbolic links. Keep
            # exercising the omission branch with a valid project at that path.
            link.write_text("<Project/>")
            original = Path.is_symlink
            with patch.object(Path, "is_symlink", lambda p: p == link or original(p)):
                d, _ = self.check()
        else:
            d, _ = self.check()
        self.assertEqual(d["dotnet"]["pin"], "invalid_or_unreadable")
        self.assertEqual(d["inventory"]["omitted_projects"], 3)
        self.assertEqual(d["projects"], [])

    def test_unknown_project_encoding_omits_only_that_project(self):
        self.seed()
        (self.root / "Good.csproj").write_text("<Project/>")
        (self.root / "Bad.csproj").write_bytes(
            b'<?xml version="1.0" encoding="missing-encoding"?><Project/>'
        )
        data, code = self.check()
        self.assertEqual(code, 0)
        self.assertEqual(data["inventory"]["omitted_projects"], 1)
        self.assertEqual([p["path"] for p in data["projects"]], ["Good.csproj"])

    def install_fake(self, folder, version):
        binary = folder / ("dotnet.exe" if os.name == "nt" else "dotnet")
        binary.parent.mkdir(parents=True, exist_ok=True)
        binary.write_text(
            "#!/bin/sh\necho ran > '$HOME/trap'\n".replace("$HOME", str(self.home))
        )
        if os.name != "nt":
            binary.chmod(0o700)
        library = folder / "sdk" / version / "dotnet.dll"
        library.parent.mkdir(parents=True)
        library.write_bytes(b"stub")

    def test_sdk_absent_wrong_and_cached_never_executed(self):
        # A real SDK may share Git's bin directory. No checkout is needed here.
        os.environ["PATH"] = str(self.hosts)
        self.assertEqual(Path.home(), self.home)
        run = patch.object(subprocess, "run", side_effect=AssertionError("executed SDK"))
        run.start()
        self.addCleanup(run.stop)
        (self.root / "global.json").write_text('{"sdk":{"version":"10.0.405"}}')
        self.assertFalse(self.check()[0]["dotnet"]["exact_present"])
        self.install_fake(self.home / ".dotnet", "10.0.404")
        self.install_fake(self.hosts, "8.0.100")
        data = self.check()[0]["dotnet"]
        self.assertFalse(data["exact_present"])
        self.assertEqual(data["available"], {"PATH": ["8.0.100"], "home": ["10.0.404"]})
        self.install_fake(
            self.home / ".cache" / "windictate" / "dotnet-10.0.405", "10.0.405"
        )
        data = self.check()[0]["dotnet"]
        self.assertEqual(data["exact_sources"], ["windictate_cache"])
        self.assertFalse((self.home / "trap").exists())

    def test_portable_vs_windows_and_version(self):
        self.seed()
        for folder, name, tfm in (
            ("source dir", "WinDictate", "net10.0-windows"),
            ("tests", "Core", "net10.0"),
            ("tests", "Ui", "net10.0-windows"),
        ):
            base = self.root / folder
            base.mkdir(exist_ok=True)
            (base / (name + ".csproj")).write_text(
                "<Project><PropertyGroup><Version>0.3.3</Version>"
                f"<TargetFramework>{tfm}</TargetFramework></PropertyGroup></Project>"
            )
        (self.root / "tests" / "ControllerTests.cs").write_text("")
        (self.root / "tests" / "Installer.Tests.ps1").write_text("")
        (self.root / "tests" / "Install.ps1").write_text("")
        (self.root / "obj").mkdir()
        (self.root / "obj" / "GeneratedTests.cs").write_text("")
        data, code = self.check()
        self.assertEqual(code, 0)
        self.assertEqual(
            data["tests"],
            dict(
                candidate_files=2,
                candidate_projects=2,
                windows_only_projects=1,
                executed=False,
            ),
        )
        self.assertEqual(data["projects"][0]["path"], "source dir/WinDictate.csproj")
        self.assertEqual(data["projects"][0]["version"], "0.3.3")

    def test_dangerous_git_filter_is_never_run(self):
        self.seed()
        (self.root / ".gitattributes").write_text("*.txt filter=fixture\n")
        (self.root / "included.config").write_text(
            '[filter "fixture"]\n  clean = echo invoked > should-not-exist\n'
        )
        self.repo("config", "include.path", str(self.root / "included.config"))
        (self.root / "tracked.txt").write_text("changed")
        data, code = self.check()
        self.assertEqual(code, 1)
        self.assertEqual(data["git"]["state"], "custom_filters_skipped")
        self.assertFalse((self.root / "should-not-exist").exists())

    def test_cli_in_space_path(self):
        sha = self.seed()
        child = subprocess.run(
            [
                sys.executable,
                "-IB",
                preflight.__file__,
                str(self.root),
                "--expect",
                sha,
            ],
            capture_output=True,
            text=True,
        )
        self.assertEqual(child.returncode, 0)
        self.assertTrue(json.loads(child.stdout)["git"]["matches_expected"])
        self.assertEqual(child.stderr, "")

    def test_missing_argument_fails_closed(self):
        child = subprocess.run(
            [sys.executable, "-IB", preflight.__file__], capture_output=True, text=True
        )
        self.assertEqual(child.returncode, 2)
        self.assertEqual(json.loads(child.stdout), {"error": "empty_root"})


if __name__ == "__main__":
    unittest.main()
