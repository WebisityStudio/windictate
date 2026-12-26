using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>Unit tests for the pure Parakeet audio, vocabulary, TDT helper and text-tidy logic.</summary>
public sealed class ParakeetCoreTests
{
    [Fact]
    public void WavParser_SkipsEmptyAncillaryChunkBeforeAudio()
    {
        var source = ParakeetAudio.BuildPcm16MonoWav([16384, -16384]);
        byte[] wav = [.. source[..36], .. "JUNK"u8, 0, 0, 0, 0, .. source[36..]];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        Assert.Equal(new[] { 0.5f, -0.5f }, ParakeetAudio.ParsePcm16MonoWav(wav));
    }

    [Fact]
    public void WavParser_Reads16KhzMonoPcm16_AndRejectsInvalidHeaders()
    {
        short[] pcm = { 0, 16384, -16384, 32767, -32768 };
        byte[] wav = ParakeetAudio.BuildPcm16MonoWav(pcm);
        using var ms = new MemoryStream(wav);
        float[] samples = ParakeetAudio.ReadPcm16MonoWav(ms);

        Assert.Equal(pcm.Length, samples.Length);
        Assert.Equal(0f, samples[0], 4);
        Assert.Equal(0.5f, samples[1], 4);
        Assert.Equal(-0.5f, samples[2], 4);
        Assert.InRange(samples[3], 0.999f, 1.0f);
        Assert.Equal(-1.0f, samples[4], 4);

        Assert.Throws<InvalidDataException>(() => ParakeetAudio.ParsePcm16MonoWav(new byte[10]));
        Assert.Throws<InvalidDataException>(() => ParakeetAudio.ParsePcm16MonoWav(new byte[64]));
    }

    [Fact]
    public void SilenceTrimmer_RemovesLongDeadAir_WhileKeepingSpeechAndPadding()
    {
        // 1.0 s silence, 0.5 s speech, 1.0 s silence at 16 kHz = 40,000 samples
        var samples = new float[40_000];
        // Quiet but distinct padding reveals a truncated or zero-filled edge.
        Array.Fill(samples, 0.0001f, 12_800, 3_200);
        Array.Fill(samples, -0.0001f, 24_000, 3_200);
        for (int i = 16_000; i < 24_000; i++)
            samples[i] = 0.2f * MathF.Sin(i * 0.1f);
        float[] expected = samples[(16_000 - 3_200)..(24_000 + 3_200)];

        float[] trimmed = ParakeetAudio.TrimSilence(samples, sampleRate: 16_000, padMs: 200);

        // Expect roughly 0.5 s speech + 0.2 s pad before + 0.2 s pad after = ~0.9 s (14,400 samples)
        Assert.InRange(trimmed.Length, 13_000, 16_000);
        Assert.Equal(expected, trimmed);
    }

    [Fact]
    public void LongAudioSplitter_LeavesShortClipsUntouched_AndSplitsLongClipsAtQuietValley()
    {
        var shortClip = new float[16_000 * 10];
        shortClip[0] = 0.25f;
        shortClip[^1] = -0.25f;
        var whole = Assert.Single(ParakeetAudio.SplitLongAudio(shortClip, maxChunkSeconds: 90));
        Assert.Equal(shortClip, whole.ToArray());

        // 25 s clip with maxChunkSeconds=20 and a quiet gap at 18.0..18.5 s
        var longClip = new float[16_000 * 25];
        for (int i = 0; i < longClip.Length; i++)
            longClip[i] = 0.25f + i / 1_000_000f;
        Array.Clear(longClip, 16_000 * 18, 8_000);
        float[] expected = longClip.ToArray();

        var chunks = ParakeetAudio.SplitLongAudio(longClip, sampleRate: 16_000, maxChunkSeconds: 20);
        Assert.Equal(2, chunks.Count);
        Assert.Equal(longClip.Length, chunks.Sum(c => c.Count));
        Assert.Equal(0, chunks[0].Offset);
        Assert.Equal(chunks[0].Count, chunks[1].Offset);
        Assert.Equal(expected, chunks.SelectMany(c => c).ToArray());
        // Split should land inside the silent valley at 18.0..18.5 s (288,000..296,000)
        Assert.InRange(chunks[0].Count, 287_000, 297_000);
    }

    [Fact]
    public void TrimmedChunks_KeepTheOriginalOffsetsAndShareTheBufferForErasure()
    {
        var samples = new float[16_000 * 6];
        Array.Fill(samples, 0.35f, 16_000, 64_000);
        var speech = ParakeetAudio.TrimmedSamples(samples, padMs: 0);
        Assert.Equal(16_000, speech.Offset);
        Assert.Equal(64_000, speech.Count);

        var chunks = ParakeetAudio.SplitSegments(speech, maxChunkSeconds: 2);
        Assert.True(chunks.Count > 1);
        int position = speech.Offset;
        foreach (var chunk in chunks)
        {
            Assert.Same(samples, chunk.Array);
            Assert.Equal(position, chunk.Offset);
            Assert.InRange(chunk.Count, 1, 32_000);
            position += chunk.Count;
        }
        Assert.Equal(80_000, position);
        Array.Clear(samples);
        Assert.All(chunks, c => Assert.False(c.AsSpan().ContainsAnyExcept(0f)));
    }

    [Fact]
    public void VocabularyAndDetokenizer_PreserveCurrencyPunctuationAndSpaces()
    {
        var vocab = ParakeetDecoder.LoadVocab(new[]
        {
            "<unk> 0",
            "\u2581Transfer 1",
            "\u2581 2",
            "£ 3",
            "5 4",
            ", 5",
            "0 6",
            "\u2581to 7",
            "\u2581the 8",
            "\u2581client 9",
            "' 10",
            "s 11",
            "\u2581ISA 12",
            ". 13",
            "<blk> 14"
        });

        Assert.Equal(14, vocab.BlankIndex);
        Assert.Equal(15, vocab.Tokens.Length);

        string text = ParakeetDecoder.DecodeTokens(new[] { 1, 2, 3, 4, 5, 6, 6, 6, 7, 8, 9, 10, 11, 12, 13, 14, 0 }, vocab);
        Assert.Equal("Transfer £5,000 to the client's ISA.", text);
    }

    [Theory]
    [InlineData(0, 12, 6)]  // 10-core/12-thread hybrid laptop -> 6 threads
    [InlineData(0, 8, 4)]
    [InlineData(0, 4, 2)]
    [InlineData(0, 2, 2)]
    [InlineData(0, 24, 6)]  // capped at 6 by default
    [InlineData(3, 12, 3)]  // explicit setting honoured
    public void ThreadCount_IsTunedForHybridLaptops(int configured, int logical, int expected) =>
        Assert.Equal(expected, ParakeetDecoder.ChooseThreadCount(configured, logical));

    [Theory]
    [InlineData("Um, please send the report.", "Please send the report.")]
    [InlineData("We, uh, need to review the the numbers.", "We need to review the numbers.")]
    [InlineData("Um, we should, uh, send the invoice today.", "We should send the invoice today.")]
    [InlineData("Please, send £1,500 to, um, Alex.", "Please, send £1,500 to Alex.")]
    [InlineData("Please send the quarterly report, erm.", "Please send the quarterly report.")]
    [InlineData("Well, so we should check this.", "Well, so we should check this.")] // real English words stay untouched
    [InlineData("It is warm in summer.", "It is warm in summer.")] // "um" inside "summer" stays untouched
    [InlineData("Um.", "")]
    [InlineData("Uh! Um. we need .5 percent.", "We need .5 percent.")]
    [InlineData("Um .5 percent.", ".5 percent.")]
    [InlineData("Done. Um, iPhone works.", "Done. iPhone works.")]
    [InlineData("Done. Um, we should.", "Done. We should.")]
    public void Tidy_RemovesUnambiguousFillersAndStutters_WithoutAlteringRealWords(string raw, string expected) =>
        Assert.Equal(expected, TranscriptText.Tidy(raw));

    [Theory]
    [InlineData("The ERM framework applies.")]
    [InlineData("Send it to the ER department.")]
    [InlineData("We should err on the side of caution.")]
    [InlineData("The deposit is approx. five thousand pounds.")]
    [InlineData("Use a secured loan, e.g. the property loan.")]
    [InlineData("Costs were up vs. last year.")]
    [InlineData("He had had a loan before.")]
    [InlineData("I agree that that account is closed.")]
    [InlineData("I told IT it was down.")]
    [InlineData("The margin is .5% over base.")]
    [InlineData("iPhone sales rose.")]
    public void Tidy_LeavesRealContentExactlyAsRecognised(string text) =>
        Assert.Equal(text, TranscriptText.Tidy(text));

    [Theory]
    [InlineData("That is done. Um, we should move on.", "That is done. We should move on.")]
    [InlineData("That is done. Um.", "That is done.")]
    [InlineData("Er, I I think the the ERM team, erm, agreed.", "I think the ERM team agreed.")]
    public void Tidy_StillRemovesHesitation_AroundSentencesAndAbbreviations(string raw, string expected) =>
        Assert.Equal(expected, TranscriptText.Tidy(raw));

    [Fact]
    public void Detokenizer_KeepsTheSpaceBeforeADecimal()
    {
        var vocab = ParakeetDecoder.LoadVocab(new[] { "\u2581is 0", "\u2581 1", ". 2", "5 3", "% 4", "<blk> 5" });
        Assert.Equal("is .5%.", ParakeetDecoder.DecodeTokens(new[] { 0, 1, 2, 3, 4, 1, 2 }, vocab));
    }

    [Fact]
    public void CustomWords_FixesCasingAndExplicitReplacements_OnWholeWordsOnly()
    {
        string result = TranscriptText.Tidy(
            "please check gdpr and kyc compliance for windictate and parakit today.",
            "GDPR, KYC, WinDictate, parakit=Parakeet");
        Assert.Equal("Please check GDPR and KYC compliance for WinDictate and Parakeet today.", result);

        const string embedded = "Keep xgdpr gdprx 1gdpr gdpr2 _gdpr gdpr_ xparakit parakitx 1parakit parakit2 _parakit parakit_.";
        Assert.Equal(embedded, TranscriptText.Tidy(embedded, "GDPR, parakit=Parakeet"));
    }

    [Fact]
    public void ReadPcm16MonoWav_SupportsPublicMemoryStreamAndNonMemoryStreams()
    {
        short[] pcm = { 0, 8192, -8192, 16384, -16384 };
        byte[] wav = ParakeetAudio.BuildPcm16MonoWav(pcm);

        // Publicly visible MemoryStream (as DictationController creates): parsed directly without extra copies.
        using (var publicMs = new MemoryStream(wav, 0, wav.Length, writable: false, publiclyVisible: true))
        {
            float[] samples = ParakeetAudio.ReadPcm16MonoWav(publicMs);
            Assert.Equal(pcm.Length, samples.Length);
            Assert.Equal(0.25f, samples[1], 4);
            Assert.Equal(-0.25f, samples[2], 4);
        }

        // Non-public MemoryStream (writable: false) and non-seekable Stream fallback both parse accurately.
        using (var privateMs = new MemoryStream(wav, writable: false))
        {
            float[] samples = ParakeetAudio.ReadPcm16MonoWav(privateMs);
            Assert.Equal(pcm.Length, samples.Length);
            Assert.Equal(0.5f, samples[3], 4);
            Assert.Equal(-0.5f, samples[4], 4);
        }

        using var wrapped = new NonSeekableReadStream(wav);
        float[] wrappedSamples = ParakeetAudio.ReadPcm16MonoWav(wrapped);
        Assert.Equal(pcm.Length, wrappedSamples.Length);
        Assert.Equal(0.5f, wrappedSamples[3], 4);
    }

    private sealed class NonSeekableReadStream : Stream
    {
        private readonly byte[] _data;
        private int _pos;
        public NonSeekableReadStream(byte[] data) => _data = data;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _data.Length - _pos);
            Buffer.BlockCopy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
