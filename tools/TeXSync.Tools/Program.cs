using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

return new VerificationTool().Run(args);

internal sealed class VerificationTool
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProtocolTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromMinutes(15);
    private static readonly string[] ToolOptions = ["--flatc", "--rustfmt", "--cargo-deny"];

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
                Console.WriteLine("""
                    TeXSync.Tools verify [--root path] [--flatc path] [--rustfmt path] [--cargo-deny path] [--continue-on-error]
                    TeXSync.Tools win32-preview [--root path] [--smoke]
                    TeXSync.Tools protocol [--root path] [--flatc path] [--rustfmt path]
                    TeXSync.Tools install-hooks [--root path] [--flatc path] [--rustfmt path] [--cargo-deny path]
                    """);
                return args.Length == 0 ? 2 : 0;
            }

            var command = args[0];
            var options = ParseOptions(command, args.AsSpan(1));
            var root = FindRoot(options.GetValueOrDefault("--root") ?? Environment.CurrentDirectory);
            if (command == "install-hooks")
            {
                InstallPrePushHook(root, options);
                return 0;
            }

            if (command == "win32-preview")
            {
                BuildNativePreview(root, options.ContainsKey("--smoke"));
                return 0;
            }

            var flatc = ToolPath(options.GetValueOrDefault("--flatc") ?? "flatc");
            var rustfmt = ToolPath(options.GetValueOrDefault("--rustfmt") ??
                Environment.GetEnvironmentVariable("RUSTFMT") ?? "rustfmt");

            if (command == "verify")
            {
                return Verify(root, flatc, rustfmt, ToolPath(options.GetValueOrDefault("--cargo-deny") ?? "cargo-deny"),
                    options.ContainsKey("--continue-on-error"));
            }

            GenerateProtocol(root, flatc, rustfmt, check: false);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static Dictionary<string, string> ParseOptions(string command, ReadOnlySpan<string> args)
    {
        string[] allowed = command switch
        {
            "win32-preview" => ["--root", "--smoke"],
            "verify" => ["--root", .. ToolOptions, "--continue-on-error"],
            "protocol" => ["--root", "--flatc", "--rustfmt"],
            "install-hooks" => ["--root", .. ToolOptions],
            _ => throw new ArgumentException($"Unknown command '{command}'. Use --help."),
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length;)
        {
            var key = args[i++];
            if (!allowed.Contains(key, StringComparer.Ordinal) || result.ContainsKey(key))
            {
                throw new ArgumentException($"Invalid option '{key}'. Use --help.");
            }
            if (key is "--continue-on-error" or "--smoke")
            {
                result.Add(key, "");
                continue;
            }
            if (i == args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                args[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Missing value for '{key}'. Use --help.");
            }
            result.Add(key, args[i++]);
        }
        return result;
    }

    private static void BuildNativePreview(string root, bool smoke)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture !=
            System.Runtime.InteropServices.Architecture.X64)
            throw new InvalidOperationException("El prototipo Win32 requiere Windows x64.");

        var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(installer))
            throw new InvalidOperationException("Instala Visual Studio Build Tools con las herramientas de C++ y Windows SDK.");
        var installation = Execute(root, installer, true, ProbeTimeout,
            ["-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
             "-property", "installationPath"]).Trim();
        var msbuild = Path.Combine(installation, "MSBuild", "Current", "Bin", "amd64", "MSBuild.exe");
        if (!File.Exists(msbuild))
            throw new InvalidOperationException("No se encontró MSBuild x64 con las herramientas de C++.");

        var project = Path.Combine(root, "desktop", "TeXSync.NativePreview");
        var output = Path.Combine(project, "bin", "native-preview");
        RibbonIconSources.Generate(root, Path.Combine(project, "obj", "native", "RibbonIcons.g.h"));
        Execute(project, "dotnet", false, VerificationTimeout,
            ["build", "TeXSync.NativePreview.csproj", "--configuration", "Release", "--output", output, "/warnaserror"]);
        Execute(project, msbuild, false, VerificationTimeout,
            ["native/TeXSync.NativePreview.vcxproj", "/nologo", "/verbosity:minimal", "/p:Configuration=Release",
             "/p:Platform=x64", $"/p:OutDir={output}{Path.DirectorySeparatorChar}"]);
        var executable = Path.Combine(output, "TeXSync.NativePreview.exe");
        if (smoke)
            Execute(project, executable, false, ProbeTimeout, ["--smoke"]);
        else
            Console.WriteLine(executable);
    }

    private static string ToolPath(string value) => Path.GetFileName(value) == value ? value : Path.GetFullPath(value);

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
        using var metadata = JsonDocument.Parse(Execute(core, "cargo", true, ProbeTimeout,
            ["metadata", "--locked", "--format-version", "1", "--no-deps"]));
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

    private static void GenerateProtocol(string root, string flatc, string rustfmt, bool check)
    {
        const string file = "contract_generated.rs";
        const string expectedVersion = "flatc version 25.2.10";
        var reportedVersion = Execute(root, flatc, true, ProbeTimeout, ["--version"]).Trim();
        if (reportedVersion != expectedVersion)
        {
            throw new InvalidOperationException(
                $"Expected '{expectedVersion}' from '{flatc}'. Got '{reportedVersion}'. Use --flatc to select the required executable.");
        }

        var ffi = Path.Combine(root, "core", "crates", "texsync-ffi");
        var canonical = Path.Combine(ffi, "src", "generated");
        var destination = check ? Path.Combine(root, "core", "target", "protocol-check") : canonical;
        Directory.CreateDirectory(destination);
        Execute(root, flatc, false, ProtocolTimeout, ["--rust", "--gen-onefile", "-o", destination,
            Path.Combine(ffi, "schema", "contract.fbs")]);
        Execute(root, rustfmt, false, ProtocolTimeout, ["--edition", "2024", Path.Combine(destination, file)]);

        if (check && !string.Equals(
            File.ReadAllText(Path.Combine(destination, file)).ReplaceLineEndings("\n"),
            File.ReadAllText(Path.Combine(canonical, file)).ReplaceLineEndings("\n"),
            StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Generated Rust protocol is stale. Run TeXSync.Tools protocol.");
        }
    }

    private static int Verify(string root, string flatc, string rustfmt, string cargoDeny, bool continueOnError)
    {
        var failures = 0;
        Check("Architecture", () => VerifyArchitecture(root));
        Check("FlatBuffers protocol", () => GenerateProtocol(root, flatc, rustfmt, check: true));

        var core = Path.Combine(root, "core");
        Check("Cargo check", () => Execute(core, "cargo", false, VerificationTimeout,
            ["check", "--locked", "--workspace", "--all-targets"]));
        Check("Rust tests", () => Execute(core, "cargo", false, VerificationTimeout,
            ["test", "--locked", "--workspace"]));
        Check("Clippy", () => Execute(core, "cargo", false, VerificationTimeout,
            ["clippy", "--locked", "--workspace", "--all-targets", "--", "-D", "warnings"]));
        Check("Rust format", () => Execute(core, "cargo", false, ProtocolTimeout,
            ["fmt", "--all", "--", "--check"], rustfmt));
        Check("Cargo deny", () => Execute(core, cargoDeny, false, VerificationTimeout, ["--locked", "check"]));

        var desktop = Path.Combine(root, "desktop");
        if (Check(".NET build", () => Execute(desktop, "dotnet", false, VerificationTimeout,
            ["build", "--configuration", "Release", "/warnaserror"])))
        {
            Check(".NET tests", () => Execute(desktop, "dotnet", false, VerificationTimeout,
                ["test", "--configuration", "Release", "--no-build"]));
        }
        else
        {
            Console.Error.WriteLine("Skipped .NET tests because the Release build failed.");
        }
        return failures == 0 ? 0 : 1;

        bool Check(string label, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception error) when (continueOnError)
            {
                failures++;
                Console.Error.WriteLine($"{label}: {error.Message}");
                return false;
            }
        }
    }

    private static void InstallPrePushHook(string root, IReadOnlyDictionary<string, string> options)
    {
        var prefix = Execute(root, "git", true, ProbeTimeout, ["rev-parse", "--show-prefix"]).TrimEnd('\r', '\n');
        if (prefix.Length != 0)
        {
            throw new InvalidOperationException("TeXSync must be the root of the Git worktree to install the hook.");
        }

        var path = Execute(root, "git", true, ProbeTimeout,
            ["rev-parse", "--path-format=absolute", "--git-path", "hooks/pre-push"]).TrimEnd('\r', '\n');
        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException("Git did not return an absolute pre-push hook path.");
        }

        var hook = "#!/usr/bin/env sh\n" +
            "set -eu\n" +
            "root=$(git rev-parse --show-toplevel)\n" +
            "exec dotnet run --project \"$root/tools/TeXSync.Tools\" -- verify --root \"$root\"";
        foreach (var key in ToolOptions)
        {
            if (options.TryGetValue(key, out var value))
            {
                hook += $" {key} '{ToolPath(value).Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";
            }
        }
        hook += " </dev/null\n";
        var bytes = Encoding.UTF8.GetBytes(hook);

        if (CheckExistingHook())
        {
            return;
        }

        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".pre-push-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(temporary) | UnixFileMode.UserExecute);
            }
            try
            {
                File.Move(temporary, path);
                Console.WriteLine($"Installed pre-push hook at {path}.");
            }
            catch (IOException) when (File.Exists(path))
            {
                if (!CheckExistingHook())
                {
                    throw;
                }
            }
        }
        finally
        {
            File.Delete(temporary);
        }

        bool CheckExistingHook()
        {
            if (!File.Exists(path))
            {
                return false;
            }
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidOperationException($"An existing pre-push hook was preserved at {path}.");
            }
            Console.WriteLine($"TeXSync pre-push hook is already installed at {path}.");
            return true;
        }
    }

    private static string Execute(string folder, string program, bool capture, TimeSpan timeout,
        string[] args, string? rustfmt = null)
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
        if (rustfmt is not null)
        {
            start.Environment["RUSTFMT"] = rustfmt;
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Could not start {program}.");
        using var deadline = new CancellationTokenSource(timeout);
        var output = capture ? process.StandardOutput.ReadToEndAsync(deadline.Token) : Task.FromResult(string.Empty);
        try
        {
            Task.WhenAll(process.WaitForExitAsync(deadline.Token), output)
                .WaitAsync(deadline.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            var message = $"{program} {string.Join(' ', args)} timed out after {timeout.TotalSeconds:0} seconds.";
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process can exit while handling the timeout.
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or AggregateException)
            {
                throw new TimeoutException($"{message} Could not stop the process tree: {error.Message}", error);
            }
            throw new TimeoutException(message);
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{program} {string.Join(' ', args)} exited with {process.ExitCode}.");
        }
        return output.GetAwaiter().GetResult();
    }
}
