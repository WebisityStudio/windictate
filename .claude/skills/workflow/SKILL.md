---
name: workflow
description: Check WinDictate source, package integrity, speech tests and local changes.
---

## Establish the current state

- Confirm the repository root, changes, SDK pin and available refs. Follow annotated tags to commits. Distinguish the requested branch, active checkout, default branch and published version.
- Quote paths or pass argument arrays. Use directory scans that tolerate empty results. Check argument types and use scoped selectors.
- Keep active job handles. After a timeout, inspect the saved result before retrying. Refresh stale files and views. If permission is missing, record the block and leave access unchanged.

## Review each claim

First check the package commit. If it differs from the requested commit, mark the mismatch and leave every downstream result unknown for the requested build. This includes audio, transcription, attestation and signing.

With the adjacent Windows CI report, use `tools/review.py` once. A returned `package.verified=true` covers the complete archive. When that result or the report is missing, use `tools/package.py` for archive integrity alone and withhold Windows claims. Recheck after any input changes. Verify GitHub provenance separately.

For a matching package, consider live capture and file transcription independently. Read the raw evidence for each.

| Live capture evidence | Microphone result |
| --- | --- |
| Audio captured through a live input, including USB | yes |
| Working device available and actual capture failed | no |
| Zero devices, skipped check, or only synthetic input | unknown |

Compare the test phrase and transcript word for word, including articles. A keyword pass alone cannot establish exact accuracy. Verify package checksums, source export, build attestation and Windows signature separately. Read back the saved report and confirm unchanged neighbouring sections.
