using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

return new VerificationTool().Run(args);

internal sealed class VerificationTool
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["texsync-ir"] = [],
        ["texsync-sync"] = ["texsync-ir"],
        ["texsync-pkg"] = [],
        ["texsync-layout"] = ["texsync-ir", "texsync-pkg"],
        ["texsync-io"] = ["texsync-ir", "texsync-pkg"],
        ["texsync-ffi"] = ["texsync-ir", "texsync-sync", "texsync-layout", "texsync-io"],
    };

    public int Run(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help")
            {
                Console.WriteLine("TeXSync.Tools verify|protocol [--root path] [--flatc path] [--cargo-deny path]");
                return args.Length == 0 ? 2 : 0;
            }

            var options = ParseOptions(args.AsSpan(1));
            var root = FindRoot(options.GetValueOrDefault("--root") ?? Environment.CurrentDirectory);
            var flatc = options.GetValueOrDefault("--flatc") ?? "flatc";

            switch (args[0])
            {
                case "verify":
                    VerifyArchitecture(root);
                    GenerateProtocol(root, flatc, check: true);
                    VerifyBuilds(root, options.GetValueOrDefault("--cargo-deny") ?? "cargo-deny");
                    return 0;
                case "protocol":
                    GenerateProtocol(root, flatc, check: false);
                    return 0;
                default:
                    throw new ArgumentException($"Unknown command '{args[0]}'. Use --help.");
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Dictionary<string, string> ParseOptions(ReadOnlySpan<string> args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            var key = args[i];
            if (key is not ("--root" or "--flatc" or "--cargo-deny")
                || i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !result.TryAdd(key, args[i + 1]))
            {
                throw new ArgumentException($"Invalid option '{key}'. Use --help.");
            }
        }
        return result;
    }

    private static string FindRoot(string from)
    {
        for (DirectoryInfo? directory = new(Path.GetFullPath(from)); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))
                && File.Exists(Path.Combine(directory.FullName, "core", "Cargo.toml"))
                && File.Exists(Path.Combine(directory.FullName, "desktop", "TeXSync.sln")))
            {
                return directory.FullName;
            }
        }
        throw new InvalidOperationException("TeXSync root not found. Run from the checkout or pass --root.");
    }

    private static void VerifyArchitecture(string root)
    {
        var core = Path.Combine(root, "core");
        using var metadata = JsonDocument.Parse(Execute(core, "cargo", true,
            "metadata", "--locked", "--format-version", "1", "--no-deps"));
        var workspace = metadata.RootElement;
        var memberIds = workspace.GetProperty("workspace_members").EnumerateArray()
            .Select(id => id.GetString()).ToHashSet(StringComparer.Ordinal);
        var members = workspace.GetProperty("packages").EnumerateArray()
            .Where(package => memberIds.Contains(package.GetProperty("id").GetString())).ToArray();

        if (members.Length != Allowed.Count
            || !Allowed.Keys.ToHashSet(StringComparer.Ordinal)
                .SetEquals(members.Select(package => package.GetProperty("name").GetString()!)))
        {
            throw new InvalidOperationException("The Rust workspace must contain the six crates in AGENTS.md.");
        }

        foreach (var member in members)
        {
            var name = member.GetProperty("name").GetString()!;
            var folder = Path.Combine(core, "crates", name);
            if (!SamePath(member.GetProperty("manifest_path").GetString()!, Path.Combine(folder, "Cargo.toml")))
            {
                throw new InvalidOperationException($"Unexpected manifest path for {name}.");
            }

            foreach (var dependency in member.GetProperty("dependencies").EnumerateArray())
            {
                var target = dependency.GetProperty("name").GetString()!;
                var path = dependency.TryGetProperty("path", out var value) ? value.GetString() : null;
                if (path is null && !Allowed.ContainsKey(target))
                {
                    continue;
                }
                if (!Allowed[name].Contains(target, StringComparer.Ordinal)
                    || path is null || !SamePath(path, Path.Combine(core, "crates", target)))
                {
                    throw new InvalidOperationException($"Forbidden dependency: {name} -> {target}.");
                }
            }
        }

        var desktop = Path.Combine(root, "desktop");
        var app = Path.Combine(desktop, "TeXSync.App", "TeXSync.App.csproj");
        var interop = Path.Combine(desktop, "TeXSync.Interop", "TeXSync.Interop.csproj");
        var references = ProjectReferences(app);
        if (references.Length != 1 || !SamePath(references[0], interop) || ProjectReferences(interop).Length != 0)
        {
            throw new InvalidOperationException("TeXSync.App may reference only TeXSync.Interop, which has no project references.");
        }

        Console.WriteLine("The project dependencies match AGENTS.md.");
    }

    private static string[] ProjectReferences(string manifest) =>
        XDocument.Load(manifest).Descendants("ProjectReference")
            .Select(reference => Path.GetFullPath(
                (string?)reference.Attribute("Include") ?? throw new InvalidOperationException(
                    $"ProjectReference in {manifest} is missing Include."),
                Path.GetDirectoryName(manifest)!)).ToArray();

    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void GenerateProtocol(string root, string flatc, bool check)
    {
        const string file = "contract_generated.rs";
        if (Execute(root, flatc, true, "--version").Trim() != "flatc version 25.2.10")
        {
            throw new InvalidOperationException("The protocol requires flatc 25.2.10.");
        }

        var ffi = Path.Combine(root, "core", "crates", "texsync-ffi");
        var canonical = Path.Combine(ffi, "src", "generated");
        var destination = check ? Path.Combine(root, "core", "target", "protocol-check") : canonical;
        Directory.CreateDirectory(destination);
        Execute(root, flatc, false, "--rust", "--gen-onefile", "-o", destination,
            Path.Combine(ffi, "schema", "contract.fbs"));
        Execute(root, "rustfmt", false, "--edition", "2024", Path.Combine(destination, file));

        if (check && !string.Equals(
            File.ReadAllText(Path.Combine(destination, file)).ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(canonical, file)).ReplaceLineEndings("\n"),
            StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Generated Rust protocol is stale. Run TeXSync.Tools protocol.");
        }
    }

    private static void VerifyBuilds(string root, string cargoDeny)
    {
        var core = Path.Combine(root, "core");
        Execute(core, "cargo", false, "check", "--locked", "--workspace", "--all-targets");
        Execute(core, "cargo", false, "test", "--locked", "--workspace");
        Execute(core, "cargo", false, "clippy", "--locked", "--workspace", "--all-targets", "--", "-D", "warnings");
        Execute(core, "cargo", false, "fmt", "--all", "--", "--check");
        Execute(core, cargoDeny, false, "--locked", "check");

        var desktop = Path.Combine(root, "desktop");
        Execute(desktop, "dotnet", false, "build", "--configuration", "Release", "/warnaserror");
        Execute(desktop, "dotnet", false, "test", "--configuration", "Release", "--no-build");
    }

    private static string Execute(string folder, string program, bool capture, params string[] args)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = capture,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Could not start {program}.");
        var output = capture ? process.StandardOutput.ReadToEnd() : string.Empty;
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{program} {string.Join(' ', args)} exited with {process.ExitCode}.");
        }
        return output;
    }
}
