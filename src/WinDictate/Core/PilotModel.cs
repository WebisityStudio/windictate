using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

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
/// A verified model file held open with <see cref="FileShare.Read"/> (denying write,
/// delete and rename on Windows NTFS) until the speech engine has finished loading it
/// from <see cref="VerifiedPath"/>. Disposing releases the file lock.
/// </summary>
public sealed class VerifiedModelHandle : IDisposable
{
    private readonly FileStream _stream;

    internal VerifiedModelHandle(FileStream stream, string verifiedPath)
    {
        _stream = stream;
        VerifiedPath = verifiedPath;
    }

    /// <summary>
    /// Path to pass to ONNX Runtime while this handle remains open. On Windows this is
    /// the canonical final path resolved directly from the open file handle.
    /// </summary>
    public string VerifiedPath { get; }

    public void Dispose() => _stream.Dispose();
}

/// <summary>
/// The one speech model this build uses: NVIDIA Parakeet TDT 0.6B v2 (English,
/// INT8 ONNX). Its four files ship in the <c>models</c> folder next to
/// WinDictate.exe and are never downloaded. Before any file is loaded, every
/// file's size and SHA-256 are compared with the pinned values generated at
/// build time from <c>pilot/model.json</c>; if any file is missing or differs,
/// nothing is loaded.
/// </summary>
public static partial class PilotModel
{
    public const string PreprocessorFileName = "nemo128.onnx";
    public const string EncoderFileName = "encoder-model.int8.onnx";
    public const string DecoderJointFileName = "decoder_joint-model.int8.onnx";
    public const string VocabFileName = "vocab.txt";

    /// <summary>The language the model understands; it is English-only.</summary>
    public const string Language = "en";

    /// <summary>Where the model files are expected: the <c>models</c> folder beside the program.</summary>
    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "models");

    /// <summary>Path to the primary encoder file inside <see cref="DefaultDirectory"/>.</summary>
    public static string DefaultPath => Path.Combine(DefaultDirectory, FileName);

    /// <summary>The first 12 characters of the encoder hash, for display.</summary>
    public static string ShortHash => Sha256[..12];

    /// <summary>Returns the pinned record for one file in the model bundle.</summary>
    public static PilotModelFile GetFileRecord(string fileName) =>
        Files.First(f => string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));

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
    /// and SHA-256 on the open file handle.
    /// </summary>
    public static ModelCheck VerifyFile(string path, long expectedSize, string expectedSha256)
    {
        try
        {
            using FileStream stream = OpenReadOnly(path);
            return VerifyStream(stream, expectedSize, expectedSha256);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ModelCheck.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ModelCheck.Unreadable;
        }
    }

    /// <summary>
    /// Reads a pinned model file once into memory and checks its exact byte length
    /// and SHA-256 before returning the verified bytes. Eliminates verify-then-reopen
    /// races for files small enough to load from memory (preprocessor, decoder, vocab).
    /// </summary>
    public static (ModelCheck Check, byte[]? Bytes) ReadAndVerifyFile(string path, long expectedSize, string expectedSha256)
    {
        if (expectedSize < 0 || expectedSize > int.MaxValue)
            return (ModelCheck.WrongSize, null);
        try
        {
            using FileStream stream = OpenReadOnly(path);
            if (stream.Length != expectedSize) return (ModelCheck.WrongSize, null);

            var buffer = new byte[(int)expectedSize];
            stream.ReadExactly(buffer);
            if (stream.ReadByte() != -1) return (ModelCheck.WrongSize, null);

            string actual = Convert.ToHexStringLower(SHA256.HashData(buffer));
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                return (ModelCheck.WrongHash, null);

            return (ModelCheck.Ok, buffer);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (ModelCheck.Missing, null);
        }
        catch (EndOfStreamException)
        {
            return (ModelCheck.WrongSize, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ModelCheck.Unreadable, null);
        }
    }

    /// <summary>
    /// Opens a large pinned model file with <see cref="FileShare.Read"/> (denying write,
    /// delete and rename on Windows NTFS), verifies its exact byte count and SHA-256 on
    /// the open handle, rejects symlink/reparse-point replacements on Windows, resolves
    /// the canonical handle path, and returns the held handle so ONNX Runtime loads the
    /// verified file without a 622 MiB managed heap copy.
    /// </summary>
    public static (ModelCheck Check, VerifiedModelHandle? Handle) OpenAndVerifyLocked(
        string path, long expectedSize, string expectedSha256)
    {
        FileStream? stream = null;
        try
        {
            if (OperatingSystem.IsWindows() && IsReparsePoint(path))
                return (ModelCheck.WrongHash, null);

            stream = OpenReadOnly(path);
            ModelCheck check = VerifyStream(stream, expectedSize, expectedSha256);
            if (check != ModelCheck.Ok)
            {
                stream.Dispose();
                return (check, null);
            }

            string verifiedPath;
            if (OperatingSystem.IsWindows())
            {
                if (!TryGetFinalPath(stream.SafeFileHandle, out string? resolved) ||
                    string.IsNullOrEmpty(resolved) ||
                    IsReparsePoint(resolved))
                {
                    stream.Dispose();
                    return (ModelCheck.Unreadable, null);
                }
                verifiedPath = resolved;
            }
            else
            {
                verifiedPath = Path.GetFullPath(path);
            }

            var handle = new VerifiedModelHandle(stream, verifiedPath);
            stream = null; // ownership transferred to handle
            return (ModelCheck.Ok, handle);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            stream?.Dispose();
            return (ModelCheck.Missing, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            return (ModelCheck.Unreadable, null);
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

    // Model reads already supply the exact byte array or a 1 MiB hashing buffer.
    private static FileStream OpenReadOnly(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);

    private static ModelCheck VerifyStream(FileStream stream, long expectedSize, string expectedSha256)
    {
        if (stream.Length != expectedSize) return ModelCheck.WrongSize;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];
        long totalRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            if (totalRead > expectedSize) return ModelCheck.WrongSize;
            hasher.AppendData(buffer, 0, read);
        }
        if (totalRead != expectedSize) return ModelCheck.WrongSize;

        string actual = Convert.ToHexStringLower(hasher.GetHashAndReset());
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase)
            ? ModelCheck.Ok
            : ModelCheck.WrongHash;
    }

    private static bool IsReparsePoint(string path)
    {
        FileAttributes attrs = File.GetAttributes(path);
        return (attrs & FileAttributes.ReparsePoint) != 0;
    }

    private static bool TryGetFinalPath(SafeFileHandle handle, out string? path)
    {
        path = null;
        const uint FileNameNormalized = 0x0;
        uint needed = GetFinalPathNameByHandleW(handle, null, 0, FileNameNormalized);
        if (needed == 0) return false;

        char[] buffer = new char[needed];
        uint written = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, FileNameNormalized);
        if (written == 0 || written >= buffer.Length) return false;

        path = NormalizeWindowsFinalPath(new string(buffer, 0, (int)written));
        return path.Length > 0;
    }

    /// <summary>
    /// Converts a <c>GetFinalPathNameByHandleW</c> DOS path (such as <c>\\?\C:\...</c> or
    /// <c>\\?\UNC\server\share\...</c>) into a normal Windows path when within MAX_PATH,
    /// keeping the extended-length prefix for longer paths. Pure, so it is unit-tested on any OS.
    /// </summary>
    internal static string NormalizeWindowsFinalPath(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            string unc = @"\\" + raw[8..];
            return unc.Length < 260 ? unc : raw;
        }
        if (raw.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            raw.Length > 6 &&
            raw[5] == ':' &&
            raw.Length - 4 < 260)
            return raw[4..];
        return raw;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile, [Out] char[]? lpszFilePath, uint cchFilePath, uint dwFlags);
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
