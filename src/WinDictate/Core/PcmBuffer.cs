using System.Buffers.Binary;

namespace WinDictate.Core;

/// <summary>
/// The recording in progress: 16-bit mono PCM kept in memory in fixed blocks.
/// Blocks never move or grow, so no stray copy of the audio is left behind for the
/// garbage collector (a growing MemoryStream leaves one each time it doubles), and
/// <see cref="Clear"/> really does overwrite every byte that was recorded.
/// Pure, so it is unit-tested on any OS. Not thread-safe: the caller locks.
/// </summary>
internal sealed class PcmBuffer
{
    internal const int BlockBytes = 64 * 1024; // about 2 seconds at 16 kHz
    internal const int WavHeaderBytes = 44;

    private readonly List<byte[]> _blocks = new();

    /// <summary>Bytes of audio recorded so far.</summary>
    public int Length { get; private set; }

    /// <summary>The blocks in use (for the tests that check they are overwritten).</summary>
    internal IReadOnlyList<byte[]> Blocks => _blocks;

    public void Append(ReadOnlySpan<byte> pcm)
    {
        while (!pcm.IsEmpty)
        {
            int used = Length % BlockBytes;
            if (used == 0) _blocks.Add(new byte[BlockBytes]);
            int take = Math.Min(pcm.Length, BlockBytes - used);
            pcm[..take].CopyTo(_blocks[^1].AsSpan(used));
            Length += take;
            pcm = pcm[take..];
        }
    }

    /// <summary>The recording as a complete WAV (header and samples), in an array of its own.</summary>
    public byte[] ToWav(int sampleRate)
    {
        int data = Length;
        var wav = new byte[WavHeaderBytes + data];
        Span<byte> h = wav;
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], WavHeaderBytes - 8 + data);
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(h[20..], 1);              // PCM
        BinaryPrimitives.WriteInt16LittleEndian(h[22..], 1);              // mono
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], sampleRate * 2); // bytes per second
        BinaryPrimitives.WriteInt16LittleEndian(h[32..], 2);              // bytes per sample
        BinaryPrimitives.WriteInt16LittleEndian(h[34..], 16);             // bits per sample
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[40..], data);

        int copied = 0;
        foreach (byte[] block in _blocks)
        {
            int take = Math.Min(BlockBytes, data - copied);
            block.AsSpan(0, take).CopyTo(h[(WavHeaderBytes + copied)..]);
            copied += take;
        }
        return wav;
    }

    /// <summary>Overwrites the recording with zeros and forgets it.</summary>
    public void Clear()
    {
        foreach (byte[] block in _blocks) Array.Clear(block);
        _blocks.Clear();
        Length = 0;
    }
}
