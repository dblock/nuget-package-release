using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NuGetPackageRelease;

/// <summary>
/// One file that a prepared release kept in its artifact directory.
/// </summary>
/// <param name="Path">The path relative to the artifact directory, with forward slashes.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="Sha256">The lowercase hexadecimal SHA-256.</param>
public sealed record PreparedFile(string Path, long Size, string Sha256);

/// <summary>
/// A container image that a release publishes.
/// </summary>
/// <param name="Name">The registry and the repository, such as <c>ghcr.io/example/widget</c>.</param>
/// <param name="Digest">The digest of the image index that the registry gets, such as <c>sha256:</c> and 64 hexadecimal digits.</param>
public sealed record ReleaseImage(string Name, string Digest)
{
    /// <summary>
    /// The digest without its algorithm, as attestations name it.
    /// </summary>
    public string Sha256 => Digest["sha256:".Length..];
}

/// <summary>
/// What a prepared release kept: the manifest <c>release.json</c> in the artifact directory, which lists the version, the release commit, and the SHA-256 of every package, release asset, and the recovery bundle.
/// The publish phase checks the files against it, so it publishes exactly what the prepare phase built.
/// </summary>
/// <param name="Version">The release version.</param>
/// <param name="Tag">The release tag.</param>
/// <param name="Commit">The release commit.</param>
/// <param name="Branch">The branch that the release pushes.</param>
/// <param name="Inventory">The path of the release asset inventory, or null without <c>assets</c>.</param>
/// <param name="Files">The packages, the release assets with their inventory, and the recovery bundle.</param>
public sealed record PreparedRelease(ReleaseVersion Version, string Tag, string Commit, string Branch, string? Inventory, IReadOnlyList<PreparedFile> Files)
{
    /// <summary>
    /// The file name of the manifest.
    /// </summary>
    public const string FileName = "release.json";

    /// <summary>
    /// The directory of the packages, relative to the artifact directory.
    /// </summary>
    public const string PackagesDirectory = "packages";

    /// <summary>
    /// The directory of the release assets, relative to the artifact directory.
    /// </summary>
    public const string AssetsDirectory = "assets";

    /// <summary>
    /// The prerelease channel of a channel prerelease, whose release commit is on no branch, or null for a release of the version file.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>
    /// The path of the SBOM, which is one of the release assets, or null without one.
    /// </summary>
    public string? Sbom { get; init; }

    /// <summary>
    /// The container images that the release publishes, or empty for a release that publishes none, such as a prerelease.
    /// </summary>
    public IReadOnlyList<ReleaseImage> Images { get; init; } = [];

    /// <summary>
    /// Whether the manifest lists the images. Versions of npr before 0.4.0 did not write them, not even an empty list.
    /// </summary>
    internal bool RecordsImages { get; private init; } = true;

    /// <summary>
    /// Every file that the release artifact must hold: the listed files and the manifest.
    /// </summary>
    public IEnumerable<string> Paths => Files.Select(file => file.Path).Append(FileName);

    internal static PreparedRelease Write(string artifacts, ReleaseVersion version, string tag, string commit, string branch, string? channel, PackedPackages packages, ReleaseAssets? assets, IReadOnlyList<ReleaseImage> images)
    {
        var files = packages.All.Select(package => package.Path)
            .Concat(assets?.Paths ?? [])
            .Append(Path.Combine(artifacts, ReleaseAssets.Bundle))
            .Select(path => Describe(artifacts, path))
            .ToList();
        var prepared = new PreparedRelease(version, tag, commit, branch, assets?.Inventory is { } inventory ? Relative(artifacts, inventory) : null, files)
        {
            Channel = channel,
            Sbom = assets?.Sbom is { } sbom ? $"{AssetsDirectory}/{sbom}" : null,
            Images = images,
        };
        File.WriteAllBytes(Path.Combine(artifacts, FileName), prepared.Json());
        return prepared;
    }

    /// <summary>
    /// Reads the manifest of an artifact directory.
    /// </summary>
    /// <param name="artifacts">The artifact directory of the prepare phase.</param>
    /// <returns>The prepared release.</returns>
    /// <exception cref="ReleaseException">The directory has no manifest, or the manifest is not valid.</exception>
    public static PreparedRelease Read(string artifacts)
    {
        var path = Path.Combine(artifacts, FileName);
        if (!File.Exists(path))
        {
            throw new ReleaseException($"The artifact directory {artifacts} has no {FileName}. Pass the artifact directory of npr release --phase prepare.");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            var files = root.GetProperty("files").EnumerateArray().Select(file => new PreparedFile(
                file.GetProperty("path").GetString()!,
                file.GetProperty("size").GetInt64(),
                file.GetProperty("sha256").GetString()!)).ToList();
            var inventory = root.TryGetProperty("inventory", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var prepared = new PreparedRelease(
                ReleaseVersion.Parse(root.GetProperty("version").GetString()!),
                root.GetProperty("tag").GetString()!,
                root.GetProperty("commit").GetString()!,
                root.GetProperty("branch").GetString()!,
                inventory,
                files)
            {
                Channel = root.TryGetProperty("channel", out var channel) && channel.ValueKind == JsonValueKind.String ? channel.GetString() : null,
                Sbom = root.TryGetProperty("sbom", out var sbom) && sbom.ValueKind == JsonValueKind.String ? sbom.GetString() : null,
                Images = root.TryGetProperty("images", out var images)
                    ? [.. images.EnumerateArray().Select(image => new ReleaseImage(image.GetProperty("name").GetString()!, image.GetProperty("digest").GetString()!))]
                    : [],
                RecordsImages = images.ValueKind != JsonValueKind.Undefined,
            };
            prepared.CheckPaths();
            return prepared;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or NullReferenceException or FormatException)
        {
            throw new ReleaseException($"{path} is not a valid manifest of a prepared release.", exception);
        }
    }

    /// <summary>
    /// Checks that every listed file is a regular file with its size and SHA-256, and that the packages and assets directories hold no other file.
    /// </summary>
    /// <param name="artifacts">The artifact directory.</param>
    /// <exception cref="ReleaseException">A file is missing, changed, or was added.</exception>
    public void Verify(string artifacts)
    {
        foreach (var file in Files)
        {
            var path = Path.Combine(artifacts, file.Path);
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length != file.Size || Sha256(path) != file.Sha256)
            {
                throw new ReleaseException($"The prepared file {file.Path} is missing or changed after the prepare phase.");
            }
        }

        var listed = Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var directory in new[] { PackagesDirectory, AssetsDirectory }.Select(name => Path.Combine(artifacts, name)).Where(Directory.Exists))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
            {
                var relative = Relative(artifacts, entry);
                if (!listed.Contains(relative))
                {
                    throw new ReleaseException($"The artifact directory has {relative}, which the prepare phase did not keep.");
                }
            }
        }
    }

    internal ReleaseAssets? Assets(string artifacts)
    {
        if (Inventory is null && Sbom is null)
        {
            return null;
        }

        var prefix = $"{AssetsDirectory}/";
        var inventory = Files.SingleOrDefault(file => file.Path == Inventory);
        var files = Files.Where(file => file.Path.StartsWith(prefix, StringComparison.Ordinal) && file.Path != Inventory)
            .Select(file => new ReleaseAsset(file.Path[prefix.Length..], file.Size, file.Sha256))
            .ToList();
        return new ReleaseAssets(Path.Combine(artifacts, AssetsDirectory), Inventory is null ? null : Path.Combine(artifacts, Inventory), files, inventory?.Sha256) { Sbom = Sbom?[prefix.Length..] };
    }

    // Every path stays inside the artifact directory: a package, an asset, or the bundle, each listed once.
    private void CheckPaths()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Files)
        {
            var parts = file.Path.Split('/');
            var valid = parts switch
            {
                [ReleaseAssets.Bundle] => true,
                [PackagesDirectory or AssetsDirectory, var name] => FileDownloader.IsFileName(name),
                _ => false,
            };
            if (!valid || !seen.Add(file.Path) || file.Size < 0 || file.Sha256.Length != 64)
            {
                throw new ReleaseException($"The manifest of the prepared release lists {file.Path}, which is not a package, a release asset, or the bundle.");
            }
        }

        if (!seen.Contains(ReleaseAssets.Bundle) || !Files.Any(file => file.Path.StartsWith($"{PackagesDirectory}/", StringComparison.Ordinal)) || (Inventory is not null && !seen.Contains(Inventory)))
        {
            throw new ReleaseException("The manifest of the prepared release lists no packages, no bundle, or no inventory of its assets.");
        }

        if (Sbom is not null && (Sbom == Inventory || !Sbom.StartsWith($"{AssetsDirectory}/", StringComparison.Ordinal) || !seen.Contains(Sbom)))
        {
            throw new ReleaseException($"The manifest of the prepared release names the SBOM {Sbom}, which is not one of its release assets.");
        }
    }

    private byte[] Json()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("version", Version.ToString());
            writer.WriteString("tag", Tag);
            writer.WriteString("commit", Commit);
            writer.WriteString("branch", Branch);
            if (Channel is not null)
            {
                writer.WriteString("channel", Channel);
            }

            if (Inventory is not null)
            {
                writer.WriteString("inventory", Inventory);
            }

            if (Sbom is not null)
            {
                writer.WriteString("sbom", Sbom);
            }

            writer.WriteStartArray("files");
            foreach (var file in Files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", file.Path);
                writer.WriteNumber("size", file.Size);
                writer.WriteString("sha256", file.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("images");
            foreach (var image in Images)
            {
                writer.WriteStartObject();
                writer.WriteString("name", image.Name);
                writer.WriteString("digest", image.Digest);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        stream.Write(Encoding.UTF8.GetBytes("\n"));
        return stream.ToArray();
    }

    private static PreparedFile Describe(string artifacts, string path) => new(Relative(artifacts, path), new FileInfo(path).Length, Sha256(path));

    internal static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Relative(string artifacts, string path) => Path.GetRelativePath(artifacts, path).Replace(Path.DirectorySeparatorChar, '/');
}
