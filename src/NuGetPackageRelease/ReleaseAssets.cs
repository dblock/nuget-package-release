using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A project-built file that a release attaches to its GitHub Release.
/// </summary>
/// <param name="Name">The file name.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="Sha256">The SHA-256 of the contents, as lowercase hexadecimal digits.</param>
public sealed record ReleaseAsset(string Name, long Size, string Sha256);

/// <summary>
/// The retained copies of the release assets and the SBOM, and the inventory that lists them.
/// </summary>
/// <param name="Directory">The directory that holds the copies and the inventory.</param>
/// <param name="Inventory">The inventory, <c>&lt;name&gt;-&lt;version&gt;.assets.json</c>, which is a release asset too, or null when the SBOM is the only file.</param>
/// <param name="Files">The assets with the SBOM, ordered by name.</param>
/// <param name="InventorySha256">The SHA-256 of the inventory, as lowercase hexadecimal digits, or null without one.</param>
internal sealed partial record ReleaseAssets(string Directory, string? Inventory, IReadOnlyList<ReleaseAsset> Files, string? InventorySha256)
{
    /// <summary>
    /// The name of the recovery bundle in the artifact directory, which no asset may have.
    /// </summary>
    public const string Bundle = "release.bundle";

    /// <summary>
    /// The file name of the SBOM, which <see cref="Files"/> lists too, or null without one.
    /// </summary>
    public string? Sbom { get; init; }

    /// <summary>
    /// Every file to attach: the assets with the SBOM, then the inventory.
    /// </summary>
    public IEnumerable<string> Paths => Files.Select(file => Path.Combine(Directory, file.Name)).Concat(Inventory is null ? [] : [Inventory]);

    /// <summary>
    /// Selects the files that match the globs and the SBOM, copies them unchanged into an empty directory, and writes the inventory beside them. Without globs, there is only the SBOM and no inventory.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="patterns">Repository-relative globs, each of which must match at least one regular file.</param>
    /// <param name="sbom">The full path of the SBOM, or null without one. A glob may select it too.</param>
    /// <param name="directory">A new or empty directory outside the repository.</param>
    /// <param name="name">The product name of the inventory.</param>
    /// <param name="version">The release version.</param>
    /// <param name="commit">The release commit.</param>
    /// <param name="reserved">File names that no asset may have, such as the packages.</param>
    /// <returns>The retained assets.</returns>
    /// <exception cref="ReleaseException">A glob matches nothing or a symbolic link, or two assets or an asset and a reserved file have the same name, or the SBOM is not valid.</exception>
    public static ReleaseAssets Retain(string root, IReadOnlyList<string> patterns, string? sbom, string directory, string name, ReleaseVersion version, string commit, IEnumerable<string> reserved)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(reserved);
        var inventory = $"{name}-{version}.assets.json";
        var taken = new HashSet<string>(reserved.Append(Bundle).Append(inventory), StringComparer.OrdinalIgnoreCase);
        var sources = new SortedSet<string>(Select(root, patterns), StringComparer.Ordinal);
        if (sbom is not null)
        {
            sources.Add(sbom);
        }

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var file = Path.GetFileName(source);
            if (!AssetName().IsMatch(file))
            {
                throw new ReleaseException($"The release asset {Relative(root, source)} needs a name of letters, digits, '.', '_', and '-' that does not start or end with '.', because GitHub renames other release assets.");
            }

            if (taken.Contains(file))
            {
                throw new ReleaseException($"The release asset {Relative(root, source)} has the same name as a package, the inventory, or the recovery bundle of the release.");
            }

            if (!names.TryAdd(file, source))
            {
                throw new ReleaseException($"The release assets {Relative(root, names[file])} and {Relative(root, source)} have the same name {file}.");
            }
        }

        System.IO.Directory.CreateDirectory(directory);
        var files = names.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => Copy(entry.Value, Path.Combine(directory, entry.Key))).ToList();
        var bill = sbom is null ? null : Path.GetFileName(sbom);
        if (bill is not null)
        {
            // The copy is what the release attaches and attests.
            _ = NuGetPackageRelease.Sbom.PredicateType(Path.Combine(directory, bill));
        }

        if (patterns.Count == 0)
        {
            return new ReleaseAssets(directory, null, files, null) { Sbom = bill };
        }

        var path = Path.Combine(directory, inventory);
        var bytes = InventoryJson(name, version, commit, files);
        File.WriteAllBytes(path, bytes);
        return new ReleaseAssets(directory, path, files, Convert.ToHexStringLower(SHA256.HashData(bytes))) { Sbom = bill };
    }

    /// <summary>
    /// Checks that every retained file and the inventory still have their recorded sizes and SHA-256 digests.
    /// </summary>
    /// <exception cref="ReleaseException">A file is missing, is not a regular file, or changed.</exception>
    public void Verify()
    {
        var retained = Files.Select(file => (Path: Path.Combine(Directory, file.Name), Size: (long?)file.Size, Digest: file.Sha256));
        if (Inventory is not null)
        {
            retained = retained.Append((Inventory, null, InventorySha256!));
        }

        foreach (var (path, size, digest) in retained)
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || (size is not null && info.Length != size) || Sha256(path) != digest)
            {
                throw new ReleaseException($"The retained release asset {path} changed after it was built.");
            }
        }
    }

    /// <summary>
    /// Finds the files that match the globs.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="patterns">Repository-relative globs, each of which must match at least one regular file.</param>
    /// <param name="setting">The setting, used in errors.</param>
    /// <returns>The full paths, in order.</returns>
    /// <exception cref="ReleaseException">A glob matches nothing or a symbolic link.</exception>
    public static IReadOnlyCollection<string> Select(string root, IReadOnlyList<string> patterns, string setting = "assets")
    {
        var selected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pattern in patterns)
        {
            var glob = Glob.Parse(pattern, setting);
            var start = glob.Directory.Length == 0 ? Path.GetFullPath(root) : RepositoryPath.Resolve(root, glob.Directory, setting);
            var found = 0;
            if (System.IO.Directory.Exists(start) && !glob.Directory.Split('/').Contains(".git"))
            {
                found = Walk(root, new DirectoryInfo(start), glob, selected, setting);
            }

            if (found == 0)
            {
                throw new ReleaseException($"The {setting} pattern \"{pattern}\" matches no file.");
            }
        }

        return selected;
    }

    private static int Walk(string root, DirectoryInfo directory, Glob glob, SortedSet<string> selected, string setting)
    {
        var found = 0;
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            var relative = Relative(root, entry.FullName);

            // An existing file such as [id].json is also the file with exactly that name.
            var matches = relative == glob.Pattern || glob.IsMatch(relative);
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (matches)
                {
                    throw new ReleaseException(setting == "assets"
                        ? $"The release asset {relative} is a symbolic link. Assets must be regular files."
                        : $"The {setting} pattern \"{glob.Pattern}\" matches the symbolic link {relative}. It must match regular files.");
                }
            }
            else if (entry is DirectoryInfo child)
            {
                if (child.Name != ".git")
                {
                    found += Walk(root, child, glob, selected, setting);
                }
            }
            else if (matches)
            {
                selected.Add(entry.FullName);
                found++;
            }
        }

        return found;
    }

    private static ReleaseAsset Copy(string source, string destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
                size += read;
            }
        }

        return new ReleaseAsset(Path.GetFileName(destination), size, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static byte[] InventoryJson(string name, ReleaseVersion version, string commit, IReadOnlyList<ReleaseAsset> files)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteString("version", version.ToString());
            writer.WriteString("commit", commit);
            writer.WriteStartArray("assets");
            foreach (var file in files)
            {
                writer.WriteStartObject();
                writer.WriteString("name", file.Name);
                writer.WriteNumber("size", file.Size);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        stream.Write(Encoding.UTF8.GetBytes("\n"));
        return stream.ToArray();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    // GitHub renames assets with other characters, so a rerun could not find them by name.
    [GeneratedRegex(@"^(?!\.)[A-Za-z0-9._-]+(?<!\.)$")]
    internal static partial Regex AssetName();
}
