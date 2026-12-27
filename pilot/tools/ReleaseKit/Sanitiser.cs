using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseKit;

/// <summary>Something the sanitisation scan found.</summary>
public sealed record Finding(string File, int Line, string Category, string Excerpt, bool Blocking, string? Note = null);

/// <summary>
/// The brief's sanitisation review, automated: scans every text file in the
/// package, including every file inside the source snapshot ZIP, for personal
/// paths, network paths, e-mail addresses, web addresses outside a reviewed
/// list of public hosts, credential-looking strings, sensitive file names and
/// any private terms supplied at build time (for example an employer's name,
/// which is never written into the repository or the report). Program
/// binaries are scanned for the build machine's user and computer names.
/// </summary>
public static class Sanitiser
{
    private const int MiB = 1024 * 1024;
    private const int MaxEntries = 4096;
    private const int MaxArchiveBytes = 96 * MiB;
    private const int MaxTextBytes = 8 * MiB;
    private const int MaxLineChars = 64 * 1024;
    private const int MaxFindings = 8192;

    private static ReleaseException Incomplete(string reason) =>
        new($"Scan incomplete: {reason}. No sanitisation approval can be given.");

    private static readonly string[] TextExtensions =
    {
        ".md", ".txt", ".json", ".csv", ".ps1", ".sh", ".py", ".cs", ".xaml", ".csproj", ".props", ".targets", ".sln",
        ".yml", ".yaml", ".config", ".manifest", ".xml", ".editorconfig", ".gitignore", ".gitattributes", ".resx"
    };

    private static readonly string[] SensitiveNames =
    {
        ".env", "secrets.json", "id_rsa", "id_ed25519", ".npmrc", ".pypirc", "credentials", ".git-credentials"
    };

    private static readonly string[] SensitiveExtensions = { ".pfx", ".p12", ".pem", ".key", ".snk", ".user", ".pdb" };

    // Built from parts so this file does not match its own patterns.
    private static readonly Regex WindowsHome = new(@"[A-Za-z]:\\" + @"Users\\(?!Public\\|Default\\|All Users\\)[^\\\s""'<>]+", RegexOptions.IgnoreCase);
    private static readonly Regex UnixHome = new("(?<![A-Za-z0-9])/(?:Users|home)/" + @"[A-Za-z][A-Za-z0-9._-]+");
    private static readonly Regex Unc = new(@"(?<![\\""'A-Za-z0-9])\\" + @"\\[A-Za-z0-9][A-Za-z0-9._-]+\\[A-Za-z0-9$._-]+");
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}");
    private static readonly Regex Url = new(@"https?://([A-Za-z0-9.-]+)", RegexOptions.IgnoreCase);
    private static readonly Regex Secret = new(
        "-----BEGIN [A-Z ]*PRIVATE " + "KEY-----|AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{20,}|xox[baprs]-[A-Za-z0-9-]{10,}|eyJ[A-Za-z0-9_-]{20,}\\.[A-Za-z0-9_-]{20,}");
    private static readonly Regex Keyword = new(@"(?i)\b(api[_-]?key|secret|password|passwd|token|connection ?string)\b");

    public static int Command(string path, string? denyFile)
    {
        var findings = Scan(Path.GetFullPath(path), denyFile);
        foreach (var f in findings.Where(f => f.Blocking))
            Console.WriteLine($"BLOCKING {f.Category}: {f.File}:{f.Line}: {f.Excerpt}");
        Console.WriteLine($"{findings.Count(f => f.Blocking)} blocking, {findings.Count(f => !f.Blocking)} reviewed or allowed.");
        return findings.Any(f => f.Blocking) ? 1 : 0;
    }

    internal static string[] ReadPrivateTerms(string? denyFile)
    {
        if (denyFile == null) return [];
        string[] terms;
        try
        {
            terms = File.ReadAllLines(denyFile, new UTF8Encoding(false, true))
                .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ReleaseException("Cannot read the requested --deny-file. Supply a readable text file.");
        }
        if (terms.Length == 0 || terms.Any(term => term.Length < 2))
            throw new ReleaseException("--deny-file must list one or more terms of at least two characters each.");
        return terms;
    }

    public static List<Finding> Scan(string root, string? denyFile, IReadOnlySet<string>? verifiedModelBinaries = null) =>
        ScanWithTerms(root, ReadPrivateTerms(denyFile), verifiedModelBinaries);

    internal static List<Finding> ScanWithTerms(string root, string[] privateTerms, IReadOnlySet<string>? verifiedModelBinaries = null)
    {
        var allowedHosts = AllowedHosts();
        var pinnedModels = verifiedModelBinaries == null ? PinnedModelBinaries() : null;
        PrivateTermCount = privateTerms.Length;
        var machineMarkers = new[] { Environment.UserName, Environment.MachineName }
            .Where(m => !string.IsNullOrWhiteSpace(m) && m.Length >= 4 && !m.Equals("runner", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var findings = new List<Finding>();
        FilesScanned = 0;
        ArchiveEntriesScanned = 0;
        foreach (string file in Hashing.Files(root))
        {
            string full = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
            string displayPath = CheckName(file, findings, privateTerms);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var source = File.OpenRead(full);
                int count = CheckArchiveDirectory(source);
                using var zip = new ZipArchive(source, ZipArchiveMode.Read);
                if (zip.Entries.Count != count) throw Incomplete("inconsistent ZIP directory");
                long remaining = MaxArchiveBytes;
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.Length > 1024 || entry.Length < 0 || entry.Length > remaining)
                        throw Incomplete("ZIP name or expanded size exceeds the limit");
                    remaining -= entry.Length;
                    string inner = CheckName($"{displayPath}!/{entry.FullName}", findings, privateTerms);
                    if (!IsText(entry.FullName)) continue;
                    if (entry.Length > MaxTextBytes) throw Incomplete("expanded ZIP text exceeds 8 MiB");
                    using var data = entry.Open();
                    using var bounded = new EntryStream(data, entry.Length);
                    ScanText(inner, bounded, findings, allowedHosts, privateTerms, machineMarkers);
                    ArchiveEntriesScanned++;
                }
            }
            else if (IsText(file))
            {
                using var data = File.OpenRead(full);
                ScanText(displayPath, data, findings, allowedHosts, privateTerms, machineMarkers);
            }
            else if (!IsVerifiedModelBinary(file, full, verifiedModelBinaries, pinnedModels))
            {
                ScanBinary(displayPath, full, findings, privateTerms, machineMarkers);
            }
            FilesScanned++;
        }
        return findings;
    }

    public static int FilesScanned { get; private set; }
    public static int ArchiveEntriesScanned { get; private set; }
    public static int PrivateTermCount { get; private set; }

    // ZipArchive materialises the directory when Entries is accessed. Bound it
    // first, on the same open file. Only single-volume, non-ZIP64 source ZIPs
    // fit this package format. Git archive includes a commit comment.
    private static int CheckArchiveDirectory(FileStream source)
    {
        const int endRecordSize = 22;
        var tail = new byte[Math.Min(source.Length, endRecordSize + ushort.MaxValue)];
        source.Position = source.Length - tail.Length;
        source.ReadExactly(tail);
        source.Position = 0;
        int end = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0 || end + endRecordSize > tail.Length) throw Incomplete("invalid ZIP directory");
        var record = tail.AsSpan(end);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != count || count > MaxEntries ||
            size > 2 * MiB || (long)offset + size != source.Length - record.Length ||
            endRecordSize + BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length)
            throw Incomplete("unsupported ZIP or directory limit exceeded");
        return count;
    }

    // Each entry has already been charged against both byte limits. Enforce
    // that charge on the actual decompressed stream, including its final read.
    private sealed class EntryStream(Stream source, long remaining) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            int read = source.Read(buffer[..(int)Math.Min(buffer.Length, remaining + 1)]);
            if (read > remaining || (read == 0 && remaining != 0))
                throw Incomplete("expanded data differs from ZIP entry size");
            remaining -= read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
    }

    private static bool IsText(string name) =>
        TextExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) ||
        Path.GetFileName(name) is "LICENSE" or "README";

    private static void Record(List<Finding> findings, Finding finding)
    {
        if (findings.Count >= MaxFindings) throw Incomplete("too many findings");
        findings.Add(finding);
    }

    private static string CheckName(string file, List<Finding> findings, string[] privateTerms)
    {
        string name = Path.GetFileName(file.Replace('\\', '/'));
        bool privatePath = privateTerms.Any(term => file.Contains(term, StringComparison.OrdinalIgnoreCase));
        string displayPath = privatePath ? "[path withheld]" : file;
        if (privatePath)
            Record(findings, new Finding(displayPath, 0, "Private term in path", "[term withheld]", Blocking: true));
        if (SensitiveNames.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase)) ||
            SensitiveExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            Record(findings, new Finding(displayPath, 0, "Sensitive file name", privatePath ? "[withheld]" : name, Blocking: true));
        return displayPath;
    }

    /// <summary>Third-party licence and notice texts are public documents: their contents are reported but never block.</summary>
    private static bool IsThirdPartyText(string file) =>
        file.Contains("THIRD-PARTY-NOTICES", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("/LICENCES/", StringComparison.Ordinal) ||
        file.Contains("pilot/compliance/licences/", StringComparison.Ordinal);

    /// <summary>The scanner's own definitions and the guard tests name the very patterns they look for.</summary>
    private static bool IsScannerDefinition(string file) =>
        file.EndsWith("pilot/tools/ReleaseKit/Sanitiser.cs", StringComparison.Ordinal) ||
        file.EndsWith("tests/WinDictate.Tests/PilotGuardTests.cs", StringComparison.Ordinal);

    private static IEnumerable<string> Lines(Stream data)
    {
        using var reader = new StreamReader(data, Encoding.UTF8, leaveOpen: true);
        var line = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) != 0)
        {
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] == '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                }
                else
                {
                    if (line.Length == MaxLineChars) throw Incomplete("text line exceeds 65536 characters");
                    line.Append(buffer[i]);
                }
            }
        }
        if (line.Length != 0) yield return line.ToString();
    }

    private static void ScanText(string file, Stream data, List<Finding> findings, HashSet<string> allowedHosts,
        string[] privateTerms, string[] machineMarkers)
    {
        bool thirdParty = IsThirdPartyText(file);
        bool scanner = IsScannerDefinition(file);
        int n = 0;
        foreach (string line in Lines(data))
        {
            n++;
            // A second match on this line (e.g. a keyword or address) could disclose the same term.
            bool containsTerm = privateTerms.Any(term => line.Contains(term, StringComparison.OrdinalIgnoreCase));
            if (containsTerm && privateTerms.Any(term => Regex.IsMatch(line, $@"(?i)(?<![A-Za-z0-9]){Regex.Escape(term)}(?![A-Za-z0-9])")))
            {
                Record(findings, new Finding(file, n, "Private term (supplied at build time)", "[term withheld]", Blocking: true));
                continue;
            }
            bool machineName = machineMarkers.Any(marker => line.Contains(marker, StringComparison.OrdinalIgnoreCase));
            bool credential = Secret.IsMatch(line);
            void Add(string category, string excerpt, bool blocking, string? note = null)
            {
                Record(findings, new Finding(file, n, category, machineName || credential || containsTerm ? "[withheld]" : Short(excerpt),
                    blocking && !thirdParty && !scanner,
                    thirdParty ? "third-party licence text (public)" : scanner ? "scanner or guard definition" : note));
            }

            foreach (Match m in WindowsHome.Matches(line)) Add("Personal Windows path", m.Value, true);
            foreach (Match m in UnixHome.Matches(line)) Add("Personal home path", m.Value, true);
            foreach (Match m in Unc.Matches(line)) Add("Network (UNC) path", m.Value, true);
            foreach (Match m in Email.Matches(line))
            {
                if (m.Value.EndsWith("@example.com", StringComparison.OrdinalIgnoreCase)) continue;
                Add("E-mail address", m.Value, true);
            }
            foreach (Match m in Url.Matches(line))
            {
                string host = m.Groups[1].Value.ToLowerInvariant().TrimEnd('.');
                if (IsReservedExample(host)) continue; // can never be a real endpoint (RFC 2606 / RFC 6761)
                bool known = allowedHosts.Contains(host) || allowedHosts.Any(h => host.EndsWith("." + h, StringComparison.Ordinal));
                if (!known) Add("Web address outside the reviewed public hosts", m.Value, true);
            }
            if (credential) Add("Credential-like string", "[withheld]", true);
            if (machineName)
                Record(findings, new Finding(file, n, "Build machine user or computer name", "[name withheld]", Blocking: !thirdParty));
            foreach (Match m in Keyword.Matches(line))
                Add("Keyword for review: " + m.Value.ToLowerInvariant(), line.Trim(), false, "reviewed: see context");
        }
    }

    /// <summary>Domains reserved for documentation and testing, which never belong to anyone.</summary>
    private static bool IsReservedExample(string host) =>
        host is "example.com" or "example.org" or "example.net" ||
        host.EndsWith(".example.com", StringComparison.Ordinal) || host.EndsWith(".example.org", StringComparison.Ordinal) ||
        host.EndsWith(".example.net", StringComparison.Ordinal) || host.EndsWith(".test", StringComparison.Ordinal) ||
        host.EndsWith(".invalid", StringComparison.Ordinal) || host.EndsWith(".example", StringComparison.Ordinal);

    /// <summary>
    /// Third-party ONNX model weights whose exact size and SHA-256 match pilot/model.json cannot
    /// contain build-machine identifiers; scanning 600+ MB of INT8 tensor weights for short
    /// usernames produces random byte collisions.
    /// </summary>
    private static bool IsVerifiedModelBinary(
        string file,
        string full,
        IReadOnlySet<string>? preVerified,
        IReadOnlyDictionary<string, ModelFileRecord>? pinnedModels)
    {
        if (!file.StartsWith("01-Runtime/win-x64/models/", StringComparison.OrdinalIgnoreCase) ||
            !file.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            return false;
        if (preVerified != null)
            return preVerified.Contains(file);
        if (pinnedModels == null || !pinnedModels.TryGetValue(Path.GetFileName(file), out ModelFileRecord? expected))
            return false;
        return new FileInfo(full).Length == expected.SizeBytes &&
               string.Equals(Hashing.Sha256Of(full), expected.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, ModelFileRecord>? PinnedModelBinaries()
    {
        try
        {
            var model = ModelRecord.Load(BuildCommand.FindRoot());
            return model.Files
                .Where(f => f.FileName.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(f => f.FileName, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return null;
        }
    }

    private static void ScanBinary(string file, string full, List<Finding> findings, string[] privateTerms, string[] machineMarkers)
    {
        var needles = machineMarkers.Select(m => ("Build machine user or computer name", m))
            .Concat(privateTerms.Select(t => ("Private term (supplied at build time)", t)))
            .ToArray();
        if (needles.Length == 0) return;
        byte[] data = File.ReadAllBytes(full);
        foreach (var (category, needle) in needles)
        {
            foreach (Encoding encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                byte[] pattern = encoding.GetBytes(needle);
                if (data.AsSpan().IndexOf(pattern) >= 0 ||
                    data.AsSpan().IndexOf(encoding.GetBytes(needle.ToLowerInvariant())) >= 0 ||
                    data.AsSpan().IndexOf(encoding.GetBytes(needle.ToUpperInvariant())) >= 0)
                {
                    Record(findings, new Finding(file, 0, category + " (in a binary)", "[withheld]", Blocking: true));
                    break;
                }
            }
        }
    }

    private static HashSet<string> AllowedHosts()
    {
        string list = Path.Combine(BuildCommand.FindRoot(), "pilot", "sanitise-allowed-hosts.txt");
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(list))
            foreach (string line in File.ReadAllLines(list))
                if (line.Trim() is { Length: > 0 } h && !h.StartsWith('#')) hosts.Add(h);
        return hosts;
    }

    public static void WriteReport(List<Finding> findings, string path, ReleaseContext ctx)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Sanitisation report");
        sb.AppendLine();
        sb.AppendLine($"WinDictate Restricted Pilot {ctx.Version}, commit `{ctx.Commit}`. Produced by the release tool before hashing and zipping.");
        sb.AppendLine();
        sb.AppendLine($"- Files scanned: {FilesScanned} (plus {ArchiveEntriesScanned} text files inside the source snapshot ZIP)");
        sb.AppendLine($"- Private terms checked (supplied at build time, not recorded here): {PrivateTermCount}");
        sb.AppendLine("- Build machine user and computer names: checked in every text file and every program binary (SHA-256-verified pinned ONNX model weights excluded from raw byte-substring matching)");
        sb.AppendLine("- Checks: personal Windows and home paths, network (UNC) paths, e-mail addresses, web addresses outside `pilot/sanitise-allowed-hosts.txt` (reserved example domains such as example.com are ignored), credential-like strings, sensitive file names, and the brief's keywords (API key, secret, password, token, connection string) for review");
        sb.AppendLine();
        var blocking = findings.Where(f => f.Blocking).ToList();
        sb.AppendLine($"## Blocking findings: {blocking.Count}");
        sb.AppendLine();
        if (blocking.Count == 0) sb.AppendLine("None. The package may be hashed and zipped.");
        foreach (var f in blocking) sb.AppendLine($"- **{f.Category}**: `{f.File}`:{f.Line} `{f.Excerpt}`");
        sb.AppendLine();
        sb.AppendLine("## Allowed findings (summary)");
        sb.AppendLine();
        sb.AppendLine("Matches inside third-party licence and notice texts (public documents shipped as their authors wrote them) and inside the scanner's own pattern definitions.");
        sb.AppendLine();
        sb.AppendLine("| Category | Reason | Count |");
        sb.AppendLine("|---|---|---|");
        foreach (var group in findings.Where(f => !f.Blocking && !f.Category.StartsWith("Keyword", StringComparison.Ordinal))
                     .GroupBy(f => (f.Category, f.Note)).OrderBy(g => g.Key.Category, StringComparer.Ordinal))
            sb.AppendLine($"| {group.Key.Category} | {group.Key.Note} | {group.Count()} |");
        sb.AppendLine();
        sb.AppendLine("## Keywords for review");
        sb.AppendLine();
        sb.AppendLine("Review these matches in context. Lines containing private terms are reported only as blocking findings. Third-party licence texts are excluded.");
        sb.AppendLine();
        foreach (var f in findings.Where(f => f.Category.StartsWith("Keyword", StringComparison.Ordinal) && f.Note != "third-party licence text (public)")
                     .OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line))
            sb.AppendLine($"- `{f.File}`:{f.Line} ({f.Category[(f.Category.IndexOf(':') + 2)..]}) `{f.Excerpt.Replace("`", "'")}`");
        Json.WriteUtf8Lf(path, sb.ToString());
    }

    private static string Short(string value) => value.Length <= 140 ? value : value[..137] + "...";
}
