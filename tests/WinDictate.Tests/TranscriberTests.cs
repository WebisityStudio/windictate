using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

public class TranscriberTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task MissingModel_IsReportedClearly_AndNothingIsDownloaded()
    {
        string missingDir = Path.Combine(Path.GetTempPath(), "WinDictate.Tests", Guid.NewGuid().ToString("N"));
        using var transcriber = new Transcriber(missingDir);
        var problem = await Assert.ThrowsAsync<ModelUnavailableException>(() => transcriber.EnsureReadyAsync(null));
        Assert.Equal(ModelCheck.Missing, problem.Check);
        Assert.Equal(PilotModel.Files[0].FileName, problem.FailedFile);
        Assert.False(transcriber.IsReady);
        Assert.False(Directory.Exists(missingDir), "nothing may be created or downloaded");
    }

    [Fact]
    public async Task ModelThatIsNotTheApprovedFile_IsNotLoaded()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinDictate.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (PilotModelFile file in PilotModel.Files)
                await File.WriteAllTextAsync(Path.Combine(dir, file.FileName), "not a model");

            using var transcriber = new Transcriber(dir);
            var problem = await Assert.ThrowsAsync<ModelUnavailableException>(() => transcriber.EnsureReadyAsync(null));
            Assert.Equal(ModelCheck.WrongSize, problem.Check);
            Assert.Contains("checksum", problem.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task TranscribeWithoutModel_Throws_AndReleasesTheGate()
    {
        using var transcriber = new Transcriber();
        var settings = new AppSettings();

        // Before the fix the "not loaded" throw skipped the semaphore release, so
        // the first call threw and every later call waited forever.
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var call = transcriber.TranscribeAsync(new MemoryStream(), settings);
            var winner = await Task.WhenAny(call, Task.Delay(Patience));
            Assert.True(winner == call, $"call {attempt} hung: the transcriber's gate was never released");
            await Assert.ThrowsAsync<InvalidOperationException>(() => call);
        }
    }

    [Fact]
    public async Task EncoderReload_DisposesRemainingSessionsOnNativeFailureAndCancellation()
    {
        using var previous = new MemoryStream();
        using var decoder = new MemoryStream();
        using var preprocessor = new MemoryStream();
        void Discard()
        {
            decoder.Dispose();
            preprocessor.Dispose();
        }

        var failure = new InvalidOperationException("simulated encoder failure");
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Transcriber.ReloadEncoderAsync(previous, () =>
            {
                Assert.False(previous.CanRead);
                throw failure;
            }, Discard, CancellationToken.None));
        Assert.Same(failure, thrown);
        Assert.False(decoder.CanRead);
        Assert.False(preprocessor.CanRead);

        using var retry = new MemoryStream();
        bool discarded = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Transcriber.ReloadEncoderAsync(retry, () => throw new InvalidOperationException(),
                () => discarded = true, new CancellationToken(canceled: true)));
        Assert.False(retry.CanRead);
        Assert.True(discarded);
    }

    [Fact]
    public async Task EncoderReload_ReleasesOldEncoderBeforeLoadingAndKeepsCompanionsOnSuccess()
    {
        using var previous = new MemoryStream();
        using var next = new MemoryStream();
        using var decoder = new MemoryStream();
        var loaded = await Transcriber.ReloadEncoderAsync(previous, () =>
        {
            Assert.False(previous.CanRead);
            return next;
        }, decoder.Dispose, CancellationToken.None);
        Assert.Same(next, loaded);
        Assert.True(loaded.CanRead);
        Assert.True(decoder.CanRead);
    }

    [Fact]
    public void EncoderReloadVerification_RejectsMissingAndTamperedFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinDictate.Tests", "reload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var transcriber = new Transcriber(dir, configuredThreads: 3);

            var missing = Assert.Throws<ModelUnavailableException>(() => transcriber.VerifyEncoderForLoad());
            Assert.Equal(ModelCheck.Missing, missing.Check);
            Assert.Equal(PilotModel.EncoderFileName, missing.FailedFile);

            File.WriteAllText(Path.Combine(dir, PilotModel.EncoderFileName), "tampered encoder");
            var wrongSize = Assert.Throws<ModelUnavailableException>(() => transcriber.VerifyEncoderForLoad());
            Assert.Equal(ModelCheck.WrongSize, wrongSize.Check);
            Assert.Equal(PilotModel.EncoderFileName, wrongSize.FailedFile);
            Assert.Equal(0, transcriber.LoadedThreads);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
