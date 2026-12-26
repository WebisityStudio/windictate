using ReleaseKit;

// See Usage() for options. A successful dry run still cannot be submitted.

try
{
    var options = Options.Parse(args);
    return options.Command switch
    {
        "build" => await BuildCommand.RunAsync(options),
        "verify" => Hashing.VerifyCommand(options.Required("path")),
        "sanitise" or "sanitize" => Sanitiser.Command(options.Required("path"), options.Get("deny-file")),
        _ => Usage()
    };
}
catch (ReleaseException ex)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine("RELEASE FAILED: " + ex.Message);
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    // Operating system errors can contain file names that the scan must withhold.
    Console.Error.WriteLine("RELEASE FAILED: Could not read or write a required file or archive.");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("Usage: ReleaseKit build --out <folder> [--model <folder>] [--build-date <iso8601>] [--branch <name>] [--allow-dirty] [--skip-tests] [--deny-file <file>]");
    Console.Error.WriteLine("       ReleaseKit verify --path <folder>");
    Console.Error.WriteLine("       ReleaseKit sanitise --path <folder> [--deny-file <file>]");
    return 2;
}

namespace ReleaseKit
{
    /// <summary>A step failed: the release must stop.</summary>
    public sealed class ReleaseException(string message) : Exception(message);

    /// <summary>Command-line options: a command, then --name value pairs and --flags.</summary>
    public sealed class Options
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

        public string Command { get; private init; } = "";

        public static Options Parse(string[] args)
        {
            var options = new Options { Command = args.Length > 0 ? args[0].ToLowerInvariant() : "" };
            for (int i = 1; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ReleaseException("Expected a named option.");
                string name = args[i][2..].ToLowerInvariant();
                bool flag = name is "allow-dirty" or "skip-tests";
                bool supported = options.Command switch
                {
                    "build" => flag || name is "out" or "model" or "build-date" or "branch" or "deny-file",
                    "verify" => name == "path",
                    "sanitise" or "sanitize" => name is "path" or "deny-file",
                    _ => false
                };
                if (!supported) throw new ReleaseException("Unknown option for this command. See ReleaseKit usage.");
                if (options.Flag(name)) throw new ReleaseException($"Duplicate option --{name}.");
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                if (flag && hasValue) throw new ReleaseException($"--{name} takes no value.");
                if (!flag && (!hasValue || string.IsNullOrWhiteSpace(args[i + 1])))
                    throw new ReleaseException($"--{name} requires a value.");
                options._values[name] = flag ? null : args[++i];
            }
            return options;
        }

        public bool Flag(string name) => _values.ContainsKey(name);

        public string? Get(string name) => _values.TryGetValue(name, out string? value) ? value : null;

        public string Required(string name) =>
            Get(name) ?? throw new ReleaseException($"--{name} is required for '{Command}'.");
    }
}
