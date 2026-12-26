using System.Security.Cryptography;
using WinDictate.Core;
using Xunit;

namespace WinDictate.Tests;

/// <summary>The model check and the system checks that run before anything native is loaded.</summary>
public sealed class PilotModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WinDictate.Tests", "model-" + Guid.NewGuid().ToString("N"));

    public PilotModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private (string Path, long Size, string Sha256) FakeFile(string content)
    {
        string path = Path.Combine(_dir, "model.onnx");
        File.WriteAllText(path, content);
        byte[] bytes = File.ReadAllBytes(path);
        return (path, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Fact]
    public void TheApprovedFile_Passes()
    {
        var (path, size, hash) = FakeFile("approved");
        Assert.Equal(ModelCheck.Ok, PilotModel.VerifyFile(path, size, hash));
        Assert.Equal(ModelCheck.Ok, PilotModel.VerifyFile(path, size, hash.ToUpperInvariant())); // case does not matter
    }

    [Fact]
    public void AMissingFile_IsReportedAsMissing()
    {
        Assert.Equal(ModelCheck.Missing, PilotModel.VerifyFile(Path.Combine(_dir, "absent.onnx"), 10, PilotModel.Sha256));
        ModelVerification check = PilotModel.VerifyDirectory(_dir);
        Assert.Equal(ModelCheck.Missing, check.Check);
        Assert.Equal(PilotModel.Files[0].FileName, check.FailedFile);
    }

    [Fact]
    public void AFileOfTheWrongSize_IsReportedAsWrongSize()
    {
        var (path, size, hash) = FakeFile("approved");
        Assert.Equal(ModelCheck.WrongSize, PilotModel.VerifyFile(path, size + 1, hash));
    }

    [Fact]
    public void AFileOfTheRightSizeButOtherContent_FailsTheChecksum()
    {
        var (path, size, _) = FakeFile("approved");
        string otherHash = Convert.ToHexStringLower(SHA256.HashData("tampered"u8.ToArray()));
        Assert.Equal(ModelCheck.WrongHash, PilotModel.VerifyFile(path, size, otherHash));
    }

    [Fact]
    public void EveryFailure_HasAPlainExplanation()
    {
        foreach (ModelCheck check in Enum.GetValues<ModelCheck>())
            Assert.Contains(check == ModelCheck.Ok ? "match" : PilotModel.FileName, PilotModel.Explain(check));
        Assert.Contains("nemo128.onnx", PilotModel.Explain(ModelCheck.Missing, "nemo128.onnx"));
        Assert.Equal(4, PilotModel.Files.Count);
        foreach (PilotModelFile file in PilotModel.Files)
            Assert.Equal(64, file.Sha256.Length);
        Assert.Equal(PilotModel.Sha256[..12], PilotModel.ShortHash);
        Assert.EndsWith(Path.Combine("models", PilotModel.FileName), PilotModel.DefaultPath);
    }

    [Fact]
    public void UnsupportedProcessor_GetsAPlainMessage()
    {
        string? message = SystemCheck.Problem(cpuSupported: false, Array.Empty<string>());
        Assert.NotNull(message);
        Assert.Contains("processor is not supported", message);
        Assert.Contains("AVX2", message);
    }

    [Fact]
    public void MissingVisualCppRuntime_GetsAPlainMessageNamingTheFiles()
    {
        string? message = SystemCheck.Problem(cpuSupported: true, new[] { "msvcp140.dll", "vcruntime140_1.dll" });
        Assert.NotNull(message);
        Assert.Contains("Visual C++ 2015-2022 Redistributable (x64)", message);
        Assert.Contains("msvcp140.dll, vcruntime140_1.dll", message);
    }

    [Fact]
    public void ASupportedPc_HasNoProblem()
    {
        Assert.Null(SystemCheck.Problem(cpuSupported: true, Array.Empty<string>()));
        Assert.Equal(new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" },
            SystemCheck.RequiredRuntimeLibraries);
    }

    [Fact]
    public void ReadAndVerifyFile_ReturnsVerifiedBytes_AndRejectsInvalidFiles()
    {
        var (path, size, hash) = FakeFile("verified-model-bytes");
        var (ok, bytes) = PilotModel.ReadAndVerifyFile(path, size, hash);
        Assert.Equal(ModelCheck.Ok, ok);
        Assert.NotNull(bytes);
        Assert.Equal("verified-model-bytes"u8.ToArray(), bytes);

        var (missing, missingBytes) = PilotModel.ReadAndVerifyFile(Path.Combine(_dir, "nope.onnx"), size, hash);
        Assert.Equal(ModelCheck.Missing, missing);
        Assert.Null(missingBytes);

        var (wrongSize, wrongSizeBytes) = PilotModel.ReadAndVerifyFile(path, size + 1, hash);
        Assert.Equal(ModelCheck.WrongSize, wrongSize);
        Assert.Null(wrongSizeBytes);

        string otherHash = Convert.ToHexStringLower(SHA256.HashData("other"u8.ToArray()));
        var (wrongHash, wrongHashBytes) = PilotModel.ReadAndVerifyFile(path, size, otherHash);
        Assert.Equal(ModelCheck.WrongHash, wrongHash);
        Assert.Null(wrongHashBytes);
    }

    [Fact]
    public void OpenAndVerifyLocked_ReturnsOpenHandle_AndRejectsInvalidFiles()
    {
        var (path, size, hash) = FakeFile("locked-encoder-bytes");
        var (ok, handle) = PilotModel.OpenAndVerifyLocked(path, size, hash);
        Assert.Equal(ModelCheck.Ok, ok);
        Assert.NotNull(handle);
        using (handle)
        {
            Assert.False(string.IsNullOrWhiteSpace(handle!.VerifiedPath));
            Assert.True(File.Exists(handle.VerifiedPath));
            if (OperatingSystem.IsWindows())
            {
                // Read sharing permits the existing reader. A refusal then isolates the requested write access.
                foreach (var share in new[] { FileShare.Read, FileShare.None })
                    Assert.Throws<IOException>(() =>
                    {
                        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, share);
                    });
            }
        }

        // After disposing the handle, the file is unlocked again.
        foreach (var share in new[] { FileShare.Read, FileShare.None })
        {
            using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, share);
            Assert.True(writer.CanWrite);
        }

        var (missing, missingHandle) = PilotModel.OpenAndVerifyLocked(Path.Combine(_dir, "nope.onnx"), size, hash);
        Assert.Equal(ModelCheck.Missing, missing);
        Assert.Null(missingHandle);

        var (wrongSize, wrongSizeHandle) = PilotModel.OpenAndVerifyLocked(path, size + 1, hash);
        Assert.Equal(ModelCheck.WrongSize, wrongSize);
        Assert.Null(wrongSizeHandle);

        string otherHash = Convert.ToHexStringLower(SHA256.HashData("tampered"u8.ToArray()));
        var (wrongHash, wrongHashHandle) = PilotModel.OpenAndVerifyLocked(path, size, otherHash);
        Assert.Equal(ModelCheck.WrongHash, wrongHash);
        Assert.Null(wrongHashHandle);
    }

    [Theory]
    [InlineData(@"\\?\C:\Programs\WinDictate\models\encoder-model.int8.onnx", @"C:\Programs\WinDictate\models\encoder-model.int8.onnx")]
    [InlineData(@"\\?\UNC\server\share\models\encoder-model.int8.onnx", @"\\server\share\models\encoder-model.int8.onnx")]
    [InlineData(@"C:\Plain\path.onnx", @"C:\Plain\path.onnx")]
    [InlineData("", "")]
    public void NormalizeWindowsFinalPath_HandlesDosUncAndPlainPaths(string raw, string expected) =>
        Assert.Equal(expected, PilotModel.NormalizeWindowsFinalPath(raw));

    [Fact]
    public void NormalizeWindowsFinalPath_PreservesExtendedPrefixForLongPaths()
    {
        string longPath = @"\\?\C:\" + new string('a', 260) + @"\encoder-model.int8.onnx";
        Assert.Equal(longPath, PilotModel.NormalizeWindowsFinalPath(longPath));
    }

    [Theory]
    [InlineData(259)]
    [InlineData(260)]
    public void NormalizeWindowsFinalPath_UncUsesLengthOfOrdinaryPath(int length)
    {
        const string prefix = @"\\server\share\models\";
        const string suffix = @"\encoder-model.int8.onnx";
        string ordinary = prefix + new string('a', length - prefix.Length - suffix.Length) + suffix;
        string extended = @"\\?\UNC\" + ordinary[2..];
        Assert.Equal(length < 260 ? ordinary : extended, PilotModel.NormalizeWindowsFinalPath(extended));
    }
}
