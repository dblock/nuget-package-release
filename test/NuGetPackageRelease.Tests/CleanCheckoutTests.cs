namespace NuGetPackageRelease.Tests;

/// <summary>
/// The check that validation leaves the checkout clean.
/// </summary>
public sealed class CleanCheckoutTests : IDisposable
{
    private const string Intro = "Validation left changes in the checkout, which the release would commit.";

    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void NamesTheIgnoreLinesForValidationOutput()
    {
        // git init writes a directory on every platform, without a shell.
        var config = new Configuration { Validation = [["git", "init", "--quiet", "TestResults/run"], ["git", "init", "--quiet", "scratch"], ["git", "init", "--quiet", "my output"]] };

        var error = fixture.Fails(ReleaseMode.Prepare, config);

        Assert.Equal($"{Intro} When validation generates the new files, add these lines to .gitignore:\n  /my output/\n  /scratch/\n  TestResults/", error.Message);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Equal(fixture.Git.Git.RemoteBranch("origin", "master"), fixture.Git.Git.Commit("HEAD"));
    }

    [Fact]
    public void ReportsChangedTrackedFiles()
    {
        var config = new Configuration { Validation = [["git", "mv", "CHANGELOG.md", "CHANGES.md"], ["git", "init", "--quiet", "Widget/obj/x"], ["git", "init", "--quiet", "Widget/TestResults/x"]] };

        var error = fixture.Fails(ReleaseMode.Prepare, config);

        Assert.Equal($"{Intro} When validation generates the new files, add these lines to .gitignore:\n  TestResults/\nIt also changed tracked files. Make validation leave them unchanged:\n  RM CHANGES.md\n   D CHANGELOG.md", error.Message);
    }

    [Fact]
    public void ReportsOnlyChangedTrackedFiles()
    {
        var error = fixture.Fails(ReleaseMode.Prepare, new Configuration { Validation = [["git", "rm", "--quiet", "--cached", "CHANGELOG.md"], ["git", "config", "--file", "README.md", "a.b", "c"]] });

        Assert.Equal($"{Intro} When validation generates the new files, add these lines to .gitignore:\n  /CHANGELOG.md\nIt also changed tracked files. Make validation leave them unchanged:\n  D  CHANGELOG.md\n   M README.md", error.Message);
    }

    [Fact]
    public void ReportsAChangedTrackedFile()
    {
        var error = fixture.Fails(ReleaseMode.Prepare, new Configuration { Validation = [["git", "config", "--file", "README.md", "a.b", "c"]] });

        Assert.Equal($"{Intro} It changed tracked files. Make validation leave them unchanged:\n   M README.md", error.Message);
    }

    [Fact]
    public void AcceptsIgnoredOutput()
    {
        var result = fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [["git", "init", "--quiet", "Widget/bin/x"]] });

        Assert.Equal("v1.2.3", result.Tag);
    }

    [Fact]
    public void ChecksTheCheckoutOnARerun()
    {
        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [] });

        // The development commit adds every file too, so a rerun on the release commit checks the checkout.
        var error = fixture.Fails(config: new Configuration { Validation = [["git", "init", "--quiet", "scratch"]] });

        Assert.StartsWith(Intro, error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Feed.Packages);
    }

    [Fact]
    public void FoldsPathsIntoOneLinePerDirectory() =>
        Assert.Equal(["/a\\[1]/", "/notes/", "/tools/bin", "/x\\*.txt\\ ", "bin/", "node_modules/"], CleanCheckout.IgnoreLines(["src/App/bin/", "bin/", "node_modules/a/b.js", "x*.txt ", "notes/", "tools/bin", "a[1]/"]));

    public void Dispose() => fixture.Dispose();
}
