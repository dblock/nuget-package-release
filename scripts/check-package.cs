// Checks the contents of the packed npr tool, library, and testing packages, installs the tool in a temporary consumer, runs npr through the library, and releases a project with the testing package.
// Usage: dotnet run scripts/check-package.cs <package-directory>
using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;

if (args.Length != 1)
{
    return Fail("Usage: dotnet run scripts/check-package.cs <package-directory>.");
}

const string tool = "nuget-package-release";
const string library = "NuGetPackageRelease";
const string testing = "NuGetPackageRelease.Testing";
var version = XDocument.Load("Directory.Build.props").Descendants("Version").Single().Value;
var directory = Path.GetFullPath(args[0]);
var expected = new[] { tool, library, testing }.Select(id => Path.Combine(directory, $"{id}.{version}.nupkg")).Order(StringComparer.Ordinal).ToArray();
var packages = Directory.GetFiles(directory, "*.nupkg").Order(StringComparer.Ordinal).ToArray();
if (!packages.SequenceEqual(expected))
{
    return Fail($"Expected only {string.Join(", ", expected)}, found: {string.Join(", ", packages)}.");
}

string[] common = ["README.md", "CHANGELOG.md", "LICENSE"];
var errors = new List<string>();
errors.AddRange(Check(tool, [.. common, "tools/net10.0/any/npr.dll", "tools/net10.0/any/NuGetPackageRelease.dll", "tools/net10.0/any/DotnetToolSettings.xml"]));
errors.AddRange(Check(library, [.. common, "lib/net10.0/NuGetPackageRelease.dll", "lib/net10.0/NuGetPackageRelease.xml"]));
errors.AddRange(Check(testing, [.. common, "lib/net10.0/NuGetPackageRelease.Testing.dll", "lib/net10.0/NuGetPackageRelease.Testing.xml"]));
if (errors.Count > 0)
{
    return Fail(string.Join(Environment.NewLine, errors));
}

var consumer = Directory.CreateTempSubdirectory("npr-consumer-");
try
{
    File.WriteAllText(Path.Combine(consumer.FullName, "nuget.config"), $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <clear />
            <add key="local" value="{directory}" />
          </packageSources>
        </configuration>
        """);
    foreach (var file in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
    {
        File.WriteAllText(Path.Combine(consumer.FullName, file), "<Project />\n");
    }

    Run(consumer.FullName, "dotnet", "new", "tool-manifest");
    Run(consumer.FullName, "dotnet", "tool", "install", tool, "--version", version);
    var installed = Run(consumer.FullName, "dotnet", "npr", "--version").Trim();
    if (installed != version)
    {
        return Fail($"The installed npr printed {installed}, expected {version}.");
    }

    var runner = Path.Combine(consumer.FullName, "Runner");
    Run(consumer.FullName, "dotnet", "new", "console", "--output", runner);
    Run(runner, "dotnet", "add", "package", library, "--version", version);
    File.WriteAllText(Path.Combine(runner, "Program.cs"), "return NuGetPackageRelease.NprCli.Run(args, Console.Out, Console.Error, new NuGetPackageRelease.NprHost { Hooks = new NuGetPackageRelease.LifecycleHooks() });\n");
    var referenced = Run(runner, "dotnet", "run", "--", "--version").Trim();
    if (referenced != version)
    {
        return Fail($"A runner that references {library} printed {referenced}, expected {version}.");
    }

    var tester = Path.Combine(consumer.FullName, "Tester");
    Run(consumer.FullName, "dotnet", "new", "console", "--output", tester);
    Run(tester, "dotnet", "add", "package", testing, "--version", version);
    File.WriteAllText(Path.Combine(tester, "Program.cs"), """
        using NuGetPackageRelease.Testing;

        using var project = ReleaseTestProject.Create();
        project.Write("README.md", "# Widget\n");
        project.Commit("Add a readme.");
        Console.Write(project.RemoteFile("master", "README.md"));
        var run = project.Run("--version");
        Console.Write(run.Output);
        return run.ExitCode;
        """);
    var tested = Run(tester, "dotnet", "run").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    if (tested is not ["# Widget", var testedVersion] || testedVersion != version)
    {
        return Fail($"A project that references {testing} printed {string.Join(" | ", tested)}, expected # Widget and {version}.");
    }

    Console.WriteLine($"Checked {string.Join(", ", packages.Select(Path.GetFileName))}, ran the installed npr {installed}, ran npr {referenced} from a runner, and ran a release test project.");
    return 0;
}
finally
{
    consumer.Delete(recursive: true);
}

IEnumerable<string> Check(string id, string[] required)
{
    using var archive = ZipFile.OpenRead(Path.Combine(directory, $"{id}.{version}.nupkg"));
    var entries = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
    return [
        .. required.Where(file => !entries.Contains(file)).Select(file => $"{id} is missing {file}."),
        .. entries.Where(entry => entry.Contains("Tests", StringComparison.Ordinal)).Select(entry => $"{id} contains test file {entry}."),
    ];
}

static string Run(string directory, string file, params string[] arguments)
{
    var start = new ProcessStartInfo(file, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"{file} {string.Join(' ', arguments)} failed with exit code {process.ExitCode}.{Environment.NewLine}{output.Result}{error}");
    }

    return output.Result;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
