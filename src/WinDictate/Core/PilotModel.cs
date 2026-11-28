using System.IO;
using System.Security.Cryptography;

namespace WinDictate.Core;

/// <summary>What a check of the speech model files found.</summary>
public enum ModelCheck
{
    Ok,
    Missing,
    WrongSize,
    WrongHash,
    Unreadable
}

/// <summary>One pinned file in the speech model bundle.</summary>
public sealed record PilotModelFile(string FileName, long SizeBytes, string Sha256, string Role);

/// <summary>Result of checking the speech model bundle, naming any file that failed.</summary>
public readonly record struct ModelVerification(ModelCheck Check, string? FailedFile = null);

/// <summary>
/// The one speech model this build uses: NVIDIA Parakeet TDT 0.6B v2 (English,
/// INT8 ONNX). Its four files ship in the <c>models</c> folder next to
/// WinDictate.exe and are never downloaded. Before any file is loaded, every
/// file's size and SHA-256 are compared with the values below; if any file is
/// missing or differs, nothing is loaded.
///
/// The same values are recorded in <c>pilot/model.json</c>, which the release
/// build uses to fetch and verify the files; a unit test keeps the two in step.
/// </summary>
public static class PilotModel
{
    /// <summary>Short model identifier.</summary>
    public const string Name = "parakeet-tdt-0.6b-v2";

    /// <summary>Human-readable model name for Settings and About.</summary>
    public const string DisplayName = "Parakeet TDT 0.6B v2 (INT8 ONNX)";

    public const string PreprocessorFileName = "nemo128.onnx";
    public const string EncoderFileName = "encoder-model.int8.onnx";
    public const string DecoderJointFileName = "decoder_joint-model.int8.onnx";
    public const string VocabFileName = "vocab.txt";

    /// <summary>Primary weights file name (encoder).</summary>
    public const string FileName = EncoderFileName;

    /// <summary>SHA-256 of the primary encoder weights file.</summary>
    public const string Sha256 = "3e0581fda6ab843888b51e56d7ee78b6d5bc3237ec113af1f732d1d5286aa155";

    /// <summary>All four pinned files that make up the speech model bundle.</summary>
    public static readonly IReadOnlyList<PilotModelFile> Files = new[]
    {
        new PilotModelFile(
            PreprocessorFileName,
            139_764,
            "a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f",
            "128-bin log-mel audio preprocessor (NeMo / onnx-asr)"),
        new PilotModelFile(
            EncoderFileName,
            652_184_014,
            Sha256,
            "FastConformer audio encoder (INT8 ONNX)"),
        new PilotModelFile(
            DecoderJointFileName,
            8_998_286,
            "a449f49acd68979d418651dd2dcb737cc0f1bf0225e009e29ee326354edbf7d3",
            "Token-and-Duration Transducer prediction and joint network (INT8 ONNX)"),
        new PilotModelFile(
            VocabFileName,
            9_384,
            "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d",
            "SentencePiece token vocabulary (1,025 entries including blank)")
    };

    /// <summary>Combined byte size of all four pinned files.</summary>
    public const long SizeBytes = 139_764L + 652_184_014L + 8_998_286L + 9_384L;

    /// <summary>The language the model understands; it is English-only.</summary>
    public const string Language = "en";

    /// <summary>Where the model files are expected: the <c>models</c> folder beside the program.</summary>
    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "models");

    /// <summary>Path to the primary encoder file inside <see cref="DefaultDirectory"/>.</summary>
    public static string DefaultPath => Path.Combine(DefaultDirectory, FileName);

    /// <summary>The first 12 characters of the encoder hash, for display.</summary>
    public static string ShortHash => Sha256[..12];

    /// <summary>
    /// Checks every pinned model file in <paramref name="modelsDir"/> against its
    /// size and SHA-256. Reads about 631 MiB in total, so it is only called off
    /// the UI thread.
    /// </summary>
    public static ModelVerification VerifyDirectory(string modelsDir)
    {
        foreach (PilotModelFile file in Files)
        {
            ModelCheck check = VerifyFile(Path.Combine(modelsDir, file.FileName), file.SizeBytes, file.Sha256);
            if (check != ModelCheck.Ok) return new ModelVerification(check, file.FileName);
        }
        return new ModelVerification(ModelCheck.Ok);
    }

    /// <summary>Checks all pinned model files in <paramref name="modelsDir"/>.</summary>
    public static ModelCheck Verify(string modelsDir) => VerifyDirectory(modelsDir).Check;

    /// <summary>
    /// Checks a single file at <paramref name="path"/> against the expected size
    /// and SHA-256.
    /// </summary>
    public static ModelCheck VerifyFile(string path, long expectedSize, string expectedSha256)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return ModelCheck.Missing;
            if (file.Length != expectedSize) return ModelCheck.WrongSize;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1 << 20, FileOptions.SequentialScan);
            string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase)
                ? ModelCheck.Ok
                : ModelCheck.WrongHash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ModelCheck.Unreadable;
        }
    }

    /// <summary>A plain explanation of a failed check, for the user and the log.</summary>
    public static string Explain(ModelCheck check, string? fileName = null)
    {
        string target = string.IsNullOrWhiteSpace(fileName) ? FileName : fileName;
        return check switch
        {
            ModelCheck.Missing => $"The speech model file ({target}) is missing from the program's models folder.",
            ModelCheck.WrongSize or ModelCheck.WrongHash =>
                $"The speech model file ({target}) is not the approved file: its checksum does not match. It may be damaged or replaced.",
            ModelCheck.Unreadable => $"The speech model file ({target}) could not be read.",
            _ => "All speech model files are in place and match the approved checksums."
        };
    }
}

/// <summary>The speech model could not be used; <see cref="Check"/> says why.</summary>
public sealed class ModelUnavailableException : Exception
{
    public ModelUnavailableException(ModelCheck check, string? fileName = null)
        : base(PilotModel.Explain(check, fileName))
    {
        Check = check;
        FailedFile = fileName;
    }

    public ModelCheck Check { get; }
    public string? FailedFile { get; }
}
