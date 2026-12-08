using System.IO.Compression;

namespace NuGetPackageRelease.Tests;

public sealed class PackingTests(PackageFixture fixture) : IClassFixture<PackageFixture>
{
    private static readonly ReleaseVersion Version = ReleaseVersion.Parse("1.2.3");

    [Fact]
    public void PacksEveryProjectWithSymbols()
    {
        Assert.Equal(["Example.Tool", "Example.Widget"], fixture.Packages.Packages.Select(package => package.Id));
        Assert.Equal(["Example.Widget"], fixture.Packages.Symbols.Select(package => package.Id));
        Assert.Equal(["Example.Tool.1.2.3.nupkg", "Example.Widget.1.2.3.nupkg", "Example.Widget.1.2.3.snupkg"], fixture.Packages.All.Select(package => package.FileName));
        Assert.All(fixture.Packages.All, package => Assert.Equal("1.2.3", package.Version));
    }

    [Fact]
    public void ReadsPackageTypes()
    {
        var tool = fixture.Packages.Packages[0];
        var widget = fixture.Packages.Packages[1];
        var symbols = fixture.Packages.Symbols[0];
        Assert.True(tool.IsTool);
        Assert.False(tool.IsLibrary);
        Assert.Equal(["DotnetTool"], tool.PackageTypes);
        Assert.True(widget.IsLibrary);
        Assert.False(widget.IsSymbols);
        Assert.True(symbols.IsSymbols);
        Assert.Equal(["SymbolsPackage"], symbols.PackageTypes);
    }

    [Fact]
    public void DigestsIgnoreTheSignatureButNotTheContents()
    {
        var widget = fixture.Packages.Packages[1];
        var signed = Copy(widget.Path, "signed");
        using (var archive = ZipFile.Open(signed, ZipArchiveMode.Update))
        {
            using var stream = archive.CreateEntry(PackageFile.SignatureEntry).Open();
            stream.Write([1, 2, 3]);
        }

        var changed = Copy(widget.Path, "changed");
        using (var archive = ZipFile.Open(changed, ZipArchiveMode.Update))
        {
            using var stream = archive.CreateEntry("extra.txt").Open();
            stream.Write([1]);
        }

        Assert.Equal(widget.ContentDigest, PackageFile.Read(signed).ContentDigest);
        Assert.NotEqual(widget.ContentDigest, PackageFile.Read(changed).ContentDigest);
        Assert.NotEqual(widget.ContentDigest, fixture.Packages.Packages[0].ContentDigest);
        Assert.Matches("^[0-9a-f]{64}$", widget.ContentDigest);
    }

    [Fact]
    public void RequiresAnEmptyOutputDirectory()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("old.nupkg", "old");
        var error = Assert.Throws<ReleaseException>(() => new Packer(fixture.Runner).Pack(fixture.Repository, ["dotnet", "pack"], Version, directory.Path));
        Assert.Equal($"The package directory {directory.Path} must be empty before packing.", error.Message);
    }

    [Fact]
    public void ReportsAFailedPack()
    {
        using var directory = new TemporaryDirectory();
        var output = Path.Combine(directory.Path, "packages");
        var error = Assert.Throws<ReleaseException>(() => new Packer(fixture.Runner).Pack(fixture.Repository, ["dotnet", "pack", "Missing.csproj"], Version, output));
        Assert.StartsWith($"{ProcessRunner.Display(["dotnet", "pack", "Missing.csproj", "--output", output])} failed with exit code 1.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAPackThatProducesNothing()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("nuget.config", "<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        directory.Write("Internal.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>{fixture.Framework}</TargetFramework>\n    <IsPackable>false</IsPackable>\n  </PropertyGroup>\n</Project>\n");
        var output = Path.Combine(directory.Path, "packages");
        var error = Assert.Throws<ReleaseException>(() => new Packer(fixture.Runner).Pack(directory.Path, ["dotnet", "pack"], Version, output));
        Assert.Equal($"Packing produced no .nupkg files in {output}. Check the pack command, and that the projects are packable.", error.Message);
    }

    [Fact]
    public void RejectsAnotherVersion()
    {
        using var directory = new TemporaryDirectory();
        PackageFixture.WritePackage(directory.Path, "Example.1.2.4.nupkg", "Example", "1.2.4");
        var error = Assert.Throws<ReleaseException>(() => Packer.Read(directory.Path, Version));
        Assert.Equal("Example.1.2.4.nupkg has version 1.2.4, not the release version 1.2.3.", error.Message);
    }

    [Fact]
    public void RejectsDuplicateIds()
    {
        using var directory = new TemporaryDirectory();
        PackageFixture.WritePackage(directory.Path, "a.nupkg", "Example", "1.2.3");
        PackageFixture.WritePackage(directory.Path, "b.nupkg", "example", "1.2.3");
        var error = Assert.Throws<ReleaseException>(() => Packer.Read(directory.Path, Version));
        Assert.Equal("More than one package has the ID Example: a.nupkg, b.nupkg.", error.Message);
    }

    [Fact]
    public void RejectsSymbolsWithoutAPackage()
    {
        using var directory = new TemporaryDirectory();
        PackageFixture.WritePackage(directory.Path, "Example.1.2.3.nupkg", "Example", "1.2.3");
        PackageFixture.WritePackage(directory.Path, "Other.1.2.3.snupkg", "Other", "1.2.3");
        var error = Assert.Throws<ReleaseException>(() => Packer.Read(directory.Path, Version));
        Assert.Equal("Other.1.2.3.snupkg is a symbol package without a matching .nupkg.", error.Message);
    }

    [Fact]
    public void IgnoresOtherFiles()
    {
        using var directory = new TemporaryDirectory();
        PackageFixture.WritePackage(directory.Path, "Example.1.2.3.nupkg", "Example", "1.2.3");
        directory.Write("notes.txt", "Notes.");
        Assert.Equal(["Example"], Packer.Read(directory.Path, Version).All.Select(package => package.Id));
    }

    [Fact]
    public void RejectsAFileThatIsNotAZip()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Write("Example.nupkg", "not a zip");
        var error = Assert.Throws<ReleaseException>(() => PackageFile.Read(path));
        Assert.StartsWith("Example.nupkg is not a valid package: ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAPackageWithoutOneNuspec()
    {
        using var directory = new TemporaryDirectory();
        var none = Path.Combine(directory.Path, "none.nupkg");
        using (ZipFile.Open(none, ZipArchiveMode.Create))
        {
        }

        var two = PackageFixture.WritePackage(directory.Path, "two.nupkg", "Example", "1.2.3", entries: new Dictionary<string, string> { ["Other.nuspec"] = "<package />" });
        Assert.Equal("none.nupkg must have exactly one .nuspec file at its root, but has 0.", Assert.Throws<ReleaseException>(() => PackageFile.Read(none)).Message);
        Assert.Equal("two.nupkg must have exactly one .nuspec file at its root, but has 2.", Assert.Throws<ReleaseException>(() => PackageFile.Read(two)).Message);
    }

    [Fact]
    public void RejectsAnInvalidNuspec()
    {
        using var directory = new TemporaryDirectory();
        var broken = Path.Combine(directory.Path, "broken.nupkg");
        using (var archive = ZipFile.Open(broken, ZipArchiveMode.Create))
        {
            using var stream = archive.CreateEntry("broken.nuspec").Open();
            stream.Write("<package>"u8);
        }

        var empty = Path.Combine(directory.Path, "empty.nupkg");
        using (var archive = ZipFile.Open(empty, ZipArchiveMode.Create))
        {
            using var stream = archive.CreateEntry("empty.nuspec").Open();
            stream.Write("<package><metadata><id>Example</id></metadata></package>"u8);
        }

        Assert.StartsWith("broken.nupkg is not a valid package: ", Assert.Throws<ReleaseException>(() => PackageFile.Read(broken)).Message, StringComparison.Ordinal);
        var bare = Path.Combine(directory.Path, "bare.nupkg");
        using (var archive = ZipFile.Open(bare, ZipArchiveMode.Create))
        {
            using var stream = archive.CreateEntry("bare.nuspec").Open();
            stream.Write("<package />"u8);
        }

        Assert.Equal("The nuspec in empty.nupkg has no package ID or version.", Assert.Throws<ReleaseException>(() => PackageFile.Read(empty)).Message);
        Assert.Equal("The nuspec in bare.nupkg has no package ID or version.", Assert.Throws<ReleaseException>(() => PackageFile.Read(bare)).Message);
    }

    [Fact]
    public void IgnoresPackageTypesWithoutNames()
    {
        using var directory = new TemporaryDirectory();
        var path = PackageFixture.WritePackage(directory.Path, "Example.1.2.3.nupkg", "Example", "1.2.3", "    <packageTypes>\n      <packageType />\n    </packageTypes>\n");
        var package = PackageFile.Read(path);
        Assert.Empty(package.PackageTypes);
        Assert.True(package.IsLibrary);
    }

    [Fact]
    public void VerifiesLibrariesAndToolsInAConsumer()
    {
        using var directory = new TemporaryDirectory();
        var report = new PackageConsumer(fixture.Runner).Verify(fixture.Packages, [], Path.Combine(directory.Path, "consumer"));
        Assert.Equal(["Example.Widget", "Example.Tool"], report.Verified);
        Assert.Empty(report.Skipped);
        Assert.True(File.Exists(Path.Combine(directory.Path, "consumer", "tool", ".config", "dotnet-tools.json")));
        Assert.Contains("example.tool", File.ReadAllText(Path.Combine(directory.Path, "consumer", "tool", ".config", "dotnet-tools.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void SkipsOtherPackageTypes()
    {
        using var directory = new TemporaryDirectory();
        var feed = Path.Combine(directory.Path, "packed");
        PackageFixture.WritePackage(feed, "Example.Templates.1.2.3.nupkg", "Example.Templates", "1.2.3", "    <packageTypes>\n      <packageType name=\"Template\" />\n    </packageTypes>\n");
        var report = new PackageConsumer(fixture.Runner).Verify(Packer.Read(feed, Version), [], Path.Combine(directory.Path, "consumer"));
        Assert.Empty(report.Verified);
        Assert.Equal(["Example.Templates"], report.Skipped);
    }

    [Fact]
    public void ReportsALibraryThatDoesNotRestore()
    {
        using var directory = new TemporaryDirectory();
        var feed = Path.Combine(directory.Path, "packed");
        PackageFixture.WritePackage(feed, "Example.1.2.3.nupkg", "Example", "1.2.3", "    <dependencies>\n      <dependency id=\"Example.Missing\" version=\"1.0.0\" />\n    </dependencies>\n");
        var error = Assert.Throws<ReleaseException>(() => new PackageConsumer(fixture.Runner).Verify(Packer.Read(feed, Version), [], Path.Combine(directory.Path, "consumer")));
        Assert.StartsWith("dotnet build --configuration Release failed with exit code 1.", error.Message, StringComparison.Ordinal);
        Assert.Contains("Example.Missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAToolThatDoesNotInstall()
    {
        using var directory = new TemporaryDirectory();
        var feed = Path.Combine(directory.Path, "packed");
        PackageFixture.WritePackage(feed, "Example.Tool.1.2.3.nupkg", "Example.Tool", "1.2.3", "    <packageTypes>\n      <packageType name=\"DotnetTool\" />\n    </packageTypes>\n");
        var error = Assert.Throws<ReleaseException>(() => new PackageConsumer(fixture.Runner).Verify(Packer.Read(feed, Version), [], Path.Combine(directory.Path, "consumer")));
        Assert.StartsWith("dotnet tool install Example.Tool --version 1.2.3 failed with exit code 1.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresAnEmptyConsumerDirectory()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("old.txt", "old");
        var error = Assert.Throws<ReleaseException>(() => new PackageConsumer(fixture.Runner).Verify(fixture.Packages, [], directory.Path));
        Assert.Equal($"The consumer directory {directory.Path} must be empty.", error.Message);
    }

    [Fact]
    public void ListsNuGetOrgAsTheDefaultSource()
    {
        Assert.Equal(["https://api.nuget.org/v3/index.json"], PackageConsumer.NuGetOrg);
    }

    private string Copy(string path, string name)
    {
        var copy = Path.Combine(fixture.Temporary, $"{name}-{Guid.NewGuid():N}.nupkg");
        File.Copy(path, copy);
        return copy;
    }
}
