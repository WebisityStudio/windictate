"""Small offline fixture for the Windows evidence reviewer."""

import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zipfile

from tools import package, review


def digest(data):
    return hashlib.sha256(data).hexdigest()


class ReviewTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name).resolve()
        self.root = self.folder / "sample root"
        self.base = package.STEM + "0.3.3"
        self.path = self.folder / (self.base + "-Submission.zip")
        self.notes = self.folder / "CI-VERIFICATION.md"
        self.scan = self.folder / "MALWARE-SCAN.txt"
        self.expected = "Send the example to our demo group."
        self.actual = "Send an example to our demo group."
        self.model = dict(fileName="encoder.onnx", sizeBytes=5, sha256=digest(b"model"))
        for name, content in {
            package.PROJECT: "<Project><PropertyGroup><Version>0.3.3</Version></PropertyGroup></Project>",
            "pilot/model.json": json.dumps(dict(self.model, files=[self.model])),
            review.FLOW: "  $synth.Speak('" + self.expected + "')\n",
            review.SMOKE: 'foreach (string word in new[] { "send", "example", "demo", "group" })\n'
            "  Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);\n",
        }.items():
            f = self.root / name
            f.parent.mkdir(exist_ok=True, parents=True)
            f.write_text(content)
        self.git("init", "-q")
        self.git("add", ".")
        self.git("commit", "-qm", "synthetic")
        self.commit = self.git("rev-parse", "HEAD").decode().strip()
        # A changed working copy must not alter the reference speech.
        (self.root / review.FLOW).write_text("  $synth.Speak('" + self.actual + "')\n")
        self.make_zip()
        self.notes.write_text(f"""# Windows verification of {self.path.stem}
Commit {self.commit}, run 123 on Microsoft Windows Server 2025 Fixture.
## Windows tests
- microphone-api: checked: 0 microphone(s) listed through winmm.dll; none present, so the format was not checked
- offline-transcription: checked: the packaged ONNX engine and demo model transcribed 4.7 s of synthesised speech correctly in 0.4 s (model check and load 2.1 s, 4 logical processors). Transcript: "{self.actual}"
## Network audit
- Windows Filtering Platform connection events during the run: 37 in total, 1 for the control (curl.exe), **0 for WinDictate.exe**.
## Malware scan
- Microsoft Defender, signatures 1.2.3, with the runner's exclusions removed and archive scanning on. Control file detected by the scan (exit code 2). ZIP: exit code 0; unpacked package: exit code 0 (0 = no threats).
""")
        self.scan.write_text(f"""Microsoft Defender scan of {self.path.name} (archive contents included) and of the unpacked package
AntivirusSignatureVersion    : 1.2.3
Control: the standard harmless antivirus test file was detected by the scan (exit code 2).
ZIP scan (exit code 0; 0 = no threats):
Folder scan (exit code 0; 0 = no threats):
""")

    def git(self, *args):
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
            env=dict(
                PATH=os.environ["PATH"],
                GIT_CONFIG_NOSYSTEM="1",
                GIT_CONFIG_GLOBAL=os.devnull,
            ),
            stderr=subprocess.DEVNULL,
        )

    def make_zip(self, cert=False):
        exe = bytearray(512)
        exe[:2] = b"MZ"
        struct.pack_into("<I", exe, 60, 64)
        exe[64:70] = b"PE\0\0\x64\x86"
        struct.pack_into("<H", exe, 84, 240)
        struct.pack_into("<H", exe, 88, 0x20B)
        struct.pack_into("<I", exe, 196, 16)
        if cert:
            struct.pack_into("<II", exe, 232, 400, 32)
        fields = dict(
            sourceCommit=self.commit,
            sourceTreeClean=True,
            version="0.3.3",
            targetRuntime="win-x64",
            executableSha256=digest(exe),
            programDllSha256=digest(b"dll"),
            modelFile=self.model["fileName"],
            modelSizeBytes=self.model["sizeBytes"],
            modelSha256=self.model["sha256"],
            modelFiles=[self.model],
        )
        members = {
            package.MANIFEST: json.dumps(fields).encode(),
            review.EXE: bytes(exe),
            review.EXE[:-3] + "dll": b"dll",
            "01-Runtime/win-x64/models/encoder.onnx": b"model",
            package.RECORD: f"Commit: {self.commit}\nVersion: 0.3.3\n".encode(),
            "02-Source/" + self.base + "-source.zip": self.git(
                "-c",
                "core.autocrlf=true",
                "archive",
                "--format=zip",
                "--prefix=" + self.base + "-source/",
                self.commit,
            ),
        }
        members[package.SUMS] = "".join(
            f"{digest(v)}  {k}\n" for k, v in members.items()
        ).encode()
        with zipfile.ZipFile(self.path, "w") as z:
            for name, data in members.items():
                z.writestr(self.path.stem + "/" + name, data)
        Path(str(self.path) + ".sha256").write_text(
            digest(self.path.read_bytes()) + "  " + self.path.name
        )

    def check(self):
        return review.review(self.root, self.path, self.commit)

    def _run_cli(self):
        return subprocess.run(
            [
                sys.executable,
                "-IB",
                review.__file__,
                str(self.root),
                str(self.path),
                "--expect",
                self.commit,
            ],
            capture_output=True,
            text=True,
        )

    def test_cli_distinguishes_exact_speech_and_avoids_paths(self):
        before = set(self.folder.rglob("*"))
        p = self._run_cli()
        self.assertEqual((p.returncode, p.stderr), (0, ""))
        result = json.loads(p.stdout)
        self.assertTrue(result["recorded_checks_passed"])
        speech = result["speech"]
        self.assertTrue(speech["keyword_pass"])
        self.assertEqual(speech["matched"], 4)
        self.assertFalse(speech["verbatim"])
        self.assertEqual(speech["microphone_devices"], 0)
        self.assertFalse(speech["live_voice_verified"])
        self.assertFalse(result["attestation_verified"])
        self.assertFalse(result["signing"]["embedded_certificate_table"])
        self.assertTrue(result["defender"]["report_cross_checked"])
        self.assertEqual(result["network"]["application_events"], 0)
        for fragment in (
            self.expected,
            self.actual,
            "example",
            str(self.folder),
            "Fixture",
        ):
            self.assertNotIn(fragment, p.stdout)
        self.assertEqual(before, set(self.folder.rglob("*")))

    def test_current_keyword_wording_and_four_part_signature(self):
        self.notes.write_text(
            self.notes.read_text()
            .replace("correctly in", "and matched all keywords in")
            .replace("1.2.3,", "1.2.3.4,")
            + "- offline-verbatim: different from the pilot sentence\n"
        )
        self.scan.write_text(self.scan.read_text().replace("1.2.3", "1.2.3.4"))
        d = self.check()
        self.assertTrue(d["recorded_checks_passed"])
        self.assertFalse(d["speech"]["verbatim"])
        self.notes.write_text(self.notes.read_text().replace(self.actual, "Other."))
        self.assertFalse(self.check()["recorded_checks_passed"])

    def test_verbatim_note_must_agree_with_the_actual_transcript(self):
        self.notes.write_text(
            self.notes.read_text() + "- offline-verbatim: exact match to the pilot sentence\n"
        )
        with self.assertRaisesRegex(package.Failure, "speech_conflict"):
            self.check()
        self.notes.write_text(self.notes.read_text().replace(self.actual, self.expected))
        self.assertTrue(self.check()["speech"]["verbatim"])

    def test_exact_speech_does_not_prove_live_capture_or_signer_trust(self):
        self.make_zip(cert=True)
        self.notes.write_text(
            self.notes.read_text()
            .replace(self.actual, self.expected)
            .replace("0 microphone", "1 microphone")
            .replace(
                "none present, so the format was not checked",
                "16 kHz mono accepted by the default one",
            )
        )
        d = self.check()
        self.assertTrue(d["speech"]["verbatim"])
        self.assertFalse(d["speech"]["live_voice_verified"])
        self.assertTrue(d["signing"]["embedded_certificate_table"])
        self.assertFalse(d["signing"]["signer_trust_verified"])

    def test_missing_or_conflicting_evidence(self):
        original = self.notes.read_text()
        for old, new, code in [
            (self.commit, "a" * 40, "evidence_commit"),
            (self.path.stem, "wrong", "evidence_package"),
            ("0 microphone", "1 microphone", "microphone_conflict"),
            ("1 for the control", "0 for the control", "network_control"),
            ("- offline-transcription:", "- skipped:", "speech_evidence"),
            ("4.7 s", "... s", "speech_evidence"),
            ("4.7 s", "4.70 s", "speech_evidence"),
            ("0.4 s", "0..4 s", "speech_evidence"),
            ("2.1 s", ". s", "speech_evidence"),
            ("ZIP: exit code 0", "ZIP: exit code 2", "scanner_result"),
            ("- Microsoft Defender,", "- **Inconclusive**", "inconclusive_evidence"),
        ]:
            with self.subTest(code=code):
                self.notes.write_text(original.replace(old, new))
                with self.assertRaisesRegex(package.Failure, code):
                    self.check()
        self.notes.write_text(original + original)
        with self.assertRaises(package.Failure):
            self.check()
        self.notes.unlink()
        with self.assertRaisesRegex(package.Failure, "missing_or_invalid_evidence"):
            self.check()

    def test_missing_keyword_or_network_event_cannot_pass(self):
        original = self.notes.read_text()
        for old, new in [
            ("demo group", "desk"),
            ("**0 for WinDictate.exe", "**1 for WinDictate.exe"),
        ]:
            with self.subTest(change=old):
                self.notes.write_text(original.replace(old, new))
                self.assertFalse(self.check()["recorded_checks_passed"])

    def test_embedded_words_only_pass_the_old_substring_check(self):
        self.notes.write_text(self.notes.read_text().replace("demo group", "demonstration grouping"))
        old = self.check()
        self.assertTrue(old["recorded_checks_passed"])
        self.assertEqual(old["speech"]["whole_word_matches"], 2)
        current = review.interpret(self.path, self.commit, self.expected,
                                   ["send", "example", "demo", "group"], True)
        self.assertEqual(current["speech"]["matched"], 2)
        self.assertFalse(current["speech"]["keyword_pass"])

    def test_defender_failure_is_not_a_clean_scan(self):
        self.notes.write_text(
            self.notes.read_text().replace("ZIP: exit code 0", "ZIP: exit code 2")
        )
        self.scan.write_text(
            self.scan.read_text().replace(
                "ZIP scan (exit code 0", "ZIP scan (exit code 2"
            )
        )
        d = self.check()
        self.assertFalse(d["defender"]["no_threats_reported"])
        self.assertFalse(d["recorded_checks_passed"])

    def test_malformed_signature_fails_even_with_matching_raw_report(self):
        notes, scan = self.notes.read_text(), self.scan.read_text()
        for version in ("...", "1..3", "1.2.", ".1.2.3", "1.2.3.4.5"):
            with self.subTest(version=version):
                self.notes.write_text(notes.replace("1.2.3", version))
                self.scan.write_text(scan.replace("1.2.3", version))
                with self.assertRaisesRegex(package.Failure, "defender_evidence"):
                    self.check()

    def test_failed_write_or_disappearance_does_not_prove_detection(self):
        notes, scan = self.notes.read_text(), self.scan.read_text()
        detected = "detected by the scan (exit code 2)"
        for failed in (
            "blocked by real-time protection as it was written (IOException)",
            "blocked by real-time protection as it was written (MethodInvocationException)",
            "removed by real-time protection as soon as it was written",
        ):
            with self.subTest(probe=failed):
                self.notes.write_text(notes.replace(detected, failed))
                self.scan.write_text(scan.replace(detected, failed))
                with self.assertRaisesRegex(package.Failure, "inconclusive_evidence"):
                    self.check()
                self.scan.unlink()
                with self.assertRaisesRegex(package.Failure, "inconclusive_evidence"):
                    self.check()

    def test_current_control_requires_a_file_specific_detection(self):
        old = "detected by the scan (exit code 2)"
        event = "confirmed by Defender for this control file"
        (self.root / review.FLOW).write_text(
            f"  $synth.Speak('{self.expected}')\n  $controlResult = '{event}'\n"
        )
        self.git("commit", "-qm", "check control event", "--", review.FLOW)
        previous = self.commit
        self.commit = self.git("rev-parse", "HEAD").decode().strip()
        self.make_zip()
        self.notes.write_text(self.notes.read_text().replace(previous, self.commit))
        with self.assertRaisesRegex(package.Failure, "inconclusive_evidence"):
            self.check()
        self.notes.write_text(self.notes.read_text().replace(old, event))
        with self.assertRaisesRegex(package.Failure, "scanner_control"):
            self.check()
        self.scan.write_text(self.scan.read_text().replace(old, event))
        result = self.check()
        self.assertTrue(result["recorded_checks_passed"])
        self.assertTrue(result["defender"]["control_confirmed"])

    def test_package_verification_cannot_be_bypassed(self):
        Path(str(self.path) + ".sha256").unlink()
        with self.assertRaisesRegex(package.Failure, "missing_sidecar"):
            self.check()

    def test_keyword_logic_is_read_from_the_pinned_assertion(self):
        smoke = self.root / review.SMOKE
        smoke.write_text(
            smoke.read_text().replace('"send", "example", "demo", "group"', '"our", "Send"')
        )
        self.git("commit", "-qm", "changed keywords", "--", review.SMOKE)
        changed = self.git("rev-parse", "HEAD").decode().strip()
        self.assertEqual(
            review.pinned_test(self.root, changed), (self.expected, ["our", "Send"], False)
        )
        smoke.write_text(smoke.read_text().replace(
            'Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);',
            r'Assert.Matches($@"(?i)\b{word}\b", text);'))
        self.git("commit", "-qm", "whole words", "--", review.SMOKE)
        changed = self.git("rev-parse", "HEAD").decode().strip()
        self.assertEqual(review.pinned_test(self.root, changed), (self.expected, ["our", "Send"], True))
        smoke.write_text(smoke.read_text().replace("Assert.Matches", "Assert.Equal"))
        self.git("commit", "-qm", "different test", "--", review.SMOKE)
        changed = self.git("rev-parse", "HEAD").decode().strip()
        with self.assertRaisesRegex(package.Failure, "unknown_keyword_check"):
            review.pinned_test(self.root, changed)

    def test_unsupported_capture_data_is_never_echoed(self):
        self.notes.write_text(
            self.notes.read_text().replace("Transcript:", "Sensitive fixture:")
        )
        p = self._run_cli()
        self.assertEqual((p.returncode, p.stderr), (1, ""))
        self.assertEqual(
            json.loads(p.stdout),
            {"recorded_checks_passed": False, "error": "speech_evidence"},
        )

    def test_invalid_report_encoding_is_a_structured_error(self):
        self.notes.write_bytes(b"\xff")
        p = self._run_cli()
        self.assertEqual((p.returncode, p.stderr), (1, ""))
        self.assertEqual(
            json.loads(p.stdout),
            {"recorded_checks_passed": False, "error": "unavailable_or_malformed"},
        )


if __name__ == "__main__":
    unittest.main()
