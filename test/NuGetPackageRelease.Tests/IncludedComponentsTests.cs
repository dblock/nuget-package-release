using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

public sealed class IncludedComponentsTests : IDisposable
{
    // What npm sbom writes, with a private registry, and with fields that not every tool writes.
    private const string Portal = """
        {
          "$schema": "http://cyclonedx.org/schema/bom-1.5.schema.json",
          "bomFormat": "CycloneDX",
          "specVersion": "1.5",
          "serialNumber": "urn:uuid:487cd0ca-8122-459b-839d-e78c136eefe7",
          "version": 1,
          "metadata": {
            "timestamp": "2026-12-25T10:54:32.004Z",
            "tools": [{ "vendor": "npm", "name": "cli", "version": "11.0.0" }],
            "component": { "bom-ref": "portal@1.0.0", "type": "library", "name": "portal", "version": "1.0.0" }
          },
          "components": [
            {
              "bom-ref": "ms@2.1.3",
              "type": "library",
              "name": "ms",
              "version": "2.1.3",
              "scope": "optional",
              "purl": "pkg:npm/ms@2.1.3",
              "externalReferences": [
                { "type": "distribution", "url": "https://user:secret@npm.example.com/ms-2.1.3.tgz" },
                { "type": "vcs", "url": "file:///home/builder/ms" }
              ],
              "evidence": { "occurrences": [{ "location": "/home/builder/ms" }] },
              "signature": { "algorithm": "ES256", "value": "c2lnbmVk" },
              "components": [{ "bom-ref": "inner", "type": "file", "name": "index.js" }]
            }
          ],
          "dependencies": [
            { "ref": "portal@1.0.0", "dependsOn": ["ms@2.1.3"] },
            { "ref": "ms@2.1.3", "dependsOn": ["inner"] }
          ]
        }
        """;

    private readonly TemporaryDirectory repository = new();

    [Fact]
    public void AddsTheComponentsAndDependenciesOfFiles()
    {
        const string Linked = """
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.6",
              "components": [
                { "type": "library", "name": "musl", "version": "1.2.5" },
                { "type": "library", "name": "zlib", "version": "1.3.1", "bom-ref": "ms@2.1.3" }
              ]
            }
            """;
        var linked = Read(Linked, "linked.cdx.json");
        var bytes = Merge(Read(Portal), linked);
        var sbom = JsonNode.Parse(bytes)!;

        Assert.Equal("1.7", (string?)sbom["specVersion"]);
        Assert.Equal(JsonNode.Parse(Merge())!["metadata"]!.ToJsonString(), sbom["metadata"]!.ToJsonString());

        // The same reference in two files names two components.
        var components = sbom["components"]!.AsArray().ToDictionary(component => (string)component!["bom-ref"]!, component => component!);
        Assert.Equal(["linked.cdx.json#/components/0", "linked.cdx.json#ms@2.1.3", "portal.cdx.json#ms@2.1.3", "portal.cdx.json#portal@1.0.0"], components.Keys);
        AssertJson(
            """
            {
              "bom-ref": "portal.cdx.json#ms@2.1.3",
              "type": "library",
              "name": "ms",
              "version": "2.1.3",
              "scope": "optional",
              "purl": "pkg:npm/ms@2.1.3",
              "externalReferences": [{ "type": "distribution", "url": "https://npm.example.com/ms-2.1.3.tgz" }],
              "components": [{ "bom-ref": "portal.cdx.json#inner", "type": "file", "name": "index.js" }]
            }
            """,
            components["portal.cdx.json#ms@2.1.3"]);

        // The release depends on the component that a file describes, or on all of them.
        Assert.Equal(["linked.cdx.json#/components/0", "linked.cdx.json#ms@2.1.3", "portal.cdx.json#portal@1.0.0"], DependsOn(sbom, "pkg:nuget/A@1.0.0"));
        Assert.Equal(["portal.cdx.json#ms@2.1.3"], DependsOn(sbom, "portal.cdx.json#portal@1.0.0"));
        Assert.Equal(["portal.cdx.json#inner"], DependsOn(sbom, "portal.cdx.json#ms@2.1.3"));
        Assert.Empty(DependsOn(sbom, "linked.cdx.json#ms@2.1.3"));

        // Another run of the tool gives the same SBOM.
        var again = Changed(document =>
        {
            document["serialNumber"] = "urn:uuid:00000000-0000-4000-8000-000000000000";
            document["metadata"]!["timestamp"] = "2027-01-01T00:00:00.000Z";
            document["annotations"] = JsonNode.Parse("""[{ "subjects": ["portal@1.0.0"], "timestamp": "2027-01-01T00:00:00.000Z", "text": "Written on Friday." }]""");
        });
        Assert.Equal(bytes, Merge(Read(again), linked));
    }

    [Fact]
    public void GivesNoPackageUrlToAPrivateNpmPackage()
    {
        static JsonNode Package(string name, string purl, string marked) => new JsonObject
        {
            ["bom-ref"] = $"{name}@1.0.0",
            ["type"] = "library",
            ["name"] = name,
            ["version"] = "1.0.0",
            ["purl"] = purl,
            ["properties"] = new JsonArray(
                new JsonObject { ["name"] = "cdx:npm:package:path", ["value"] = name },
                new JsonObject { ["name"] = "cdx:npm:package:private", ["value"] = marked }),
        };
        var document = Changed(document =>
        {
            document["metadata"]!["component"] = Package("portal", "pkg:npm/portal@1.0.0", "true");
            document["components"] = new JsonArray(
                Package("workspace", "pkg:npm/workspace@1.0.0", "true"),
                Package("public", "pkg:npm/public@1.0.0", "false"),
                Package("tool", "pkg:npm/tool@1.0.0?vcs_url=git%2Bssh%3A%2F%2Fgit%40example.com%2Ftool.git", "true"));
            document["dependencies"] = new JsonArray();
        });

        Assert.Equal(
            [
                ("portal.cdx.json#portal@1.0.0", null),
                ("portal.cdx.json#workspace@1.0.0", null),
                ("portal.cdx.json#public@1.0.0", "pkg:npm/public@1.0.0"),
                ("portal.cdx.json#tool@1.0.0", "pkg:npm/tool@1.0.0?vcs_url=git%2Bssh%3A%2F%2Fexample.com%2Ftool.git"),
            ],
            Read(document).Components.Select(component => ((string)component["bom-ref"]!, (string?)component["purl"])));

        // npm before 11.1 lists a private package beside the one of the registry with the same name and version.
        document["components"]!.AsArray().Add(Package("workspace", "pkg:npm/workspace@1.0.0", "false"));
        Assert.Equal("It lists \"workspace@1.0.0\" both as a private package and as a public one. Rename the private package.", Refuses(document));
    }

    [Fact]
    public void ListsCopiesOfAPackageOnce()
    {
        // npm 10 lists each directory that the package is installed in.
        static string Copy(string directory, string scope) =>
            $$"""{ "bom-ref": "ms@2.0.0", "type": "library", "name": "ms", "version": "2.0.0", {{scope}} "purl": "pkg:npm/ms@2.0.0", "properties": [{ "name": "path", "value": "{{directory}}" }] }""";
        var document = JsonNode.Parse($$"""
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.5",
              "components": [
                {{Copy("a/ms", "\"scope\": \"optional\",")}},
                {{Copy("b/ms", "\"author\": \"Example\",")}},
                {{Copy("a/ms", "\"scope\": \"excluded\",")}},
                { "bom-ref": "a", "type": "library", "name": "a" },
                { "bom-ref": "b", "type": "library", "name": "b" }
              ],
              "dependencies": [{ "ref": "ms@2.0.0", "dependsOn": ["a"] }, { "ref": "ms@2.0.0", "dependsOn": ["b"] }]
            }
            """)!;

        var contents = Read(document);

        Assert.Equal(3, contents.Components.Count);
        AssertJson("""{ "bom-ref": "portal.cdx.json#ms@2.0.0", "type": "library", "name": "ms", "version": "2.0.0", "scope": "required", "purl": "pkg:npm/ms@2.0.0", "properties": [{ "name": "path", "value": "a/ms" }, { "name": "path", "value": "b/ms" }], "author": "Example" }""", contents.Components[0]);
        Assert.Equal(["portal.cdx.json#a", "portal.cdx.json#b"], contents.Dependencies["portal.cdx.json#ms@2.0.0"].Order(StringComparer.Ordinal));

        // Another package cannot have the same reference.
        document["components"]![1]!["version"] = "2.1.3";
        Assert.Equal("Two of its components have the bom-ref \"ms@2.0.0\".", Refuses(document));
    }

    [Theory]
    [InlineData("string-width", "string-width-cjs", "pkg:npm/string-width@4.2.3")]
    [InlineData("string-width-cjs", "string-width", "pkg:npm/string-width@4.2.3")]
    [InlineData("width", "@example/string-width", "pkg:npm/%40example/string-width@4.2.3")]
    public void ListsAnAliasedCopyUnderTheNameOfThePackage(string first, string second, string purl)
    {
        // npm before 11.1 writes the alias as the name, with the reference and package URL of the package.
        string Copy(string name) => $$"""{ "bom-ref": "string-width@4.2.3", "type": "library", "name": "{{name}}", "version": "4.2.3", "purl": "{{purl}}" }""";

        var component = Assert.Single(Read($$"""{ "bomFormat": "CycloneDX", "specVersion": "1.5", "components": [{{Copy(first)}}, {{Copy(second)}}] }""").Components);

        Assert.Equal(purl.Contains("%40", StringComparison.Ordinal) ? "@example/string-width" : "string-width", (string?)component["name"]);
        Assert.Equal(purl, (string?)component["purl"]);
    }

    [Fact]
    public void ReadsAFileWithAByteOrderMark() =>
        Assert.Equal(2, IncludedComponents.Read("portal.cdx.json", [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Portal)]).Components.Count);

    [Fact]
    public void RemovesCredentialsEverywhere()
    {
        const string Url = "pkg:generic/a@1?download_url=https://example.com/a&vcs_url=git%2Bhttps%3A%2F%2Fuser%3Asecret%40example.com%2Fb&repository_url=https://user:secret@example.com";
        const string Clean = "pkg:generic/a@1?download_url=https://example.com/a&vcs_url=git%2Bhttps%3A%2F%2Fexample.com%2Fb&repository_url=https://example.com";
        var contents = Read($$"""
            {
              "bomFormat": "CycloneDX",
              "specVersion": "1.6",
              "components": [
                {
                  "bom-ref": "{{Url}}",
                  "type": "library",
                  "name": "a",
                  "purl": "{{Url}}",
                  "description": "From https://user:se&cret@example.com/a and https://example.com/@scope/b, by me@example.com",
                  "supplier": { "url": ["https://user:secret@example.com/", "//user:secret@example.com/b", "file:///home/builder/a"] },
                  "properties": [{ "name": "resolved", "value": "https://user:p%40secret@example.com/a.tgz" }]
                },
                { "bom-ref": "signing-key=1", "type": "library", "name": "b" }
              ],
              "dependencies": [{ "ref": "{{Url}}", "dependsOn": ["signing-key=1"] }]
            }
            """);

        AssertJson(
            $$"""
            {
              "bom-ref": "portal.cdx.json#{{Clean}}",
              "type": "library",
              "name": "a",
              "purl": "{{Clean}}",
              "description": "From https://example.com/a and https://example.com/@scope/b, by me@example.com",
              "supplier": { "url": ["https://example.com/", "//example.com/b"] },
              "properties": [{ "name": "resolved", "value": "https://example.com/a.tgz" }]
            }
            """,
            contents.Components[0]);

        // A reference with the name of the file in front is not a URL with a secret in its fragment.
        Assert.Equal(["portal.cdx.json#signing-key=1"], DependsOn(JsonNode.Parse(Merge(contents))!, $"portal.cdx.json#{Clean}"));
    }

    [Theory]
    [InlineData("components/0/description", "From https://user:secret/word@example.com/a.")]
    [InlineData("components/0/purl", "pkg:npm/ms@2.1.3?download_url=https%3A%2F%2Fuser%3Asecret%2Fword%40example.com%2Fa")]
    [InlineData("components/0/externalReferences/0/url", "https://user:secret?word@example.com/a")]
    [InlineData("metadata/component/name", "https://user:secret#word@example.com/a")]
    [InlineData("dependencies/0/ref", "https://user:secret/word@example.com/a")]
    public void RefusesAPasswordWithoutAClearEndAndDoesNotShowIt(string path, string url) =>
        Assert.Equal(
            "It has a URL that can have a password or token that npr cannot remove. Remove it, or percent-encode each '/', '?', '#', '&', '@', space, and quote in it.",
            Refuses(Changed(document => Set(document, path, url))));

    [Theory]
    [InlineData("[]", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is null.")]
    [InlineData("null", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is null.")]
    [InlineData("""{"spdxVersion":"SPDX-2.3"}""", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is null.")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6"}""", "It lists no components.")]
    public void RefusesAnotherDocument(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Read(json)).Message);

    [Theory]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","ghp_secret":true}""", "It has an unknown field, and npr includes only components and their dependencies.")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","https://user:secret@example.com":true}""", "It has an unknown field, and npr includes only components and their dependencies.")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"a","https://user:secret@example.com":true}]}""", "It has a field whose name is a URL with a password.")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"a","properties":[{"https://user:secret/word@example.com":true}]}]}""", "It has a field whose name is a URL with a password.")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"https://user:secret@example.com":1,"https://user:secret@example.com":2}]}""", "It is not valid JSON. It has invalid text, or an object has two fields with the same name.")]
    [InlineData("""{"bomFormat":"CycloneDX","https://user:secret@example.com":1,"https://user:secret@example.com":2}""", "It is not valid JSON. It has invalid text, or an object has two fields with the same name.")]
    [InlineData("{\"bomFormat\":\n thttps://user:secret@example.com}", "It is not valid JSON. The error is in line 2.")]
    public void DoesNotShowAPasswordInAnError(string json, string message) =>
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Read(json)).ToString().Split("ReleaseException: ")[1].Split('\n')[0].TrimEnd('\r'));

    [Fact]
    public void StopsForAFileThatTakesTooLong()
    {
        var url = "://" + new string(':', 40000);
        var file = JsonSerializer.SerializeToUtf8Bytes(new { bomFormat = "CycloneDX", specVersion = "1.6", components = Enumerable.Repeat(new { type = "library", name = "a", description = url }, 200) });

        Assert.Equal(
            "It takes longer than 0.1 seconds to search for passwords in URLs.",
            Assert.Throws<ReleaseException>(() => IncludedComponents.Read("a.cdx.json", file, TimeSpan.FromMilliseconds(100))).Message);
    }

    [Theory]
    [InlineData("portal")]
    [InlineData("")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","components":[{"type":"library","name":"a","name":"b"}]}""")]
    public void RefusesInvalidJson(string json) =>
        Assert.StartsWith("It is not valid JSON. ", Assert.Throws<ReleaseException>(() => Read(json)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("specVersion", "\"1.7\"", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is \"1.7\".")]
    [InlineData("specVersion", "\"https://user:secret@example.com\"", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is not a version.")]
    [InlineData("specVersion", "[\"https://user:secret@example.com\"]", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is not a version.")]
    [InlineData("components/0/bom-ref", "{\"https://user:secret@example.com\": 1}", "It has a field whose name is a URL with a password.")]
    [InlineData("components/0/bom-ref", "{\"a\": 1}", "It has the bom-ref an object, which must be text.")]
    [InlineData("specVersion", "\"1.3\"", "It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is \"1.3\".")]
    [InlineData("services", "[{\"name\": \"api\"}]", "It has services, and npr includes only components and their dependencies.")]
    [InlineData("vulnerabilities", "[{\"id\": \"CVE-1\"}]", "It has vulnerabilities, and npr includes only components and their dependencies.")]
    [InlineData("compositions", "[{\"aggregate\": \"incomplete\"}]", "It has compositions, and npr includes only components and their dependencies.")]
    [InlineData("components", "{}", "Its components are not a list.")]
    [InlineData("components/0", "\"ms\"", "It has a component without a type or name.")]
    [InlineData("components/0/name", "\"\"", "It has a component without a type or name.")]
    [InlineData("metadata/component/type", "null", "It has a component without a type or name.")]
    [InlineData("components/0/bom-ref", "\"portal@1.0.0\"", "Two of its components have the bom-ref \"portal@1.0.0\".")]
    [InlineData("components/0/components/0/bom-ref", "\"ms@2.1.3\"", "Two of its components have the bom-ref \"ms@2.1.3\".")]
    [InlineData("components/0/bom-ref", "5", "It has the bom-ref 5, which must be text.")]
    [InlineData("components/0/bom-ref", "\"\"", "It has the bom-ref \"\", which must be text.")]
    [InlineData("components/0/cryptoProperties", "{\"assetType\": \"algorithm\"}", "It lists cryptographic assets, which npr does not include.")]
    [InlineData("components/0/licenses", "[{\"license\": {\"id\": \"MIT\"}}, {\"expression\": \"Apache-2.0\"}]", "It has a component with a license expression and other licenses. Join them in one expression.")]
    [InlineData("components/0/modelCard", "{\"modelParameters\": {\"datasets\": [{\"ref\": \"data\"}]}}", "It has a component that refers to \"data\", and npr includes only references in dependencies.")]
    [InlineData("dependencies/0/ref", "\"other\"", "Its dependencies name \"other\", which is none of its components.")]
    [InlineData("dependencies/0", "5", "Its dependencies name null, which is none of its components.")]
    [InlineData("dependencies/0/dependsOn/0", "\"other\"", "Its dependencies name \"other\", which is none of its components.")]
    [InlineData("dependencies/0/dependsOn", "\"ms\"", "Its dependsOn are not a list.")]
    [InlineData("dependencies/0/provides", "[\"ms@2.1.3\"]", "It lists cryptographic assets, which npr does not include.")]
    public void RefusesAFileThatItCannotIncludeInFull(string path, string value, string message) =>
        Assert.Equal(message, Refuses(Changed(document => Set(document, path, JsonNode.Parse(value)))));

    [Fact]
    public void AcceptsEmptyFieldsThatItDoesNotKnow()
    {
        var document = Changed(document =>
        {
            document["vulnerabilities"] = new JsonArray();
            document["declarations"] = new JsonObject();
            document["services"] = null;
        });

        Assert.Equal(2, Read(document).Components.Count);
    }

    [Fact]
    public void SelectsFilesByNameAndGlob()
    {
        repository.Write("[id]/a.cdx.json", Portal);
        repository.Write("out/b.cdx.json", Portal);
        repository.Write("out/deep/c.cdx.json", Portal);
        repository.Write("out/other.json", "{}");

        Assert.Equal(["a.cdx.json", "b.cdx.json", "c.cdx.json"], Of("out/**/*.cdx.json", "[id]/a.cdx.json", "out/b.cdx.json"));
    }

    [Fact]
    public void RefusesFilesThatItCannotSelect()
    {
        repository.Write("out/a.cdx.json", Portal);
        repository.Write("out/deep/a.cdx.json", Portal);
        repository.Write("out/a b.json", Portal);
        repository.Write("out/bad.json", "{}");
        repository.Write("out/large.json", new string(' ', Sbom.MaximumSize + 1));

        Assert.Equal("The include pattern \"out/none.cdx.json\" matches no file.", Fails("out/none.cdx.json"));
        Assert.Equal("The include pattern \"none/*.cdx.json\" matches no file.", Fails("none/*.cdx.json"));
        Assert.Equal("The included files out/a.cdx.json and out/deep/a.cdx.json have the same name a.cdx.json. Rename one.", Fails("out/**/a.cdx.json"));
        Assert.Equal("The included file out/a b.json needs a name of letters, digits, '.', '_', and '-' that does not start or end with '.'.", Fails("out/a b.json"));
        Assert.Equal("Including out/bad.json in the generated SBOM failed. It must be CycloneDX JSON of a version from 1.4 to 1.6, and its specVersion is null.", Fails("out/bad.json"));
        Assert.Equal("Including out/large.json in the generated SBOM failed. It is larger than 16 MiB.", Fails("out/large.json"));
        Assert.StartsWith("include must ", Fails("../a.cdx.json/*"), StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesSymbolicLinks()
    {
        var file = repository.Write("out/a.cdx.json", Portal);
        try
        {
            File.CreateSymbolicLink(Path.Combine(repository.Path, "out", "link.cdx.json"), file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }

        Assert.Equal("The include pattern \"out/*.cdx.json\" matches the symbolic link out/link.cdx.json. It must match regular files.", Fails("out/*.cdx.json"));
    }

    public void Dispose() => repository.Dispose();

    private static JsonNode Changed(Action<JsonNode> change)
    {
        var document = JsonNode.Parse(Portal)!;
        change(document);
        return document;
    }

    private static void Set(JsonNode document, string path, JsonNode? value)
    {
        var names = path.Split('/');
        var parent = names[..^1].Aggregate(document, (node, name) => int.TryParse(name, out var index) ? node[index]! : node[name]!);
        if (int.TryParse(names[^1], out var last))
        {
            parent[last] = value;
        }
        else
        {
            parent[names[^1]] = value;
        }
    }

    private static IncludedComponents Read(string json, string file = "portal.cdx.json") => IncludedComponents.Read(file, Encoding.UTF8.GetBytes(json));

    private static IncludedComponents Read(JsonNode document) => Read(document.ToJsonString());

    private static string Refuses(JsonNode document) => Assert.Throws<ReleaseException>(() => Read(document)).Message;

    private static byte[] Merge(params IncludedComponents[] included)
    {
        const string Package = """{"bomFormat":"CycloneDX","specVersion":"1.7","metadata":{"component":{"bom-ref":"pkg:nuget/A@1.0.0","name":"A","version":"1.0.0"}}}""";
        return CycloneDxDocument.Merge([CycloneDxDocument.Read(Encoding.UTF8.GetBytes(Package), "A", "1.0.0", new HashSet<string>())], [], included, DateTimeOffset.UnixEpoch);
    }

    private static IEnumerable<string> DependsOn(JsonNode sbom, string reference) =>
        (sbom["dependencies"]!.AsArray().Single(entry => (string)entry!["ref"]! == reference)!["dependsOn"] as JsonArray ?? []).Select(target => (string)target!);

    private static void AssertJson(string expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());

    private IEnumerable<string> Of(params string[] patterns) => IncludedComponents.Of(repository.Path, patterns).Select(file => file.File);

    private string Fails(string pattern) => Assert.Throws<ReleaseException>(() => Of(pattern)).Message;
}
