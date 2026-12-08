// Checks the contents of the packed npr tool, and installs it as a local tool in a temporary consumer.
// Usage: dotnet run scripts/check-package.cs <package-directory>
using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;

if (args.Length != 1)
{
    return Fail("Usage: dotnet run scripts/check-package.cs <package-directory>.");
}

const string id = "nuget-package-release";
var version = XDocument.Load("Directory.Build.props").Descendants("Version").Single().Value;
var directory = Path.GetFullPath(args[0]);
var packages = Directory.GetFiles(directory, "*.nupkg");
var path = Path.Combine(directory, $"{id}.{version}.nupkg");
if (packages.Length != 1 || packages[0] != path)
{
    return Fail($"Expected only {path}, found: {string.Join(", ", packages)}.");
}

var errors = new List<string>();
using (var archive = ZipFile.OpenRead(path))
{
    var entries = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
    string[] required = ["tools/net10.0/any/NuGetPackageRelease.dll", "tools/net10.0/any/DotnetToolSettings.xml", "README.md", "CHANGELOG.md", "LICENSE"];
    errors.AddRange(required.Where(file => !entries.Contains(file)).Select(file => $"The package is missing {file}."));
    errors.AddRange(entries.Where(entry => entry.Contains("Tests", StringComparison.Ordinal)).Select(entry => $"The package contains test file {entry}."));
}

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
    Run(consumer.FullName, "dotnet", "new", "tool-manifest");
    Run(consumer.FullName, "dotnet", "tool", "install", id, "--version", version);
    var output = Run(consumer.FullName, "dotnet", "npr", "--version").Trim();
    if (output != version)
    {
        return Fail($"The installed npr printed {output}, expected {version}.");
    }

    Console.WriteLine($"Checked {Path.GetFileName(path)} and ran the installed npr {output}.");
    return 0;
}
finally
{
    consumer.Delete(recursive: true);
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
