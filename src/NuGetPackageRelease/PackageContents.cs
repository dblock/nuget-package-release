using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace NuGetPackageRelease;

/// <summary>
/// What a package needs and ships besides its own files, as far as an SBOM lists it.
/// </summary>
/// <param name="Dependencies">The IDs of the packages that its <c>.nuspec</c> depends on.</param>
/// <param name="Runtimes">The name and version of each .NET runtime pack that it ships, without duplicates and in order.</param>
internal sealed record PackageContents(IReadOnlySet<string> Dependencies, IReadOnlyList<(string Name, string Version)> Runtimes)
{
    private const string RuntimeConfig = ".runtimeconfig.json";

    // How the SDK names a runtime pack in the .deps.json file of a self-contained program.
    private const string RuntimePack = "runtimepack";

    /// <summary>
    /// Reads a package.
    /// </summary>
    /// <param name="package">The package.</param>
    /// <returns>Its dependencies and runtimes.</returns>
    /// <exception cref="ReleaseException">It ships a .NET runtime, or can ship one, that its files do not name.</exception>
    public static PackageContents Read(PackageFile package)
    {
        using var archive = ZipFile.OpenRead(package.Path);
        var files = archive.Entries.GroupBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var runtimes = new HashSet<(string Name, string Version)>();
        var described = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in files.Values.Where(file => file.FullName.EndsWith(RuntimeConfig, StringComparison.OrdinalIgnoreCase)))
            {
                var included = Included(file);
                if (included.Count == 0)
                {
                    continue;
                }

                // The project restores the runtime packs of several platforms, and not those that the SDK contains. Only this file names what is in the package.
                var packs = files.TryGetValue(file.FullName[..^RuntimeConfig.Length] + ".deps.json", out var dependencies) ? Packs(dependencies) : [];
                if (included.Any(framework => !packs.Any(pack => pack.Name.StartsWith($"{framework}.", StringComparison.OrdinalIgnoreCase))))
                {
                    throw Unknown(package, file.FullName, "is the configuration of a self-contained program, but no .deps.json file next to it names the runtime");
                }

                runtimes.UnionWith(packs);
                described.Add(Folder(file.FullName));
            }

            if (files.Values.FirstOrDefault(file => file.Name.Equals("System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) && !described.Contains(Folder(file.FullName))) is { } library)
            {
                throw Unknown(package, library.FullName, "is part of a runtime, but no .runtimeconfig.json file next to it describes a self-contained program");
            }

            foreach (var program in files.Values.Where(file => file.Name.Equals("DotnetToolSettings.xml", StringComparison.OrdinalIgnoreCase)).SelectMany(Programs))
            {
                var name = program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^".exe".Length] : program;
                if (!files.ContainsKey(name + RuntimeConfig))
                {
                    throw Unknown(package, program, "is a program without a .runtimeconfig.json file, as with PublishAot or PublishSingleFile");
                }
            }

            var nuspec = Xml(files.Values.First(file => file.FullName == file.Name && file.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)));
            var needed = nuspec.Descendants().Where(element => element.Name.LocalName == "dependency").Select(element => element.Attribute("id")?.Value).OfType<string>();
            return new PackageContents(needed.ToHashSet(StringComparer.OrdinalIgnoreCase), [.. runtimes.OrderBy(pack => pack.Name, StringComparer.Ordinal).ThenBy(pack => pack.Version, StringComparer.Ordinal)]);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or XmlException)
        {
            throw new ReleaseException($"Cannot generate the SBOM, because npr cannot read which .NET runtime {package.FileName} contains. {exception.Message}", exception);
        }
    }

    private static ReleaseException Unknown(PackageFile package, string file, string reason) =>
        new($"Cannot generate the SBOM, because npr cannot tell which .NET runtime {package.FileName} contains: {file} {reason}. Set \"sbom\" to the path of an SBOM that the project builds.");

    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    // A program that needs an installed runtime has "framework" or "frameworks" instead.
    private static List<string> Included(ZipArchiveEntry file)
    {
        using var stream = file.Open();
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("runtimeOptions").TryGetProperty("includedFrameworks", out var frameworks)
            ? [.. frameworks.EnumerateArray().Select(framework => framework.GetProperty("name").GetString()!)]
            : [];
    }

    private static List<(string Name, string Version)> Packs(ZipArchiveEntry file)
    {
        using var stream = file.Open();
        using var document = JsonDocument.Parse(stream);
        return [.. document.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() == RuntimePack)
            .Select(library => library.Name.Split('/') is [var name, var version]
                ? (name.StartsWith($"{RuntimePack}.", StringComparison.Ordinal) ? name[(RuntimePack.Length + 1)..] : name, version)
                : throw new InvalidOperationException($"The library {library.Name} of {file.FullName} has no version."))];
    }

    // The paths of the native programs of a tool. The others are assemblies, which dotnet runs.
    private static List<string> Programs(ZipArchiveEntry settings) =>
        [.. Xml(settings).Descendants()
            .Where(element => element.Name.LocalName == "Command" && element.Attribute("Runner")?.Value == "executable")
            .Select(element => element.Attribute("EntryPoint")?.Value)
            .OfType<string>()
            .Select(program => Folder(settings.FullName) + program.Replace('\\', '/'))];

    private static XDocument Xml(ZipArchiveEntry file)
    {
        using var stream = file.Open();
        return XDocument.Load(stream);
    }
}
