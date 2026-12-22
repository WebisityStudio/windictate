using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WinDictate.Core;

/// <summary>
/// Pure token vocabulary and TDT decoding helpers for NVIDIA Parakeet TDT 0.6B v2.
/// Kept independent of ONNX Runtime so every step is unit-tested on any OS.
/// </summary>
public static class ParakeetDecoder
{
    public const int MaxTokensPerStep = 10;
    private const char SentencePieceSpace = '\u2581';

    private static readonly Regex MultiSpace = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex SpaceBeforePunctuation = new(@"\s+([,!?;:]|\.(?!\d))", RegexOptions.CultureInvariant); // but not before a decimal: "is .5%"

    /// <summary>Parsed SentencePiece vocabulary and the blank token index.</summary>
    public sealed record Vocabulary(string[] Tokens, int BlankIndex);

    /// <summary>
    /// Parses <c>vocab.txt</c> (each line: <c>&lt;token&gt; &lt;id&gt;</c>) and locates <c>&lt;blk&gt;</c>.
    /// </summary>
    public static Vocabulary LoadVocab(IEnumerable<string> lines)
    {
        var map = new Dictionary<int, string>();
        int maxId = -1;
        int blankIdx = -1;

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd('\r', '\n');
            if (line.Length == 0) continue;
            int sep = line.LastIndexOf(' ');
            if (sep <= 0 || !int.TryParse(line.AsSpan(sep + 1), out int id) || id < 0)
                continue;

            string token = line[..sep];
            if (token == "<blk>") blankIdx = id;
            map[id] = token;
            if (id > maxId) maxId = id;
        }

        if (maxId < 0)
            throw new InvalidDataException("Parakeet vocabulary file is empty or unreadable.");
        if (blankIdx < 0)
            throw new InvalidDataException("Parakeet vocabulary file does not contain <blk>.");

        var tokens = new string[maxId + 1];
        for (int i = 0; i < tokens.Length; i++)
            tokens[i] = map.TryGetValue(i, out string? t) ? t : "";

        return new Vocabulary(tokens, blankIdx);
    }

    /// <summary>
    /// Converts emitted SentencePiece token IDs into clean English text.
    /// Preserves currency symbols (£, $, €), brackets, numbers and apostrophes
    /// while removing stray leading spaces or spaces before punctuation.
    /// </summary>
    public static string DecodeTokens(IReadOnlyList<int> tokenIds, Vocabulary vocab)
    {
        if (tokenIds.Count == 0) return "";
        var sb = new StringBuilder(tokenIds.Count * 4);
        for (int i = 0; i < tokenIds.Count; i++)
        {
            int id = tokenIds[i];
            if (id < 0 || id >= vocab.Tokens.Length || id == vocab.BlankIndex) continue;
            string piece = vocab.Tokens[id];
            if (piece.Length == 0 || piece == "<unk>" || piece == "<blk>") continue;
            sb.Append(piece.Replace(SentencePieceSpace, ' '));
        }

        string text = MultiSpace.Replace(sb.ToString(), " ").Trim();
        text = SpaceBeforePunctuation.Replace(text, "$1");
        return text;
    }

    /// <summary>Index of the largest value in <paramref name="values"/>.</summary>
    public static int ArgMax(ReadOnlySpan<float> values)
    {
        if (values.Length == 0) return 0;
        int bestIndex = 0;
        float bestValue = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] > bestValue)
            {
                bestValue = values[i];
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    /// <summary>
    /// Thread count for ONNX Runtime intra-op execution on laptop CPUs.
    /// On hybrid Intel/AMD corporate laptops (for example 10-core/12-thread U-series
    /// chips sharing a 15 W envelope with Teams/Zoom and security agents), capping
    /// default threads to half of logical processors (between 2 and 6) avoids thread
    /// contention and thermal throttling while keeping short dictations fast.
    /// </summary>
    public static int ChooseThreadCount(int configuredThreads, int logicalProcessors)
    {
        if (configuredThreads > 0) return configuredThreads;
        int procs = Math.Max(1, logicalProcessors);
        return Math.Clamp(procs / 2, 2, 6);
    }
}
