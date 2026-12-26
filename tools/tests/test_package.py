"""Offline WinDictate fixtures. Each tamper scenario recomputes the outer SHA-256."""

import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from tools import package


def digest(data):
    return hashlib.sha256(data).hexdigest()


class PackageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve() / "local source"
        project = self.root / package.PROJECT
        project.parent.mkdir(parents=True)
        project.write_bytes(
            b"<Project>\n<PropertyGroup><Version>0.3.3</Version></PropertyGroup>\n</Project>\n"
        )
        self.models = {"encoder.onnx": b"model", "vocab.txt": b"v"}
        self.model = dict(
            fileName="encoder.onnx",
            sizeBytes=6,
            sha256=digest(b"model"),
            files=[
                dict(fileName=name, sizeBytes=len(data), sha256=digest(data))
                for name, data in self.models.items()
            ],
        )
        self.record = self.root / "pilot/model.json"
        self.record.parent.mkdir()
        self.record.write_text(json.dumps(self.model))
        (self.root / "readme.txt").write_bytes(b"fixture\nline two\n")
        (self.root / "binary.bin").write_bytes(b"\x00binary\r\n")
        self.git("init", "-q")
        self.git("add", ".")
        self.git("commit", "-qm", "fixture")
        self.commit = self.git("rev-parse", "HEAD").decode().strip()
        self.base = package.STEM + "0.3.3"
        self.file = self.root.parent / (self.base + "-Submission.zip")
        self.side = Path(str(self.file) + ".sha256")

    def git(self, *args):
        env = dict(
            PATH=os.environ["PATH"],
            GIT_CONFIG_NOSYSTEM="1",
            GIT_CONFIG_GLOBAL=os.devnull,
        )
        return subprocess.check_output(
            [
                "git",
                "-c",
                "core.hooksPath=" + os.devnull,
                "-c",
                "user.name=Test",
                "-c",
                "user.email=fixture@example.com",
                *args,
            ],
            cwd=self.root,
            env=env,
            stderr=subprocess.DEVNULL,
        )

    def make(
        self,
        windows=False,
        change=None,
        extra=False,
        clean=True,
        bad_hash=False,
        metadata_version="0.3.3",
        source_extra=False,
        source_record=None,
        duplicate=False,
        models=None,
        manifest_fields=None,
    ):
        prefix = self.base + "-source/"
        snapshot = self.git(
            "-c",
            "core.autocrlf=" + ("true" if windows else "false"),
            "archive",
            "--prefix=" + prefix,
            "--format=zip",
            self.commit,
        )
        if change is not None or source_extra:
            buffer = io.BytesIO()
            with (
                zipfile.ZipFile(io.BytesIO(snapshot)) as archive,
                zipfile.ZipFile(buffer, "w") as new,
            ):
                new.comment = archive.comment
                for info in archive.infolist():
                    data = archive.read(info)
                    if change and info.filename == prefix + change[0]:
                        data = change[1]
                    new.writestr(info, data)
                if source_extra:
                    new.writestr(prefix + "extra.txt", b"extra")
            snapshot = buffer.getvalue()
        metadata = dict(
            sourceCommit=self.commit,
            sourceTreeClean=clean,
            version=metadata_version,
            targetRuntime="win-x64",
            executableSha256=digest(b"exe"),
            programDllSha256=digest(b"dll"),
            modelFile=self.model["fileName"],
            modelSizeBytes=self.model["sizeBytes"],
            modelSha256=self.model["sha256"],
            modelFiles=self.model["files"],
        )
        if manifest_fields is not None:
            metadata.update(manifest_fields)
        entries = {
            package.MANIFEST: json.dumps(metadata).encode(),
            package.RECORD: f"Commit: {source_record or self.commit}\nVersion: 0.3.3\n".encode(),
            "01-Runtime/win-x64/WinDictate.exe": b"exe",
            "01-Runtime/win-x64/WinDictate.dll": b"dll",
            "02-Source/" + self.base + "-source.zip": snapshot,
        }
        for name, data in (self.models if models is None else models).items():
            entries["01-Runtime/win-x64/models/" + name] = data
        if duplicate:
            entries[package.MANIFEST] = (
                b'{"sourceTreeClean": false, ' + entries[package.MANIFEST][1:]
            )
        entries[package.SUMS] = "".join(
            f"{digest(data)}  {name}\n" for name, data in entries.items()
        ).encode()
        if bad_hash:
            entries["01-Runtime/win-x64/WinDictate.exe"] = b"broken"
        if extra:
            entries["surprise.txt"] = b"x"
        with zipfile.ZipFile(self.file, "w") as outer:
            for name, payload in entries.items():
                outer.writestr(self.file.stem + "/" + name, payload)
        self.side.write_text(
            digest(self.file.read_bytes()) + "  " + self.file.name + "\n"
        )

    def check(self):
        return package.verify(self.root, self.file, self.commit)

    def test_exact_windows_export_after_naive_mismatch_and_mac_control(self):
        self.make(windows=True)
        with zipfile.ZipFile(self.file) as z:
            source = z.read(next(n for n in z.namelist() if n.endswith("-source.zip")))
        with zipfile.ZipFile(io.BytesIO(source)) as z:
            archived = z.read(self.base + "-source/readme.txt")
            self.assertNotEqual(archived, (self.root / "readme.txt").read_bytes())
            self.assertEqual(archived, b"fixture\r\nline two\r\n")
        d = self.check()
        self.assertEqual((d["source_export"], d["lf_byte_mismatches"]), ("crlf", 2))
        self.make()
        self.assertEqual(self.check()["source_export"], "lf")

    def test_changed_source_even_after_rehashing(self):
        self.make(True, change=("readme.txt", b"changed\r\nline two\r\n"))
        with self.assertRaisesRegex(package.Failure, "source_bytes"):
            self.check()

    def test_mixed_exports_are_not_one_exact_export(self):
        self.make(True, change=("readme.txt", b"fixture\nline two\n"))
        with self.assertRaisesRegex(package.Failure, "source_bytes"):
            self.check()

    def test_binary_newlines_are_data(self):
        self.make(change=("binary.bin", b"\x00binary\n"))
        with self.assertRaisesRegex(package.Failure, "source_bytes"):
            self.check()

    def test_pinned_source_is_independent_of_the_working_tree(self):
        self.make()
        (self.root / "readme.txt").write_bytes(b"new checkout\n")
        self.record.write_text("{}")
        self.git("commit", "-am", "later", "-q")
        self.assertTrue(self.check()["verified"])

    def test_model_bytes_and_inventory_must_match_even_after_rehashing(self):
        for models, code in [
            ({}, "model_inventory"),
            ({"encoder.onnx": b"model"}, "model_inventory"),
            ({**self.models, "extra.onnx": b"x"}, "model_inventory"),
            ({**self.models, "vocab.txt": b"x"}, "model_digest"),
            ({**self.models, "encoder.onnx": b"cut"}, "model_size"),
        ]:
            with self.subTest(models=models):
                self.make(models=models)
                with self.assertRaisesRegex(package.Failure, code):
                    self.check()

        # An attacker can also replace the manifest, but not the pinned commit.
        encoder, vocab = self.model["files"]
        self.make(
            models={**self.models, "vocab.txt": b"x"},
            manifest_fields=dict(modelFiles=[encoder, dict(vocab, sha256=digest(b"x"))]),
        )
        with self.assertRaisesRegex(package.Failure, "model_metadata"):
            self.check()

    def test_missing_or_malformed_model_manifest(self):
        encoder, vocab = self.model["files"]
        for values in [
            dict(modelFiles=None),
            dict(modelFiles=[]),
            dict(modelFiles=[encoder]),
            dict(modelFiles=[encoder, vocab, vocab]),
            dict(modelFiles=[encoder, None]),
            dict(modelFiles=[encoder, dict(vocab, sizeBytes=True)]),
            dict(modelFiles=[encoder, dict(vocab, sha256="bad")]),
            dict(modelFiles=[encoder, dict(vocab, fileName="../vocab.txt")]),
            dict(modelFile="vocab.txt"),
            dict(modelSizeBytes=5),
            dict(modelSha256=digest(b"v")),
        ]:
            with self.subTest(manifest=values):
                self.make(manifest_fields=values)
                with self.assertRaisesRegex(package.Failure, "model_metadata"):
                    self.check()

    def test_source_model_record_must_be_present_and_valid(self):
        self.make(change=("pilot/model.json", b"{}"))
        with self.assertRaisesRegex(package.Failure, "source_bytes"):
            self.check()
        for content, code in [
            ('{"files": [], "files": []}', "duplicate_metadata"),
            ("[]", "model_metadata"),
            (json.dumps(dict(self.model, files=[])), "model_metadata"),
            (json.dumps(dict(self.model, sizeBytes=5)), "model_metadata"),
            (None, "missing_or_large_record"),
        ]:
            with self.subTest(content=content):
                if content is None:
                    self.record.unlink()
                else:
                    self.record.write_text(content)
                self.git("commit", "-qam", "invalid pinned model")
                self.commit = self.git("rev-parse", "HEAD").decode().strip()
                self.make()
                with self.assertRaisesRegex(package.Failure, code):
                    self.check()

    def test_zip_size_limit_before_reading(self):
        self.make()
        with (
            patch.object(package, "MAX_ZIP", 128),
            self.assertRaisesRegex(package.Failure, "zip_limits"),
        ):
            self.check()

    def test_metadata_and_inventory_checks(self):
        for kwargs, why in [
            (dict(clean=False), "release_metadata"),
            (dict(duplicate=True), "duplicate_metadata"),
            (dict(metadata_version="0.3.2"), "release_metadata"),
            (dict(source_record="1" * 40), "source_metadata"),
            (dict(extra=True), "checksum_inventory"),
            (dict(source_extra=True), "source_inventory"),
            (dict(bad_hash=True), "member_digest"),
        ]:
            with self.subTest(reason=why):
                self.make(**kwargs)
                with self.assertRaisesRegex(package.Failure, why):
                    self.check()

    def test_release_flags_must_be_true_when_declared(self):
        flags = dict(unitTestsPassed=True, releaseCandidate=True)
        self.make(manifest_fields=flags)
        self.assertTrue(self.check()["verified"])
        for key in ("unitTestsPassed", "releaseCandidate", "sourceTreeClean"):
            for value in (False, None, 1, "true"):
                with self.subTest(key=key, value=value):
                    self.make(manifest_fields={**flags, key: value})
                    with self.assertRaisesRegex(package.Failure, "release_metadata"):
                        self.check()

    def test_wrong_revision_and_sidecar(self):
        self.make()
        with self.assertRaisesRegex(package.Failure, "release_metadata"):
            package.verify(self.root, self.file, "0" * 40)
        self.side.write_text("0" * 64 + "  " + self.file.name)
        with self.assertRaisesRegex(package.Failure, "sidecar_digest"):
            self.check()

    def test_cli_fails_without_leaking_paths_or_extracting(self):
        self.make(extra=True)
        self.assert_cli_failure("checksum_inventory")

    def test_unknown_project_encoding_is_a_structured_error(self):
        xml = b'<?xml version="1.0" encoding="missing-encoding"?><Project/>'
        self.make(change=(package.PROJECT, xml))
        self.assert_cli_failure("invalid_project")

    def test_malformed_xml_is_a_structured_error(self):
        self.make(change=(package.PROJECT, b"<Project>"))
        self.assert_cli_failure("unavailable_or_malformed")

    def assert_cli_failure(self, error):
        before = set(self.root.parent.rglob("*"))
        p = subprocess.run(
            [
                sys.executable,
                "-IB",
                package.__file__,
                str(self.root),
                str(self.file),
                "--expect",
                self.commit,
            ],
            capture_output=True,
            text=True,
        )
        self.assertEqual(p.returncode, 1)
        self.assertEqual(p.stderr, "")
        self.assertEqual(json.loads(p.stdout), dict(verified=False, error=error))
        self.assertEqual(before, set(self.root.parent.rglob("*")))


if __name__ == "__main__":
    unittest.main()
