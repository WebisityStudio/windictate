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
/// Missing optional local fixtures are skipped. A configured bad path, or
/// a missing required pilot fixture, fails the run.
/// </summary>
public class PilotPackageTests
{
    private readonly ITestOutputHelper _output;

    public PilotPackageTests(ITestOutputHelper output) => _output = output;

    private static string? RuntimeDir => Environment.GetEnvironmentVariable("PILOT_RUNTIME_DIR");
    private static string? SpeechWav => Environment.GetEnvironmentVariable("PILOT_SPEECH_WAV");
    private static bool Required => Environment.GetEnvironmentVariable("PILOT_SMOKE_REQUIRED") == "1"
        || Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") == "pilot-release";

    private sealed class PackageFactAttribute : FactAttribute
    {
        public PackageFactAttribute(bool speech = false)
        {
            if (Required) return;
            if (speech && SpeechWav == null)
                Skip = "PILOT_SPEECH_WAV was not supplied.";
            else if (!speech && RuntimeDir == null)
                Skip = "PILOT_RUNTIME_DIR was not supplied.";
        }
    }

    private static string RequireRuntime()
    {
        if (Required) Assert.True(SmokeEnvironment.Disposable, SmokeEnvironment.DesktopRequired);
        string? runtime = RuntimeDir;
        Assert.True(Directory.Exists(runtime), "PILOT_RUNTIME_DIR must identify the packaged runtime directory.");
        return runtime;
    }

    [PackageFact]
    public void ThePackagedModel_PassesTheProgramsOwnCheck()
    {
        string runtime = RequireRuntime();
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
            // Sharing reads permits the verifier's open reader. Only its denial of writes should block us.
            var error = Assert.Throws<IOException>(() => { using var writer = OpenWriter(); });
            Assert.Equal(unchecked((int)0x80070020), error.HResult); // ERROR_SHARING_VIOLATION
        }
        using (OpenWriter()) { } // Control: the identical open succeeds once the verifier releases its lock.
        FileStream OpenWriter() => new(encoderPath, FileMode.Open, FileAccess.Write, FileShare.Read);

        Ui.Note("packaged-model", $"checked: all {PilotModel.Files.Count} files for {PilotModel.Name} in the package pass size and SHA-256 checks. The encoder denied a concurrent writer until disposal ({clock.ElapsedMilliseconds} ms)");
    }

    [PackageFact(speech: true)]
    public async Task ThePackagedEngineAndModel_RecogniseSpeechKeywords()
    {
        string runtime = RequireRuntime();
        string? wav = SpeechWav;
        Assert.True(File.Exists(wav), "PILOT_SPEECH_WAV must identify the synthesised speech file.");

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
        using (var stream = new MemoryStream(audio, 0, audio.Length, writable: false, publiclyVisible: true))
            text = await transcriber.TranscribeAsync(stream, settings);
        run.Stop();

        _output.WriteLine($"Transcript: {text}");
        foreach (string word in new[] { "quarterly", "report", "finance", "Friday" })
            Assert.Matches($@"(?i)\b{word}\b", text);
        Ui.Note("offline-transcription",
            $"checked: the packaged ONNX engine and {PilotModel.DisplayName} transcribed {seconds:F1} s of synthesised speech and matched all keywords in {run.Elapsed.TotalSeconds:F1} s " +
            $"(model check and load {load.Elapsed.TotalSeconds:F1} s, {Environment.ProcessorCount} logical processors). Transcript: \"{text.Trim()}\"");
        const string pilotSentence = "Please send the quarterly report to the finance team by Friday.";
        Ui.Note("offline-verbatim", text.Trim() == pilotSentence
            ? "exact match to the pilot sentence" : "different from the pilot sentence");
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
