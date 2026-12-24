using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The formats and sizes of the SBOM, which are those that the attestation action of GitHub accepts.
/// </summary>
public sealed class SbomTests : IDisposable
{
    private readonly TemporaryDirectory directory = new();

    [Theory]
    [InlineData("""{"spdxVersion": "SPDX-2.3", "SPDXID": "SPDXRef-DOCUMENT"}""", "https://spdx.dev/Document/v2.3")]
    [InlineData("""{"spdxVersion": "SPDX-2.2", "SPDXID": "SPDXRef-DOCUMENT"}""", "https://spdx.dev/Document/v2.2")]
    [InlineData("""{"bomFormat": "CycloneDX", "specVersion": "1.6", "serialNumber": "urn:uuid:1"}""", "https://cyclonedx.org/bom")]
    public void KnowsThePredicateTypeOfEachFormat(string json, string type) =>
        Assert.Equal(type, Sbom.PredicateType(directory.Write("sbom.json", json)));

    [Theory]
    [InlineData("""{"spdxVersion": "SPDX-2.3"}""")]
    [InlineData("""{"spdxVersion": "SPDX-3.0", "SPDXID": "SPDXRef-DOCUMENT"}""")]
    [InlineData("""{"spdxVersion": "SPDX-2.3 ", "SPDXID": "SPDXRef-DOCUMENT"}""")]
    [InlineData("""{"spdxVersion": 2.3, "SPDXID": "SPDXRef-DOCUMENT"}""")]
    [InlineData("""{"bomFormat": "CycloneDX", "specVersion": "1.6"}""")]
    [InlineData("""{"bomFormat": "CycloneDX", "serialNumber": "urn:uuid:1"}""")]
    [InlineData("""{"bomFormat": "Other", "specVersion": "1.6", "serialNumber": "urn:uuid:1"}""")]
    [InlineData("""[{"spdxVersion": "SPDX-2.3", "SPDXID": "SPDXRef-DOCUMENT"}]""")]
    [InlineData("{}")]
    public void RejectsAnotherFormat(string json)
    {
        var error = Assert.Throws<ReleaseException>(() => Sbom.PredicateType(directory.Write("sbom.json", json)));

        Assert.Equal("The SBOM sbom.json must be SPDX 2 JSON with an SPDXID, or CycloneDX JSON with a serialNumber and a specVersion.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("SPDXVersion: SPDX-2.3")]
    [InlineData("""<bom xmlns="http://cyclonedx.org/schema/bom/1.6"/>""")]
    public void RejectsWhatIsNotJson(string contents)
    {
        var error = Assert.Throws<ReleaseException>(() => Sbom.PredicateType(directory.Write("sbom.json", contents)));

        Assert.StartsWith("The SBOM sbom.json is not valid JSON. ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAByteOrderMarkThatTheActionCannotRead()
    {
        var path = Path.Combine(directory.Path, "sbom.json");
        File.WriteAllText(path, """{"spdxVersion": "SPDX-2.3", "SPDXID": "SPDXRef-DOCUMENT"}""", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.StartsWith("The SBOM sbom.json is not valid JSON. ", Assert.Throws<ReleaseException>(() => Sbom.PredicateType(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TakesAtMost16MiB()
    {
        var path = Path.Combine(directory.Path, "sbom.json");
        File.WriteAllBytes(path, new byte[16 * 1024 * 1024]);
        Assert.Equal(Path.GetFullPath(path), Sbom.Find(directory.Path, "sbom.json"));

        File.WriteAllBytes(path, new byte[(16 * 1024 * 1024) + 1]);
        Assert.Equal("The SBOM sbom.json is larger than 16 MiB, the most that GitHub attests.", Assert.Throws<ReleaseException>(() => Sbom.Find(directory.Path, "sbom.json")).Message);
    }

    [Fact]
    public void NeedsARegularFile()
    {
        const string Message = "The SBOM sbom.json is not a file. \"package-command\" or another build command must write it.";
        Assert.Equal(Message, Assert.Throws<ReleaseException>(() => Sbom.Find(directory.Path, "sbom.json")).Message);

        Directory.CreateDirectory(Path.Combine(directory.Path, "sbom.json"));
        Assert.Equal(Message, Assert.Throws<ReleaseException>(() => Sbom.Find(directory.Path, "sbom.json")).Message);
    }

    [Fact]
    public void RejectsASymbolicLink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to create symbolic links.");
        directory.Write("other.json", "{}");
        File.CreateSymbolicLink(Path.Combine(directory.Path, "sbom.json"), Path.Combine(directory.Path, "other.json"));

        Assert.Equal("sbom must not pass through a symbolic link, but \"sbom.json\" does.", Assert.Throws<ReleaseException>(() => Sbom.Find(directory.Path, "sbom.json")).Message);
    }

    [Theory]
    [InlineData("""{"a": {"x": 1, "y": [true, null, "s"]}, "b": 2}""", """{"b":2,"a":{"y":[true,null,"s"],"x":1}}""", true)]
    [InlineData("""{"a": 10.0, "b": 0.76762634487247094, "c": 1e2, "d": -0.0}""", """{"a":10,"b":0.767626344872471,"c":100,"d":0}""", true)]
    [InlineData("""{"a": "<b> \/ é"}""", """{"a":"<b> / é"}""", true)]
    [InlineData("""{"a": 1, "a": 2}""", """{"a":2}""", true)]
    [InlineData("""{"a": [1, 2]}""", """{"a":[2,1]}""", false)]
    [InlineData("""{"a": [1]}""", """{"a":[1,2]}""", false)]
    [InlineData("""{"a": 1}""", """{"a":1,"b":null}""", false)]
    [InlineData("""{"a": 1, "b": null}""", """{"a":1,"c":null}""", false)]
    [InlineData("""{"a": 1}""", """{"a":2}""", false)]
    [InlineData("""{"a": 1}""", """{"a":"1"}""", false)]
    [InlineData("""{"a": true}""", """{"a":false}""", false)]
    [InlineData("""{"a": "x"}""", """{"a":"X"}""", false)]
    public void ComparesTheValuesOfTheSignedSbom(string sbom, string signed, bool same) =>
        Assert.Equal(same, IsAttested(sbom, ReleaseFixture.Attestations(signed)));

    [Fact]
    public void NeedsOneAttestationOfTheSbom()
    {
        Assert.True(IsAttested("{}", ReleaseFixture.Attestations("""{"a":1}""", "{}")));
        Assert.False(IsAttested("{}", "[]"));
        Assert.False(IsAttested("{}", """[null, {}, {"verificationResult": 1}, {"verificationResult": {"statement": {}}}]"""));
    }

    [Theory]
    [InlineData("", "gh did not return the attestations of widget.nupkg as JSON. ")]
    [InlineData("[", "gh did not return the attestations of widget.nupkg as JSON. ")]
    [InlineData("{}", "gh returned no list of the attestations of widget.nupkg.")]
    [InlineData("""[{"verificationResult":{"statement":{"predicate":{"a":"\ud800"}}}}]""", "The SBOM sbom.json or the one signed for widget.nupkg has text that is not valid Unicode.")]
    public void NamesTheFileWhenTheAttestationsCannotBeRead(string verified, string message) =>
        Assert.StartsWith(message, Assert.Throws<ReleaseException>(() => IsAttested("""{"a": "b"}""", verified)).Message, StringComparison.Ordinal);

    // The deepest SBOM that a release accepts.
    [Fact]
    public void ComparesADeepSbom()
    {
        var deep = $"{new string('[', 1000)}{new string(']', 1000)}";

        Assert.True(IsAttested(deep, ReleaseFixture.Attestations(deep)));
    }

    public void Dispose() => directory.Dispose();

    private bool IsAttested(string sbom, string verified) => Sbom.IsAttested(directory.Write("sbom.json", sbom), verified, "widget.nupkg");
}
