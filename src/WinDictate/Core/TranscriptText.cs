using System.Text.RegularExpressions;

namespace WinDictate.Core;

/// <summary>
/// Pure text handling between speech recognition and insertion (unit-tested off Windows).
/// Deterministic rules only — no generative rewriting.
/// </summary>
public static class TranscriptText
{
    // Non-speech annotations such as [BLANK_AUDIO], [MUSIC], [ Silence ],
    // (coughing), (upbeat music) or *sighs*. Dictated text can contain brackets
    // too ("[GBP]", "(not the current account)"), so a span is only treated as
    // an annotation when every word in it describes a sound and at least one
    // word is an actual sound or noise word.

    private static readonly HashSet<string> SoundWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "blank", "audio", "silence", "silent", "pause", "speech", "foreign",
        "music", "musical", "song", "singing", "sings", "humming", "hums", "whistling", "whistles",
        "applause", "applauding", "clapping", "claps", "cheering", "cheers",
        "laughter", "laugh", "laughs", "laughing", "chuckle", "chuckles", "chuckling",
        "giggle", "giggles", "giggling",
        "cough", "coughs", "coughing", "sneeze", "sneezes", "sneezing",
        "sniff", "sniffs", "sniffing", "sniffles", "sniffling",
        "sigh", "sighs", "sighing", "gasp", "gasps", "gasping", "groan", "groans", "groaning",
        "yawn", "yawns", "yawning", "breath", "breaths", "breathing", "breathes",
        "inhales", "exhales", "panting", "throat",
        "noise", "noises", "sound", "sounds", "static", "beep", "beeps", "beeping",
        "buzz", "buzzing", "ringing", "rings", "click", "clicks", "clicking",
        "typing", "tapping", "knocking", "knock", "knocks", "footsteps", "rustling",
        "thud", "bang", "crash", "whoosh", "chime", "chimes", "ding", "door", "slams",
        "crying", "cries", "sobbing", "sobs", "screaming", "screams", "shouting", "shouts",
        "inaudible", "unintelligible", "indistinct", "mumbling", "mumbles",
        "muttering", "mutters", "whispering", "whispers", "crosstalk", "chatter", "chattering",
        "engine", "traffic", "wind", "rain", "thunder", "siren", "chirping", "barking"
    };

    // Words that may accompany a sound word ("upbeat music", "clears throat",
    // "speaking in foreign language") but never make an annotation on their own.
    private static readonly HashSet<string> DescriptorWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "in", "of", "on", "with", "no", "some",
        "soft", "softly", "gentle", "gently", "light", "lightly", "loud", "loudly",
        "quiet", "quietly", "faint", "faintly", "distant", "background", "heavy", "heavily",
        "upbeat", "dramatic", "suspenseful", "ominous", "cheerful", "sad", "slow", "fast",
        "intense", "mysterious", "tense", "eerie", "calm", "relaxing", "nervous", "nervously",
        "playing", "plays", "continues", "continuing", "fades", "fading", "ends", "starts", "begins",
        "audience", "crowd", "people", "man", "woman", "men", "women", "person", "speaker",
        "speaking", "speaks", "language", "clears", "clearing", "phone", "keyboard", "dog", "birds"
    };

    private const char Removed = '\u0001'; // placeholder for a removed annotation; never in model output

    private static readonly Regex SquareSpan = new(@"\[([^\[\]\r\n]{1,80})\]", RegexOptions.CultureInvariant);
    private static readonly Regex RoundSpan = new(@"\(([^()\r\n]{1,80})\)", RegexOptions.CultureInvariant);
    private static readonly Regex StarSpan = new(@"\*([^*\r\n]{1,60})\*", RegexOptions.CultureInvariant);
    private static readonly Regex MusicNotes = new("[♩♪♫♬]+", RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);

    // A run of removed annotations, possibly separated by spaces.
    private const string RemovedRun = "\u0001(?:\\s*\u0001)*";
    // Annotation at the start or after a sentence/clause mark, followed by its own
    // now-orphaned punctuation: "Hello. (laughs). Next" -> "Hello. Next".
    private static readonly Regex OrphanedPunctuation =
        new(@"(?:^|(?<=[.!?,;:]))\s*" + RemovedRun + @"\s*[.,;:!?]+", RegexOptions.CultureInvariant);
    // Annotation right before punctuation: "I agree (laughs)." -> "I agree."
    private static readonly Regex BeforePunctuation =
        new(@"\s*" + RemovedRun + @"\s*(?=[.,;:!?])", RegexOptions.CultureInvariant);
    // Annotation between words: "Hello [BLANK_AUDIO] world" -> "Hello world".
    private static readonly Regex BetweenWords =
        new(@"\s*" + RemovedRun + @"\s*", RegexOptions.CultureInvariant);

    // Unambiguous non-lexical hesitation fillers ("Um, we should", "we, uh, need").
    // Never touches real English words such as "so", "like", "well", "actually" or "err",
    // nor capitals: ERM (enterprise risk management), ER and UM are abbreviations.
    private const string Filler = "(?:[Uu]m+|[Uu]h+|[Ee]r(?:m+)?|[Hh]mm+)";
    private static readonly Regex LeadingFiller =
        new(@"^(?:(?:" + Filler + @"|[Aa]h+)\b[,\s]*)+", RegexOptions.CultureInvariant);
    // At the start of a later sentence: "Done. Um, we should" -> "Done. We should".
    private static readonly Regex SentenceStartFiller =
        new(@"([.!?]\s+)(?:" + Filler + @"\b[,\s]*)+(\p{L})", RegexOptions.CultureInvariant);
    // A sentence of its own at the end: "Done. Um." -> "Done."
    private static readonly Regex TrailingFillerSentence =
        new(@"(?<=[.!?])\s+" + Filler + @"\b[.!?]?$", RegexOptions.CultureInvariant);
    private static readonly Regex MidFiller =
        new(@"(?:,\s*|\s+)" + Filler + @"\b(?:\s*,|\s+(?=[A-Za-z]))", RegexOptions.CultureInvariant);
    private static readonly Regex TrailingFiller =
        new(@"(?:,\s*|\s+)" + Filler + @"\b([.!?]?)$", RegexOptions.CultureInvariant);
    // "that that" and "had had" are left out: both are ordinary English ("he had had a loan").
    private static readonly Regex StutteredWord =
        new(@"\b(the|a|an|to|of|in|on|at|for|with|and|or|but|this|we|i|it|is|was|are|be|have)\s+(\1)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SpaceBeforePunct =
        new(@"\s+([,!?;:]|\.(?!\d))", RegexOptions.CultureInvariant); // but not before a decimal: "is .5%"
    private static readonly Regex DoubleComma =
        new(@",\s*,+", RegexOptions.CultureInvariant);

    /// <summary>
    /// The exact text to insert: trimmed, plus one trailing space when enabled so
    /// that consecutive dictations do not run together ("Hello there.How are you?").
    /// Returns "" when there is nothing to insert.
    /// </summary>
    public static string ForInsertion(string? text, bool addTrailingSpace)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return "";
        return addTrailingSpace ? trimmed + " " : trimmed;
    }

    /// <summary>
    /// Removes non-speech annotations and tidies the whitespace they leave behind,
    /// without touching dictated content in brackets.
    /// </summary>
    public static string StripAnnotations(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";

        var text = SquareSpan.Replace(raw, RemoveIfAnnotation);
        text = RoundSpan.Replace(text, RemoveIfAnnotation);
        text = StarSpan.Replace(text, RemoveIfAnnotation);
        text = MusicNotes.Replace(text, Removed.ToString());

        text = Whitespace.Replace(text, " ");
        if (text.Contains(Removed))
        {
            text = OrphanedPunctuation.Replace(text, "");
            text = BeforePunctuation.Replace(text, "");
            text = BetweenWords.Replace(text, " ");
        }
        return text.Trim();
    }

    /// <summary>
    /// Safe, deterministic post-recognition tidy: removes unambiguous hesitation
    /// fillers (um/uh/er/erm), collapses accidental repeated function words, tidies
    /// punctuation spacing, and applies optional custom word casing or
    /// <c>heard=written</c> replacements. The model's own capitals are kept: a full stop
    /// is not always the end of a sentence ("e.g. the", "approx. five", "vs. last year").
    /// </summary>
    public static string Tidy(string raw, string? vocabularyHint = null)
    {
        string text = StripAnnotations(raw);
        if (text.Length == 0) return "";

        text = LeadingFiller.Replace(text, "");
        text = SentenceStartFiller.Replace(text, m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        text = TrailingFillerSentence.Replace(text, "");
        text = MidFiller.Replace(text, m => m.Value.StartsWith(',') && m.Value.EndsWith(',') ? ", " : " ");
        text = TrailingFiller.Replace(text, "$1");
        text = StutteredWord.Replace(text, m =>
            IsAbbreviation(m.Groups[1].Value) || IsAbbreviation(m.Groups[2].Value) ? m.Value : m.Groups[1].Value);
        text = DoubleComma.Replace(text, ",");
        text = SpaceBeforePunct.Replace(text, "$1");
        text = Whitespace.Replace(text, " ").Trim();

        if (text.Length == 0) return "";

        // Capitalise the first letter if filler removal exposed a lowercase sentence start,
        // but not in names written that way (iPhone, eBay).
        if (char.IsLower(text[0]) && !text.TakeWhile(char.IsLetter).Any(char.IsUpper))
            text = char.ToUpperInvariant(text[0]) + text[1..];

        if (!string.IsNullOrWhiteSpace(vocabularyHint))
            text = ApplyCustomWords(text, vocabularyHint);

        return text.Trim();
    }

    /// <summary>
    /// Applies user-entered custom words deterministically after recognition.
    /// Plain entries (<c>GDPR, WinDictate</c>) fix exact whole-word casing;
    /// <c>heard=written</c> entries replace exact whole words or phrases case-insensitively.
    /// </summary>
    public static string ApplyCustomWords(string text, string vocabularyHint)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(vocabularyHint))
            return text;

        string result = text;
        string[] entries = vocabularyHint.Split(new[] { ',', ';', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string entry in entries)
        {
            if (entry.Length == 0) continue;
            int eq = entry.IndexOf('=');
            string find;
            string replace;
            if (eq > 0 && eq < entry.Length - 1)
            {
                find = entry[..eq].Trim();
                replace = entry[(eq + 1)..].Trim();
            }
            else
            {
                find = entry;
                replace = entry;
            }
            if (find.Length == 0 || replace.Length == 0) continue;

            // Match whole tokens only so partial substrings inside other words are never altered.
            var pattern = new Regex($@"(?<![\p{{L}}\p{{N}}_]){Regex.Escape(find)}(?![\p{{L}}\p{{N}}_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            result = pattern.Replace(result, _ => replace);
        }
        return result;
    }

    /// <summary>"IT", "OR": written in capitals, so not a repeat of the small word ("I told IT it was down").</summary>
    private static bool IsAbbreviation(string word) => word.Length > 1 && word.All(char.IsUpper);

    private static string RemoveIfAnnotation(Match m) =>
        IsAnnotation(m.Groups[1].Value) ? Removed.ToString() : m.Value;

    /// <summary>True when a bracketed span's inner text only describes non-speech audio.</summary>
    internal static bool IsAnnotation(string inner)
    {
        var words = inner.Split(new[] { ' ', '\t', '_', '-', Removed }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', '!', '?', ';', ':', '"', '\'', '’'))
            .Where(w => w.Length > 0)
            .ToList();
        if (words.Count == 0 || words.Count > 6) return false;

        bool anySound = false;
        foreach (var word in words)
        {
            if (SoundWords.Contains(word)) anySound = true;
            else if (!DescriptorWords.Contains(word)) return false;
        }
        return anySound;
    }
}
