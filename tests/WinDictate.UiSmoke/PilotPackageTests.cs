using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using WinDictate.Core;
using Xunit;
using Xunit.Abstractions;

namespace WinDictate.UiSmoke;

/// <summary>
/// Checks on the assembled pilot package, run by the official build after the
/// release tool has made it. They need two environment variables, set by
/// .github/workflows/pilot-release.yml:
///   PILOT_RUNTIME_DIR  the package's 01-Runtime\win-x64 folder;
///   PILOT_SPEECH_WAV   a 16 kHz mono WAV of synthesised speech with invented words.
/// Without them (for example on a developer's PC) they record "not checked" and pass.
/// </summary>
public class PilotPackageTests
{
    private readonly ITestOutputHelper _output;

    public PilotPackageTests(ITestOutputHelper output) => _output = output;

    private static string? RuntimeDir => Environment.GetEnvironmentVariable("PILOT_RUNTIME_DIR") is { Length: > 0 } d && Directory.Exists(d) ? d : null;
    private static string? SpeechWav => Environment.GetEnvironmentVariable("PILOT_SPEECH_WAV") is { Length: > 0 } f && File.Exists(f) ? f : null;

    [Fact]
    public void ThePackagedModel_PassesTheProgramsOwnCheck()
    {
        if (RuntimeDir is not { } runtime)
        {
            Ui.Note("packaged-model", "NOT CHECKED: PILOT_RUNTIME_DIR is not set");
            return;
        }
        var clock = Stopwatch.StartNew();
        ModelVerification check = PilotModel.VerifyDirectory(Path.Combine(runtime, "models"));
        Assert.Equal(ModelCheck.Ok, check.Check);

        // Verify the locked-handle path used for the 622 MiB encoder blocks concurrent writes on Windows NTFS.
        string encoderPath = Path.Combine(runtime, "models", PilotModel.EncoderFileName);
        PilotModelFile encoderRecord = PilotModel.GetFileRecord(PilotModel.EncoderFileName);
        var (lockedCheck, locked) = PilotModel.OpenAndVerifyLocked(encoderPath, encoderRecord.SizeBytes, encoderRecord.Sha256);
        Assert.Equal(ModelCheck.Ok, lockedCheck);
        Assert.NotNull(locked);
        using (locked)
        {
            Assert.True(File.Exists(locked!.VerifiedPath));
            Assert.Throws<IOException>(() =>
                new FileStream(encoderPath, FileMode.Open, FileAccess.Write, FileShare.None));
        }

        Ui.Note("packaged-model", $"checked: all {PilotModel.Files.Count} files for {PilotModel.Name} in the package pass size, SHA-256 and locked-handle checks ({clock.ElapsedMilliseconds} ms)");
    }

    /// <summary>
    /// The speech engine and model from the package turn real (synthesised)
    /// speech into the right words, on this machine, with nothing downloaded.
    /// </summary>
    [Fact]
    public async Task ThePackagedEngineAndModel_TranscribeSpeech()
    {
        if (RuntimeDir is not { } runtime || SpeechWav is not { } wav)
        {
            Ui.Note("offline-transcription", "NOT CHECKED: PILOT_RUNTIME_DIR or PILOT_SPEECH_WAV is not set");
            return;
        }

        // The native engine this test loads must be the very files the package ships.
        foreach (string dllName in new[] { "onnxruntime.dll", "onnxruntime_providers_shared.dll" })
        {
            string packaged = Path.Combine(runtime, dllName);
            Assert.True(File.Exists(packaged), $"the package is missing {dllName}");
            string mine = Path.Combine(AppContext.BaseDirectory, dllName);
            if (!File.Exists(mine))
                mine = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", dllName);
            Assert.True(File.Exists(mine), $"the test's own copy of {dllName} is missing");
            Assert.Equal(Hash(packaged), Hash(mine));
        }

        var settings = new AppSettings { Threads = 2 };
        using var transcriber = new Transcriber(Path.Combine(runtime, "models"), configuredThreads: settings.Threads);
        var load = Stopwatch.StartNew();
        await transcriber.EnsureReadyAsync(null);
        load.Stop();
        Assert.Equal(2, transcriber.LoadedThreads);

        byte[] audio = File.ReadAllBytes(wav);
        double seconds = (audio.Length - 44) / 32000.0;
        var run = Stopwatch.StartNew();
        string text;
        using (var stream = new MemoryStream(audio, writable: false))
            text = await transcriber.TranscribeAsync(stream, settings);
        run.Stop();

        _output.WriteLine($"Transcript: {text}");
        foreach (string word in new[] { "quarterly", "report", "finance", "Friday" })
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
        Ui.Note("offline-transcription",
            $"checked: the packaged ONNX engine and {PilotModel.DisplayName} transcribed {seconds:F1} s of synthesised speech correctly in {run.Elapsed.TotalSeconds:F1} s " +
            $"(model check and load {load.Elapsed.TotalSeconds:F1} s, {Environment.ProcessorCount} logical processors). Transcript: \"{text.Trim()}\"");
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
