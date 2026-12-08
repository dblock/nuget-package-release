using System.Security;

namespace NuGetPackageRelease;

/// <summary>
/// What a consumer check covered.
/// </summary>
/// <param name="Verified">The IDs of the packages a consumer restored, built, or installed.</param>
/// <param name="Skipped">The IDs of packages of other types, which npr cannot consume.</param>
public sealed record ConsumerReport(IReadOnlyList<string> Verified, IReadOnlyList<string> Skipped);

/// <summary>
/// Verifies packed packages the way a user would get them: libraries in a new console project, and tools in a tool manifest.
/// </summary>
/// <param name="runner">Runs <c>dotnet</c>.</param>
public sealed class PackageConsumer(ProcessRunner runner)
{
    /// <summary>
    /// The nuget.org feed, for the dependencies the packages have outside the release.
    /// </summary>
    public static IReadOnlyList<string> NuGetOrg { get; } = ["https://api.nuget.org/v3/index.json"];

    /// <summary>
    /// Builds a consumer of every library and installs every tool, from a feed that holds only the packed files.
    /// </summary>
    /// <param name="packages">The packages.</param>
    /// <param name="sources">More package sources for dependencies, such as <see cref="NuGetOrg"/>.</param>
    /// <param name="directory">A new or empty directory outside the repository for the consumer projects.</param>
    /// <returns>Which packages were verified and which were skipped.</returns>
    /// <exception cref="ReleaseException">A package could not be restored, built, or installed.</exception>
    public ConsumerReport Verify(PackedPackages packages, IReadOnlyList<string> sources, string directory)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(sources);
        var root = Path.GetFullPath(directory);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new ReleaseException($"The consumer directory {root} must be empty.");
        }

        var feed = Path.Combine(root, "feed");
        Directory.CreateDirectory(feed);
        foreach (var package in packages.Packages)
        {
            File.Copy(package.Path, Path.Combine(feed, package.FileName));
        }

        // Empty MSBuild and NuGet files stop the search for settings in parent directories.
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), "<Project />\n");
        File.WriteAllText(Path.Combine(root, "Directory.Build.targets"), "<Project />\n");
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), "<Project />\n");
        File.WriteAllText(Path.Combine(root, "nuget.config"), NuGetConfig([feed, .. sources]));
        var environment = new Dictionary<string, string?>
        {
            ["NUGET_PACKAGES"] = Path.Combine(root, "packages"),
            ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        };

        var libraries = packages.Packages.Where(package => package.IsLibrary).ToList();
        var tools = packages.Packages.Where(package => package.IsTool).ToList();
        if (libraries.Count > 0)
        {
            var project = Path.Combine(root, "library");
            Directory.CreateDirectory(project);
            var framework = $"net{SdkMajor(root, environment)}.0";
            File.WriteAllText(Path.Combine(project, "Consumer.csproj"), ConsumerProject(framework, libraries));
            File.WriteAllText(Path.Combine(project, "Program.cs"), "System.Console.WriteLine(\"Consumed.\");\n");
            Check(["dotnet", "build", "--configuration", "Release"], project, environment);
        }

        if (tools.Count > 0)
        {
            var project = Path.Combine(root, "tool");
            Directory.CreateDirectory(Path.Combine(project, ".config"));
            File.WriteAllText(Path.Combine(project, ".config", "dotnet-tools.json"), "{\n  \"version\": 1,\n  \"isRoot\": true,\n  \"tools\": {}\n}\n");
            foreach (var tool in tools)
            {
                Check(["dotnet", "tool", "install", tool.Id, "--version", tool.Version], project, environment);
            }
        }

        var verified = libraries.Concat(tools).Select(package => package.Id).ToList();
        var skipped = packages.Packages.Select(package => package.Id).Except(verified).ToList();
        return new ConsumerReport(verified, skipped);
    }

    private int SdkMajor(string directory, Dictionary<string, string?> environment)
    {
        // The SDK builds for its own framework without downloading a targeting pack.
        var version = Check(["dotnet", "--version"], directory, environment);
        return int.Parse(version.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture);
    }

    private string Check(IReadOnlyList<string> command, string directory, Dictionary<string, string?> environment) => runner.Check(command, directory, environment);

    private static string NuGetConfig(IEnumerable<string> sources)
    {
        var lines = sources.Select((source, index) => $"    <add key=\"source{index}\" value=\"{SecurityElement.Escape(source)}\" />");
        return $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n{string.Join("\n", lines)}\n  </packageSources>\n</configuration>\n";
    }

    private static string ConsumerProject(string framework, IEnumerable<PackageFile> libraries)
    {
        var references = libraries.Select(library => $"    <PackageReference Include=\"{SecurityElement.Escape(library.Id)}\" Version=\"[{SecurityElement.Escape(library.Version)}]\" />");
        return $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>{framework}</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n{string.Join("\n", references)}\n  </ItemGroup>\n</Project>\n";
    }
}
