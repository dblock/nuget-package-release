using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The CycloneDX JSON document of one released package.
/// </summary>
internal sealed partial class CycloneDxDocument
{
    /// <summary>
    /// Writes JSON on one line, with text as it is.
    /// </summary>
    internal static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true, NewLine = "\n" };

    private readonly JsonObject json;

    private readonly string id;

    private readonly IReadOnlySet<string> projects;

    private CycloneDxDocument(JsonObject json, string id, IReadOnlySet<string> projects)
    {
        this.json = json;
        this.id = id;
        this.projects = projects;
    }

    private JsonObject Main => json["metadata"]!["component"]!.AsObject();

    /// <summary>
    /// Reads what the generator wrote.
    /// </summary>
    /// <param name="bytes">The document.</param>
    /// <param name="id">The ID that its main component must have.</param>
    /// <param name="version">The version that its main component must have.</param>
    /// <param name="projects">The names of the components that are projects of the repository, and not packages from a source.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ReleaseException">It is not a CycloneDX document of the package.</exception>
    public static CycloneDxDocument Read(byte[] bytes, string id, string version, IReadOnlySet<string> projects)
    {
        try
        {
            if (JsonNode.Parse(bytes) is JsonObject json && Text(json, "bomFormat") == "CycloneDX" && Text(json, "specVersion") is not null
                && json["metadata"] is JsonObject metadata && metadata["component"] is JsonObject main
                && Text(main, "name") == id && Text(main, "version") == version && Text(main, "bom-ref") is not null
                && Objects(json, "components").All(component => Text(component, "bom-ref") is not null)
                && Objects(json, "dependencies").All(dependency => Text(dependency, "ref") is not null))
            {
                return new CycloneDxDocument(json, id, projects);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new ReleaseException($"The generated SBOM of {id} is not valid JSON, so nothing is published. {exception.Message}", exception);
        }

        throw new ReleaseException($"The generated SBOM of {id} is not a CycloneDX document of version {version}, so nothing is published.");
    }

    /// <summary>
    /// Adds the .NET runtimes that a self-contained package ships. They are not among its restored packages.
    /// </summary>
    /// <param name="runtimes">The name and version of each runtime pack.</param>
    public void AddRuntimes(IReadOnlyList<(string Name, string Version)> runtimes)
    {
        var references = runtimes.Select(runtime => $"pkg:nuget/{runtime.Name}@{runtime.Version}").ToList();
        json["components"] = new JsonArray([.. Objects(json, "components").Select(component => component.DeepClone()), .. runtimes.Zip(references, (runtime, reference) => new JsonObject
        {
            ["type"] = "framework",
            ["bom-ref"] = reference,
            ["name"] = runtime.Name,
            ["version"] = runtime.Version,
            ["scope"] = "required",
            ["purl"] = reference,
        })]);
        json["dependencies"] = new JsonArray(
        [
            .. Objects(json, "dependencies").Select(dependency => dependency.DeepClone()),
            new JsonObject { ["ref"] = Text(Main, "bom-ref"), ["dependsOn"] = new JsonArray([.. references.Select(reference => JsonValue.Create(reference))]) },
        ]);
    }

    /// <summary>
    /// Leaves the package with only its name and version. Its package URL would mean the package with that name on nuget.org, which can be another one.
    /// </summary>
    public void RemovePackageUrl()
    {
        var old = Text(Main, "bom-ref")!;
        var reference = $"{id}@{Text(Main, "version")}";
        Main.Remove("purl");
        Main["bom-ref"] = reference;
        foreach (var dependency in Objects(json, "dependencies"))
        {
            if (string.Equals(Text(dependency, "ref"), old, StringComparison.OrdinalIgnoreCase))
            {
                dependency["ref"] = reference;
            }
        }
    }

    /// <summary>
    /// Makes one document of the packages and images of a release, and of the files that the project includes. The first package is its main component, and the others are components. It depends on every image and on what the files describe.
    /// </summary>
    /// <param name="documents">The documents of the packages, which are used up.</param>
    /// <param name="images">The images.</param>
    /// <param name="included">The contents of the included files.</param>
    /// <param name="time">The time of the document.</param>
    /// <returns>The document without credentials and local paths, with a serial number that depends only on the rest of it.</returns>
    public static byte[] Merge(IReadOnlyList<CycloneDxDocument> documents, IReadOnlyList<ImageComponents> images, IReadOnlyList<IncludedComponents> included, DateTimeOffset time)
    {
        // Before the references of included files get the name of the file in front, which would change how they read as URLs.
        foreach (var document in documents)
        {
            Clean(document.json);
        }

        var merged = documents[0].json;
        var released = documents.ToDictionary(document => document.id, document => Text(document.Main, "bom-ref")!, StringComparer.OrdinalIgnoreCase);
        var main = released[documents[0].id];

        // NuGet ignores the case of IDs, so two restores can write one differently.
        var components = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var dependencies = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in documents.Skip(1))
        {
            components[released[document.id]] = document.Main;
        }

        foreach (var document in documents)
        {
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var component in Objects(document.json, "components"))
            {
                var reference = Text(component, "bom-ref")!;

                // A project that is released too has its own document. A package from a source does not, also if it is an earlier release of the same package.
                if (Text(component, "name") is { } name && document.projects.Contains(name) && released.TryGetValue(name, out var other))
                {
                    renamed[reference] = other;
                }
                else if (Text(component, "name") is { } project && document.projects.Contains(project))
                {
                    // No NuGet source has a package of a project that is not released, but a stranger could publish one under its name.
                    component.Remove("purl");
                    component["bom-ref"] = renamed[reference] = $"{project}@{Text(component, "version")}";
                    components.TryAdd(renamed[reference], component);
                }
                else if (reference != main)
                {
                    components.TryAdd(reference, component);
                }
            }

            foreach (var dependency in Objects(document.json, "dependencies"))
            {
                var reference = Name(Text(dependency, "ref")!);
                if (!dependencies.TryGetValue(reference, out var targets))
                {
                    dependencies[reference] = targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                targets.UnionWith((dependency["dependsOn"] as JsonArray ?? []).Select(target => Name(target!.GetValue<string>())));
            }

            string Name(string reference) => renamed.GetValueOrDefault(reference, reference);
        }

        // The generator marks a dependency of an analyzer as excluded, although the package can ship it. The restore no longer has the analyzers that only the build used.
        foreach (var component in components.Values)
        {
            component["scope"] = "required";
        }

        var references = components.Keys.Append(main).ToDictionary(reference => reference, StringComparer.OrdinalIgnoreCase);
        var uses = references.Values.ToDictionary(reference => reference, reference => dependencies.GetValueOrDefault(reference, []).Where(references.ContainsKey).Select(target => references[target]).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        // Images with the same package share its component. Unlike IDs of NuGet, versions of other packages can differ only by case.
        var all = components.ToDictionary(StringComparer.Ordinal);
        foreach (var image in images)
        {
            var reference = Text(image.Image, "bom-ref")!;
            uses[main].Add(reference);
            uses[reference] = image.Contents.Select(content => Text(content, "bom-ref")!).ToHashSet(StringComparer.Ordinal);
            foreach (var component in image.Contents.Prepend(image.Image))
            {
                all[Text(component, "bom-ref")!] = component;
                uses.TryAdd(Text(component, "bom-ref")!, []);
            }
        }

        foreach (var file in included)
        {
            uses[main].UnionWith(file.Roots);
            foreach (var component in file.Components)
            {
                var reference = Text(component, "bom-ref")!;
                all[reference] = component;
                uses[reference] = [];
            }

            foreach (var (reference, targets) in file.Dependencies)
            {
                uses[reference] = targets;
            }
        }

        merged["components"] = new JsonArray([.. all.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Value.DeepClone())]);
        merged["dependencies"] = new JsonArray([.. uses.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(use =>
        {
            var entry = new JsonObject { ["ref"] = use.Key };
            var targets = use.Value.Order(StringComparer.Ordinal).ToList();
            if (targets.Count > 0)
            {
                entry["dependsOn"] = new JsonArray([.. targets.Select(target => JsonValue.Create(target))]);
            }

            return (JsonNode)entry;
        })]);
        merged["metadata"]!["timestamp"] = time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        merged.Remove("serialNumber");
        merged.Insert(merged.IndexOf("specVersion") + 1, "serialNumber", Serial(Encoding.UTF8.GetBytes(merged.ToJsonString(Compact))));
        return Encoding.UTF8.GetBytes(merged.ToJsonString(Indented) + "\n");
    }

    // A UUID of version 8, which RFC 9562 leaves to the application.
    private static string Serial(byte[] contents)
    {
        var bytes = SHA256.HashData(contents)[..16];
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return $"urn:uuid:{new Guid(bytes, bigEndian: true)}";
    }

    /// <summary>
    /// Removes credentials from links, and links to files. Package metadata can have links with credentials, or to files of the machine that packed it.
    /// </summary>
    /// <param name="node">The JSON to change.</param>
    internal static void Clean(JsonNode node)
    {
        if (node is JsonObject fields)
        {
            foreach (var (name, value) in fields.ToList())
            {
                if (value is JsonValue && Text(fields, name) is { } text)
                {
                    if (name == "url" && LocalPath().IsMatch(text))
                    {
                        fields.Remove(name);
                    }
                    else if (UrlCredentials.Remove(text) is var clean && clean != text)
                    {
                        fields[name] = clean;
                    }
                }
                else if (value is not null)
                {
                    // An organization has a list of URLs.
                    if (name == "url" && value is JsonArray urls)
                    {
                        urls.RemoveAll(url => url is JsonValue item && item.TryGetValue<string>(out var address) && LocalPath().IsMatch(address));
                    }

                    Clean(value);
                }
            }
        }
        else if (node is JsonArray items)
        {
            for (var index = items.Count - 1; index >= 0; index--)
            {
                if (items[index] is JsonValue item)
                {
                    if (item.TryGetValue<string>(out var text) && UrlCredentials.Remove(text) is var clean && clean != text)
                    {
                        items[index] = clean;
                    }
                }
                else if (items[index] is JsonObject reference && Text(reference, "url") is { } url && LocalPath().IsMatch(url))
                {
                    // An external reference is nothing but its URL.
                    items.RemoveAt(index);
                }
                else if (items[index] is { } value)
                {
                    Clean(value);
                }
            }
        }
    }

    private static List<JsonObject> Objects(JsonObject parent, string name) => [.. (parent[name] as JsonArray ?? []).Select(item => item!.AsObject())];

    private static string? Text(JsonObject parent, string name) => parent[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    [GeneratedRegex(@"^(file:|/(?!/)|\\|[A-Za-z]:[\\/])", RegexOptions.IgnoreCase)]
    private static partial Regex LocalPath();
}
