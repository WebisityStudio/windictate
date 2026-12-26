# Checking a WinDictate pilot

These local checks use Git and Python 3.9 or newer. Run them from the checkout containing these tools. Pass the path of the build checkout as an argument. Keep the two paths distinct when auditing a release from a later tooling commit.

## Source and refs

1. Read the live branch and latest published release from the intended remote. Example for the Windows audio pilot, using the GitHub CLI and Git.

```sh
gh repo view WebisityStudio/windictate --json latestRelease,defaultBranchRef
git ls-remote https://github.com/WebisityStudio/windictate.git \
  refs/heads/fix/text-accuracy-and-windows-audio 'refs/tags/pilot-v*'
```

2. Set `ROOT` to the build checkout and `EXPECTED` to the full requested commit. Run `python3 -IB tools/preflight.py "$ROOT" --expect "$EXPECTED"`. A zero exit requires that commit and a clean checkout. Without `--expect` the tool reports local state only. Cached refs can be stale. For annotated tags use the peeled commit. The comparison reports how many commits are unique to the checkout (ahead) and to the target (behind). Missing or incomplete history leaves the distance unknown.
3. Check the SDK pin and test inventory separately. They report availability. Check `inventory.omitted_projects` for unreadable or malformed projects, including unknown XML encodings. Use the pinned SDK to run `dotnet test tests/WinDictate.Tests/WinDictate.Tests.csproj -c Release` in the intended checkout. Use Windows to exercise UI, installation and audio.

## Downloaded builds

Keep the ZIP, its adjacent `.zip.sha256`, `CI-VERIFICATION.md` and `MALWARE-SCAN.txt` together. Set `ZIP` to the ZIP path. The first command works without the Windows reports. The second includes the first command's checks.

```sh
python3 -IB tools/package.py "$ROOT" "$ZIP" --expect "$EXPECTED"
python3 -IB tools/review.py "$ROOT" "$ZIP" --expect "$EXPECTED"
```

The package check streams the archive and checks every member against the checksum list. It checks the manifest, source metadata and a complete LF or CRLF Git export from the named commit. It does not extract or run packaged code. ZIP64 and packages larger than 1 GiB are outside the supported pilot format.

The verified export's `pilot/model.json` determines the exact filenames, sizes and SHA-256 digests required in both `modelFiles` and the packaged `01-Runtime/win-x64/models/` directory. The primary file supplies `modelSha256`, while `modelSizeBytes` covers all model files. The manifest must declare a clean source tree. When present, `unitTestsPassed` and `releaseCandidate` must both be true. Their absence in older manifests supplies no evidence that tests ran.

The review matches the local report name and commit and reads the assertion from committed test code. A successful exit means that the recorded keyword, network and scan checks passed. Read `speech.verbatim` separately. Both the older “correctly” wording and the newer keyword wording trigger a fresh comparison of the transcript with the pinned phrase. A microphone format check, a generated audio file and a live recording answer different questions. Zero devices leaves live capture untested.

The workflow requires a detection for the exact control file. It checks Defender history or a scan that returns code 2 and identifies the EICAR test file at the expected path. Some runners omit the history entry. The exit code alone is insufficient for current builds. A write error or a missing control file alone is inconclusive. Run `./tests/DefenderControl.Tests.ps1` in PowerShell to check the parser with simulated reports. This does not run Defender.

Both package scans must report zero, and a companion `MALWARE-SCAN.txt` must agree when present. Check `defender.report_cross_checked` for its presence. The local reports are separate from the signed archive. A certificate table alone cannot establish signer trust.

For this pilot, verify the archive's provenance independently against the expected workflow and source. This command reads GitHub. Use the actual requested ref when changing branches.

```sh
gh attestation verify "$ZIP" --repo WebisityStudio/windictate \
  --source-digest "$EXPECTED" --source-ref refs/heads/fix/text-accuracy-and-windows-audio \
  --signer-workflow WebisityStudio/windictate/.github/workflows/pilot-release.yml
```

Run the helper tests offline with `python3 -B -m unittest discover -s tools/tests`. They use disposable repositories, packages and reports. They do not build or publish a release.
