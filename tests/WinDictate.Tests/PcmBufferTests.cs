using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>The in-memory recording: complete, in order, and really overwritten afterwards.</summary>
public sealed class PcmBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(480)]
    [InlineData(PcmBuffer.BlockBytes / 2)]      // exactly one block
    [InlineData(PcmBuffer.BlockBytes / 2 + 1)]
    [InlineData(PcmBuffer.BlockBytes + 777)]    // across blocks
    public void Wav_HoldsEverySampleInOrder(int samples)
    {
        var pcm = new short[samples];
        for (int i = 0; i < samples; i++) pcm[i] = (short)(i * 31);
        var bytes = new byte[samples * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);

        var buffer = new PcmBuffer();
        for (int at = 0; at < bytes.Length; at += 958) // uneven pieces, so they straddle blocks
            buffer.Append(bytes.AsSpan(at, Math.Min(958, bytes.Length - at)));

        Assert.Equal(bytes.Length, buffer.Length);
        Assert.Equal(ParakeetAudio.BuildPcm16MonoWav(pcm), buffer.ToWav(SpeechGate.SampleRate));
    }

    [Fact]
    public void Clear_OverwritesEveryBlock()
    {
        var buffer = new PcmBuffer();
        var noise = new byte[PcmBuffer.BlockBytes * 2 + 100];
        Array.Fill(noise, (byte)0x5A);
        buffer.Append(noise);
        byte[][] blocks = buffer.Blocks.ToArray();
        Assert.Equal(3, blocks.Length);

        buffer.Clear();

        Assert.All(blocks, block => Assert.All(block, b => Assert.Equal(0, b)));
        Assert.Equal(0, buffer.Length);
    }
}
