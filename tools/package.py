#!/usr/bin/env python3
"""Verify a WinDictate pilot ZIP against a local commit without extracting files.

Checks consistency and source identity. Check GitHub attestation separately
before relying on the provenance of the compiled binaries.
"""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import subprocess
import sys
import threading
import xml.etree.ElementTree as ET
import zipfile
import zlib

MIB = 1024 * 1024
MAX_ZIP = 1024 * MIB
MAX_SOURCE = 32 * MIB
SUMS = "05-Release/SHA256SUMS.txt"
MANIFEST = "05-Release/RELEASE-MANIFEST.json"
RECORD = "02-Source/SOURCE_COMMIT.txt"
PROJECT = "src/WinDictate/WinDictate.csproj"
MODELS = "01-Runtime/win-x64/models/"
STEM = "WinDictate-Restricted-Pilot-"
MALFORMED_INPUT = (
    OSError,
    ValueError,
    KeyError,
    RuntimeError,
    OverflowError,
    EOFError,
    zipfile.BadZipFile,
    ET.ParseError,
    struct.error,
    zlib.error,
    subprocess.SubprocessError,
)


class Failure(Exception):
    """Only constant, non-sensitive error codes go in the report."""


def require(ok, code):
    if not ok:
        raise Failure(code)


def unique_keys(pairs):
    fields = dict(pairs)
    require(len(fields) == len(pairs), "duplicate_metadata")
    return fields


def sha256(stream):
    digest = hashlib.sha256()
    for chunk in iter(lambda: stream.read(MIB), b""):
        digest.update(chunk)
    return digest.hexdigest()


def open_zip(stream):
    # Check the ordinary ZIP end record before zipfile loads the central directory.
    # Pilot packages use no ZIP64 and have either no comment or a 40-byte Git ID.
    stream.seek(0, os.SEEK_END)
    size = stream.tell()
    stream.seek(max(0, size - 64))
    tail = stream.read(64)
    pos = tail.rfind(b"PK\x05\x06")
    require(0 <= pos <= len(tail) - 22, "bad_zip")
    _, disk, start, local, count, length, offset, comment = struct.unpack_from(
        "<4s4H2LH", tail, pos
    )
    require(
        disk == start == 0
        and local == count
        and count <= 4096
        and length <= 2 * MIB
        and len(tail) - pos == 22 + comment
        and offset + length + 22 + comment == size,
        "zip_limits",
    )
    return zipfile.ZipFile(stream)


def index(archive, prefix, source=False):
    entries = {}
    seen = set()
    total = 0
    for item in archive.infolist():
        name = item.filename
        require(
            name.startswith(prefix)
            and name == item.orig_filename
            and len(name) <= 360
            and not any(part in ("", ".", "..") for part in name.rstrip("/").split("/"))
            and not re.search(r"[\\:\x00-\x1f]", name)
            and not stat.S_ISLNK(item.external_attr >> 16)
            and item.compress_type in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED)
            and not item.flag_bits & 1,
            "unsafe_zip_entry",
        )
        key = name.rstrip("/").casefold()
        require(key not in seen, "duplicate_entry")
        seen.add(key)
        total += item.file_size
        require(total <= (96 * MIB if source else 1536 * MIB), "zip_limits")
        if item.is_dir():
            require(source and item.file_size == 0, "extra_directory")
        entries[name[len(prefix) :]] = item
    return entries


def read_small(archive, entries, name, limit=MIB):
    require(
        name in entries and entries[name].file_size <= limit, "missing_or_large_record"
    )
    return archive.read(entries[name])


def git(root, *args, limit=MAX_SOURCE, config_check=False):
    env = {k: os.environ[k] for k in ("PATH", "SYSTEMROOT") if k in os.environ}
    env.update(
        GIT_CONFIG_GLOBAL=os.devnull,
        GIT_CONFIG_NOSYSTEM="1",
        GIT_ATTR_NOSYSTEM="1",
        GIT_ALLOW_PROTOCOL="",
        GIT_NO_LAZY_FETCH="1",
        GIT_OPTIONAL_LOCKS="0",
        GIT_CEILING_DIRECTORIES=str(root.parent),
        GIT_TERMINAL_PROMPT="0",
        GIT_NO_REPLACE_OBJECTS="1",
        LC_ALL="C",
    )
    exe = shutil.which("git", path=os.defpath) or shutil.which("git")
    require(exe, "git_unavailable")
    cmd = [
        exe,
        "--no-pager",
        "-c",
        "core.fsmonitor=false",
        "-c",
        "core.hooksPath=" + os.devnull,
        *args,
    ]
    with subprocess.Popen(
        cmd,
        cwd=root,
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
    ) as proc:
        timer = threading.Timer(35, proc.kill)
        timer.start()
        try:
            data = proc.stdout.read(limit + 1)
            if len(data) > limit:
                proc.kill()
                raise Failure("git_export_limit")
            code = proc.wait()
        finally:
            timer.cancel()
        if config_check:
            require(code == 1 and not data, "custom_filter_or_config_error")
        else:
            require(code == 0, "git_export_unavailable")
        return data


def verify_source(root, payload, prefix, commit, version):
    require(
        (root / ".git").exists() and not (root / ".git").is_symlink(), "no_checkout"
    )
    git(
        root,
        "config",
        "--includes",
        "--name-only",
        "--get-regexp",
        r"^filter\.",
        limit=4096,
        config_check=True,
    )
    with open_zip(io.BytesIO(payload)) as source:
        entries = index(source, prefix, source=True)
        require(source.comment == commit.encode(), "source_revision")
        xml = read_small(source, entries, PROJECT)
        require(b"<!DOCTYPE" not in xml.upper(), "invalid_project")
        try:
            project = ET.fromstring(xml)
        except LookupError as exc:
            raise Failure("invalid_project") from exc
        require(project.findtext("./PropertyGroup/Version") == version, "source_version")
        files = [name for name, item in entries.items() if not item.is_dir()]
        mismatches = {}
        for mode, auto in (("lf", "false"), ("crlf", "true")):
            exported = git(
                root,
                "-c",
                "core.autocrlf=" + auto,
                "-c",
                "core.eol=" + mode,
                "archive",
                "--format=zip",
                "--prefix=" + prefix,
                commit,
            )
            with open_zip(io.BytesIO(exported)) as reference:
                expected = index(reference, prefix, source=True)
                require(
                    reference.comment == commit.encode()
                    and entries.keys() == expected.keys(),
                    "source_inventory",
                )
                mismatches[mode] = sum(
                    source.read(entries[n]) != reference.read(expected[n])
                    for n in files
                )
        matches = [mode for mode, count in mismatches.items() if count == 0]
        require(matches, "source_bytes")
        model = json.loads(
            read_small(source, entries, "pilot/model.json"), object_pairs_hook=unique_keys
        )
        return dict(
            source_files=len(files),
            source_export="both" if len(matches) == 2 else matches[0],
            lf_byte_mismatches=mismatches["lf"],
        ), model


def model_files(records):
    require(isinstance(records, list) and records, "model_metadata")
    files = {}
    for record in records:
        require(isinstance(record, dict), "model_metadata")
        name = record.get("fileName")
        size = record.get("sizeBytes")
        digest = record.get("sha256")
        require(
            isinstance(name, str)
            and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", name)
            and name not in files
            and type(size) is int
            and size > 0
            and isinstance(digest, str)
            and re.fullmatch("[0-9a-f]{64}", digest),
            "model_metadata",
        )
        files[name] = (size, digest)
    return files


def verify_models(model, metadata, entries, hashes):
    require(isinstance(model, dict), "model_metadata")
    pinned = model_files(model.get("files"))
    primary = model.get("fileName")
    total = sum(size for size, _ in pinned.values())
    # ReleaseKit records the primary file's digest but the whole bundle's size.
    require(
        model_files(metadata.get("modelFiles")) == pinned
        and isinstance(primary, str)
        and primary in pinned
        and metadata.get("modelFile") == primary
        and metadata.get("modelSha256") == model.get("sha256") == pinned[primary][1]
        and type(model.get("sizeBytes")) is int
        and type(metadata.get("modelSizeBytes")) is int
        and metadata["modelSizeBytes"] == model["sizeBytes"] == total,
        "model_metadata",
    )
    actual = {name for name in entries if name.casefold().startswith(MODELS.casefold())}
    require(actual == {MODELS + name for name in pinned}, "model_inventory")
    for name, (size, digest) in pinned.items():
        require(entries[MODELS + name].file_size == size, "model_size")
        # Each digest in hashes has already been checked against the streamed bytes.
        require(hashes[MODELS + name] == digest, "model_digest")


def verify(root, path, commit):
    require(re.fullmatch(r"[a-f0-9]{40}", commit), "invalid_commit")
    match = re.fullmatch(STEM + r"(\d+\.\d+\.\d+)-Submission\.zip", path.name)
    require(match, "invalid_package_name")
    version = match[1]
    sidecar = path.with_name(path.name + ".sha256")
    require(
        sidecar.is_file()
        and not sidecar.is_symlink()
        and sidecar.stat().st_size <= 512,
        "missing_sidecar",
    )
    check = sidecar.read_text(encoding="utf-8-sig").strip().split()
    require(len(check) == 2 and check[1] == path.name, "sidecar_name")
    require(
        path.is_file() and not path.is_symlink() and path.stat().st_size <= MAX_ZIP,
        "zip_limits",
    )
    with path.open("rb") as stream:
        digest = sha256(stream)
        require(check[0].lower() == digest, "sidecar_digest")
        with open_zip(stream) as archive:
            entries = index(archive, path.stem + "/")
            hashes = {}
            for line in (
                read_small(archive, entries, SUMS).decode("utf-8-sig").splitlines()
            ):
                h, sep, name = line.partition("  ")
                require(
                    sep
                    and re.fullmatch("[a-fA-F0-9]{64}", h)
                    and name not in hashes
                    and name != SUMS,
                    "invalid_checksums",
                )
                hashes[name] = h.lower()
            require(set(hashes) | {SUMS} == set(entries), "checksum_inventory")
            for name, h in hashes.items():
                with archive.open(entries[name]) as item:
                    require(sha256(item) == h, "member_digest")
            metadata = json.loads(
                read_small(archive, entries, MANIFEST), object_pairs_hook=unique_keys
            )
            require(
                isinstance(metadata, dict)
                and metadata.get("sourceCommit") == commit
                and metadata.get("sourceTreeClean") is True
                and metadata.get("unitTestsPassed", True) is True
                and metadata.get("releaseCandidate", True) is True
                and metadata.get("version") == version
                and metadata.get("targetRuntime") == "win-x64",
                "release_metadata",
            )
            for ext, field in (
                ("exe", "executableSha256"),
                ("dll", "programDllSha256"),
            ):
                key = "01-Runtime/win-x64/WinDictate." + ext
                require(
                    key in hashes and hashes[key] == metadata.get(field),
                    "binary_metadata",
                )
            lines = (
                read_small(archive, entries, RECORD).decode("utf-8-sig").splitlines()
            )
            for key, value in (("Commit", commit), ("Version", version)):
                require(
                    [s for s in lines if s.startswith(key + ":")]
                    == [key + ": " + value],
                    "source_metadata",
                )
            stem = STEM + version + "-source"
            payload = read_small(
                archive, entries, "02-Source/" + stem + ".zip", MAX_SOURCE
            )
            info, model = verify_source(root, payload, stem + "/", commit, version)
            verify_models(model, metadata, entries, hashes)
    return dict(
        verified=True,
        version=version,
        source_commit=commit,
        sha256=digest,
        checksums=len(hashes),
        source_tree_clean=True,
        **info,
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root")
    parser.add_argument("zip")
    parser.add_argument("--expect", required=True)
    args = parser.parse_args()
    try:
        require(args.root.strip() and args.zip.strip(), "empty_path")
        data = verify(
            Path(args.root).expanduser().resolve(strict=True),
            Path(args.zip).expanduser(),
            args.expect,
        )
    except Failure as problem:
        data = dict(verified=False, error=str(problem))
    except MALFORMED_INPUT:
        data = dict(verified=False, error="unavailable_or_malformed")
    print(json.dumps(data, sort_keys=True))
    return 0 if data["verified"] else 1


if __name__ == "__main__":
    sys.exit(main())
