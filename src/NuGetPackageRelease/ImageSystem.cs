using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace NuGetPackageRelease;

/// <summary>
/// An operating system package that is installed in an image.
/// </summary>
/// <param name="Type">The type of its package URL, <c>apk</c> or <c>deb</c>.</param>
/// <param name="Name">The name.</param>
/// <param name="Version">The version.</param>
/// <param name="Architecture">The architecture.</param>
/// <param name="Source">The source package when its name or version differs, since vulnerability databases often list only that one.</param>
/// <param name="License">The license, as the distribution writes it.</param>
internal sealed record ImagePackage(string Type, string Name, string Version, string Architecture, string? Source, string? License);

/// <summary>
/// The operating system of an image, from the package databases in its layers. It reads the text databases of apk and dpkg.
/// </summary>
/// <param name="Id">The <c>ID</c> of <c>os-release</c>, such as <c>alpine</c>.</param>
/// <param name="Version">The <c>VERSION_ID</c> of <c>os-release</c>, which rolling releases lack.</param>
/// <param name="Packages">The installed packages.</param>
internal sealed record ImageSystem(string Id, string? Version, IReadOnlyList<ImagePackage> Packages)
{
    private const string Dpkg = "var/lib/dpkg/status";

    // Distroless images have one file per package here.
    private const string DpkgDirectory = "var/lib/dpkg/status.d/";

    // A gzip layer can unpack to a thousand times its size. Real databases have a few megabytes.
    private const int FileLimit = 64 << 20;

    // The first often links to the second, and comes first when it is a file.
    private static readonly string[] Releases = ["etc/os-release", "usr/lib/os-release"];

    // The second is the one of systems whose lib links to usr/lib.
    private static readonly string[] Apk = ["lib/apk/db/installed", "usr/lib/apk/db/installed"];

    // The databases of rpm and pacman.
    private static readonly string[] Unreadable = ["var/lib/rpm/", "usr/lib/sysimage/rpm/", "var/lib/pacman/local/"];

    /// <summary>
    /// Reads the operating system of an image.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="limit">The most bytes that npr reads from one file. It reads four times as much from one image.</param>
    /// <returns>The operating system, or null for an image without one, such as <c>FROM scratch</c>.</returns>
    /// <exception cref="ReleaseException">The image has packages that npr cannot read, since a shorter list would look complete.</exception>
    public static ImageSystem? Read(ContainerImage image, int limit = FileLimit)
    {
        if (image.Os != "linux")
        {
            throw Unsupported($"it is a {image.Os} image");
        }

        var files = Files(image, limit);
        if (files.Count == 0)
        {
            return null;
        }

        // Old systems have such a database and no os-release file.
        if (files.Keys.FirstOrDefault(IsUnreadable) is { } database)
        {
            throw Unsupported($"npr cannot read {database}");
        }

        var release = Fields(Releases.Select(path => files.GetValueOrDefault(path)).FirstOrDefault(contents => contents is not null) ?? throw Unsupported("it has no readable os-release file"));
        var id = release.GetValueOrDefault("ID") is { Length: > 0 } name ? name : throw Unsupported("its os-release file has no ID");
        var packages = new List<ImagePackage>();
        foreach (var (path, contents) in files.Where(file => !Releases.Contains(file.Key)))
        {
            var text = contents ?? throw Unsupported($"{path} is a link");
            packages.AddRange(Apk.Contains(path) ? ApkPackages(path, text) : DpkgPackages(path, text));
        }

        if (packages.Count == 0)
        {
            throw Unsupported($"it is based on {id} and has no apk or dpkg packages");
        }

        return new ImageSystem(id, release.GetValueOrDefault("VERSION_ID") is { Length: > 0 } version ? version : null, packages);
    }

    private static ReleaseException Unsupported(string reason) =>
        new($"Cannot list the operating system packages of the image, because {reason}. Set \"sbom\" to the path of an SBOM that your project builds.");

    private static bool IsUnreadable(string path) => Unreadable.Any(directory => path.StartsWith(directory, StringComparison.Ordinal));

    private static bool IsRead(string path) => Releases.Contains(path) || Apk.Contains(path) || path == Dpkg || path == DpkgDirectory.TrimEnd('/')
        || (path.StartsWith(DpkgDirectory, StringComparison.Ordinal) && !path.EndsWith(".md5sums", StringComparison.Ordinal) && !path[DpkgDirectory.Length..].Contains('/', StringComparison.Ordinal));

    // The files that matter here as a container sees them, since later layers replace and remove earlier files. A link has no contents, and those of an unreadable database are empty.
    private static SortedDictionary<string, string?> Files(ContainerImage image, int limit)
    {
        var files = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var layer in image.Layers)
        {
            try
            {
                foreach (var (path, contents) in Apply(layer, files, limit))
                {
                    files[path] = contents;
                }

                RequireTotal(files.Values.Sum(contents => contents?.Length ?? 0L), limit);
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or FormatException or ArgumentException or OverflowException or NotSupportedException)
            {
                throw new ReleaseException($"A layer of the image is damaged. {exception.Message}", exception);
            }
        }

        return files;
    }

    // Removes what a layer hides from the files of earlier layers, and returns the files of its own.
    private static Dictionary<string, string?> Apply(ContainerContent layer, SortedDictionary<string, string?> earlier, int limit)
    {
        var added = new Dictionary<string, string?>(StringComparer.Ordinal);
        var size = 0L;
        using var gzip = new GZipStream(new MemoryStream(layer.Bytes), CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes)
            {
                continue;
            }

            var path = Normalize(entry.Name);
            var separator = path.LastIndexOf('/');
            var (directory, name) = separator < 0 ? (string.Empty, path) : (path[..separator], path[(separator + 1)..]);

            // A marker removes what earlier layers have, and nothing of its own layer.
            if (name == ".wh..wh..opq")
            {
                RemoveBelow(earlier, directory);
                continue;
            }

            if (name.StartsWith(".wh.", StringComparison.Ordinal))
            {
                var removed = Normalize($"{directory}/{name[".wh.".Length..]}");
                RemoveBelow(earlier, removed);
                earlier.Remove(removed);
                continue;
            }

            earlier.Remove(path);
            added.Remove(path);
            if (entry.EntryType == TarEntryType.Directory)
            {
                continue;
            }

            // A file or a link can also take the place of a directory.
            RemoveBelow(earlier, path);
            RemoveBelow(added, path);
            var regular = entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
            if (IsUnreadable(path))
            {
                // An empty file, such as a lock, is no database.
                if (!regular || entry.Length > 0)
                {
                    added[path] = string.Empty;
                }
            }
            else if (IsRead(path))
            {
                if (regular && entry.Length > limit)
                {
                    throw Unsupported($"{path} is larger than {limit >> 20} MiB");
                }

                RequireTotal(size += entry.Length, limit);
                added[path] = regular ? Contents(entry) : null;
            }
        }

        return added;
    }

    private static void RequireTotal(long size, int limit)
    {
        if (size > 4L * limit)
        {
            throw Unsupported($"its package databases are larger than {4L * limit >> 20} MiB");
        }
    }

    private static string Contents(TarEntry entry)
    {
        if (entry.DataStream is not { } stream)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string Normalize(string path) => string.Join('/', path.Split('/').Where(part => part is not ("" or ".")));

    private static void RemoveBelow(IDictionary<string, string?> files, string directory)
    {
        foreach (var path in files.Keys.Where(path => directory.Length == 0 || path.StartsWith($"{directory}/", StringComparison.Ordinal)).ToList())
        {
            files.Remove(path);
        }
    }

    private static Dictionary<string, string> Fields(string release)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in release.Split('\n'))
        {
            if (line.Trim().Split('=', 2) is [var key, var value])
            {
                fields[key] = value.Trim('"', '\'');
            }
        }

        return fields;
    }

    // apk has fields of one letter.
    private static IEnumerable<ImagePackage> ApkPackages(string path, string contents) => Records(contents).Select(fields =>
    {
        var name = Required(path, fields, "P");

        // The source has the version of the package.
        var origin = fields.GetValueOrDefault("o") is { Length: > 0 } source && source != name ? source : null;
        return new ImagePackage("apk", name, Required(path, fields, "V"), Required(path, fields, "A"), origin, fields.GetValueOrDefault("L") is { Length: > 0 } license ? license : null);
    });

    // A removed package can stay in the list with its configuration. The files of distroless images have no status.
    private static IEnumerable<ImagePackage> DpkgPackages(string path, string contents) => Records(contents)
        .Where(fields => fields.GetValueOrDefault("Status")?.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is not ("not-installed" or "config-files"))
        .Select(fields =>
        {
            var name = Required(path, fields, "Package");

            // The version is there only if it differs, as in "glibc" or "glibc (2.41-12)".
            var source = fields.GetValueOrDefault("Source")?.Split(" (", 2) switch
            {
                [var origin, var version] => $"{origin}@{version.TrimEnd(')')}",
                [{ Length: > 0 } origin] when origin != name => origin,
                _ => null,
            };
            return new ImagePackage("deb", name, Required(path, fields, "Version"), Required(path, fields, "Architecture"), source, null);
        });

    // The fields of each package, which ends at an empty line. A line that continues a field starts with a space.
    private static IEnumerable<Dictionary<string, string>> Records(string contents)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in contents.Split('\n').Append(string.Empty))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (fields.Count > 0)
                {
                    yield return fields;
                    fields = new Dictionary<string, string>(StringComparer.Ordinal);
                }
            }
            else if (line[0] is not (' ' or '\t') && line.Split(':', 2) is [var key, var value])
            {
                // apk repeats some fields for the files of a package, but none of those read here.
                fields.TryAdd(key, value.Trim());
            }
        }
    }

    private static string Required(string path, Dictionary<string, string> fields, string name) =>
        fields.GetValueOrDefault(name) is { Length: > 0 } value ? value : throw Unsupported($"a package in {path} has no {name} field");
}
