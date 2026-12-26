using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace WinDictate.Core;

/// <summary>
/// Local speech-to-text via NVIDIA Parakeet TDT 0.6B v2 (INT8 ONNX) running on
/// Microsoft ONNX Runtime (CPU). Runs entirely on this PC, uses only the four
/// pinned files shipped beside the program (<see cref="PilotModel"/>), never
/// downloads anything, and verifies every file against its pinned size and
/// SHA-256 on the same open handle / byte buffer that is loaded.
/// </summary>
public sealed class Transcriber : ISpeechToText
{
    private readonly string _modelsDir;
    private readonly int _configuredThreads;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private InferenceSession? _preprocessor;
    private InferenceSession? _encoder;
    private InferenceSession? _decoderJoint;
    private ParakeetDecoder.Vocabulary? _vocab;
    private int _stateLayers = 2;
    private int _stateHidden = 640;
    private int _loadedThreads;

    /// <summary>
    /// Creates a transcriber using the pinned model files in <paramref name="modelsPath"/>
    /// (either the <c>models</c> folder itself or the path to a file inside it).
    /// </summary>
    public Transcriber(string? modelsPath = null, int configuredThreads = 0)
    {
        _configuredThreads = configuredThreads;
        if (string.IsNullOrWhiteSpace(modelsPath))
        {
            _modelsDir = PilotModel.DefaultDirectory;
        }
        else if (modelsPath.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) ||
                 modelsPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            _modelsDir = Path.GetDirectoryName(modelsPath) ?? PilotModel.DefaultDirectory;
        }
        else
        {
            _modelsDir = modelsPath;
        }
    }

    public bool IsReady => _preprocessor != null && _encoder != null && _decoderJoint != null && _vocab != null;

    /// <summary>
    /// The intra-op thread count currently loaded for the encoder session (0 before load).
    /// </summary>
    internal int LoadedThreads => _loadedThreads;

    /// <summary>
    /// Verifies and loads all pinned model files, once. Small files (preprocessor,
    /// decoder/joint, vocabulary) are read into memory once, verified by SHA-256 and
    /// loaded directly from those verified bytes. The 622 MiB encoder is verified on
    /// an open read-shared handle that blocks concurrent writes, deletes or renames
    /// on Windows NTFS until ONNX Runtime finishes loading it from the handle's
    /// canonical path (avoiding a ~622 MiB peak RAM spike on 8 GB laptops).
    /// Runs off the caller's thread so the UI never blocks.
    /// </summary>
    /// <exception cref="ModelUnavailableException">A model file is missing, damaged or not the approved file.</exception>
    public async Task EnsureReadyAsync(IProgress<string>? status, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsReady) return;

            status?.Report("Loading speech model…");
            int threads = ParakeetDecoder.ChooseThreadCount(_configuredThreads, Environment.ProcessorCount);
            await Task.Run(() => LoadSessions(threads), ct).ConfigureAwait(false);
            _loadedThreads = threads;
            Logger.Info($"Loaded model {PilotModel.Name} ({PilotModel.Files.Count} files, encoder SHA-256 {PilotModel.ShortHash}…, {threads} threads, verified)");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void LoadSessions(int threads)
    {
        InferenceSession? prep = null;
        InferenceSession? enc = null;
        InferenceSession? dec = null;
        try
        {
            // Load small files from verified in-memory byte buffers (zero TOCTOU, < 10 MiB transient).
            // Preprocessor is checked first so missing/corrupt directories fail fast in PilotModel.Files order
            // before any native ONNX Runtime session is created.
            prep = LoadVerifiedSessionFromMemory(PilotModel.PreprocessorFileName, Math.Min(threads, 2));
            dec = LoadVerifiedSessionFromMemory(PilotModel.DecoderJointFileName, 1); // small LSTM/joint step runs fastest single-threaded
            var vocab = LoadVerifiedVocabFromMemory();

            // Load the 622 MiB encoder under an open FileShare.Read lock + canonical path.
            enc = LoadVerifiedEncoder(threads);

            if (dec.InputMetadata.TryGetValue("input_states_1", out NodeMetadata? stateMeta) && stateMeta.Dimensions.Length == 3)
            {
                if (stateMeta.Dimensions[0] > 0) _stateLayers = stateMeta.Dimensions[0];
                if (stateMeta.Dimensions[2] > 0) _stateHidden = stateMeta.Dimensions[2];
            }

            _preprocessor = prep;
            _encoder = enc;
            _decoderJoint = dec;
            _vocab = vocab;
        }
        catch
        {
            dec?.Dispose();
            enc?.Dispose();
            prep?.Dispose();
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private InferenceSession LoadVerifiedSessionFromMemory(string fileName, int intraOpThreads)
    {
        PilotModelFile record = PilotModel.GetFileRecord(fileName);
        var (check, bytes) = PilotModel.ReadAndVerifyFile(
            Path.Combine(_modelsDir, record.FileName), record.SizeBytes, record.Sha256);
        if (check != ModelCheck.Ok || bytes == null)
        {
            Logger.Error($"Speech model check failed: {check} ({record.FileName})");
            throw new ModelUnavailableException(check, record.FileName);
        }
        DisableOnnxTelemetry();
        using var options = CreateSessionOptions(intraOpThreads);
        return new InferenceSession(bytes, options);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ParakeetDecoder.Vocabulary LoadVerifiedVocabFromMemory()
    {
        PilotModelFile record = PilotModel.GetFileRecord(PilotModel.VocabFileName);
        var (check, bytes) = PilotModel.ReadAndVerifyFile(
            Path.Combine(_modelsDir, record.FileName), record.SizeBytes, record.Sha256);
        if (check != ModelCheck.Ok || bytes == null)
        {
            Logger.Error($"Speech model check failed: {check} ({record.FileName})");
            throw new ModelUnavailableException(check, record.FileName);
        }
        string text = Encoding.UTF8.GetString(bytes);
        return ParakeetDecoder.LoadVocab(ReadLines(text));
    }

    internal VerifiedModelHandle VerifyEncoderForLoad()
    {
        PilotModelFile record = PilotModel.GetFileRecord(PilotModel.EncoderFileName);
        var (check, locked) = PilotModel.OpenAndVerifyLocked(
            Path.Combine(_modelsDir, record.FileName), record.SizeBytes, record.Sha256);
        if (check != ModelCheck.Ok || locked == null)
        {
            Logger.Error($"Speech model check failed: {check} ({record.FileName})");
            throw new ModelUnavailableException(check, record.FileName);
        }
        return locked;
    }

    private InferenceSession LoadVerifiedEncoder(int threads)
    {
        using VerifiedModelHandle locked = VerifyEncoderForLoad();
        DisableOnnxTelemetry();
        using var encOptions = CreateSessionOptions(threads);
        return new InferenceSession(locked.VerifiedPath, encOptions);
    }

    private static void DisableOnnxTelemetry()
    {
        try { OrtEnv.Instance().DisableTelemetryEvents(); } catch { }
    }

    private static IEnumerable<string> ReadLines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    private static SessionOptions CreateSessionOptions(int intraOpThreads)
    {
        return new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Max(1, intraOpThreads),
            InterOpNumThreads = 1,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
    }

    public async Task<string> TranscribeAsync(Stream wav, AppSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Check inside the gate and inside the try, so this throw still
            // releases the gate (otherwise every later call would wait forever).
            if (!IsReady) throw new InvalidOperationException("Speech model is not loaded yet");

            // If Threads changed from what was loaded, reload the encoder through the
            // same verified locked-handle path used at startup (fail-closed on mismatch).
            // Dispose the previous encoder first so two 622 MiB sessions are never live at once.
            int desiredThreads = ParakeetDecoder.ChooseThreadCount(settings.Threads, Environment.ProcessorCount);
            if (desiredThreads != _loadedThreads)
            {
                var previous = _encoder!;
                _encoder = null;
                _encoder = await ReloadEncoderAsync(previous, () => LoadVerifiedEncoder(desiredThreads),
                    DisposeSessionsLocked, ct).ConfigureAwait(false);
                _loadedThreads = desiredThreads;
            }

            float[] rawSamples = ParakeetAudio.ReadPcm16MonoWav(wav);
            float[] trimmed = ParakeetAudio.TrimSilence(rawSamples);
            try
            {
                if (trimmed.Length == 0) return "";
                string raw = await Task.Run(() => RecognizeSamples(trimmed, ct), ct).ConfigureAwait(false);
                return TranscriptText.Tidy(raw, settings.VocabularyHint);
            }
            finally
            {
                Array.Clear(rawSamples);
                if (!ReferenceEquals(trimmed, rawSamples)) Array.Clear(trimmed);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // The caller has detached the old encoder under the gate. Native failures
    // and cancellation also invalidate the remaining sessions. Otherwise the
    // next EnsureReadyAsync would overwrite them without freeing their handles.
    internal static async Task<T> ReloadEncoderAsync<T>(T previous, Func<T> load,
        Action discardSessions, CancellationToken ct) where T : IDisposable
    {
        try
        {
            previous.Dispose();
            return await Task.Run(load, ct).ConfigureAwait(false);
        }
        catch
        {
            discardSessions();
            throw;
        }
    }

    private string RecognizeSamples(float[] samples, CancellationToken ct)
    {
        var chunks = ParakeetAudio.SplitLongAudio(samples);
        if (chunks.Count == 1)
            return RecognizeChunk(chunks[0], ct);

        var sb = new StringBuilder();
        foreach (ArraySegment<float> chunk in chunks)
        {
            string part = RecognizeChunk(chunk, ct);
            if (part.Length == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(part);
        }
        return sb.ToString();
    }

    private string RecognizeChunk(ArraySegment<float> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var vocab = _vocab!;
        int n = chunk.Count;
        if (n == 0) return "";

        // 1. Preprocessor: float[1, N] + int64[1] -> features float[1, 128, T], features_lens int64[1]
        float[] waveBuf = chunk.Offset == 0 && chunk.Count == chunk.Array!.Length
            ? chunk.Array
            : chunk.ToArray();
        try
        {
            var waveTensor = new DenseTensor<float>(waveBuf, new[] { 1, n });
            var lenTensor = new DenseTensor<long>(new long[] { n }, new[] { 1 });

            var prepInputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("waveforms", waveTensor),
                NamedOnnxValue.CreateFromTensor("waveforms_lens", lenTensor)
            };

            using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> prepOutputs = _preprocessor!.Run(prepInputs);
            Tensor<float> features = prepOutputs.First(v => v.Name == "features").AsTensor<float>();
            Tensor<long> featureLens = prepOutputs.First(v => v.Name == "features_lens").AsTensor<long>();

            ct.ThrowIfCancellationRequested();

            // 2. Encoder: audio_signal float[1, 128, T] + length int64[1] -> outputs float[1, D, T_enc], encoded_lengths int64[1]
            var encInputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("audio_signal", features),
                NamedOnnxValue.CreateFromTensor("length", featureLens)
            };

            using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> encOutputs = _encoder!.Run(encInputs);
            var encodedTensor = (DenseTensor<float>)encOutputs.First(v => v.Name == "outputs").AsTensor<float>();
            long encodedLenLong = encOutputs.First(v => v.Name == "encoded_lengths").AsTensor<long>()[0];

            int encDim = encodedTensor.Dimensions[1];
            int encTime = encodedTensor.Dimensions[2];
            int encodedLen = (int)Math.Min(encodedLenLong, encTime);
            if (encodedLen <= 0) return "";

            // 3. Greedy TDT decode loop over encoded frames [0..encodedLen)
            ReadOnlySpan<float> encodedSpan = encodedTensor.Buffer.Span;
            int vocabSize = vocab.Tokens.Length;
            int blankIdx = vocab.BlankIndex;

            int stateSize = _stateLayers * _stateHidden;
            var state1 = new float[stateSize];
            var state2 = new float[stateSize];
            var stateDims = new[] { _stateLayers, 1, _stateHidden };

            var frameBuf = new float[encDim];
            var frameTensor = new DenseTensor<float>(frameBuf, new[] { 1, encDim, 1 });
            var targetBuf = new int[1];
            var targetTensor = new DenseTensor<int>(targetBuf, new[] { 1, 1 });
            var targetLenTensor = new DenseTensor<int>(new[] { 1 }, new[] { 1 });
            var state1Tensor = new DenseTensor<float>(state1, stateDims);
            var state2Tensor = new DenseTensor<float>(state2, stateDims);
            var decInputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("encoder_outputs", frameTensor),
                NamedOnnxValue.CreateFromTensor("targets", targetTensor),
                NamedOnnxValue.CreateFromTensor("target_length", targetLenTensor),
                NamedOnnxValue.CreateFromTensor("input_states_1", state1Tensor),
                NamedOnnxValue.CreateFromTensor("input_states_2", state2Tensor)
            };

            var emittedIds = new List<int>(64);
            int lastToken = blankIdx;
            int t = 0;
            int emittedAtFrame = 0;

            while (t < encodedLen)
            {
                ct.ThrowIfCancellationRequested();

                // Copy column t from [1, encDim, encTime] into [1, encDim, 1]
                for (int d = 0; d < encDim; d++)
                    frameBuf[d] = encodedSpan[d * encTime + t];

                targetBuf[0] = lastToken;

                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> decOutputs = _decoderJoint!.Run(decInputs);
                var logitsTensor = (DenseTensor<float>)decOutputs.First(v => v.Name == "outputs").AsTensor<float>();
                ReadOnlySpan<float> logits = logitsTensor.Buffer.Span;

                int token = ParakeetDecoder.ArgMax(logits[..vocabSize]);
                int step = logits.Length > vocabSize ? ParakeetDecoder.ArgMax(logits[vocabSize..]) : 0;

                if (token != blankIdx)
                {
                    var outState1 = (DenseTensor<float>)decOutputs.First(v => v.Name == "output_states_1").AsTensor<float>();
                    var outState2 = (DenseTensor<float>)decOutputs.First(v => v.Name == "output_states_2").AsTensor<float>();
                    outState1.Buffer.Span.CopyTo(state1);
                    outState2.Buffer.Span.CopyTo(state2);

                    lastToken = token;
                    emittedIds.Add(token);
                    emittedAtFrame++;
                }

                if (step > 0)
                {
                    t += step;
                    emittedAtFrame = 0;
                }
                else if (token == blankIdx || emittedAtFrame >= ParakeetDecoder.MaxTokensPerStep)
                {
                    t += 1;
                    emittedAtFrame = 0;
                }
            }

            return ParakeetDecoder.DecodeTokens(emittedIds, vocab);
        }
        finally
        {
            if (!ReferenceEquals(waveBuf, chunk.Array)) Array.Clear(waveBuf);
        }
    }

    private void DisposeSessionsLocked()
    {
        _decoderJoint?.Dispose();
        _encoder?.Dispose();
        _preprocessor?.Dispose();
        _decoderJoint = null;
        _encoder = null;
        _preprocessor = null;
        _vocab = null;
        _loadedThreads = 0;
    }

    public void Dispose()
    {
        // Freeing native sessions under a running load or transcription would crash
        // in native code, so wait briefly for it; at shutdown the OS reclaims the rest.
        if (_gate.Wait(TimeSpan.FromSeconds(2)))
        {
            DisposeSessionsLocked();
        }
    }
}
