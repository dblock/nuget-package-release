using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease;

/// <summary>
/// What NuGet restored for a project.
/// </summary>
/// <param name="File">The <c>project.assets.json</c> file.</param>
/// <param name="Name">The package ID of the project.</param>
/// <param name="Project">The path of the project.</param>
/// <param name="Runtimes">The runtime identifiers of the project.</param>
/// <param name="Projects">The package IDs of the projects that it references, directly or not.</param>
/// <param name="Folders">The folders that NuGet restored the packages to, or found them in.</param>
/// <param name="Packages">The path of each package in its folder.</param>
internal sealed record NuGetRestore(string File, string Name, string Project, IReadOnlySet<string> Runtimes, IReadOnlySet<string> Projects, IReadOnlyList<string> Folders, IReadOnlyList<string> Packages)
{
    /// <summary>
    /// The name of the file that NuGet writes for each project.
    /// </summary>
    public const string FileName = "project.assets.json";

    // The files of a package that a program or its build output can contain. The rest are for the build, such as analyzers.
    private static readonly string[] Files = ["compile", "runtime", "native", "runtimeTargets", "resource", "contentFiles", "embed"];

    /// <summary>
    /// Finds the restores of the projects in a checkout. Files that are not a restore do not matter until a package has none.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="excluded">A directory that is not searched.</param>
    /// <returns>The restores.</returns>
    public static Restores Find(string root, string excluded)
    {
        var found = new Restores(root);
        Walk(new DirectoryInfo(root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(excluded)), found);
        return found;
    }

    /// <summary>
    /// Writes the restore without the packages that only the build used.
    /// </summary>
    /// <param name="dependencies">The IDs of the packages that the released package depends on, which stay even when they are analyzers.</param>
    /// <returns>The contents of a <c>project.assets.json</c> file.</returns>
    public byte[] Used(IReadOnlySet<string> dependencies)
    {
        var assets = JsonNode.Parse(System.IO.File.ReadAllBytes(File))!;
        var frameworks = assets["project"]!["frameworks"]!.AsObject().Select(framework => framework.Value!["dependencies"] as JsonObject).OfType<JsonObject>().ToList();
        var direct = frameworks.SelectMany(references => references).Select(reference => reference.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in assets["targets"]!.AsObject().Select(target => target.Value!.AsObject()))
        {
            var libraries = target.ToDictionary(library => library.Key.Split('/')[0], library => (library.Key, Value: library.Value!.AsObject()), StringComparer.OrdinalIgnoreCase);

            // The tool takes a direct reference without such files for one that only the build uses.
            foreach (var name in direct.Where(name => dependencies.Contains(name) && libraries.ContainsKey(name) && !HasFiles(name)))
            {
                libraries[name].Value["runtime"] = new JsonObject { [$"{name}.dll"] = new JsonObject() };
            }

            var build = direct.Where(name => !dependencies.Contains(name) && !Reach([name]).Any(HasFiles)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var kept = Reach(libraries.Keys.Where(name => direct.Contains(name) ? !build.Contains(name) : Text(libraries[name].Value, "type") == "project"));
            foreach (var name in Reach(build).Where(name => !kept.Contains(name)))
            {
                target.Remove(libraries[name].Key);
            }

            used.UnionWith(kept);

            bool HasFiles(string name) => Files.Any(kind => libraries[name].Value[kind] is JsonObject files && files.Any(file => !file.Key.EndsWith("_._", StringComparison.Ordinal)));

            HashSet<string> Reach(IEnumerable<string> names)
            {
                var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var next = new Stack<string>(names);
                while (next.TryPop(out var name))
                {
                    if (libraries.TryGetValue(name, out var library) && reached.Add(name) && library.Value["dependencies"] is JsonObject references)
                    {
                        foreach (var (reference, _) in references)
                        {
                            next.Push(reference);
                        }
                    }
                }

                return reached;
            }
        }

        foreach (var references in frameworks)
        {
            foreach (var name in references.Select(reference => reference.Key).Where(name => !used.Contains(name)).ToList())
            {
                references.Remove(name);
            }
        }

        return JsonSerializer.SerializeToUtf8Bytes(assets);
    }

    /// <summary>
    /// Finds one folder with all the packages.
    /// </summary>
    /// <param name="directory">Where to put the descriptions of the packages when they are in several folders.</param>
    /// <returns>The folder, or null when the restore names none.</returns>
    public string? Folder(string directory)
    {
        if (Folders.Count < 2)
        {
            return Folders.FirstOrDefault();
        }

        foreach (var package in Packages)
        {
            // NuGet uses the first folder that has the package. The description and the hash are at the top of it.
            if (Folders.Select(folder => Path.Combine(folder, package)).FirstOrDefault(Directory.Exists) is { } source)
            {
                var copy = Directory.CreateDirectory(Path.Combine(directory, package)).FullName;
                foreach (var file in Directory.EnumerateFiles(source))
                {
                    System.IO.File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), overwrite: true);
                }
            }
        }

        return directory;
    }

    private static string? Text(JsonObject parent, string name) => parent[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static void Walk(DirectoryInfo directory, string excluded, Restores found)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (entry is DirectoryInfo child)
            {
                // A directory with its own .git is another checkout.
                if (child.Name is not (".git" or "node_modules") && child.FullName != excluded && !Path.Exists(Path.Combine(child.FullName, ".git")))
                {
                    Walk(child, excluded, found);
                }
            }
            else if (entry.Name == FileName)
            {
                found.Add(entry.FullName);
            }
        }
    }

    // Returns null for a file that is not a restore.
    private static NuGetRestore? Read(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
            var root = document.RootElement;
            var project = root.GetProperty("project");
            var restore = project.GetProperty("restore");
            var runtimes = project.TryGetProperty("runtimes", out var platforms) ? platforms.EnumerateObject().Select(platform => platform.Name) : [];
            var libraries = root.GetProperty("libraries").EnumerateObject().ToLookup(library => library.Value.GetProperty("type").GetString() == "project");
            return new NuGetRestore(
                file,
                restore.GetProperty("projectName").GetString()!,
                restore.GetProperty("projectPath").GetString()!,
                runtimes.Append("any").ToHashSet(StringComparer.OrdinalIgnoreCase),
                libraries[true].Select(library => library.Name.Split('/')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase),
                [.. root.GetProperty("packageFolders").EnumerateObject().Select(folder => folder.Name)],
                [.. libraries[false].Select(library => library.Value.GetProperty("path").GetString()!)]);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The restores of a checkout.
    /// </summary>
    /// <param name="root">The repository root.</param>
    public sealed class Restores(string root)
    {
        private readonly List<NuGetRestore> restores = [];

        private readonly List<string> others = [];

        /// <summary>
        /// Adds a file. The restore of a project that was moved or deleted since does not count.
        /// </summary>
        /// <param name="file">The path of a <c>project.assets.json</c> file.</param>
        public void Add(string file)
        {
            if (Read(file) is not { } restore)
            {
                others.Add(Relative(file));
            }
            else if (System.IO.File.Exists(restore.Project))
            {
                restores.Add(restore);
            }
        }

        /// <summary>
        /// Finds the restore of a package.
        /// </summary>
        /// <param name="id">The package ID.</param>
        /// <returns>The restore.</returns>
        /// <exception cref="ReleaseException">No project has the ID, or several do.</exception>
        public NuGetRestore Of(string id)
        {
            var matches = Matches(restore => restore.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (matches.Count == 0)
            {
                // A tool for one platform is named after the tool and the platform.
                matches = Matches(restore => id.StartsWith($"{restore.Name}.", StringComparison.OrdinalIgnoreCase) && restore.Runtimes.Contains(id[(restore.Name.Length + 1)..]));
            }

            var unreadable = others.Count == 0 ? string.Empty : $" npr cannot read {string.Join(" and ", others.Order(StringComparer.Ordinal))}.";
            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new ReleaseException($"Cannot generate the SBOM, because no {FileName} in the checkout is of a project with the package ID {id}.{unreadable} The \"pack\" command must restore the project in the checkout. Otherwise set \"sbom\" to the path of an SBOM that the project builds."),
                _ => throw new ReleaseException($"Cannot generate the SBOM, because {string.Join(" and ", matches.Select(match => Relative(match.Project)).Order(StringComparer.Ordinal))} have the package ID {id}. Give each project its own PackageId, or set \"sbom\" to the path of an SBOM that the project builds."),
            };
        }

        private string Relative(string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

        // A project can have an older restore in another output directory.
        private List<NuGetRestore> Matches(Func<NuGetRestore, bool> match) =>
            [.. restores.Where(match).GroupBy(restore => restore.Project, StringComparer.Ordinal).Select(group => group.MaxBy(restore => System.IO.File.GetLastWriteTimeUtc(restore.File))!)];
    }
}
