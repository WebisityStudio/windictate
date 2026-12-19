using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace WinDictate.Core;

/// <summary>
/// Pure audio utilities between the in-memory WAV stream and Parakeet TDT ONNX:
/// RIFF/WAVE 16-bit mono PCM decoding, leading/trailing silence trimming, and
/// quiet-valley chunking for long dictations. Unit-tested on any OS.
/// </summary>
public static class ParakeetAudio
{
    public const int ExpectedSampleRate = SpeechGate.SampleRate; // 16 kHz

    /// <summary>Maximum single-pass audio duration (seconds) before splitting at a quiet pause.</summary>
    public const int MaxChunkSeconds = 90;

    /// <summary>
    /// Reads a 16 kHz mono 16-bit PCM WAV stream into normalised float samples in [-1, 1].
    /// Handles extra RIFF chunks (such as LIST or fact) before the data chunk.
    /// Reads directly from a publicly visible <see cref="MemoryStream"/> without extra
    /// copies; for other streams, zeroes any temporary buffer before returning.
    /// </summary>
    public static float[] ReadPcm16MonoWav(Stream wav)
    {
        if (wav.CanSeek) wav.Position = 0;
        if (wav is MemoryStream existing && existing.TryGetBuffer(out ArraySegment<byte> segment))
            return ParsePcm16MonoWav(segment.AsSpan());

        using var ms = new MemoryStream(wav.CanSeek && wav.Length > 0 && wav.Length <= int.MaxValue ? (int)wav.Length : 0);
        try
        {
            wav.CopyTo(ms);
            if (ms.TryGetBuffer(out ArraySegment<byte> copy))
                return ParsePcm16MonoWav(copy.AsSpan());
            byte[] fallback = ms.ToArray();
            try { return ParsePcm16MonoWav(fallback); }
            finally { Array.Clear(fallback); }
        }
        finally
        {
            if (ms.TryGetBuffer(out ArraySegment<byte> buf) && buf.Array != null)
                Array.Clear(buf.Array);
        }
    }

    /// <summary>Parses a 16 kHz mono 16-bit PCM WAV byte buffer into normalised float samples.</summary>
    public static float[] ParsePcm16MonoWav(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 44)
            throw new InvalidDataException("Audio buffer is too short to be a WAV file.");

        if (!bytes[0..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Audio buffer is not a RIFF/WAVE stream.");

        ushort audioFormat = 0;
        ushort channels = 0;
        uint sampleRate = 0;
        ushort bitsPerSample = 0;
        bool hasFmt = false;
        int dataOffset = -1;
        int dataLength = 0;

        int pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            ReadOnlySpan<byte> id = bytes.Slice(pos, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos + 4, 4));
            int bodyStart = pos + 8;
            int available = Math.Max(0, bytes.Length - bodyStart);
            int size = (int)Math.Min(chunkSize, (uint)available);

            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(bodyStart, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(bodyStart + 2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(bodyStart + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(bodyStart + 14, 2));
                hasFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                dataOffset = bodyStart;
                dataLength = size;
                break;
            }

            // RIFF chunks are word-aligned (padded to even byte count).
            long advance = 8L + chunkSize + (chunkSize & 1);
            if (advance <= 8 || pos + advance > bytes.Length) break;
            pos += (int)advance;
        }

        if (!hasFmt || dataOffset < 0)
            throw new InvalidDataException("WAV stream is missing required fmt or data chunks.");
        if (audioFormat != 1 || channels != 1 || bitsPerSample != 16 || sampleRate != ExpectedSampleRate)
            throw new InvalidDataException(
                $"Unsupported WAV format: format={audioFormat}, channels={channels}, rate={sampleRate}, bits={bitsPerSample}. Expected 16 kHz mono 16-bit PCM.");

        int sampleCount = dataLength / 2;
        var samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            short pcm = BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(dataOffset + i * 2, 2));
            samples[i] = pcm / 32768f;
        }
        return samples;
    }

    /// <summary>
    /// Trims leading and trailing silence while keeping <paramref name="padMs"/> of context
    /// on both ends so initial plosives and trailing consonants are never clipped.
    /// Because Parakeet's CPU time scales linearly with audio duration, removing dead air
    /// before and after speech directly speeds up push-to-talk dictation.
    /// </summary>
    public static float[] TrimSilence(float[] samples, int sampleRate = ExpectedSampleRate, int padMs = 200)
    {
        if (samples.Length == 0) return samples;

        int frameLen = Math.Max(1, sampleRate / 50); // 20 ms frames
        int frameCount = samples.Length / frameLen;
        if (frameCount < 4) return samples;

        var energy = new float[frameCount];
        float maxEnergy = 0f;
        for (int f = 0; f < frameCount; f++)
        {
            int start = f * frameLen;
            double sum = 0;
            for (int i = 0; i < frameLen; i++) sum += MathF.Abs(samples[start + i]);
            float mean = (float)(sum / frameLen);
            energy[f] = mean;
            if (mean > maxEnergy) maxEnergy = mean;
        }

        if (maxEnergy < SpeechGate.AbsoluteFloor) return samples;

        var sorted = (float[])energy.Clone();
        Array.Sort(sorted);
        float noiseFloor = sorted[(int)((sorted.Length - 1) * 0.10)];
        float threshold = MathF.Max((float)SpeechGate.AbsoluteFloor, MathF.Min(maxEnergy * 0.12f, MathF.Max(noiseFloor * 2.5f, 0.002f)));

        int firstVoiced = -1;
        int lastVoiced = -1;
        for (int f = 0; f < frameCount; f++)
        {
            if (energy[f] >= threshold)
            {
                if (firstVoiced < 0) firstVoiced = f;
                lastVoiced = f;
            }
        }
        if (firstVoiced < 0) return samples;

        int padSamples = (int)(sampleRate * (padMs / 1000.0));
        int startSample = Math.Max(0, firstVoiced * frameLen - padSamples);
        int endSample = Math.Min(samples.Length, (lastVoiced + 1) * frameLen + padSamples);
        if (startSample == 0 && endSample == samples.Length) return samples;

        int len = endSample - startSample;
        var trimmed = new float[len];
        Array.Copy(samples, startSample, trimmed, 0, len);
        return trimmed;
    }

    /// <summary>
    /// Splits long clips (over <paramref name="maxChunkSeconds"/>) into bounded chunks,
    /// choosing the quietest 200 ms valley inside the final 15% of each window so words
    /// are not cut in half. Short dictations return a single chunk containing the whole clip.
    /// </summary>
    public static IReadOnlyList<ArraySegment<float>> SplitLongAudio(
        float[] samples, int sampleRate = ExpectedSampleRate, int maxChunkSeconds = MaxChunkSeconds)
    {
        int maxSamples = Math.Max(sampleRate, maxChunkSeconds * sampleRate);
        if (samples.Length <= maxSamples)
            return new[] { new ArraySegment<float>(samples, 0, samples.Length) };

        var chunks = new List<ArraySegment<float>>();
        int window = Math.Max(1, sampleRate / 5); // 200 ms RMS-like window
        int offset = 0;
        while (offset < samples.Length)
        {
            int remaining = samples.Length - offset;
            if (remaining <= maxSamples)
            {
                chunks.Add(new ArraySegment<float>(samples, offset, remaining));
                break;
            }

            // Search for the quietest split point in [85%..100%] of the max chunk window.
            int searchStart = offset + (int)(maxSamples * 0.85);
            int searchEnd = offset + maxSamples - window;
            int bestSplit = offset + maxSamples;
            double bestEnergy = double.MaxValue;
            int step = Math.Max(1, sampleRate / 20); // 50 ms step
            for (int pos = searchStart; pos <= searchEnd; pos += step)
            {
                double sum = 0;
                for (int i = 0; i < window; i++) sum += MathF.Abs(samples[pos + i]);
                if (sum < bestEnergy)
                {
                    bestEnergy = sum;
                    bestSplit = pos + window / 2;
                }
            }

            chunks.Add(new ArraySegment<float>(samples, offset, bestSplit - offset));
            offset = bestSplit;
        }
        return chunks;
    }

    /// <summary>Builds a valid 16 kHz mono 16-bit PCM WAV byte array from samples (used by unit tests).</summary>
    internal static byte[] BuildPcm16MonoWav(ReadOnlySpan<short> pcm, int sampleRate = ExpectedSampleRate)
    {
        int dataBytes = pcm.Length * 2;
        var wav = new byte[44 + dataBytes];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
        for (int i = 0; i < pcm.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), pcm[i]);
        return wav;
    }
}
