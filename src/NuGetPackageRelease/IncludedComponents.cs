using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// What a CycloneDX file of the project adds to a generated SBOM.
/// </summary>
/// <param name="Roots">The references of the components that the release contains itself.</param>
/// <param name="Components">The components, with references that start with the name of the file.</param>
/// <param name="Dependencies">What each component depends on, by reference.</param>
internal sealed partial record IncludedComponents(IReadOnlyList<string> Roots, IReadOnlyList<JsonObject> Components, IReadOnlyDictionary<string, HashSet<string>> Dependencies)
{
    // Earlier versions allow unknown fields, which are not valid in the generated document.
    private static readonly string[] Versions = ["1.4", "1.5", "1.6"];

    // What a file can have. Anything else would be missing from the generated document. Annotations are comments, and those of cdxgen have the current time.
    private static readonly string[] Fields = ["$schema", "bomFormat", "specVersion", "serialNumber", "version", "metadata", "annotations", "components", "dependencies"];

    // The other fields of CycloneDX. An error does not show any other name, which can be a token.
    private static readonly string[] OtherFields = ["services", "externalReferences", "vulnerabilities", "compositions", "formulation", "properties", "declarations", "definitions", "signature"];

    private static readonly string[] Identity = ["bom-ref", "type", "version", "purl"];

    // A package URL names the package. Without one, only the name does.
    private static readonly string[] Names = ["group", "name"];

    /// <summary>
    /// Reads the files that the globs select.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <param name="patterns">Repository-relative globs, each of which must match at least one regular file.</param>
    /// <returns>The contents of each file, and its name.</returns>
    /// <exception cref="ReleaseException">A glob matches nothing, two files have the same name, or a file cannot be included in full.</exception>
    public static IReadOnlyList<(string File, IncludedComponents Contents)> Of(string root, IReadOnlyList<string> patterns)
    {
        var files = ReleaseAssets.Select(root, patterns, "include").Select(path => (Path: path, Name: Path.GetFileName(path), Relative: ReleaseAssets.Relative(root, path))).ToList();
        foreach (var (_, name, relative) in files)
        {
            // References in the SBOM start with the name.
            if (!ReleaseAssets.AssetName().IsMatch(name))
            {
                throw new ReleaseException($"The included file {relative} needs a name of letters, digits, '.', '_', and '-' that does not start or end with '.'.");
            }
        }

        if (files.GroupBy(file => file.Name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } same)
        {
            throw new ReleaseException($"The included files {string.Join(" and ", same.Take(2).Select(file => file.Relative))} have the same name {same.Key}. Rename one.");
        }

        return [.. files.Select(file =>
        {
            try
            {
                return new FileInfo(file.Path).Length <= Sbom.MaximumSize ? (file.Name, Read(file.Name, File.ReadAllBytes(file.Path))) : throw new ReleaseException("It is larger than 16 MiB.");
            }
            catch (ReleaseException exception)
            {
                throw new ReleaseException($"Including {file.Relative} in the generated SBOM failed. {exception.Message}", exception);
            }
        })];
    }

    /// <summary>
    /// Reads the components and dependencies of a document. The rest of its metadata is left out, because it describes the file, and most tools change it with each run.
    /// </summary>
    /// <param name="file">The name of the file.</param>
    /// <param name="bytes">The document.</param>
    /// <param name="limit">How long to read, by default one minute.</param>
    /// <returns>The contents.</returns>
    /// <exception cref="ReleaseException">The document is not CycloneDX JSON, takes too long to read, or something would have to be left out.</exception>
    public static IncludedComponents Read(string file, byte[] bytes, TimeSpan? limit = null)
    {
        // Real files take seconds. The search for passwords in URLs can take much longer in a file made for that.
        var time = limit ?? TimeSpan.FromMinutes(1);
        var read = Task.Run(() => ReadDocument(file, bytes));
        return Task.WaitAny([read], time) == 0
            ? read.GetAwaiter().GetResult()
            : throw new ReleaseException($"It takes longer than {time.TotalSeconds:0.###} seconds to search for passwords in URLs.");
    }

    private static IncludedComponents ReadDocument(string file, byte[] bytes)
    {
        try
        {
            // Some tools on Windows write a byte order mark.
            return Read(file, JsonNode.Parse(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(Encoding.UTF8.Preamble.Length) : bytes));
        }
        catch (JsonException exception)
        {
            // The message of the exception can have text of the file, which can have a password.
            throw new ReleaseException($"It is not valid JSON. The error is in line {exception.LineNumber + 1}.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            throw new ReleaseException("It is not valid JSON. It has invalid text, or an object has two fields with the same name.");
        }
    }

    private static IncludedComponents Read(string file, JsonNode? document)
    {
        var json = document as JsonObject ?? [];
        if (Text(json, "bomFormat") != "CycloneDX" || !Versions.Contains(Text(json, "specVersion")))
        {
            throw new ReleaseException($"It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is {(json["specVersion"] is not { } version || (Text(version) is { } number && VersionNumber().IsMatch(number)) ? Display(json["specVersion"]) : "not a version")}.");
        }

        if (json.FirstOrDefault(field => !Fields.Contains(field.Key) && field.Value is not (null or JsonArray { Count: 0 } or JsonObject { Count: 0 })) is { Key: { } unknown })
        {
            throw new ReleaseException($"It has {(OtherFields.Contains(unknown) ? unknown : "an unknown field")}, and npr includes only components and their dependencies.");
        }

        var main = (json["metadata"] as JsonObject)?["component"];
        if (HasAmbiguousPassword(main) || HasAmbiguousPassword(json["components"]) || HasAmbiguousPassword(json["dependencies"]))
        {
            // The message does not show the URL, which can have the password.
            throw new ReleaseException("It has a URL that can have a password or token that npr cannot remove. Remove it, or percent-encode each '/', '?', '#', '&', '@', space, and quote in it.");
        }

        if (HasPasswordInName(main) || HasPasswordInName(json["components"]) || HasPasswordInName(json["dependencies"]))
        {
            throw new ReleaseException("It has a field whose name is a URL with a password.");
        }

        CycloneDxDocument.Clean(json);

        // The format does not require a reference, so a component without one gets its place.
        var entries = List(json, "components").Select((component, index) => (Component: component, Place: $"/components/{index}"));
        var components = new List<JsonObject>();
        var references = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (entry, place) in main is null ? entries : entries.Prepend((main, "/metadata/component")))
        {
            if (entry is not JsonObject component || string.IsNullOrEmpty(Text(component, "type")) || string.IsNullOrEmpty(Text(component, "name")))
            {
                throw new ReleaseException("It has a component without a type or name.");
            }

            component["bom-ref"] ??= place;
            if (references.TryAdd(Display(component["bom-ref"]), component))
            {
                components.Add(component);
            }
            else
            {
                Merge(references[Display(component["bom-ref"])], component);
            }
        }

        if (components.Count == 0)
        {
            throw new ReleaseException("It lists no components.");
        }

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in components)
        {
            Prepare(component, file, known);
        }

        var dependencies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var entry in List(json, "dependencies"))
        {
            var dependency = entry as JsonObject ?? [];
            if (List(dependency, "provides").Count > 0)
            {
                throw CryptographicAssets();
            }

            var reference = Known(dependency["ref"]);
            if (!dependencies.TryGetValue(reference, out var targets))
            {
                dependencies[reference] = targets = new HashSet<string>(StringComparer.Ordinal);
            }

            targets.UnionWith(List(dependency, "dependsOn").Select(Known));
        }

        // Without a main component, nothing says which of them the others belong to.
        return new IncludedComponents([.. components.Take(main is null ? components.Count : 1).Select(component => Text(component, "bom-ref")!)], components, dependencies);

        string Known(JsonNode? reference) => Text(reference) is { } text && known.Contains(Prefixed(file, text))
            ? Prefixed(file, text)
            : throw new ReleaseException($"Its dependencies name {Display(reference)}, which is none of its components.");
    }

    // npm before 11.1 lists a package once for each directory it is installed in, always with the same reference.
    private static void Merge(JsonObject first, JsonObject component)
    {
        if (!(Text(first, "purl") is null ? Identity.Concat(Names) : Identity).All(field => JsonNode.DeepEquals(first[field], component[field])))
        {
            throw new ReleaseException($"Two of its components have the bom-ref {Display(component["bom-ref"])}.");
        }

        if (IsPrivate(first) != IsPrivate(component))
        {
            throw new ReleaseException($"It lists {Display(component["bom-ref"])} both as a private package and as a public one. Rename the private package.");
        }

        // npm names a package that is installed under an alias after the alias.
        if (!HasNameOfPackageUrl(first) && HasNameOfPackageUrl(component))
        {
            foreach (var name in Names)
            {
                first.Remove(name);
            }
        }

        // A package that is required in one place is required, and one without a scope is.
        string[] scopes = [Text(first, "scope") ?? "required", Text(component, "scope") ?? "required"];
        if (scopes[0] != scopes[1] && Array.Find(["required", "optional"], scopes.Contains) is { } scope)
        {
            first["scope"] = scope;
        }

        foreach (var (name, value) in component)
        {
            if (first[name] is JsonArray values && value is JsonArray others)
            {
                foreach (var other in others.Where(other => !values.Any(item => JsonNode.DeepEquals(item, other))).ToList())
                {
                    values.Add(other?.DeepClone());
                }
            }
            else if (name != "scope" && !first.ContainsKey(name))
            {
                first[name] = value?.DeepClone();
            }
        }
    }

    private static bool HasAmbiguousPassword(JsonNode? node) => node switch
    {
        JsonArray items => items.Any(HasAmbiguousPassword),
        JsonObject fields => fields.Any(field => field.Key is not ("evidence" or "signature") && HasAmbiguousPassword(field.Value)),
        _ => Text(node) is { } text && UrlCredentials.IsAmbiguous(text),
    };

    // Names of fields are not cleaned, since those of CycloneDX are no URLs.
    private static bool HasPasswordInName(JsonNode? node) => node switch
    {
        JsonArray items => items.Any(HasPasswordInName),
        JsonObject fields => fields.Any(field => field.Key is not ("evidence" or "signature") && (UrlCredentials.IsAmbiguous(field.Key) || UrlCredentials.Remove(field.Key) != field.Key || HasPasswordInName(field.Value))),
        _ => false,
    };

    private static bool HasNameOfPackageUrl(JsonObject component)
    {
        var name = Text(component, "group") is { Length: > 0 } group ? $"{group}/{Text(component, "name")}" : Text(component, "name");
        return Uri.UnescapeDataString(Text(component, "purl") ?? string.Empty).Contains($"/{name}@", StringComparison.Ordinal);
    }

    // Makes the references in a component unique among all files, and removes what is not valid or true in the generated document.
    private static void Prepare(JsonNode? node, string file, HashSet<string> known)
    {
        if (node is JsonArray items)
        {
            foreach (var item in items)
            {
                Prepare(item, file, known);
            }
        }

        if (node is not JsonObject fields)
        {
            return;
        }

        // Evidence says where a scanner found the component, with paths of that machine. A signature signs the references that change here.
        fields.Remove("evidence");
        fields.Remove("signature");
        if (IsPrivate(fields))
        {
            fields.Remove("purl");
        }

        if (fields.ContainsKey("cryptoProperties"))
        {
            throw CryptographicAssets();
        }

        foreach (var (name, value) in fields.ToList())
        {
            // Version 1.6 allows an expression only alone.
            if (name == "licenses" && value is JsonArray { Count: > 1 } licenses && licenses.Any(license => (license as JsonObject)?["expression"] is not null))
            {
                throw new ReleaseException("It has a component with a license expression and other licenses. Join them in one expression.");
            }

            // The data of a machine learning model.
            if (name == "ref")
            {
                throw new ReleaseException($"It has a component that refers to {Display(value)}, and npr includes only references in dependencies.");
            }

            if (name != "bom-ref")
            {
                Prepare(value, file, known);
                continue;
            }

            if (Text(value) is not { Length: > 0 } reference)
            {
                throw new ReleaseException($"It has the bom-ref {Display(value)}, which must be text.");
            }

            if (!known.Add(Prefixed(file, reference)))
            {
                throw new ReleaseException($"Two of its components have the bom-ref {Display(value)}.");
            }

            fields[name] = Prefixed(file, reference);
        }
    }

    // npm refuses to publish such a package, so its package URL would mean another one in the registry. That of a Git dependency has the repository, so it is right.
    private static bool IsPrivate(JsonObject component) =>
        Text(component, "purl")?.Contains("vcs_url=", StringComparison.Ordinal) != true
        && component["properties"] is JsonArray properties
        && properties.OfType<JsonObject>().Any(property => Text(property, "name") == "cdx:npm:package:private" && Text(property, "value") == "true");

    // They refer to each other in many fields.
    private static ReleaseException CryptographicAssets() => new("It lists cryptographic assets, which npr does not include.");

    private static string Prefixed(string file, string reference) => $"{file}#{reference}";

    private static JsonArray List(JsonObject parent, string name) => parent[name] switch
    {
        null => [],
        JsonArray items => items,
        _ => throw new ReleaseException($"Its {name} are not a list."),
    };

    private static string Display(JsonNode? value) => value switch
    {
        null => "null",
        JsonObject => "an object",
        JsonArray => "a list",
        _ => value.ToJsonString(CycloneDxDocument.Compact),
    };

    private static string? Text(JsonObject parent, string name) => Text(parent[name]);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // What an error message can show before the file is checked for passwords.
    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){1,2}\z")]
    private static partial Regex VersionNumber();
}
