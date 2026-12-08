namespace NuGetPackageRelease.Tests;

public class RepositoryPathTests
{
    [Fact]
    public void ResolvesPathsInsideTheRoot()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("docs/CHANGELOG.md", "");
        Assert.Equal(Path.Combine(Path.GetFullPath(directory.Path), "docs", "CHANGELOG.md"), RepositoryPath.Resolve(directory.Path, "docs/CHANGELOG.md", "changelog"));
        Assert.Equal(Path.Combine(Path.GetFullPath(directory.Path), "missing.md"), RepositoryPath.Resolve(directory.Path, "docs/../missing.md", "changelog"));
    }

    [Theory]
    [InlineData("", "changelog must be a relative path inside the repository, not \"\".")]
    [InlineData("..", "changelog must stay inside the repository, not \"..\".")]
    [InlineData("../CHANGELOG.md", "changelog must stay inside the repository, not \"../CHANGELOG.md\".")]
    public void RejectsPathsOutsideTheRoot(string relative, string message)
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<ReleaseException>(() => RepositoryPath.Resolve(directory.Path, relative, "changelog"));
        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void RejectsAbsolutePaths()
    {
        using var directory = new TemporaryDirectory();
        var absolute = Path.Combine(directory.Path, "CHANGELOG.md");
        var exception = Assert.Throws<ReleaseException>(() => RepositoryPath.Resolve(directory.Path, absolute, "changelog"));
        Assert.Equal($"changelog must be a relative path inside the repository, not \"{absolute}\".", exception.Message);
    }

    [Fact]
    public void RejectsSymbolicLinks()
    {
        using var directory = new TemporaryDirectory();
        using var outside = new TemporaryDirectory();
        outside.Write("CHANGELOG.md", "");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(directory.Path, "docs"), outside.Path);
        }
        catch (IOException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Skip("This system does not allow creating symbolic links.");
        }

        var exception = Assert.Throws<ReleaseException>(() => RepositoryPath.Resolve(directory.Path, "docs/CHANGELOG.md", "changelog"));
        Assert.Equal("changelog must not pass through a symbolic link, but \"docs/CHANGELOG.md\" does.", exception.Message);
    }
}
