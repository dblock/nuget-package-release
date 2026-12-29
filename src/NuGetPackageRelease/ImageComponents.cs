using System.Text;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease;

/// <summary>
/// The components of an image in an SBOM.
/// </summary>
/// <param name="Image">The component of the image.</param>
/// <param name="Contents">The components of its operating system and of each package in it.</param>
internal sealed record ImageComponents(JsonObject Image, IReadOnlyList<JsonObject> Contents)
{
    /// <summary>
    /// Describes the images among the assets of a release, once for each repository that gets one.
    /// </summary>
    /// <param name="containers">The repositories, whose globs select the image files.</param>
    /// <param name="assets">The paths of the release assets.</param>
    /// <param name="version">The release version.</param>
    /// <returns>The components of the images.</returns>
    /// <exception cref="ReleaseException">An image cannot be read, or it has packages that npr cannot read.</exception>
    public static IReadOnlyList<ImageComponents> Of(IReadOnlyList<ContainerTarget> containers, IEnumerable<string> assets, ReleaseVersion version)
    {
        var matchers = containers.Select(container => (container.Name, IsImage: ContainerPublisher.Matcher(container))).ToList();
        var images = new List<ImageComponents>();
        foreach (var path in assets)
        {
            var file = Path.GetFileName(path);
            var repositories = matchers.Where(matcher => matcher.IsImage(file)).Select(matcher => matcher.Name).ToList();
            if (repositories.Count == 0)
            {
                continue;
            }

            try
            {
                var image = ContainerImage.Read(path);
                var contents = ImageSystem.Read(image) is { } system ? Describe(system) : [];
                images.AddRange(repositories.Select(repository => new ImageComponents(Describe(image, repository, version), contents)));
            }
            catch (ReleaseException exception)
            {
                throw new ReleaseException($"Describing {file} in the SBOM failed. {exception.Message}", exception);
            }
        }

        return images;
    }

    private static JsonObject Describe(ContainerImage image, string repository, ReleaseVersion version)
    {
        var url = $"pkg:oci/{Encode(repository.Split('/')[^1])}@{image.Manifest().Digest}?arch={Encode(image.Architecture)}&repository_url={Encode(repository)}";
        return new JsonObject
        {
            ["type"] = "container",
            ["bom-ref"] = url,
            ["name"] = repository,
            ["version"] = version.ToString(),
            ["description"] = $"Container image for {image.Platform}",
            ["purl"] = url,
        };
    }

    private static List<JsonObject> Describe(ImageSystem system)
    {
        // Scanners choose their list of vulnerabilities by this name and version.
        var distribution = system.Version is null ? system.Id : $"{system.Id}-{system.Version}";
        var component = new JsonObject { ["type"] = "operating-system", ["bom-ref"] = $"os/{distribution}", ["name"] = system.Id };
        if (system.Version is not null)
        {
            component["version"] = system.Version;
        }

        return [component, .. system.Packages.Select(package => Describe(package, system.Id, distribution))];
    }

    private static JsonObject Describe(ImagePackage package, string system, string distribution)
    {
        // Package URLs of both types have lowercase names.
        var url = $"pkg:{package.Type}/{Encode(system)}/{Encode(package.Name.ToLowerInvariant())}@{Encode(package.Version)}?arch={Encode(package.Architecture)}&distro={Encode(distribution)}";
        if (package.Source is not null)
        {
            url = $"{url}&upstream={Encode(package.Source)}";
        }

        var component = new JsonObject { ["type"] = "library", ["bom-ref"] = url, ["name"] = package.Name, ["version"] = package.Version, ["purl"] = url };
        if (package.License is not null)
        {
            // A distribution does not promise a valid SPDX expression.
            component["licenses"] = new JsonArray(new JsonObject { ["license"] = new JsonObject { ["name"] = package.License } });
        }

        return component;
    }

    // Encodes a part of a package URL.
    private static string Encode(string part)
    {
        var encoded = new StringBuilder();
        foreach (var value in Encoding.UTF8.GetBytes(part))
        {
            _ = char.IsAsciiLetterOrDigit((char)value) || ".-_~:".Contains((char)value, StringComparison.Ordinal) ? encoded.Append((char)value) : encoded.Append('%').Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return encoded.ToString();
    }
}
