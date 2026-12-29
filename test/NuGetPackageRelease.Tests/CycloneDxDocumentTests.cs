using System.Text;
using System.Text.Json.Nodes;

namespace NuGetPackageRelease.Tests;

public sealed class CycloneDxDocumentTests
{
    [Fact]
    public void ReplacesAReferencedProjectWithItsReleasedPackage()
    {
        // The first package references the second as a project, and also uses an earlier release of itself from a source.
        var first = Read("A", ["B", "Inner"], [("B@1.0.0", "B", "1.0.0"), ("pkg:nuget/Inner@1.0.0", "Inner", "1.0.0"), ("pkg:nuget/A@0.9.0", "A", "0.9.0")], ("pkg:nuget/A@1.0.0", ["pkg:nuget/Inner@1.0.0", "B@1.0.0", "pkg:nuget/A@0.9.0", "pkg:nuget/Missing@1.0.0"]));
        var second = Read("B", [], [("pkg:nuget/c@1.0.0", "c", "1.0.0")], ("pkg:nuget/B@1.0.0", ["pkg:nuget/c@1.0.0"]));

        var sbom = JsonNode.Parse(CycloneDxDocument.Merge([first, second], [], [], DateTimeOffset.UnixEpoch))!;

        Assert.Equal("A", (string)sbom["metadata"]!["component"]!["name"]!);
        Assert.Equal("1970-01-01T00:00:00Z", (string)sbom["metadata"]!["timestamp"]!);
        Assert.Equal(["Inner@1.0.0", "pkg:nuget/A@0.9.0", "pkg:nuget/B@1.0.0", "pkg:nuget/c@1.0.0"], sbom["components"]!.AsArray().Select(component => (string)component!["bom-ref"]!));

        // A project that is not released is in no source, so it has no package URL.
        Assert.Equal([null, "pkg:nuget/A@0.9.0", "pkg:nuget/B@1.0.0", "pkg:nuget/c@1.0.0"], sbom["components"]!.AsArray().Select(component => (string?)component!["purl"]));
        Assert.Equal(
            ["Inner@1.0.0:", "pkg:nuget/A@0.9.0:", "pkg:nuget/A@1.0.0:Inner@1.0.0,pkg:nuget/A@0.9.0,pkg:nuget/B@1.0.0", "pkg:nuget/B@1.0.0:pkg:nuget/c@1.0.0", "pkg:nuget/c@1.0.0:"],
            sbom["dependencies"]!.AsArray().Select(entry => $"{entry!["ref"]}:{string.Join(',', entry["dependsOn"]?.AsArray().Select(target => (string)target!) ?? [])}"));
    }

    [Fact]
    public void AddsRuntimesToTheirPackageOnly()
    {
        var first = Read("A", [], [], ("pkg:nuget/A@1.0.0", []));
        var second = Read("B", [], [("pkg:nuget/c@1.0.0", "c", "1.0.0")], ("pkg:nuget/B@1.0.0", ["pkg:nuget/c@1.0.0"]));
        second.AddRuntimes([("Microsoft.NETCore.App.Runtime.linux-x64", "10.0.1")]);

        var sbom = JsonNode.Parse(CycloneDxDocument.Merge([first, second], [], [], DateTimeOffset.UnixEpoch))!;

        const string Reference = "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@10.0.1";
        var runtime = sbom["components"]!.AsArray().Single(component => (string)component!["bom-ref"]! == Reference)!;
        Assert.Equal(("framework", "Microsoft.NETCore.App.Runtime.linux-x64", "10.0.1", Reference), ((string)runtime["type"]!, (string)runtime["name"]!, (string)runtime["version"]!, (string)runtime["purl"]!));
        Assert.Equal(
            ["pkg:nuget/A@1.0.0:", $"pkg:nuget/B@1.0.0:{Reference},pkg:nuget/c@1.0.0", $"{Reference}:", "pkg:nuget/c@1.0.0:"],
            sbom["dependencies"]!.AsArray().Select(entry => $"{entry!["ref"]}:{string.Join(',', entry["dependsOn"]?.AsArray().Select(target => (string)target!) ?? [])}"));
    }

    [Fact]
    public void DoesNotDependOnTheOrderOfTheGeneratedDocument()
    {
        (string, string, string) b = ("pkg:nuget/b@1.0.0", "b", "1.0.0");
        (string, string, string) c = ("pkg:nuget/c@1.0.0", "c", "1.0.0");

        var one = CycloneDxDocument.Merge([Read("A", [], [b, c], ("pkg:nuget/A@1.0.0", [b.Item1, c.Item1]))], [], [], DateTimeOffset.UnixEpoch);
        var two = CycloneDxDocument.Merge([Read("A", [], [c, b], ("pkg:nuget/A@1.0.0", [c.Item1, b.Item1]))], [], [], DateTimeOffset.UnixEpoch);

        Assert.Equal(one, two);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","metadata":{"component":{"name":"B","version":"1.0.0","bom-ref":"b"}}}""")]
    [InlineData("""{"bomFormat":"CycloneDX","specVersion":"1.6","metadata":{"component":{"name":"A","version":"1.0.0","bom-ref":"a"}},"components":[{"name":"b"}]}""")]
    public void RefusesAnotherDocument(string json) =>
        Assert.Equal(
            "The generated SBOM of A is not a CycloneDX document of version 1.0.0, so nothing is published.",
            Assert.Throws<ReleaseException>(() => CycloneDxDocument.Read(Encoding.UTF8.GetBytes(json), "A", "1.0.0", new HashSet<string>())).Message);

    private static CycloneDxDocument Read(string id, string[] projects, (string Reference, string Name, string Version)[] components, (string Reference, string[] Targets) dependencies)
    {
        var json = new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.7",
            ["metadata"] = new JsonObject { ["component"] = new JsonObject { ["bom-ref"] = $"pkg:nuget/{id}@1.0.0", ["name"] = id, ["version"] = "1.0.0", ["purl"] = $"pkg:nuget/{id}@1.0.0" } },
            ["components"] = new JsonArray([.. components.Select(component => new JsonObject { ["bom-ref"] = component.Reference, ["name"] = component.Name, ["version"] = component.Version, ["purl"] = $"pkg:nuget/{component.Name}@{component.Version}" })]),
            ["dependencies"] = new JsonArray(new JsonObject { ["ref"] = dependencies.Reference, ["dependsOn"] = new JsonArray([.. dependencies.Targets.Select(target => JsonValue.Create(target))]) }),
        };
        return CycloneDxDocument.Read(Encoding.UTF8.GetBytes(json.ToJsonString()), id, "1.0.0", projects.ToHashSet());
    }
}
