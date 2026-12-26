# WinDictate engineering

Identify the requested pilot, each checkout and its current changes before drawing conclusions. Enumerate available refs before resolving a revision. Use a tag’s target commit. The default branch, latest pilot, latest packaged build and published release can differ. Use semantic versions for version fields and a commit ID for source identity. Report divergence with its direction.

For local checks use `python3 tools/preflight.py .` and add `--expect FULL_COMMIT` for a clean pinned build. It reads cached refs and installed SDK versions. For a live comparison also query GitHub read-only. Do not change the SDK pin to pass a build. Use the workflow skill for verification. No remote runs, publications, configuration changes or destructive operations without explicit approval. Never expose secrets.

For a pilot ZIP use `python3 tools/package.py ROOT ZIP --expect FULL_COMMIT`. Accept a complete Git export with consistent Windows or Mac line endings. Never weaken an integrity check to hide mixed or changed files. Check provenance independently.

Use `python3 tools/review.py ROOT ZIP --expect FULL_COMMIT` for the Windows package with its adjacent CI report. Check the report's commit before relying on any of its results. If the commits differ, withhold all package-specific claims, including hardware capture and transcription accuracy. An unsigned local report does not establish provenance. Use the signed build record as a separate check.
