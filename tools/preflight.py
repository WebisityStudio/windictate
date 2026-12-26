#!/usr/bin/env python3
"""Inspect a project root locally. Never fetch, build, install, or run a project SDK.

Exit 0 means a checkout with HEAD was inspected. With --expect, it also means
the full commit matched and the superproject was clean. Exit 1 indicates an
unverified checkout. Exit 2 indicates invalid input or an unavailable path.
SDK discovery and test candidates are informational. Build and test separately.
"""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

SHA = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})")
VERSION = re.compile(r"\d+\.\d+\.\d+(?:\.\d+)?(?:-[A-Za-z0-9.-]{1,35})?")
TEST = re.compile(
    r"^(?:test_.+\.py|.+\.Tests\.ps1|.+_test\.(?:go|py)|.+(?:Test|Tests|Spec)\.(?:cs|java|kt|swift)|.+[.](?:test|spec)\.[cm]?[jt]sx?)$",
    re.I,
)
PRIVATE = re.compile(
    r"(?i)(?:secret|password|credentials?|api[-_]?key|private[-_]?key|token|[a-z0-9_-]{40,})"
)
IGNORE = {
    "bin",
    "obj",
    "node_modules",
    "dist",
    "vendor",
    "target",
    "build",
    "venv",
    "__pycache__",
}


def safe(name):
    return (
        len(name) <= 200
        and not PRIVATE.search(name)
        and all(
            re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9._()+ -]*", part)
            for part in name.split("/")
        )
    )


def git(root, *args):
    # Ignore inherited repository selection, hooks, monitors, user filters and transports.
    env = {k: os.environ[k] for k in ("PATH", "SYSTEMROOT") if k in os.environ}
    env.update(
        GIT_OPTIONAL_LOCKS="0",
        GIT_NO_LAZY_FETCH="1",
        GIT_NO_REPLACE_OBJECTS="1",
        GIT_ALLOW_PROTOCOL="",
        GIT_TERMINAL_PROMPT="0",
        GIT_CONFIG_NOSYSTEM="1",
        GIT_CONFIG_GLOBAL=os.devnull,
        GIT_ATTR_NOSYSTEM="1",
        GIT_CEILING_DIRECTORIES=str(root.parent),
        LC_ALL="C",
    )
    exe = shutil.which("git", path=os.defpath) or shutil.which("git")
    if not exe:
        raise OSError
    proc = subprocess.run(
        [
            exe,
            "--no-pager",
            "-c",
            "core.fsmonitor=false",
            "-c",
            "core.hooksPath=" + os.devnull,
            *args,
        ],
        cwd=root,
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        timeout=12,
        check=True,
    )
    return proc.stdout


def distance(root, head, expected):
    """Return both directional counts for known full commits with common history."""
    if not head or not expected:
        return None
    if head == expected:
        return {"state": "equal", "ahead": 0, "behind": 0}
    try:
        if git(root, "rev-parse", "--is-shallow-repository").strip() != b"false":
            return {"state": "incomplete_history"}
        if git(root, "cat-file", "-t", expected).strip() != b"commit":
            return {"state": "not_a_commit"}
        git(root, "merge-base", head, expected)
        raw = git(root, "rev-list", "--left-right", "--count", head + "..." + expected)
        ahead, behind = map(int, raw.split())
        state = "diverged" if ahead and behind else ("ahead" if ahead else "behind")
        return {"state": state, "ahead": ahead, "behind": behind}
    except (OSError, ValueError, subprocess.SubprocessError):
        return {"state": "unknown_or_unrelated"}


def checkout(root, expected):
    if not (root / ".git").exists():
        return {"state": "no_checkout"}
    if (root / ".git").is_symlink():
        return {"state": "unsafe_git_link"}
    try:
        # A repository-defined clean filter could execute code just by checking status.
        try:
            git(
                root,
                "config",
                "--includes",
                "--name-only",
                "--get-regexp",
                r"^filter\.",
            )
        except subprocess.CalledProcessError as e:
            if e.returncode != 1:
                raise
        else:
            return {"state": "custom_filters_skipped"}
        data = git(
            root,
            "status",
            "--porcelain=v2",
            "--branch",
            "--ahead-behind",
            "--ignore-submodules=all",
            "-uall",
            "-z",
        )
        changes = dict(staged=0, unstaged=0, untracked=0, conflicts=0)
        meta = {}
        rows = iter(data.decode("utf-8", "replace").split("\0"))
        for row in rows:
            if row.startswith("# "):
                key, _, value = row[2:].partition(" ")
                meta[key] = value
            elif row.startswith("? "):
                changes["untracked"] += 1
            elif row.startswith("u "):
                changes["conflicts"] += 1
            elif row.startswith(("1 ", "2 ")):
                changes["staged"] += int(row[2] != ".")
                changes["unstaged"] += int(row[3] != ".")
                if row.startswith("2 "):
                    next(rows)
            elif row:
                raise ValueError
        head, branch = meta["branch.oid"], meta["branch.head"]
        if head == "(initial)":
            head = None
        elif not SHA.fullmatch(head):
            raise ValueError
        refs = {}
        omitted = 0
        lines = git(
            root,
            "for-each-ref",
            "--format=%(objectname) %(objecttype) %(refname)",
            "refs/heads",
            "refs/remotes",
            "refs/tags",
        ).decode("utf-8", "replace")
        for line in lines.splitlines():
            pair, _, ref = line.partition(" refs/")
            oid, kind = pair.split()
            if not safe(ref) or not SHA.fullmatch(oid) or len(refs) >= 48:
                omitted += 1
                continue
            if kind == "tag":
                # A tag object's ID and the commit it names are different.
                # Peel recursively and omit tags whose targets are trees or blobs.
                try:
                    oid = (
                        git(root, "rev-parse", "--verify", oid + "^{commit}")
                        .decode()
                        .strip()
                    )
                except subprocess.CalledProcessError:
                    omitted += 1
                    continue
            elif kind != "commit":
                omitted += 1
                continue
            if SHA.fullmatch(oid):
                refs[ref] = oid
            else:
                omitted += 1
        upstream = None
        if "branch.upstream" in meta:
            name = meta["branch.upstream"]
            upstream = {"ref": name if safe(name) else None, "cached": True}
            diff = re.fullmatch(r"\+(\d+) -(\d+)", meta.get("branch.ab", ""))
            if diff:
                upstream.update(ahead=int(diff[1]), behind=int(diff[2]))
        return dict(
            state="ready" if head else "unborn",
            head=head,
            branch=branch if safe(branch) else None,
            detached=branch == "(detached)",
            clean=not any(changes.values()),
            changes=changes,
            upstream=upstream,
            cached_refs=refs,
            omitted_refs=omitted,
            submodules_checked=False,
            matches_expected=(head == expected if expected else None),
            relative_to_expected=distance(root, head, expected),
        )
    except (
        OSError,
        ValueError,
        KeyError,
        IndexError,
        StopIteration,
        subprocess.SubprocessError,
    ):
        return {"state": "git_unavailable"}


def small(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError
    with path.open("rb") as handle:
        data = handle.read(512 * 1024 + 1)
    if len(data) > 512 * 1024:
        raise ValueError
    return data


def sdk(root):
    pin = root / "global.json"
    requested = None
    state = "absent"
    if pin.exists() or pin.is_symlink():
        try:
            requested = json.loads(small(pin).decode("utf-8-sig"))["sdk"]["version"]
            if not VERSION.fullmatch(requested):
                raise ValueError
            state = "pinned"
        except (OSError, KeyError, ValueError, TypeError, RecursionError):
            return {"pin": "invalid_or_unreadable"}
    command = shutil.which("dotnet")
    base = Path.home()
    roots = [("home", base / ".dotnet")]
    if command:
        roots.insert(0, ("PATH", Path(command).resolve().parent))
    if requested:
        roots.append(
            (
                "windictate_cache",
                base / ".cache" / "windictate" / ("dotnet-" + requested),
            )
        )
    available = {}
    for label, folder in roots:
        host = folder / ("dotnet.exe" if os.name == "nt" else "dotnet")
        if host.is_file() and os.access(host, os.X_OK):
            versions = sorted(
                p.name
                for p in (folder / "sdk").glob("*")
                if VERSION.fullmatch(p.name) and (p / "dotnet.dll").is_file()
            )
            if versions:
                available[label] = versions
    exact = [key for key, versions in available.items() if requested in versions]
    return dict(
        pin=state,
        requested=requested,
        available=available,
        exact_sources=exact,
        exact_present=bool(exact) if requested else None,
        executed=False,
    )


def project(path, relative):
    xml = small(path)
    if b"<!DOCTYPE" in xml.upper():
        raise ValueError
    tree = ET.fromstring(xml)
    tags = {}
    packages = set()
    for node in tree.iter():
        tag = node.tag.rsplit("}", 1)[-1]
        if tag == "PackageReference":
            packages.add(node.get("Include", "").lower())
        elif node.text:
            tags[tag] = node.text.strip()
    tfms = (
        tags.get("TargetFrameworks", tags.get("TargetFramework", "")).lower().split(";")
    )
    windows = all("-windows" in t for t in tfms) or any(
        tags.get(k, "").lower() == "true" for k in ("UseWPF", "UseWindowsForms")
    )
    is_test = (
        "microsoft.net.test.sdk" in packages
        or tags.get("IsTestProject", "").lower() == "true"
        or bool(re.search(r"(?:^|[./])tests?(?:[./]|$)", relative, re.I))
    )
    result = dict(path=relative, test_candidate=is_test, windows_only=windows)
    if VERSION.fullmatch(tags.get("Version", "")):
        result["version"] = tags["Version"]
    return result


def inventory(root):
    projects = []
    counts = dict(
        candidate_files=0, candidate_projects=0, windows_only_projects=0, executed=False
    )
    warnings = dict(incomplete=False, omitted_projects=0)

    def failed(_):
        warnings["incomplete"] = True

    for index, (parent, dirs, files) in enumerate(os.walk(root, onerror=failed)):
        if index >= 10000:
            failed(None)
            break
        folder = Path(parent)
        if folder != root and (folder / ".git").exists():
            dirs.clear()
            continue
        dirs[:] = sorted(
            d
            for d in dirs
            if d not in IGNORE
            and not d.startswith(".")
            and not (folder / d).is_symlink()
        )
        for name in sorted(files):
            if TEST.fullmatch(name) and not (folder / name).is_symlink():
                counts["candidate_files"] += 1
            if not name.endswith(".csproj"):
                continue
            rel = (folder / name).relative_to(root).as_posix()
            try:
                if not safe(rel) or len(projects) >= 48:
                    raise ValueError
                info = project(folder / name, rel)
            except (OSError, ValueError, LookupError, ET.ParseError):
                warnings["omitted_projects"] += 1
                continue
            projects.append(info)
            if info["test_candidate"]:
                counts["candidate_projects"] += 1
                counts["windows_only_projects"] += int(info["windows_only"])
    return projects, counts, warnings


def inspect(path, expected=None):
    path = os.fspath(path)
    if expected is not None and not SHA.fullmatch(expected):
        return {"error": "invalid_expected_commit"}, 2
    if not path or not path.strip():
        return {"error": "empty_root"}, 2
    try:
        root = Path(path).expanduser().resolve(strict=True)
        if not root.is_dir():
            return {"error": "not_directory"}, 2
        repo = checkout(root, expected)
        projects, tests, warnings = inventory(root)
        result = dict(
            git=repo,
            dotnet=sdk(root),
            projects=projects,
            tests=tests,
            inventory=warnings,
        )
    except (OSError, RuntimeError, ValueError):
        return {"error": "unavailable_root"}, 2
    success = repo["state"] == "ready" and (
        not expected or (repo["matches_expected"] and repo["clean"])
    )
    return result, 0 if success else 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "root", nargs="?", default="", help="Explicit project directory"
    )
    parser.add_argument(
        "--expect", help="Require this full commit and a clean checkout"
    )
    args = parser.parse_args()
    data, code = inspect(args.root, args.expect)
    print(json.dumps(data, sort_keys=True, indent=2))
    sys.exit(code)
