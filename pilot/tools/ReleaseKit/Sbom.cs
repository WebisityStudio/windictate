using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace ReleaseKit;

/// <summary>One component of the runtime package (or of the build), for the SBOM.</summary>
public sealed class Component
{
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required string Supplier { get; init; }
    public required string SourceUrl { get; init; }
    public required string Licence { get; init; }
    public bool IsLicenceExpression { get; init; }
    public required string Purpose { get; init; }
    public string Type { get; init; } = "library";        // CycloneDX: application, library, framework, machine-learning-model
    public bool Shipped { get; init; } = true;              // false: build-only, or a prerequisite installed separately
    public string Scope { get; init; } = "Runtime";         // Runtime, Build-only, Prerequisite (not included)
    public string Modified { get; init; } = "Unmodified";
    public string? Purl { get; init; }
    public string? PackageSha512 { get; init; }             // of the NuGet package, hex
    public string? Sha256 { get; init; }                    // of the primary file itself (the model)
    public List<string> Files { get; } = new();
    public string Ref => $"{Name}@{Version}";
}

/// <summary>
/// Builds the software bill of materials from what was actually published:
/// every file in the program folder is assigned to exactly one component (the
/// build fails otherwise), using WinDictate.deps.json, the locked package
/// versions and the packages' own metadata.
/// </summary>
public static class Sbom
{
    public const string UpdateOwner = "TO BE ASSIGNED (support and ownership template)";

    public static List<Component> Collect(ReleaseContext ctx, string runtimeDir)
    {
        string packagesRoot = NuGetPackagesRoot(ctx.Root);
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(runtimeDir, "WinDictate.deps.json")));
        var target = deps.RootElement.GetProperty("targets").EnumerateObject().First(t => t.Name.EndsWith("/win-x64", StringComparison.Ordinal)).Value;
        var libraries = deps.RootElement.GetProperty("libraries");

        var components = new Dictionary<string, Component>(StringComparer.Ordinal);
        var owner = new Dictionary<string, Component>(StringComparer.OrdinalIgnoreCase); // file name -> component

        var app = new Component
        {
            Name = "WinDictate Restricted Pilot", Version = ctx.Version, Supplier = "Konrad Major (WinDictate project)",
            SourceUrl = $"{ctx.RepositoryUrl} (commit {ctx.Commit})", Licence = "MIT", Type = "application",
            Purpose = "Push-to-talk dictation: records while a shortcut is held, transcribes on the PC, inserts the text",
            Modified = "First-party code", Purl = $"pkg:github/WebisityStudio/windictate@{ctx.Commit}"
        };
        components[app.Ref] = app;

        foreach (var entry in target.EnumerateObject())
        {
            string[] nameVersion = entry.Name.Split('/');
            string id = nameVersion[0], version = nameVersion[1];
            if (id == "WinDictate") continue;
            string type = libraries.GetProperty(entry.Name).GetProperty("type").GetString()!;
            Component component = type == "runtimepack"
                ? RuntimePack(id.Replace("runtimepack.", ""), version)
                : Package(id, version, libraries.GetProperty(entry.Name), packagesRoot);
            components[component.Ref] = component;
            foreach (string kind in new[] { "runtime", "native", "resources" })
            {
                if (!entry.Value.TryGetProperty(kind, out var files)) continue;
                foreach (var file in files.EnumerateObject()) owner[Path.GetFileName(file.Name)] = component;
            }
        }

        ModelFileRecord prepRecord = ctx.Model.Files.First(f => f.FileName == "nemo128.onnx");
        var parakeetWeights = new Component
        {
            Name = $"NVIDIA Parakeet TDT 0.6B v2 ({ctx.Model.Name}, INT8 ONNX)",
            Version = $"upstream {ctx.Model.UpstreamRevision[..12]} / ONNX {ctx.Model.Revision[..12]}",
            Supplier = "NVIDIA (weights, CC-BY-4.0); onnx-asr / Ilya Stupakov (ONNX export and INT8 quantisation, MIT)",
            SourceUrl = ctx.Model.Url,
            Licence = "CC-BY-4.0",
            Type = "machine-learning-model",
            Modified = "Exported to ONNX and INT8-quantised from NVIDIA parakeet-tdt-0.6b-v2",
            Purpose = "Fixed English speech recognition model (encoder, TDT decoder/joint and vocabulary), loaded only after every file's SHA-256 is checked",
            Sha256 = ctx.Model.Sha256,
            Purl = $"pkg:huggingface/nvidia/parakeet-tdt-0.6b-v2@{ctx.Model.UpstreamRevision}"
        };
        components[parakeetWeights.Ref] = parakeetWeights;

        var preprocessor = new Component
        {
            Name = "onnx-asr NeMo 128-mel audio preprocessor (nemo128.onnx)",
            Version = $"revision {ctx.Model.Revision[..12]}",
            Supplier = "Ilya Stupakov (onnx-asr project)",
            SourceUrl = prepRecord.Url,
            Licence = "MIT",
            Type = "machine-learning-model",
            Purpose = "128-bin log-mel spectrogram audio feature extractor for Parakeet TDT, verified by SHA-256 before loading",
            Sha256 = prepRecord.Sha256,
            Purl = $"pkg:huggingface/istupakov/parakeet-tdt-0.6b-v2-onnx@{ctx.Model.Revision}"
        };
        components[preprocessor.Ref] = preprocessor;

        // Assign every shipped file to exactly one component.
        var unassigned = new List<string>();
        foreach (string file in Hashing.Files(runtimeDir))
        {
            string name = Path.GetFileName(file);
            Component? c =
                file.Equals("models/nemo128.onnx", StringComparison.Ordinal) ? preprocessor :
                file.StartsWith("models/", StringComparison.Ordinal) ? parakeetWeights :
                file is "WinDictate.exe" or "WinDictate.dll" or "WinDictate.deps.json" or "WinDictate.runtimeconfig.json"
                    or "LICENSE.txt" or "THIRD-PARTY-NOTICES.txt" ? app :
                owner.GetValueOrDefault(name);
            if (c == null) unassigned.Add(file);
            else c.Files.Add(file);
        }
        if (unassigned.Count > 0)
            throw new ReleaseException("These shipped files belong to no known component (the SBOM would be incomplete): " + string.Join(", ", unassigned));

        // Packages in the dependency graph that put no file in the program folder.
        foreach (var (id, version) in LockedPackages(ctx.Root))
        {
            string key = $"{id}@{version}";
            if (components.Values.Any(c => c.Name == id && c.Version == version)) continue;
            var notShipped = Package(id, version, null, packagesRoot, scope: "Not shipped (no files for win-x64)");
            components[key] = notShipped;
        }

        components["dotnet-sdk"] = new Component
        {
            Name = ".NET SDK", Version = ctx.SdkVersion, Supplier = "Microsoft / .NET Foundation", SourceUrl = "https://dotnet.microsoft.com",
            Licence = "MIT", Type = "application", Purpose = "Compiler and build tools (pinned in global.json)", Shipped = false, Scope = "Build-only"
        };
        components["vc-redist"] = new Component
        {
            Name = "Microsoft Visual C++ 2015-2022 Redistributable (x64)", Version = "14.x (latest supported)", Supplier = "Microsoft",
            SourceUrl = "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist", Licence = "Microsoft Software License Terms",
            Type = "framework", Purpose = "C/C++ runtime onnxruntime.dll loads (vcruntime140, vcruntime140_1, msvcp140)",
            Shipped = false, Scope = "Prerequisite (not included; install through the approved software route)"
        };
        foreach (var (id, version) in TestPackages(ctx.Root))
        {
            Component p = Package(id, version, null, packagesRoot, scope: "Build-only (tests)");
            components[$"test:{id}@{version}"] = new Component
            {
                Name = p.Name, Version = p.Version, Supplier = p.Supplier, SourceUrl = p.SourceUrl, Licence = p.Licence, Purl = p.Purl,
                Purpose = "Unit and Windows smoke tests; never shipped", Shipped = false, Scope = "Build-only (tests)",
                PackageSha512 = p.PackageSha512, IsLicenceExpression = p.IsLicenceExpression
            };
        }

        return components.Values
            .OrderBy(c => c.Shipped ? 0 : 1)
            .ThenBy(c => c.Type == "application" ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Component RuntimePack(string id, string version)
    {
        bool desktop = id.Contains("WindowsDesktop", StringComparison.Ordinal);
        return new Component
        {
            Name = id, Version = version, Supplier = "Microsoft / .NET Foundation",
            SourceUrl = desktop ? "https://github.com/dotnet/wpf, https://github.com/dotnet/winforms" : "https://github.com/dotnet/runtime",
            Licence = "MIT", Type = "framework", Purl = $"pkg:nuget/{id}@{version}",
            Purpose = desktop ? "WPF and Windows Forms user-interface frameworks (bundled, self-contained)"
                              : ".NET runtime and base class library (bundled, self-contained; unused parts such as the network stack are present but never called)"
        };
    }

    private static Component Package(string id, string version, JsonElement? library, string packagesRoot, string scope = "Runtime")
    {
        string folder = Path.Combine(packagesRoot, id.ToLowerInvariant(), version.ToLowerInvariant());
        string nuspecPath = Path.Combine(folder, id.ToLowerInvariant() + ".nuspec");
        if (!File.Exists(nuspecPath))
            throw new ReleaseException($"Package {id} {version} is missing its .nuspec in the NuGet cache.");
        XDocument nuspec;
        try { nuspec = XDocument.Load(nuspecPath); }
        catch (System.Xml.XmlException)
        {
            throw new ReleaseException($"Package {id} {version} has invalid .nuspec XML.");
        }
        XElement? meta = nuspec.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
        XElement? Get(string name) => meta?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        var licences = meta?.Elements().Where(e => e.Name.LocalName == "license").ToArray() ?? [];
        if (licences.Length > 1 || licences.Any(licence => licence.HasElements))
            throw new ReleaseException($"Package {id} {version} has ambiguous <license> metadata in its .nuspec.");
        XElement? licenceElement = licences.SingleOrDefault();
        string licence = ResolveLicence(id, version, folder, licenceElement);
        XElement? repo = Get("repository");
        string url = repo?.Attribute("url")?.Value is { Length: > 0 } repoUrl
            ? repoUrl + (repo.Attribute("commit")?.Value is { Length: > 0 } c ? $" (commit {c})" : "")
            : Get("projectUrl")?.Value.Trim() ?? $"https://www.nuget.org/packages/{id}/{version}";
        string supplier = Get("authors")?.Value.Trim() ?? "UNKNOWN";
        string description = Get("description")?.Value.Trim() ?? "";
        string? sha512 = null;
        string shaFile = Path.Combine(folder, $"{id.ToLowerInvariant()}.{version.ToLowerInvariant()}.nupkg.sha512");
        string? base64 = library?.TryGetProperty("sha512", out var s) == true ? s.GetString()?.Replace("sha512-", "") : null;
        base64 ??= File.Exists(shaFile) ? File.ReadAllText(shaFile).Trim() : null;
        if (base64 != null) sha512 = Convert.ToHexStringLower(Convert.FromBase64String(base64));

        return new Component
        {
            Name = id, Version = version, Supplier = supplier, SourceUrl = url, Licence = licence,
            IsLicenceExpression = string.Equals(licenceElement?.Attribute("type")?.Value.Trim(), "expression", StringComparison.OrdinalIgnoreCase),
            Purpose = PurposeOf(id, description), Purl = $"pkg:nuget/{id}@{version}", PackageSha512 = sha512,
            Shipped = scope == "Runtime", Scope = scope
        };
    }

    internal static string ResolveLicence(string id, string version, string packageFolder, XElement? licenceElement)
    {
        if (licenceElement == null)
            throw new ReleaseException($"Package {id} {version} has no <license> metadata in its .nuspec.");

        string? type = licenceElement.Attribute("type")?.Value?.Trim();
        string value = licenceElement.Value.Trim();
        if (string.Equals(type, "expression", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(value))
                throw new ReleaseException($"Package {id} {version} has an empty <license type=\"expression\"> element.");
            return value;
        }

        if (string.Equals(type, "file", StringComparison.OrdinalIgnoreCase))
        {
            string relative = value.Replace('\\', '/');
            if (relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Contains(".."))
                throw new ReleaseException($"Package {id} {version} must reference a licence file inside its package.");
            string licencePath = Path.Combine(packageFolder, relative);
            if (!File.Exists(licencePath))
                throw new ReleaseException($"Package {id} {version} references licence file '{value}', which was not found in the NuGet cache.");

            string detected = DetectLicenceFromText(File.ReadAllText(licencePath));
            if (detected.Length == 0)
                throw new ReleaseException($"Package {id} {version} licence file '{value}' could not be matched to a known SPDX identifier; review and map it explicitly.");
            return detected;
        }

        throw new ReleaseException($"Package {id} {version} has unsupported <license type=\"{type}\"> metadata.");
    }

    internal static string DetectLicenceFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (text.Contains("Permission is hereby granted, free of charge", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("THE SOFTWARE IS PROVIDED \"AS IS\"", StringComparison.OrdinalIgnoreCase))
            return "MIT";
        if (text.Contains("Apache License", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("Version 2.0", StringComparison.OrdinalIgnoreCase))
            return "Apache-2.0";
        if (text.Contains("Redistribution and use in source and binary forms", StringComparison.OrdinalIgnoreCase))
            return text.Contains("Neither the name of", StringComparison.OrdinalIgnoreCase) ? "BSD-3-Clause" : "BSD-2-Clause";
        return "";
    }

    private static string PurposeOf(string id, string description) => id switch
    {
        "Microsoft.ML.OnnxRuntime" => "Native Microsoft ONNX Runtime CPU inference engine for win-x64 (onnxruntime.dll, telemetry disabled)",
        "Microsoft.ML.OnnxRuntime.Managed" => "Managed .NET bindings to Microsoft ONNX Runtime",
        "System.Numerics.Tensors" => "Tensor primitives required by Microsoft.ML.OnnxRuntime.Managed",
        _ => description.Length > 140 ? description[..137] + "..." : description
    };

    private static string NuGetPackagesRoot(string root)
    {
        string? fromEnv = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;
        string listed = BuildCommand.Run(root, "dotnet", "nuget locals global-packages --list");
        int colon = listed.IndexOf(':');
        return colon > 0 ? listed[(colon + 1)..].Trim() : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    }

    private static IEnumerable<(string Id, string Version)> LockedPackages(string root, string project = "src/WinDictate")
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, project, "packages.lock.json")));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in doc.RootElement.GetProperty("dependencies").EnumerateObject())
            foreach (var package in framework.Value.EnumerateObject())
                if (package.Value.TryGetProperty("resolved", out var resolved) && seen.Add(package.Name + "@" + resolved.GetString()))
                    yield return (package.Name, resolved.GetString()!);
    }

    /// <summary>The test projects' direct packages (build-only).</summary>
    private static IEnumerable<(string Id, string Version)> TestPackages(string root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string project in new[] { "tests/WinDictate.Tests", "tests/WinDictate.UiSmoke" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, project, "packages.lock.json")));
            foreach (var framework in doc.RootElement.GetProperty("dependencies").EnumerateObject())
                foreach (var package in framework.Value.EnumerateObject())
                    if (package.Value.GetProperty("type").GetString() == "Direct" &&
                        !package.Name.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) &&
                        seen.Add(package.Name))
                        yield return (package.Name, package.Value.GetProperty("resolved").GetString()!);
        }
    }

    // ----- Output -----

    public static void WriteCycloneDx(List<Component> components, ReleaseContext ctx, string path)
    {
        string serial = DeterministicUuid($"{ctx.Commit}/{ctx.Version}/{ctx.Model.Sha256}");
        var root = new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.5",
            ["serialNumber"] = "urn:uuid:" + serial,
            ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["timestamp"] = ctx.BuildDate.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["tools"] = new JsonObject
                {
                    ["components"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "application", ["name"] = "WinDictate ReleaseKit", ["version"] = ctx.Version,
                        ["description"] = "pilot/tools/ReleaseKit in the source snapshot"
                    })
                },
                ["component"] = ToJson(components.First(c => c.Type == "application" && c.Shipped)),
                ["properties"] = new JsonArray(
                    Property("windictate:source-commit", ctx.Commit),
                    Property("windictate:dotnet-sdk", ctx.SdkVersion),
                    Property("windictate:dotnet-runtime", ctx.RuntimeVersion),
                    Property("windictate:network-access", "false"),
                    Property("windictate:external-cleanup", "false"),
                    Property("windictate:transcript-history", "false"))
            },
            ["components"] = new JsonArray(components.Where(c => !(c.Type == "application" && c.Shipped)).Select(c => (JsonNode)ToJson(c)).ToArray())
        };
        Json.WriteUtf8Lf(path, root.ToJsonString(Json.Readable) + "\n");
    }

    private static JsonObject ToJson(Component c)
    {
        var o = new JsonObject
        {
            ["type"] = c.Type,
            ["bom-ref"] = c.Ref,
            ["name"] = c.Name,
            ["version"] = c.Version,
            ["supplier"] = new JsonObject { ["name"] = c.Supplier },
            ["description"] = c.Purpose,
            ["scope"] = c.Shipped ? "required" : "excluded"
        };
        o["licenses"] = new JsonArray(c.Licence switch
        {
            "MIT" or "CC-BY-4.0" or "Apache-2.0" or "BSD-2-Clause" or "BSD-3-Clause" =>
                new JsonObject { ["license"] = new JsonObject { ["id"] = c.Licence } },
            _ when c.IsLicenceExpression => new JsonObject { ["expression"] = c.Licence },
            _ => new JsonObject { ["license"] = new JsonObject { ["name"] = c.Licence } }
        });
        if (c.Purl != null) o["purl"] = c.Purl;
        var hashes = new JsonArray();
        if (c.PackageSha512 != null) hashes.Add(new JsonObject { ["alg"] = "SHA-512", ["content"] = c.PackageSha512 });
        if (c.Sha256 != null) hashes.Add(new JsonObject { ["alg"] = "SHA-256", ["content"] = c.Sha256 });
        if (hashes.Count > 0) o["hashes"] = hashes;
        o["externalReferences"] = new JsonArray(new JsonObject { ["type"] = "vcs", ["url"] = c.SourceUrl.Split(' ')[0].TrimEnd(',') });
        o["properties"] = new JsonArray(
            Property("windictate:scope", c.Scope),
            Property("windictate:modified", c.Modified),
            Property("windictate:update-owner", UpdateOwner),
            Property("windictate:shipped-files", c.Files.Count.ToString()));
        return o;
    }

    private static JsonObject Property(string name, string value) => new() { ["name"] = name, ["value"] = value };

    public static void WriteCsv(List<Component> components, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name,Version or commit,Supplier or project,Source URL,Licence,Runtime or build-only,Modified,Purpose,Shipped files,Package SHA-512 or file SHA-256,Update owner");
        foreach (var c in components)
        {
            sb.AppendLine(string.Join(",", new[]
            {
                c.Name, c.Version, c.Supplier, c.SourceUrl, c.Licence, c.Scope, c.Modified, c.Purpose,
                c.Files.Count.ToString(), c.Sha256 ?? c.PackageSha512 ?? "", UpdateOwner
            }.Select(Csv)));
        }
        Json.WriteUtf8Lf(path, sb.ToString());
    }

    public static void WriteInventory(List<Component> components, ReleaseContext ctx, string runtimeDir, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Component inventory");
        sb.AppendLine();
        sb.AppendLine($"WinDictate Restricted Pilot {ctx.Version}, commit `{ctx.Commit}`. Generated from the published program folder by the release tool; every file in `01-Runtime/win-x64` is assigned to exactly one component below (the build fails otherwise).");
        sb.AppendLine();
        sb.AppendLine("| Component | Version | Licence | Scope | Files shipped | Purpose |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var c in components)
            sb.AppendLine($"| {Md(c.Name)} | {Md(c.Version)} | {Md(c.Licence)} | {Md(c.Scope)} | {c.Files.Count} | {Md(c.Purpose)} |");
        sb.AppendLine();
        sb.AppendLine("## Files by component");
        sb.AppendLine();
        foreach (var c in components.Where(c => c.Files.Count > 0))
        {
            long bytes = c.Files.Sum(f => new FileInfo(Path.Combine(runtimeDir, f)).Length);
            sb.AppendLine($"### {Md(c.Name)} {Md(c.Version)} ({c.Files.Count} files, {bytes / 1024.0 / 1024.0:F1} MB)");
            sb.AppendLine();
            foreach (string f in c.Files.OrderBy(x => x, StringComparer.Ordinal)) sb.AppendLine($"- `{f}`");
            sb.AppendLine();
        }
        sb.AppendLine("SHA-256 hashes of every file are in `05-Release/SHA256SUMS.txt`.");
        Json.WriteUtf8Lf(path, sb.ToString());
    }

    private static string Csv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    private static string Md(string value) => value.Replace("|", "\\|");

    private static string DeterministicUuid(string seed)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50); // version 5 style
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // RFC 4122 variant
        string hex = Convert.ToHexStringLower(hash.AsSpan(0, 16));
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }
}
