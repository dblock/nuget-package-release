using System.IO.Compression;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// A NuGet source on disk with some libraries and a stand-in for the CycloneDX tool, so no test needs nuget.org.
/// </summary>
public sealed class FakeCycloneDx : IDisposable
{
    /// <summary>
    /// The variable with the way in which the tool fails: <c>exit</c>, <c>silent</c>, <c>text</c>, <c>paths</c>, <c>version</c>, <c>change</c>, or <c>large</c>.
    /// </summary>
    public const string Failure = "FAKE_CYCLONEDX_FAILURE";

    /// <summary>
    /// The variable with the path of the file to which the tool adds its arguments, the names of its environment variables, and its package folder.
    /// </summary>
    public const string Log = "FAKE_CYCLONEDX_LOG";

    // Like the real tool, it writes a random serial number and the current time, and copies the links of the package metadata.
    private const string Source = """
        using System.Text.Json;

        string Option(string name) => args[Array.IndexOf(args, name) + 1];
        if (Environment.GetEnvironmentVariable("FAKE_CYCLONEDX_LOG") is { } log)
        {
            File.AppendAllText(log, string.Join(" ", args) + "\n" + string.Join("\n", Environment.GetEnvironmentVariables().Keys.Cast<string>()) + "\npackages: " + Environment.GetEnvironmentVariable("NUGET_PACKAGES") + "\n");
        }

        var failure = Environment.GetEnvironmentVariable("FAKE_CYCLONEDX_FAILURE");
        if (failure == "exit")
        {
            // The line endings of Windows on every platform.
            Console.Error.Write("Unable to read https://user:hunter2@packages.example.com/index.json?token=hunter2.\r\n");
            Console.Error.Write("Unable to read https://user:hunter2/x@packages.example.com/index.json.\r\n");
            return 4;
        }

        if (failure == "paths")
        {
            Console.WriteLine($"Failed for {Path.Combine(Environment.CurrentDirectory, "a.cs")}, {args[0]}, {Path.Combine(Environment.GetEnvironmentVariable("NUGET_PACKAGES")!, "b")}, and {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "c")}.");
            return 5;
        }

        // The real tool contacts nuget.org without another source, and searches the source for a package that the folder does not have.
        if (!Directory.Exists(Option("--url")))
        {
            Console.Error.WriteLine("The source is not a directory.");
            return 6;
        }

        if (failure == "change")
        {
            File.WriteAllText("changed.txt", "changed");
        }

        var output = Path.Combine(Option("--output"), Option("--filename"));
        if (failure is "silent" or "text")
        {
            if (failure == "text")
            {
                File.WriteAllText(output, "not JSON");
            }

            return 0;
        }

        var file = Path.Combine(Option("--base-intermediate-output-path"), "obj", Path.GetFileNameWithoutExtension(args[0]), "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(file));
        var components = new List<object>();
        var dependencies = new List<object>();
        var references = new Dictionary<string, string>();
        var libraries = new List<(string Name, string Version, JsonElement Value)>();
        foreach (var library in assets.RootElement.GetProperty("targets").EnumerateObject().SelectMany(target => target.Value.EnumerateObject()).DistinctBy(library => library.Name))
        {
            var project = library.Value.GetProperty("type").GetString() == "project";
            if (project && !args.Contains("--include-project-references"))
            {
                continue;
            }

            var parts = library.Name.Split('/');
            if (!project && !File.Exists(Path.Combine(Environment.GetEnvironmentVariable("NUGET_PACKAGES")!, library.Name.ToLowerInvariant(), $"{parts[0]}.nuspec".ToLowerInvariant())))
            {
                Console.Error.WriteLine($"Unable to extract the nuget package: {library.Name}");
                return 7;
            }

            references[parts[0]] = project ? $"{parts[0]}@{parts[1]}" : $"pkg:nuget/{parts[0]}@{parts[1]}";
            libraries.Add((parts[0], parts[1], library.Value));
        }

        // Like the real tool, this excludes a direct reference that is private or has no files to run, and what only such references need.
        var direct = assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject()
            .SelectMany(framework => framework.Value.TryGetProperty("dependencies", out var list) ? list.EnumerateObject().ToArray() : [])
            .DistinctBy(dependency => dependency.Name).ToLookup(dependency => dependency.Value.TryGetProperty("suppressParent", out var assets) && assets.GetString() == "All" || !HasFiles(dependency.Name), dependency => dependency.Name);
        var development = Reach(direct[true]);
        development.ExceptWith(Reach(direct[false].Concat(libraries.Where(library => library.Value.GetProperty("type").GetString() == "project").Select(library => library.Name))));

        foreach (var (name, version, value) in libraries)
        {
            components.Add(new Dictionary<string, object>
            {
                ["type"] = "library",
                ["bom-ref"] = references[name],
                ["name"] = name,
                ["version"] = version,
                ["scope"] = development.Contains(name) ? "excluded" : "required",
                ["purl"] = $"pkg:nuget/{name}@{version}?repository_url=https%3A%2F%2Fuser%3Ahunter2%40packages.example.com%2Fnuget",
                ["externalReferences"] = new object[]
                {
                    new { url = "https://user:hunter2@packages.example.com/" + name + "?tab=readme&token=hunter2", type = "website" },
                    new { url = file, type = "vcs" },
                },
            });
            dependencies.Add(new Dictionary<string, object> { ["ref"] = references[name], ["dependsOn"] = Targets(value) });
        }

        var main = $"pkg:nuget/{Option("--set-name")}@{Option("--set-version")}";
        var names = assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject()
            .SelectMany(framework => framework.Value.TryGetProperty("dependencies", out var list) ? list.EnumerateObject().Select(dependency => dependency.Name) : [])
            .Distinct();
        names = names.Concat(libraries.Where(library => library.Value.GetProperty("type").GetString() == "project").Select(library => library.Name));
        dependencies.Add(new Dictionary<string, object> { ["ref"] = main, ["dependsOn"] = names.Where(references.ContainsKey).Select(name => references[name]).ToArray() });
        var document = new Dictionary<string, object>
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.7",
            ["serialNumber"] = $"urn:uuid:{Guid.NewGuid()}",
            ["version"] = 1,
            ["metadata"] = new Dictionary<string, object>
            {
                ["timestamp"] = DateTime.UtcNow.ToString("O"),
                ["component"] = new Dictionary<string, object>
                {
                    ["type"] = Option("--set-type").ToLowerInvariant(),
                    ["bom-ref"] = main,
                    ["name"] = Option("--set-name"),
                    ["version"] = failure == "version" ? "0.0.0" : Option("--set-version"),
                    ["description"] = failure == "large" ? new string('x', 16 * 1024 * 1024) : "An example.",
                    ["purl"] = main,
                },
            },
            ["components"] = components,
            ["dependencies"] = dependencies,
        };
        File.WriteAllText(output, JsonSerializer.Serialize(document));
        return 0;

        bool HasFiles(string name) => libraries.Where(library => library.Name == name)
            .Any(library => new[] { "compile", "runtime", "runtimeTargets" }.Any(kind => library.Value.TryGetProperty(kind, out var files) && files.EnumerateObject().Any(file => !file.Name.EndsWith("_._"))));

        HashSet<string> Reach(IEnumerable<string> names)
        {
            var reached = new HashSet<string>();
            var next = new Stack<string>(names);
            while (next.TryPop(out var name))
            {
                if (reached.Add(name) && libraries.FirstOrDefault(library => library.Name == name).Value is { ValueKind: JsonValueKind.Object } library && library.TryGetProperty("dependencies", out var list))
                {
                    foreach (var dependency in list.EnumerateObject())
                    {
                        next.Push(dependency.Name);
                    }
                }
            }

            return reached;
        }

        string[] Targets(JsonElement library) => library.TryGetProperty("dependencies", out var list)
            ? list.EnumerateObject().Select(dependency => dependency.Name).Where(references.ContainsKey).Select(name => references[name]).ToArray()
            : [];
        """;

    private readonly TemporaryDirectory directory = new();

    public FakeCycloneDx()
    {
        var framework = ReleaseFixture.Framework.Value;
        directory.Write("tool/nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        directory.Write("tool/CycloneDX.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>{framework}</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n    <UseAppHost>false</UseAppHost>\n  </PropertyGroup>\n</Project>\n");
        directory.Write("tool/Program.cs", Source);
        var tool = Path.Combine(directory.Path, "tool");
        new ProcessRunner(new Dictionary<string, string?>
        {
            ["NUGET_PACKAGES"] = Path.Combine(directory.Path, "nuget"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        }).Check(["dotnet", "build", "--configuration", "Release", "--output", Path.Combine(tool, "out")], tool);

        var package = PackageFixture.WritePackage(Feed, "CycloneDX.6.3.2.nupkg", "CycloneDX", "6.3.2", "    <packageTypes>\n      <packageType name=\"DotnetTool\" />\n    </packageTypes>\n", new Dictionary<string, string>
        {
            ["tools/net10.0/any/DotnetToolSettings.xml"] = "<DotNetCliTool Version=\"1\">\n  <Commands>\n    <Command Name=\"dotnet-CycloneDX\" EntryPoint=\"CycloneDX.dll\" Runner=\"dotnet\" />\n  </Commands>\n</DotNetCliTool>\n",
        });
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            foreach (var name in new[] { "CycloneDX.dll", "CycloneDX.runtimeconfig.json" })
            {
                archive.CreateEntryFromFile(Path.Combine(tool, "out", name), $"tools/net10.0/any/{name}");
            }
        }

        // The files are placeholders, which NuGet accepts for a library without an assembly.
        Library("Example.Text", "2.0.0", $"lib/{framework}/_._");
        Library("Example.Text", "2.1.0", $"lib/{framework}/_._");
        Library("Example.Logging", "3.0.0", $"lib/{framework}/_._", $"    <dependencies>\n      <group targetFramework=\"{framework}\">\n        <dependency id=\"Example.Text\" version=\"2.0.0\" />\n      </group>\n    </dependencies>\n");
        Library("Example.Analyzers", "4.0.0", "analyzers/dotnet/cs/_._");
        Library("Example.Rules", "6.0.0", "build/_._", $"    <dependencies>\n      <group targetFramework=\"{framework}\">\n        <dependency id=\"Example.Analyzers\" version=\"4.0.0\" />\n      </group>\n    </dependencies>\n");
        Library("Example.Checks", "7.0.0", "analyzers/dotnet/cs/_._", $"    <dependencies>\n      <group targetFramework=\"{framework}\">\n        <dependency id=\"Example.Native\" version=\"8.0.0\" />\n      </group>\n    </dependencies>\n");
        Library("Example.Native", "8.0.0", "runtimes/linux-x64/native/libexample.so");
        Library("Example.Testing", "5.0.0", $"lib/{framework}/_._");
    }

    /// <summary>
    /// The directory of the packages.
    /// </summary>
    public string Feed => Path.Combine(directory.Path, "feed");

    public void Dispose() => directory.Dispose();

    private void Library(string id, string version, string file, string? metadata = null) =>
        PackageFixture.WritePackage(Feed, $"{id}.{version}.nupkg", id, version, metadata, new Dictionary<string, string> { [file] = string.Empty });
}
