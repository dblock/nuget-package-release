namespace NuGetPackageRelease.Tests;

public sealed class PackageContentsTests : IDisposable
{
    private const string SelfContained = """{ "runtimeOptions": { "includedFrameworks": [{ "name": "Microsoft.NETCore.App", "version": "10.0.1" }, { "name": "Microsoft.AspNetCore.App", "version": "10.0.1" }] } }""";
    private const string NeedsRuntime = """{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App", "version": "10.0.1" } } }""";
    private const string Unknown = "Cannot generate the SBOM, because npr cannot tell which .NET runtime Example.1.0.0.nupkg contains: ";
    private const string Advice = " Set \"sbom\" to the path of an SBOM that the project builds.";

    private readonly TemporaryDirectory directory = new();

    [Fact]
    public void ReadsTheRuntimesOfEveryPlatform()
    {
        var contents = Read(new()
        {
            ["tools/net10.0/win-x64/DotnetToolSettings.xml"] = Settings("Example.exe", "executable"),
            ["tools/net10.0/win-x64/Example.runtimeconfig.json"] = SelfContained,
            ["tools/net10.0/win-x64/Example.deps.json"] = Dependencies("win-x64"),
            ["tools/net10.0/win-x64/System.Private.CoreLib.dll"] = string.Empty,
            ["tools/net10.0/linux-x64/DotnetToolSettings.xml"] = Settings("Example", "executable"),
            ["tools/net10.0/linux-x64/Example.runtimeconfig.json"] = SelfContained,
            ["tools/net10.0/linux-x64/Example.deps.json"] = Dependencies("linux-x64"),
        });

        Assert.Equal(
            [
                ("Microsoft.AspNetCore.App.Runtime.linux-x64", "10.0.1"), ("Microsoft.AspNetCore.App.Runtime.win-x64", "10.0.1"),
                ("Microsoft.NETCore.App.Runtime.linux-x64", "10.0.1"), ("Microsoft.NETCore.App.Runtime.win-x64", "10.0.1"),
            ],
            contents.Runtimes);
    }

    [Fact]
    public void ReadsNoRuntimeOfAProgramThatNeedsAnInstalledOne()
    {
        var contents = Read(new()
        {
            ["tools/net10.0/any/DotnetToolSettings.xml"] = Settings("Example.dll", "dotnet"),
            ["tools/net10.0/linux-x64/DotnetToolSettings.xml"] = Settings("Example", "executable"),
            ["tools/net10.0/linux-x64/Example.runtimeconfig.json"] = NeedsRuntime,
            ["lib/net10.0/Example.dll"] = string.Empty,
        });

        Assert.Empty(contents.Runtimes);
    }

    [Fact]
    public void ReadsTheDependenciesOfEveryFramework()
    {
        var contents = Read([], "    <dependencies>\n      <group targetFramework=\"net10.0\">\n        <dependency id=\"A\" version=\"1.0.0\" />\n      </group>\n      <group targetFramework=\"net8.0\">\n        <dependency id=\"B\" version=\"1.0.0\" />\n      </group>\n    </dependencies>\n");

        Assert.Equal(["A", "B"], contents.Dependencies.Order(StringComparer.Ordinal));
        Assert.Contains("a", contents.Dependencies);
    }

    [Fact]
    public void RefusesASelfContainedProgramThatDoesNotNameItsRuntime()
    {
        const string Message = Unknown + "tools/any/linux-x64/Example.runtimeconfig.json is the configuration of a self-contained program, but no .deps.json file next to it names the runtime." + Advice;
        var files = new Dictionary<string, string> { ["tools/any/linux-x64/Example.runtimeconfig.json"] = SelfContained };
        Assert.Equal(Message, Fails(files));

        // One of the two runtimes is missing.
        files["tools/any/linux-x64/Example.deps.json"] = """{ "libraries": { "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.1": { "type": "runtimepack" } } }""";
        Assert.Equal(Message, Fails(files));
    }

    [Fact]
    public void RefusesARuntimeWithoutAVersion() =>
        Assert.Equal(
            "Cannot generate the SBOM, because npr cannot read which .NET runtime Example.1.0.0.nupkg contains. The library runtimepack.Example of tools/any/linux-x64/Example.deps.json has no version.",
            Fails(new()
            {
                ["tools/any/linux-x64/Example.runtimeconfig.json"] = SelfContained,
                ["tools/any/linux-x64/Example.deps.json"] = """{ "libraries": { "runtimepack.Example": { "type": "runtimepack" } } }""",
            }));

    [Fact]
    public void RefusesARuntimeWithoutAConfiguration() =>
        Assert.Equal(
            Unknown + "content/app/System.Private.CoreLib.dll is part of a runtime, but no .runtimeconfig.json file next to it describes a self-contained program." + Advice,
            Fails(new() { ["content/app/System.Private.CoreLib.dll"] = string.Empty, ["content/app/Example.runtimeconfig.json"] = NeedsRuntime }));

    [Theory]
    [InlineData("Example", "linux-x64")]
    [InlineData("Example.exe", "win-x64")]
    public void RefusesANativeOrSingleFileTool(string program, string platform) =>
        Assert.Equal(
            Unknown + $"tools/any/{platform}/{program} is a program without a .runtimeconfig.json file, as with PublishAot or PublishSingleFile." + Advice,
            Fails(new() { [$"tools/any/{platform}/DotnetToolSettings.xml"] = Settings(program, "executable"), [$"tools/any/{platform}/{program}"] = string.Empty }));

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{}")]
    [InlineData("""{ "runtimeOptions": { "includedFrameworks": 1 } }""")]
    public void RefusesAnUnreadableConfiguration(string json) =>
        Assert.StartsWith("Cannot generate the SBOM, because npr cannot read which .NET runtime Example.1.0.0.nupkg contains. ", Fails(new() { ["tools/any/linux-x64/Example.runtimeconfig.json"] = json }), StringComparison.Ordinal);

    public void Dispose() => directory.Dispose();

    private static string Settings(string program, string runner) => $"<DotNetCliTool Version=\"2\">\n  <Commands>\n    <Command Name=\"example\" EntryPoint=\"{program}\" Runner=\"{runner}\" />\n  </Commands>\n</DotNetCliTool>\n";

    private static string Dependencies(string platform) =>
        $$"""{ "libraries": { "Example/1.0.0": { "type": "project" }, "runtimepack.Microsoft.NETCore.App.Runtime.{{platform}}/10.0.1": { "type": "runtimepack" }, "runtimepack.Microsoft.AspNetCore.App.Runtime.{{platform}}/10.0.1": { "type": "runtimepack" } } }""";

    private string Fails(Dictionary<string, string> files) => Assert.Throws<ReleaseException>(() => Read(files)).Message;

    private PackageContents Read(Dictionary<string, string> files, string? metadata = null)
    {
        File.Delete(Path.Combine(directory.Path, "Example.1.0.0.nupkg"));
        return PackageContents.Read(PackageFile.Read(PackageFixture.WritePackage(directory.Path, "Example.1.0.0.nupkg", "Example", "1.0.0", metadata, files)));
    }
}
