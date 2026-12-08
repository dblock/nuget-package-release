using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace NuGetPackageRelease.Benchmarks;

/// <summary>
/// Generates deterministic benchmark inputs from a fixed seed.
/// </summary>
internal static class Inputs
{
    public const int Seed = 20261207;

    public static string Changelog(ChangelogFormat format, int sections)
    {
        var random = new Random(Seed);
        var text = new StringBuilder("# Changelog\n\n");
        text.Append(format == ChangelogFormat.Intridea ? "## 100.0.0 (Next)\n\n- A change.\n- Your contribution here.\n" : "## [Unreleased]\n\n- A change.\n");
        for (var section = sections; section > 0; section--)
        {
            var version = string.Create(CultureInfo.InvariantCulture, $"{section / 100}.{section % 100}.0");
            text.Append(format == ChangelogFormat.Intridea ? $"\n## {version} (2026/01/01)\n\n" : $"\n## [{version}] - 2026-01-01\n\n");
            for (var line = random.Next(1, 8); line > 0; line--)
            {
                text.Append(CultureInfo.InvariantCulture, $"- [#{random.Next(1, 10_000)}](https://example.com/pull/{line}): Change number {random.Next()} - [@example](https://example.com).\n");
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Writes a repository with one version file and many projects, each with the build output that a build leaves behind.
    /// </summary>
    public static void Repository(string root, int projects)
    {
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), "<Project>\n  <PropertyGroup>\n    <Version>1.0.0</Version>\n  </PropertyGroup>\n</Project>\n");
        for (var project = 0; project < projects; project++)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "src", $"Group{project % 10}", $"Project{project}"));
            File.WriteAllText(Path.Combine(directory.FullName, $"Project{project}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
            File.WriteAllText(Path.Combine(directory.FullName, "Code.cs"), "namespace Example;\n");
            foreach (var output in new[] { "obj/project.assets.json", "obj/Release/net10.0/Code.AssemblyInfo.cs", "obj/Release/net10.0/Project.dll", "bin/Release/net10.0/Project.dll", "bin/Release/net10.0/Project.pdb", "bin/Release/net10.0/Project.xml" })
            {
                var path = Path.Combine(directory.FullName, output);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "Build output.\n");
            }
        }

        // A Node.js tool, such as a documentation linter, installs its packages under the root.
        for (var module = 0; module < 2000; module++)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, "node_modules", $"module{module % 200}", "lib"));
            File.WriteAllText(Path.Combine(directory.FullName, $"file{module}.js"), "module.exports = {};\n");
        }
    }

    public static string Package(string directory, string id, string version, int entries, int seed = Seed)
    {
        var random = new Random(seed);
        var path = Path.Combine(directory, $"{id}.{version}.nupkg");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry($"{id}.nuspec").Open()))
        {
            writer.Write($"<?xml version=\"1.0\"?>\n<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n  <metadata>\n    <id>{id}</id>\n    <version>{version}</version>\n    <authors>Example</authors>\n    <description>An example.</description>\n  </metadata>\n</package>\n");
        }

        for (var entry = 1; entry < entries; entry++)
        {
            var bytes = new byte[random.Next(64, 4096)];
            random.NextBytes(bytes);
            using var stream = archive.CreateEntry($"lib/net10.0/File{entry}.bin").Open();
            stream.Write(bytes);
        }

        return path;
    }

    public static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
