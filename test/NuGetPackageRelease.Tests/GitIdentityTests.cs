namespace NuGetPackageRelease.Tests;

public sealed class GitIdentityTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    public void Dispose() => fixture.Dispose();

    private string Release(string settings, string command = "release")
    {
        fixture.Commit("npr.json", $$"""{ "validation": [], "destinations": ["nuget"]{{settings}} }""");
        var (code, _, error) = fixture.Cli(command, "--artifact-directory", Path.Combine(fixture.Git.Temporary, "kept"));
        Assert.True(code == 0, error);
        // The author and committer of the release commit, and the tagger of its tag.
        return fixture.Git.Run("log", "-1", "--format=%an <%ae> %cn <%ce>", "v1.2.3") + "\n" + fixture.Git.Run("tag", "--list", "v1.2.3", "--format=%(taggername) %(taggeremail)");
    }

    private static string Identity(string name, string email) => $"{name} <{email}> {name} <{email}>\n{name} <{email}>";

    [Fact]
    public void UsesTheActionsBotInAWorkflow()
    {
        fixture.Environment["GITHUB_ACTIONS"] = "true";

        Assert.Equal(Identity("github-actions[bot]", "41898282+github-actions[bot]@users.noreply.github.com"), Release(string.Empty, "prepare"));
    }

    [Fact]
    public void UsesTheConfiguredIdentity() =>
        Assert.Equal(Identity("Release Bot", "bot@example.com"), Release(""", "git-user-name": "Release Bot", "git-user-email": "bot@example.com" """));

    [Fact]
    public void PrefersTheInputsToTheConfiguration()
    {
        fixture.Environment["NPR_GIT_USER_NAME"] = "Input Bot";
        fixture.Environment["NPR_GIT_USER_EMAIL"] = string.Empty;

        Assert.Equal(Identity("Input Bot", "bot@example.com"), Release(""", "git-user-name": "Release Bot", "git-user-email": "bot@example.com" """));
    }

    [Fact]
    public void TakesTheOtherHalfFromGitOutsideAWorkflow() =>
        Assert.Equal(Identity("Release Bot", GitFixture.Identity.Email), Release(""", "git-user-name": "Release Bot" """));

    [Theory]
    [InlineData("\"git-user-name\": \" \"")]
    [InlineData("\"git-user-email\": \"a@example.com\\nb\"")]
    public void RefusesAnUnusableSetting(string setting)
    {
        var error = Assert.Throws<ReleaseException>(() => Configuration.Parse($"{{ {setting} }}"));

        Assert.Contains("git-user-", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAnUnusableInput()
    {
        fixture.Environment["NPR_GIT_USER_NAME"] = "a\nb";

        var (code, _, error) = fixture.Cli("release");

        Assert.NotEqual(0, code);
        Assert.Contains("NPR_GIT_USER_NAME must be a Git identity", error, StringComparison.Ordinal);
    }
}
