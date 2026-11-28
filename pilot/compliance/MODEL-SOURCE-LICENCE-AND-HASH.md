# Model source, licence and hashes

The one speech recognition model in WinDictate Restricted Pilot {{VERSION}}.

| | |
|---|---|
| Model | **{{MODEL_DISPLAY_NAME}}** (`{{MODEL_NAME}}`, English-only, ~600 million parameters) |
| Format | ONNX (INT8 dynamically quantised encoder and TDT decoder/joint, plus NeMo 128-mel ONNX audio preprocessor and SentencePiece vocabulary) |
| Files in bundle | {{MODEL_FILE_COUNT}} pinned files, {{MODEL_SIZE}} bytes (~{{MODEL_SIZE_MB}} MB) in total |
| Primary encoder SHA-256 | `{{MODEL_SHA256}}` |
| Location in the package | `01-Runtime/win-x64/models/` |
| Location when installed | `<install folder>\models\` |
| Upstream weights | {{MODEL_UPSTREAM_REPOSITORY}}, revision `{{MODEL_UPSTREAM_REVISION}}` (NVIDIA) |
| Pinned ONNX export | {{MODEL_REPOSITORY}}, revision `{{MODEL_REVISION}}` (a fixed commit, not "latest") |
| Weights licence | **Creative Commons Attribution 4.0 International (CC-BY-4.0)** — commercial and internal enterprise use permitted; requires attribution to NVIDIA, licence link (`https://creativecommons.org/licenses/by/4.0/`), and notice of changes made (exported and INT8-quantised to ONNX). Full text in `LICENCES/Model-LICENCE.txt` and `LICENCES/NVIDIA-Parakeet-CC-BY-4.0-LICENCE.txt` |
| Conversion / preprocessor licence | **MIT** (`onnx-asr` project by Ilya Stupakov, `LICENCES/OnnxAsr-LICENCE.txt`) |
| Why this model | FastConformer + Token-and-Duration Transducer (TDT) scales linearly with actual spoken duration (no fixed 30-second padding) and uses hardware INT8 instructions on modern laptop CPUs, delivering substantially higher English accuracy and cleaner punctuation than Whisper `small.en` while staying fast without a GPU |

## Pinned files

{{MODEL_FILES_TABLE}}

## How the hashes are established and enforced

1. Each SHA-256 above is the verified hash of the file at the pinned commit `{{MODEL_REVISION}}`.
2. Every file's name, size and SHA-256 are recorded in two places: `pilot/model.json`, which the release tool uses, and `src/WinDictate/Core/PilotModel.cs`, compiled into the program. A unit test fails the build if they differ.
3. The release tool obtains the files from the pinned revision (or a local copy passed with `-Model`) and refuses to package them unless every file's size and SHA-256 match.
4. Every packaged file is listed in `05-Release/SHA256SUMS.txt`.
5. WinDictate checks every file's size and SHA-256 again **every time it starts**, before loading any ONNX session. If any file is missing or differs, nothing is loaded: the program explains which file failed and exits.

## Verify it yourself

Windows PowerShell:

```powershell
{{MODEL_VERIFY_POWERSHELL}}
```

macOS or Linux: `shasum -a 256 01-Runtime/win-x64/models/*`
