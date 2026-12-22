# Operational AI factsheet

WinDictate Restricted Pilot {{VERSION}}.

| | |
|---|---|
| Function | Automatic speech recognition (speech-to-text) for dictation |
| AI component | NVIDIA **{{MODEL_DISPLAY_NAME}}** (`{{MODEL_NAME}}`, English-only FastConformer + Token-and-Duration Transducer, about 600 million parameters), INT8 ONNX format |
| Model files | {{MODEL_FILE_COUNT}} pinned files in `models/` ({{MODEL_SIZE}} bytes total); encoder SHA-256 `{{MODEL_SHA256}}` (full list in `MODEL-SOURCE-LICENCE-AND-HASH.md`) |
| Model source | Upstream weights: {{MODEL_UPSTREAM_REPOSITORY}} (revision `{{MODEL_UPSTREAM_REVISION}}`); pinned ONNX export: {{MODEL_REPOSITORY}} (revision `{{MODEL_REVISION}}`) |
| Inference engine | Microsoft ONNX Runtime {{ONNXRUNTIME_VERSION}} (`Microsoft.ML.OnnxRuntime`, MIT), on the CPU, with ONNX Runtime telemetry explicitly disabled |
| Where inference runs | **Locally, on the user's PC.** No cloud service, no server, no network |
| Input | Audio from the user's microphone, captured only while the user holds the shortcut or, with the optional hands-free setting (off by default), between two presses of it (up to 5 minutes either way), 16 kHz mono, held in memory (leading and trailing silence trimmed before recognition) |
| Output | Text with automatic punctuation and capitalisation, inserted where the user's cursor is |
| Post-processing | Deterministic text tidying only: removal of non-speech annotations, unambiguous hesitation fillers (`um`, `uh`, `er`, `erm`), immediate accidental repeated function words, whitespace/punctuation tidying, and optional user-supplied custom word casing or `heard=written` replacements. No generative LLM or external AI cleanup |

## What it does not do

- **No autonomous decisions.** It produces draft text only. It does not send, save, submit, classify, score or act on anything; the user decides what to do with the text.
- **No generative rewriting.** Speech recognition transcribes what was spoken; no local or remote language model rewrites the user's meaning.
- **No training or learning.** The model files are fixed and read-only. Nothing the user says is used to train, tune or update any model, locally or elsewhere.
- **No external transmission.** Audio and text never leave the PC through WinDictate; the program has no network code.
- **No retention.** No audio files, no transcript history (see `DATA-FLOW-AND-PRIVACY.md`).
- **No profiling.** The model does not identify the speaker or infer anything about them.

## Expected errors

Speech recognition is probabilistic and will make mistakes, especially with:

- names of people, companies and places;
- numbers, amounts, dates, account and reference numbers;
- acronyms and specialist terminology;
- strong regional accents under-represented in training data;
- US vs UK English spelling (Parakeet TDT is trained primarily on US English speech corpora and may output US spellings such as "organize" or "color");
- background noise, cross-talk, distance from the microphone, very quiet or fast speech;
- homophones ("their", "there") and punctuation.

Transducer models rarely hallucinate unvoiced phrases on silence compared with encoder-decoder models, and WinDictate also discards silent clips and trims dead air, but recognition mistakes remain possible.

## Human review (mandatory)

Users must read every dictated text before saving, sending or submitting it. The first-run notice states this and must be acknowledged; the user guide repeats it. The text appears in the destination application as an ordinary draft, never sent automatically.

## Hardware and performance

| | |
|---|---|
| Processor | x64 with AVX, AVX2 and FMA (checked at start-up); uses 2 to 6 CPU threads by default (tuned for hybrid corporate laptops) |
| Memory | About 1.0 to 1.5 GB while recognising |
| Speed | Scales linearly with spoken length (no fixed 30-second padding); typically 1 to 3 seconds for a short sentence on a modern laptop CPU. Measured in UAT (T-2) |
| Battery | Recognition uses the processor briefly for each dictation; idle use is negligible |
| GPU | Not used |

## Model governance

- **Change control:** the four model files are fixed for this release. Any different model needs a new release, with new hashes, SBOM and review.
- **Integrity:** every file is checked against its pinned size and SHA-256 at every start; any mismatch stops the program.
- **Licences:** CC-BY-4.0 (NVIDIA model weights, with attribution and modification notice for ONNX/INT8 conversion); MIT (`onnx-asr` export and `nemo128.onnx` preprocessor; Microsoft ONNX Runtime).
- **Known model documentation:** NVIDIA's model card at {{MODEL_UPSTREAM_REPOSITORY}} describes training data, evaluation and limitations.
