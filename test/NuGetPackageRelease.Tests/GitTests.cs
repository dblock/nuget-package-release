namespace NuGetPackageRelease.Tests;

public class GitTests
{
    [Fact]
    public void OpensTheRootFromASubdirectory()
    {
        using var fixture = new GitFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Path, "src"));
        Assert.Equal(Path.GetFullPath(fixture.Git.Root), Git.Open(Path.Combine(fixture.Path, "src"), fixture.Runner).Root);
        Assert.Equal(fixture.Git.Root, Git.Open(fixture.Path).Root);
    }

    [Fact]
    public void RejectsADirectoryOutsideARepository()
    {
        using var directory = new TemporaryDirectory();
        var exception = Assert.Throws<ReleaseException>(() => Git.Open(directory.Path, new ProcessRunner(new Dictionary<string, string?> { ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(directory.Path) })));
        Assert.Equal($"{directory.Path} is not inside a Git repository.", exception.Message);
    }

    [Fact]
    public void RequiresACleanWorkTree()
    {
        using var fixture = new GitFixture();
        fixture.Git.RequireClean();
        fixture.Write("README.md", "# Changed\n");
        fixture.Write("NEW.md", "New.\n");
        Assert.Equal([" M README.md", "?? NEW.md"], fixture.Git.Status());
        var exception = Assert.Throws<ReleaseException>(fixture.Git.RequireClean);
        Assert.Equal("The work tree has uncommitted changes. Commit or remove them before releasing:\n M README.md\n?? NEW.md", exception.Message);
    }

    [Fact]
    public void ReadsBranchesAndCommits()
    {
        using var fixture = new GitFixture();
        var head = fixture.Git.Commit("HEAD")!;
        Assert.Equal(40, head.Length);
        Assert.Equal("master", fixture.Git.CurrentBranch());
        Assert.Null(fixture.Git.Commit("missing"));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), fixture.Git.CommitTime("HEAD"));

        fixture.Write("CHANGELOG.md", "# Changelog\n");
        var next = fixture.Git.CommitFiles("Add a changelog.", ["CHANGELOG.md"]);
        Assert.True(fixture.Git.IsAncestor(head, next));
        Assert.False(fixture.Git.IsAncestor(next, head));

        fixture.Run("checkout", "--quiet", "--detach", head);
        Assert.Null(fixture.Git.CurrentBranch());
    }

    [Fact]
    public void ReadsRemoteBranchesTagsAndTheDefaultBranch()
    {
        using var fixture = new GitFixture();
        var head = fixture.Git.Commit("HEAD")!;
        Assert.Equal(head, fixture.Git.RemoteBranch("origin", "master"));
        Assert.Null(fixture.Git.RemoteBranch("origin", "missing"));
        Assert.Null(fixture.Git.RemoteTag("origin", "v0.1.0"));
        Assert.Equal("master", fixture.Git.RemoteDefaultBranch("origin"));

        fixture.Git.Tag("v0.1.0", "Release 0.1.0.");
        fixture.Run("tag", "lightweight");
        fixture.Run("push", "--quiet", "origin", "v0.1.0", "lightweight");
        Assert.Equal(head, fixture.Git.RemoteTag("origin", "v0.1.0"));
        Assert.Equal(head, fixture.Git.RemoteTag("origin", "lightweight"));
        Assert.Equal(head, fixture.Git.LocalTag("v0.1.0"));
        Assert.Null(fixture.Git.LocalTag("v9.9.9"));
        Assert.Equal("Release 0.1.0.", fixture.Run("tag", "--list", "--format=%(contents:subject) %(taggername)", "v0.1.0").Replace(" Example", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsNoDefaultBranchForAnEmptyRemote()
    {
        using var fixture = new GitFixture();
        var empty = Path.Combine(fixture.Temporary, "empty.git");
        fixture.Runner.Check(["git", "init", "--quiet", "--bare", empty], fixture.Temporary);
        fixture.Run("remote", "add", "empty", empty);
        Assert.Null(fixture.Git.RemoteDefaultBranch("empty"));
    }

    [Fact]
    public void FetchesARemoteBranch()
    {
        using var fixture = new GitFixture();
        var other = fixture.PushElsewhere();
        Assert.Null(fixture.Git.Commit(other));
        fixture.Git.Fetch("origin", "master");
        Assert.Equal(other, fixture.Git.Commit("FETCH_HEAD"));
    }

    [Fact]
    public void CommitsAndBundlesARelease()
    {
        using var fixture = new GitFixture();
        fixture.Write("CHANGELOG.md", "# Changelog\n");
        var commit = fixture.Git.CommitFiles("Preparing for release, 0.1.0.", ["CHANGELOG.md"]);
        Assert.Equal("Preparing for release, 0.1.0.|Example <example@example.com>", fixture.Run("log", "-1", "--format=%s|%an <%ae>"));
        fixture.Git.Tag("v0.1.0", "Release 0.1.0.");

        var bundle = Path.Combine(fixture.Temporary, "release.bundle");
        fixture.Git.Bundle(bundle, "master", "v0.1.0");
        var heads = fixture.Run("bundle", "list-heads", bundle);
        Assert.Contains($"{commit} refs/heads/master", heads, StringComparison.Ordinal);
        Assert.Contains("refs/tags/v0.1.0", heads, StringComparison.Ordinal);
    }

    [Fact]
    public void PushesABranchAndTagTogether()
    {
        using var fixture = new GitFixture();
        fixture.Write("CHANGELOG.md", "# Changelog\n");
        var commit = fixture.Git.CommitFiles("Preparing for release, 0.1.0.", ["CHANGELOG.md"]);
        fixture.Git.Tag("v0.1.0", "Release 0.1.0.");
        fixture.Git.PushAtomic("origin", "master", "v0.1.0");
        Assert.Equal(commit, fixture.Git.RemoteBranch("origin", "master"));
        Assert.Equal(commit, fixture.Git.RemoteTag("origin", "v0.1.0"));
    }

    [Fact]
    public void PushesNeitherWhenTheBranchMoved()
    {
        using var fixture = new GitFixture();
        var other = fixture.PushElsewhere();
        fixture.Write("CHANGELOG.md", "# Changelog\n");
        fixture.Git.CommitFiles("Preparing for release, 0.1.0.", ["CHANGELOG.md"]);
        fixture.Git.Tag("v0.1.0", "Release 0.1.0.");

        var exception = Assert.Throws<ReleaseException>(() => fixture.Git.PushAtomic("origin", "master", "v0.1.0"));
        Assert.StartsWith("Pushing to origin was rejected, and the remote did not change.\n", exception.Message, StringComparison.Ordinal);
        Assert.Equal(other, fixture.Git.RemoteBranch("origin", "master"));
        Assert.Null(fixture.Git.RemoteTag("origin", "v0.1.0"));
    }

    [Fact]
    public void PushesNeitherWhenTheTagExists()
    {
        using var fixture = new GitFixture();
        var head = fixture.Git.Commit("HEAD")!;
        fixture.Git.Tag("v0.1.0", "Release 0.1.0.");
        fixture.Git.PushAtomic("origin", "master", "v0.1.0");
        fixture.Run("tag", "--delete", "v0.1.0");

        fixture.Write("CHANGELOG.md", "# Changelog\n");
        fixture.Git.CommitFiles("Preparing for release, 0.1.0.", ["CHANGELOG.md"]);
        fixture.Git.Tag("v0.1.0", "Release 0.1.0 again.");
        Assert.Throws<ReleaseException>(() => fixture.Git.PushAtomic("origin", "master", "v0.1.0"));
        Assert.Equal(head, fixture.Git.RemoteBranch("origin", "master"));
        Assert.Equal(head, fixture.Git.RemoteTag("origin", "v0.1.0"));
    }

    [Fact]
    public void RejectsABranchPushWhenTheBranchMoved()
    {
        using var fixture = new GitFixture();
        fixture.PushElsewhere();
        fixture.Write("CHANGELOG.md", "# Changelog\n");
        fixture.Git.CommitFiles("Preparing for next development iteration, 0.1.1.", ["CHANGELOG.md"]);
        var exception = Assert.Throws<ReleaseException>(() => fixture.Git.Push("origin", "master"));
        Assert.StartsWith("Pushing to origin was rejected, and the remote did not change.\n", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UsesGitConfigurationWithoutAnIdentity()
    {
        using var fixture = new GitFixture();
        fixture.Run("config", "user.name", "Configured");
        fixture.Run("config", "user.email", "configured@example.com");
        var git = Git.Open(fixture.Path, fixture.Runner);
        fixture.Write("CHANGELOG.md", "# Changelog\n");
        git.CommitFiles("Add a changelog.", ["CHANGELOG.md"]);
        Assert.Equal("Configured <configured@example.com>", fixture.Run("log", "-1", "--format=%an <%ae>"));
    }

    [Fact]
    public void HasTheActionsIdentity() =>
        Assert.Equal(("github-actions[bot]", "41898282+github-actions[bot]@users.noreply.github.com"), Git.ActionsIdentity);
}
