#!/usr/bin/env python3
"""Read-only review of WinDictate's packaged source and Windows evidence.

Exit 0 means the evidence was consistent and the recorded checks passed.
Exact transcription, physical microphone use and signer trust are separate
questions. The Markdown is a local report, not a signed part of the ZIP.
"""

import argparse
import json
from pathlib import Path
import re
import struct
import sys

if __package__:
    from . import package
else:
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import package

require = package.require
FLOW = ".github/workflows/pilot-release.yml"
SMOKE = "tests/WinDictate.UiSmoke/PilotPackageTests.cs"
EXE = "01-Runtime/win-x64/WinDictate.exe"
CONTROL_EVENT = "confirmed by Defender for this control file"
LEGACY_SCAN = "detected by the scan (exit code 2)"
LIMIT = 256 * 1024


def one(lines, prefix, pattern, issue):
    candidates = [s for s in lines if s.startswith(prefix)]
    require(len(candidates) == 1, issue)
    match = re.fullmatch(pattern, candidates[0])
    require(match, issue)
    return match.groups()


def committed_lines(root, commit, path):
    # Read committed blobs as data. No YAML commands or test code are executed.
    data = package.git(root, "cat-file", "blob", commit + ":" + path, limit=LIMIT)
    return [s.strip() for s in data.decode("utf-8-sig").splitlines()]


def pinned_test(root, commit, workflow=None):
    (speech,) = one(
        workflow if workflow is not None else committed_lines(root, commit, FLOW),
        "$synth.Speak(",
        r"\$synth\.Speak\('([^']{1,1000})'\)",
        "unknown_synthesis",
    )
    test = committed_lines(root, commit, SMOKE)
    (literal,) = one(
        test,
        "foreach (string word in ",
        r'foreach \(string word in new\[\] \{ ((?:"[A-Za-z]+", )*"[A-Za-z]+") \}\)',
        "unknown_keyword_check",
    )
    loop = next(
        i for i, line in enumerate(test) if line.startswith("foreach (string word in ")
    )
    require(
        test[loop + 1 : loop + 2]
        in (["Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);"],
            [r'Assert.Matches($@"(?i)\b{word}\b", text);']),
        "unknown_keyword_check",
    )
    words = json.loads("[" + literal + "]")
    whole_words = test[loop + 1].startswith("Assert.Matches(")
    require(
        words and matches(words, speech, whole_words) == len(words),
        "inconsistent_keyword_check",
    )
    return speech, words, whole_words


def matches(words, text, whole_words):
    if whole_words:
        return sum(bool(re.search(rf"\b{re.escape(w)}\b", text, re.I)) for w in words)
    return sum(w.lower() in text.lower() for w in words)


def report_lines(path):
    require(
        path.is_file() and not path.is_symlink() and path.stat().st_size <= LIMIT,
        "missing_or_invalid_evidence",
    )
    with path.open("rb") as stream:
        data = stream.read(LIMIT + 1)
    require(len(data) <= LIMIT and b"\0" not in data, "invalid_evidence")
    return [s.strip() for s in data.decode("utf-8-sig").splitlines() if s.strip()]


def interpret(path, commit, expected, words, whole_words, *, require_control_event=False):
    lines = report_lines(path.with_name("CI-VERIFICATION.md"))
    require(
        lines[:1] == ["# Windows verification of " + path.stem]
        and sum(s.startswith("# Windows verification of ") for s in lines) == 1,
        "evidence_package",
    )
    one(
        lines,
        "Commit ",
        r"Commit " + commit + r", run [1-9][0-9]* on Microsoft Windows [^\n]+\.",
        "evidence_commit",
    )
    (actual,) = one(
        lines,
        "- offline-transcription:",
        r"- offline-transcription: checked: the packaged ONNX engine and .{1,200} "
        r"transcribed [0-9]+\.[0-9] s of synthesised speech "
        r"(?:correctly|and matched all keywords) in [0-9]+\.[0-9] s "
        r"\(model check and load [0-9]+\.[0-9] s, [1-9][0-9]* logical processors\)\. "
        r'Transcript: "([^"]{1,2000})"',
        "speech_evidence",
    )
    matched = matches(words, actual, True)
    recorded = matched if whole_words else matches(words, actual, False)
    verbatim = actual == expected
    exact_notes = [s for s in lines if s.startswith("- offline-verbatim:")]
    if exact_notes:
        result = "exact match to" if verbatim else "different from"
        require(
            exact_notes == [f"- offline-verbatim: {result} the pilot sentence"],
            "speech_conflict",
        )
    devices, detail = one(
        lines,
        "- microphone-api:",
        r"- microphone-api: checked: ([0-9]+) microphone\(s\) listed through winmm\.dll; (.+)",
        "microphone_evidence",
    )
    count = int(devices)
    require(
        detail
        == (
            "16 kHz mono accepted by the default one"
            if count
            else "none present, so the format was not checked"
        ),
        "microphone_conflict",
    )
    total, control, app = map(
        int,
        one(
            lines,
            "- Windows Filtering Platform",
            r"- Windows Filtering Platform connection events during the run: ([0-9]+) in total, "
            r"([0-9]+) for the control \(curl\.exe\), \*\*([0-9]+) for WinDictate\.exe\*\*\.",
            "network_evidence",
        ),
    )
    require(control > 0 and control + app <= total, "network_control")
    require(
        not any(s.startswith(("- **Inconclusive**", "- **Not run**")) for s in lines),
        "inconclusive_evidence",
    )
    signatures, probe, zipped, unpacked = one(
        lines,
        "- Microsoft Defender,",
        r"- Microsoft Defender, signatures ([0-9]+(?:\.[0-9]+){2,3}), "
        r"with the runner's exclusions removed and archive scanning on\. "
        r"Control file ([^.]{1,160})\. "
        r"ZIP: exit code ([0-9]+); unpacked package: exit code ([0-9]+) \(0 = no threats\)\.",
        "defender_evidence",
    )
    require(
        probe == CONTROL_EVENT or (probe == LEGACY_SCAN and not require_control_event),
        "inconclusive_evidence",
    )
    scan_path = path.with_name("MALWARE-SCAN.txt")
    corroborated = scan_path.exists() or scan_path.is_symlink()
    if corroborated:
        raw = report_lines(scan_path)
        require(
            raw[:1]
            == [
                "Microsoft Defender scan of "
                + path.name
                + " (archive contents included) and of the unpacked package"
            ],
            "scanner_package",
        )
        one(
            raw,
            "AntivirusSignatureVersion",
            r"AntivirusSignatureVersion\s*:\s*" + re.escape(signatures),
            "scanner_signature_version",
        )
        one(
            raw,
            "Control:",
            r"Control: the standard harmless antivirus test file was "
            + re.escape(probe)
            + r"\.",
            "scanner_control",
        )
        for label, code in (("ZIP", zipped), ("Folder", unpacked)):
            one(
                raw,
                label + " scan",
                label + r" scan \(exit code " + code + r"; 0 = no threats\):",
                "scanner_result",
            )
    return dict(
        speech=dict(
            synthetic=True,
            keyword_count=len(words),
            assertion="whole_words" if whole_words else "substrings",
            whole_word_matches=matched,
            matched=recorded,
            keyword_pass=recorded == len(words),
            verbatim=verbatim,
            microphone_devices=count,
            live_voice_verified=False,
        ),
        network=dict(
            total_events=total, control_events=control, application_events=app
        ),
        defender=dict(
            control_confirmed=True,
            report_cross_checked=corroborated,
            zip_exit=int(zipped),
            unpacked_exit=int(unpacked),
            no_threats_reported=int(zipped) == int(unpacked) == 0,
        ),
    )


def certificate_table(path):
    # Read the security directory of a PE32+ image. Presence alone says nothing
    # about the certificate chain, catalog signatures or local application policy.
    with path.open("rb") as stream, package.open_zip(stream) as archive:
        entries = package.index(archive, path.stem + "/")
        exe = package.read_small(archive, entries, EXE, 8 * package.MIB)
    require(len(exe) >= 64 and exe[:2] == b"MZ", "invalid_pe")
    pe = struct.unpack_from("<I", exe, 60)[0]
    optional = pe + 24
    require(
        pe >= 64
        and len(exe) >= optional + 152
        and exe[pe : pe + 6] == b"PE\0\0\x64\x86",
        "invalid_pe",
    )
    size = struct.unpack_from("<H", exe, pe + 20)[0]
    require(
        size >= 152
        and len(exe) >= optional + size
        and struct.unpack_from("<H", exe, optional)[0] == 0x20B
        and struct.unpack_from("<I", exe, optional + 108)[0] >= 5,
        "invalid_pe",
    )
    offset, length = struct.unpack_from("<II", exe, optional + 144)
    require(
        (offset == 0 and length == 0)
        or (offset >= optional + size and length >= 8 and offset + length <= len(exe)),
        "invalid_certificate_table",
    )
    return bool(length)


def review(root, path, commit):
    require(re.fullmatch("[a-f0-9]{40}", commit), "invalid_commit")
    require(
        (root / ".git").exists() and not (root / ".git").is_symlink(), "no_checkout"
    )
    workflow = committed_lines(root, commit, FLOW)
    evidence = interpret(
        path,
        commit,
        *pinned_test(root, commit, workflow),
        require_control_event=any(CONTROL_EVENT in line for line in workflow),
    )
    checked = package.verify(root, path, commit)
    evidence["signing"] = dict(
        embedded_certificate_table=certificate_table(path), signer_trust_verified=False
    )
    passed = (
        evidence["speech"]["keyword_pass"]
        and evidence["network"]["application_events"] == 0
        and evidence["defender"]["no_threats_reported"]
    )
    return dict(
        recorded_checks_passed=passed,
        package=checked,
        report_binding="local_name_and_commit_only",
        attestation_verified=False,
        **evidence,
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root")
    parser.add_argument("zip")
    parser.add_argument("--expect", required=True)
    args = parser.parse_args()
    try:
        require(args.root.strip() and args.zip.strip(), "empty_path")
        data = review(
            Path(args.root).expanduser().resolve(strict=True),
            Path(args.zip).expanduser(),
            args.expect,
        )
    except package.Failure as problem:
        data = dict(recorded_checks_passed=False, error=str(problem))
    except package.MALFORMED_INPUT:
        data = dict(recorded_checks_passed=False, error="unavailable_or_malformed")
    print(json.dumps(data, sort_keys=True))
    return 0 if data["recorded_checks_passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
