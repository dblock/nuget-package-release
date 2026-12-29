namespace NuGetPackageRelease;

/// <summary>
/// Publishes the container images of a release to the registries of <c>containers</c>, over the OCI distribution API, without a container runtime. It reads the images from the retained release assets.
/// </summary>
public sealed class ContainerPublisher
{
    private readonly Func<ContainerTarget, ContainerAccess, IContainerRegistry> open;

    /// <summary>
    /// Creates a publisher.
    /// </summary>
    /// <param name="environment">Reads an environment variable, for the logins.</param>
    /// <param name="http">The client for the registries and their token services. It must not follow redirects.</param>
    public ContainerPublisher(Func<string, string?> environment, HttpClient http)
        : this((settings, access) => new ContainerRegistry(http, new Uri($"https://{settings.Registry}/"), settings.Repository, Login(settings, access, environment), access))
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(http);
    }

    internal ContainerPublisher(Func<ContainerTarget, ContainerAccess, IContainerRegistry> open) => this.open = open;

    /// <summary>
    /// The login of an entry for an access. To push, it fails when a variable that the entry names is not set, because a registry such as Docker Hub lets anyone read a public repository, and would refuse only the images, after the packages are published.
    /// </summary>
    private static RegistryCredentials? Login(ContainerTarget settings, ContainerAccess access, Func<string, string?> environment)
    {
        if (access == ContainerAccess.Push && settings.Auth == ContainerAuth.Variables)
        {
            var missing = new[] { settings.UsernameVariable!, settings.TokenVariable! }.Where(name => string.IsNullOrEmpty(environment(name))).ToList();
            if (missing.Count > 0)
            {
                throw new ReleaseException($"Set {string.Join(" and ", missing)} to log in to the registry.");
            }
        }

        return Credentials(settings, environment);
    }

    /// <summary>
    /// The login of an entry, or null when a variable is not set.
    /// </summary>
    internal static RegistryCredentials? Credentials(ContainerTarget settings, Func<string, string?> environment)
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
    /// <returns>The images that the release publishes, or none without <paramref name="publishes"/>.</returns>
    internal IReadOnlyList<ReleaseImage> Check(IReadOnlyList<ContainerTarget> containers, ReleaseAssets assets, ReleaseVersion version, bool publishes, Action<string> progress)
    {
        var read = new Dictionary<string, ContainerImage>(StringComparer.Ordinal);
        var found = new List<ReleaseImage>();
        Each(containers, "The container check", settings =>
        {
            var index = ContainerImage.Index(Images(settings, assets, read));
            if (publishes)
            {
                Plan(open(settings, ContainerAccess.Push), settings.Name, index, version);
                found.Add(new ReleaseImage(settings.Name, index.Digest));
            }

            progress(publishes ? $"{settings.Name} can take {version} as {index.Digest}." : $"The images of {settings.Name} are readable. {version} publishes no image.");
        });
        return found;
    }

    /// <summary>
    /// The index that each registry gets, built from the retained images without asking a registry.
    /// </summary>
    internal static IReadOnlyList<(string Name, ContainerContent Index)> Indexes(IReadOnlyList<ContainerTarget> containers, ReleaseAssets assets)
    {
        var read = new Dictionary<string, ContainerImage>(StringComparer.Ordinal);
        var indexes = new List<(string, ContainerContent)>();
        Each(containers, "Reading the images", settings => indexes.Add((settings.Name, ContainerImage.Index(Images(settings, assets, read)))));
        return indexes;
    }

    /// <summary>
    /// Reads the image under the tag of the version from every registry, and fails unless it is the image that the release recorded. It writes nothing.
    /// </summary>
    /// <returns>The bytes of the index of each image, as its registry holds them. Building the index again could give other bytes, because another .NET runtime may compress plain layers differently.</returns>
    internal IReadOnlyList<(string Name, ContainerContent Index)> Verify(IReadOnlyList<ContainerTarget> containers, IReadOnlyList<ReleaseImage> images, ReleaseVersion version)
    {
        static string Names(IEnumerable<string> names) => string.Join(", ", names.Order(StringComparer.Ordinal)) is { Length: > 0 } list ? list : "no images";
        var (recorded, published) = (Names(images.Select(image => image.Name)), Names(containers.Select(settings => settings.Name)));
        if (recorded != published)
        {
            throw new ReleaseException($"{PreparedRelease.FileName} lists {recorded}, but the configuration of {version} publishes {published}.{(images.Count == 0 ? " Versions of npr before 0.4.0, also in a custom runner, attest no images." : string.Empty)}");
        }

        var digests = images.ToDictionary(image => image.Name, image => image.Digest, StringComparer.Ordinal);
        var indexes = new List<(string, ContainerContent)>();
        Each(containers, "The image check", settings =>
        {
            // The digest comes from the bytes, not from the header of the registry.
            var index = ContainerContent.Of(ContainerImage.IndexType, open(settings, ContainerAccess.Pull).Manifest(version.ToString()) ?? throw new ReleaseException($"The registry has no tag {version}."));
            if (index.Digest != digests[settings.Name])
            {
                throw new ReleaseException($"The tag {version} holds {index.Digest}, not the image {digests[settings.Name]} of this release.");
            }

            indexes.Add((settings.Name, index));
        });
        return indexes;
    }

    /// <summary>
    /// Reads the tags of each registry, to find login and access problems before anything is built.
    /// </summary>
    internal string Preflight(IReadOnlyList<ContainerTarget> containers, ReleaseVersion version)
    {
        var found = new List<string>();
        Each(containers, "The container check", settings =>
        {
            // This asks to push, so that a missing login stops the release before the packages are published.
            var registry = open(settings, ContainerAccess.Push);
            var taken = registry.Tags().Contains(version.ToString());
            found.Add(taken
                ? $"{settings.Name} already has {version}, so the release succeeds only if it builds the same images."
                : $"{settings.Name} is readable and has no {version}. The images are checked after they are built.");
        });
        return string.Join(" ", found);
    }

    /// <summary>
    /// Fails when a login variable of an entry is not set, without asking a registry. A publish phase can run without the variables that the prepare phase had.
    /// </summary>
    internal void CheckLogins(IReadOnlyList<ContainerTarget> containers) => Each(containers, "The container login check", settings => open(settings, ContainerAccess.Push));

    /// <summary>
    /// Pushes to each registry what it lacks, then reads every tag back. A failed registry does not stop the others.
    /// </summary>
    internal void Publish(IReadOnlyList<ContainerTarget> containers, ReleaseAssets assets, ReleaseVersion version, Action<string> progress)
    {
        var read = new Dictionary<string, ContainerImage>(StringComparer.Ordinal);
        Each(containers, "Container publication", settings =>
        {
            var images = Images(settings, assets, read);
            Publish(open(settings, ContainerAccess.Push), settings.Name, images, version, progress);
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

    /// <summary>
    /// Tells by its name whether a release asset is an image of a repository.
    /// </summary>
    internal static Func<string, bool> Matcher(ContainerTarget settings)
    {
        var globs = settings.Images.Select(pattern => Glob.Parse(pattern, "containers images")).ToList();
        return file => globs.Any(glob => glob.IsMatch(file));
    }

    private static List<ContainerImage> Images(ContainerTarget settings, ReleaseAssets assets, Dictionary<string, ContainerImage> read)
    {
        var matches = Matcher(settings);

        // The SBOM is never an image, also when * matches it.
        var files = assets.Files.Select(file => file.Name).Where(file => file != assets.Sbom && matches(file)).ToList();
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
    private static void Each(IReadOnlyList<ContainerTarget> containers, string operation, Action<ContainerTarget> run)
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
