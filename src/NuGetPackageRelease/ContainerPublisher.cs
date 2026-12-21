namespace NuGetPackageRelease;

/// <summary>
/// Publishes the container images of a release to the registries of <c>containers</c>, over the OCI distribution API, without a container runtime. It reads the images from the retained release assets.
/// </summary>
public sealed class ContainerPublisher
{
    private readonly Func<ContainerSettings, IContainerRegistry> open;

    /// <summary>
    /// Creates a publisher.
    /// </summary>
    /// <param name="environment">Reads an environment variable, for the logins.</param>
    /// <param name="http">The client for the registries and their token services. It must not follow redirects.</param>
    public ContainerPublisher(Func<string, string?> environment, HttpClient http)
        : this(settings => new ContainerRegistry(http, new Uri($"https://{settings.Registry}/"), settings.Repository, Credentials(settings, environment)))
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(http);
    }

    internal ContainerPublisher(Func<ContainerSettings, IContainerRegistry> open) => this.open = open;

    /// <summary>
    /// The login of an entry, or null to ask anonymously when a variable is not set.
    /// </summary>
    internal static RegistryCredentials? Credentials(ContainerSettings settings, Func<string, string?> environment)
    {
        // Settings that code builds don't go through the npr.json checks.
        settings.CheckLogin($"The container entry {settings.Name}");
        string? Read(string name) => environment(name) is { Length: > 0 } value ? value : null;
        var (username, token) = settings.Auth == ContainerAuth.Variables
            ? (Read(settings.UsernameVariable!), Read(settings.TokenVariable!))
            : (Read("GITHUB_ACTOR"), Read("GH_TOKEN") ?? Read("GITHUB_TOKEN"));
        return username is null || token is null ? null : new RegistryCredentials(username, token);
    }

    /// <summary>
    /// The tags that a version takes, given the tags that a registry has. A prerelease takes none, and <c>major.minor</c> and <c>latest</c> never move to an older version.
    /// </summary>
    internal static IReadOnlyList<string> Tags(ReleaseVersion version, IEnumerable<string> published)
    {
        if (version.IsPrerelease)
        {
            return [];
        }

        var higher = published.Select(ReleaseVersion.TryParse).Where(other => other is { IsPrerelease: false } && other > version).ToList();
        List<string> tags = [version.ToString()];
        if (!higher.Any(other => other!.Major == version.Major && other.Minor == version.Minor))
        {
            tags.Add($"{version.Major}.{version.Minor}");
        }

        if (higher.Count == 0)
        {
            tags.Add("latest");
        }

        return tags;
    }

    /// <summary>
    /// Builds the index of every entry, and with <paramref name="publishes"/> fails when a registry holds another image under the version. It writes nothing.
    /// </summary>
    internal void Check(IReadOnlyList<ContainerSettings> containers, ReleaseAssets assets, ReleaseVersion version, bool publishes, Action<string> progress)
    {
        var read = new Dictionary<string, ContainerImage>(StringComparer.Ordinal);
        Each(containers, "The container check", settings =>
        {
            var index = ContainerImage.Index(Images(settings, assets, read));
            if (publishes)
            {
                Plan(open(settings), settings.Name, index, version);
            }

            progress(publishes ? $"{settings.Name} can take {version} as {index.Digest}." : $"The images of {settings.Name} are readable. {version} publishes no image.");
        });
    }

    /// <summary>
    /// Reads the tags of each registry, to find login and access problems before anything is built.
    /// </summary>
    internal string Preflight(IReadOnlyList<ContainerSettings> containers, ReleaseVersion version)
    {
        var found = new List<string>();
        Each(containers, "The container check", settings =>
        {
            var registry = open(settings);
            var taken = registry.Tags().Contains(version.ToString());
            found.Add(taken
                ? $"{settings.Name} already has {version}, so the release succeeds only if it builds the same images."
                : $"{settings.Name} is readable and has no {version}. The images are checked after they are built.");
        });
        return string.Join(" ", found);
    }

    /// <summary>
    /// Pushes to each registry what it lacks, then reads every tag back. A failed registry does not stop the others.
    /// </summary>
    internal void Publish(IReadOnlyList<ContainerSettings> containers, ReleaseAssets assets, ReleaseVersion version, Action<string> progress)
    {
        var read = new Dictionary<string, ContainerImage>(StringComparer.Ordinal);
        Each(containers, "Container publication", settings =>
        {
            var images = Images(settings, assets, read);
            Publish(open(settings), settings.Name, images, version, progress);
        });
    }

    private static void Publish(IContainerRegistry registry, string name, IReadOnlyList<ContainerImage> images, ReleaseVersion version, Action<string> progress)
    {
        var index = ContainerImage.Index(images);
        if (Plan(registry, name, index, version).Count == 0)
        {
            return;
        }

        foreach (var blob in images.SelectMany(image => image.Blobs).DistinctBy(blob => blob.Digest))
        {
            if (!registry.HasBlob(blob.Digest))
            {
                registry.PutBlob(blob);
            }
        }

        foreach (var manifest in images.Select(image => image.Manifest()).Append(index))
        {
            if (registry.ManifestDigest(manifest.Digest) != manifest.Digest)
            {
                registry.PutManifest(manifest.Digest, manifest);
            }
        }

        // The uploads take a while, so plan the tags again: a newer release may have landed, or another may have taken the version.
        var tags = Plan(registry, name, index, version);
        foreach (var tag in tags)
        {
            var existing = registry.ManifestDigest(tag);
            var reused = existing == index.Digest;
            if (!reused && existing is not null && tag == version.ToString())
            {
                throw new ReleaseException(Taken(name, version, existing, index.Digest));
            }

            if (!reused)
            {
                registry.PutManifest(tag, index);
            }

            progress($"{(reused ? "Reused" : "Pushed")} {name}:{tag}.");
        }

        foreach (var tag in tags)
        {
            if (registry.ManifestDigest(tag) != index.Digest)
            {
                throw new ReleaseException($"The tag {tag} doesn't hold {index.Digest} after it was written. Read the registry before retrying.");
            }
        }
    }

    private static string Taken(string name, ReleaseVersion version, string existing, string digest) =>
        $"{name}:{version} already holds {existing}, not {digest}, and a published version is never replaced.";

    private static IReadOnlyList<string> Plan(IContainerRegistry registry, string name, ContainerContent index, ReleaseVersion version)
    {
        var tags = Tags(version, registry.Tags());
        if (tags.Count > 0 && registry.ManifestDigest(version.ToString()) is { } existing && existing != index.Digest)
        {
            throw new ReleaseException(Taken(name, version, existing, index.Digest));
        }

        return tags;
    }

    private static List<ContainerImage> Images(ContainerSettings settings, ReleaseAssets assets, Dictionary<string, ContainerImage> read)
    {
        var globs = settings.Images.Select(pattern => Glob.Parse(pattern, "containers images")).ToList();
        var files = assets.Files.Select(file => file.Name).Where(file => globs.Any(glob => glob.IsMatch(file))).ToList();
        if (files.Count == 0)
        {
            throw new ReleaseException($"No release asset matches the images of {settings.Name}.");
        }

        return [.. files.Select(file =>
        {
            if (!read.TryGetValue(file, out var image))
            {
                try
                {
                    read[file] = image = ContainerImage.Read(Path.Combine(assets.Directory, file));
                }
                catch (ReleaseException exception)
                {
                    throw new ReleaseException($"Reading {file} failed. {exception.Message}", exception);
                }
            }

            return image;
        })];
    }

    // Registries are independent, so try each one and report every failure together.
    private static void Each(IReadOnlyList<ContainerSettings> containers, string operation, Action<ContainerSettings> run)
    {
        var failures = new List<string>();
        foreach (var settings in containers)
        {
            try
            {
                run(settings);
            }
            catch (Exception exception) when (exception is ReleaseException or IOException)
            {
                failures.Add($"{settings.Name}: {exception.Message}");
            }
        }

        if (failures.Count > 0)
        {
            throw new ReleaseException($"{operation} failed for {failures.Count} of {containers.Count} registries. Read each registry before retrying.\n{string.Join("\n", failures)}");
        }
    }
}
