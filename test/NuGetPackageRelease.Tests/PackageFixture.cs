using System.IO.Compression;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// A repository with a library and a tool, packed once with the real <c>dotnet pack</c> and shared by a test class.
/// </summary>
public sealed class PackageFixture : IDisposable
{
    private readonly TemporaryDirectory directory = new();

    public PackageFixture()
    {
        Runner = new ProcessRunner(new Dictionary<string, string?>
        {
            ["NUGET_PACKAGES"] = System.IO.Path.Combine(directory.Path, "nuget"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        });
        Repository = System.IO.Path.Combine(directory.Path, "repository");
        Directory.CreateDirectory(Repository);
        Framework = $"net{Runner.Check(["dotnet", "--version"], Repository).Split('.')[0]}.0";
        WriteRepository(Repository, Framework, "1.2.3");
        Packages = new Packer(Runner).Pack(Repository, ["dotnet", "pack", "--configuration", "Release"], ReleaseVersion.Parse("1.2.3"), Output);
    }

    /// <summary>
    /// Runs <c>dotnet</c> with its own package folder, away from the user's.
    /// </summary>
    public ProcessRunner Runner { get; }

    public string Repository { get; }

    public string Framework { get; }

    public string Output => System.IO.Path.Combine(directory.Path, "packages");

    public PackedPackages Packages { get; }

    public string Temporary => directory.Path;

    /// <summary>
    /// Writes a repository with the Example.Widget library, with symbols, and the Example.Tool tool.
    /// </summary>
    public static void WriteRepository(string root, string framework, string version)
    {
        // An empty source list keeps restore offline.
        File.WriteAllText(System.IO.Path.Combine(root, "nuget.config"), "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        File.WriteAllText(System.IO.Path.Combine(root, "Directory.Build.props"), $"<Project>\n  <PropertyGroup>\n    <Version>{version}</Version>\n    <TargetFramework>{framework}</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n");
        Directory.CreateDirectory(System.IO.Path.Combine(root, "Widget"));
        File.WriteAllText(System.IO.Path.Combine(root, "Widget", "Example.Widget.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <IncludeSymbols>true</IncludeSymbols>\n    <SymbolPackageFormat>snupkg</SymbolPackageFormat>\n  </PropertyGroup>\n</Project>\n");
        File.WriteAllText(System.IO.Path.Combine(root, "Widget", "Widget.cs"), "namespace Example;\n\npublic static class Widget\n{\n    public static string Name => \"widget\";\n}\n");
        Directory.CreateDirectory(System.IO.Path.Combine(root, "Tool"));
        File.WriteAllText(System.IO.Path.Combine(root, "Tool", "Example.Tool.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <PackAsTool>true</PackAsTool>\n    <ToolCommandName>example-tool</ToolCommandName>\n  </PropertyGroup>\n</Project>\n");
        File.WriteAllText(System.IO.Path.Combine(root, "Tool", "Program.cs"), "System.Console.WriteLine(\"tool\");\n");
        File.WriteAllText(System.IO.Path.Combine(root, "Example.slnx"), "<Solution>\n  <Project Path=\"Widget/Example.Widget.csproj\" />\n  <Project Path=\"Tool/Example.Tool.csproj\" />\n</Solution>\n");
    }

    /// <summary>
    /// Writes a small package by hand, for cases that <c>dotnet pack</c> cannot produce.
    /// </summary>
    public static string WritePackage(string directory, string fileName, string id, string version, string? metadata = null, IReadOnlyDictionary<string, string>? entries = null)
    {
        Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, fileName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var nuspec = $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n  <metadata>\n    <id>{id}</id>\n    <version>{version}</version>\n    <authors>Example</authors>\n    <description>An example.</description>\n{metadata}  </metadata>\n</package>\n";
        Add(archive, $"{id}.nuspec", nuspec);
        foreach (var (name, contents) in entries ?? new Dictionary<string, string>())
        {
            Add(archive, name, contents);
        }

        return path;
    }

    public void Dispose() => directory.Dispose();

    private static void Add(ZipArchive archive, string name, string contents)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(Encoding.UTF8.GetBytes(contents));
    }
}
