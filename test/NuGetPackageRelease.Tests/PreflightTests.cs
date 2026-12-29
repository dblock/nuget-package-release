using System.Text.Json;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// Preflights, which check what a release needs without changing anything.
/// </summary>
public sealed class PreflightTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void ChecksEverythingWithoutChangingAnything()
    {
        var head = fixture.Git.Git.Commit("HEAD");

        var result = Preflight(credentials: () => "Checked the credentials.");

        Assert.Equal(ReleaseFixture.Version, result.Version);
        Assert.Equal("v1.2.3", result.Tag);
        Assert.Equal("master", result.Branch);
        Assert.Equal(
            [
                "master is clean and at the tip of origin/master, and v1.2.3 is not taken.",
                "The changelog has notes for 1.2.3.",
                "origin would accept pushing master and v1.2.3.",
                "Checked the credentials.",
                "No ruleset of example/widget blocks pushing master or creating v1.2.3.",
            ],
            result.Checks);
        Assert.Equal(head, fixture.Git.Git.Commit("HEAD"));
        Assert.Equal(head, fixture.Git.Git.RemoteBranch("origin", "master"));
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
        Assert.Empty(fixture.Git.Git.Status());
        Assert.Empty(fixture.Feed.Requests);
        Assert.Equal(["GET rules/branches/master", "GET rulesets", "GET branches/master"], fixture.GitHub.Requests);
        Assert.False(Directory.Exists(fixture.Artifacts));
    }

    [Fact]
    public void ReportsEveryProblem()
    {
        fixture.Write("CHANGELOG.md", "# Changelog\n\n## 1.2.2 (2026/01/02)\n\n- Initial release.\n");
        fixture.Git.Run("commit", "--quiet", "--all", "-m", "Release nothing.");
        fixture.Git.Git.Push("origin", "master");
        fixture.Git.Run("config", "remote.origin.pushurl", Path.Combine(fixture.Git.Temporary, "missing.git"));
        fixture.GitHub.AddRuleset("Protect master", "branch", ["~DEFAULT_BRANCH"], "pull_request", "deletion", "required_status_checks");

        var error = Assert.Throws<ReleaseException>(() => Preflight(credentials: () => throw new ReleaseException("No credentials.")));

        var lines = error.Message.Split('\n');
        Assert.Equal("The preflight found 4 problems:", lines[0]);
        Assert.Contains("The changelog has no \"## 1.2.3 (Next)\" section.", lines);
        Assert.Contains("origin would reject pushing master and v1.2.3. The release needs to push both, which takes push access, such as the contents: write permission in GitHub Actions.", lines);
        Assert.Contains("No credentials.", lines);
        Assert.Contains("The ruleset \"Protect master\" of the branch master requires pull_request, required_status_checks. A pull request satisfies the rules of master: set \"branch-updates\" to \"pull-request\", grant pull-requests: write to the release job, and turn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General. A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.", lines);
        Assert.Contains("master is clean and at the tip of origin/master, and v1.2.3 is not taken.", fixture.Progress);
    }

    [Fact]
    public void AllowsRulesThatTheTokenCanBypass()
    {
        fixture.GitHub.AddRuleset("Protect master", "branch", ["refs/heads/master"], "pull_request").CurrentUserCanBypass = "always";
        fixture.GitHub.AddRuleset("Releases", "tag", ["refs/tags/v*"], "creation").CurrentUserCanBypass = "exempt";

        var result = Preflight();

        Assert.Contains("No ruleset of example/widget blocks pushing master or creating v1.2.3.", result.Checks);
    }

    [Fact]
    public void FindsTagRulesThatBlockTheReleaseTag()
    {
        fixture.GitHub.AddRuleset("Immutable releases", "tag", ["refs/tags/v*"], "creation", "deletion");
        fixture.GitHub.AddRuleset("Other tags", "tag", ["refs/tags/release-*"], "creation");
        fixture.GitHub.AddRuleset("Excluded", "tag", ["~ALL"], "required_signatures").Exclude = ["refs/tags/v1.*"];
        fixture.GitHub.AddRuleset("Evaluated", "tag", ["~ALL"], "creation").Enforcement = "evaluate";
        fixture.GitHub.AddRuleset("Unreadable", "tag", ["refs/tags/{v*"], "creation");

        var error = Assert.Throws<ReleaseException>(() => Preflight());

        Assert.Equal("The preflight found a problem:\nThe ruleset \"Immutable releases\" of the tag v1.2.3 restricts creation.", error.Message);
    }

    [Fact]
    public void BlocksRulesThatTheTokenCanBypassOnlyWithPullRequests()
    {
        fixture.GitHub.AddRuleset("Default branch", "branch", ["~DEFAULT_BRANCH"], "pull_request", "update").CurrentUserCanBypass = "pull_requests_only";
        fixture.GitHub.AddRuleset("Everything but releases", "branch", ["~ALL"], "required_signatures").Exclude = ["~ALL"];

        var error = Assert.Throws<ReleaseException>(() => Preflight());

        Assert.Equal("The preflight found a problem:\nThe ruleset \"Default branch\" of the branch master requires pull_request, update. A release pull request does not satisfy update either. A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.", error.Message);
    }

    [Fact]
    public void AdvisesOnceForAllRulesetsOfTheBranch()
    {
        fixture.GitHub.AddRuleset("Reviews", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.AddRuleset("Signatures", "branch", ["~DEFAULT_BRANCH"], "required_signatures");

        var error = Assert.Throws<ReleaseException>(() => Preflight());

        Assert.Equal("The preflight found 2 problems:\nThe ruleset \"Reviews\" of the branch master requires pull_request.\nThe ruleset \"Signatures\" of the branch master requires required_signatures. A release pull request does not satisfy required_signatures either. A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.", error.Message);
    }

    [Fact]
    public void NamesTheRuleThatRefusesTheBranchOfAPullRequest()
    {
        fixture.GitHub.AddRuleset("Reviews", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.AddRuleset("Branches", "branch", ["refs/heads/release/*"], "creation");

        var error = Assert.Throws<ReleaseException>(() => Preflight());

        Assert.EndsWith("requires pull_request. A release pull request does not help until the rules allow its branch. The ruleset \"Branches\" stops creating the branch release/v1.2.3 of the release pull request. It requires creation. A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RecommendsAPullRequestThatSatisfiesAllRulesets()
    {
        fixture.GitHub.AddRuleset("Reviews", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.AddRuleset("Checks", "branch", ["~DEFAULT_BRANCH"], "required_status_checks");

        var lines = Assert.Throws<ReleaseException>(() => Preflight()).Message.Split('\n');

        Assert.Equal("The ruleset \"Reviews\" of the branch master requires pull_request.", lines[1]);
        Assert.StartsWith("The ruleset \"Checks\" of the branch master requires required_status_checks. A pull request satisfies the rules of master: set \"branch-updates\" to \"pull-request\"", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void SaysHowToAllowTheBranchOfAPullRequestWithStatusChecks()
    {
        fixture.GitHub.AddRuleset("Everything", "branch", ["~ALL"], "pull_request", "required_status_checks");

        Assert.Contains("does not help until the rules allow its branch. The ruleset \"Everything\" stops creating the branch release/v1.2.3 of the release pull request. It requires required_status_checks. Turn on \"Do not require status checks on creation\" in it.", Assert.Throws<ReleaseException>(() => Preflight()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsTheRefusalWhenTheRulesOfThePullRequestCannotBeRead()
    {
        fixture.GitHub.AddRuleset("Reviews", "branch", ["~DEFAULT_BRANCH"], "pull_request");
        fixture.GitHub.Fail = request => request.RequestUri!.AbsolutePath.Contains("/rules/branches/release", StringComparison.Ordinal) ? System.Net.HttpStatusCode.NotFound : null;

        var message = Assert.Throws<ReleaseException>(() => Preflight()).Message;

        Assert.StartsWith("The ruleset \"Reviews\" of the branch master requires pull_request. A pull request satisfies the rules of master:", message[(message.IndexOf("The ruleset", StringComparison.Ordinal))..], StringComparison.Ordinal);
        Assert.Contains("The rules of the branch release/v1.2.3 could not be read, so make sure that they allow it.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AdvisesNothingForATagRule()
    {
        fixture.GitHub.AddRuleset("Tags", "tag", ["refs/tags/v*"], "creation");

        Assert.DoesNotContain("branch-updates", Assert.Throws<ReleaseException>(() => Preflight()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RunsNoHooks()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Capture, context => throw new ReleaseException("A hook ran."));
        var result = new ReleaseEngine(Options() with { Hooks = hooks }).Preflight();
        Assert.Equal("v1.2.3", result.Tag);
    }

    [Fact]
    public void RefusesGeneratedNotesWithoutAProvider()
    {
        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options(new Configuration { Validation = [], ChangelogFormat = ChangelogFormat.GitHubReleaseNotes })).Preflight());
        Assert.Equal("changelog-format \"github-release-notes\" needs a release notes provider and a GitHub Release.", error.Message);
    }

    [Fact]
    public void ReadsTheRulesetsOfTheRemoteWithoutAGitHubRelease()
    {
        fixture.Commit("npr.json", """{"destinations": ["nuget"], "github-repository": "example/widget"}""");
        fixture.GitHub.AddRuleset("Protect master", "branch", ["refs/heads/master"], "pull_request");

        var (code, _, error) = fixture.Cli("preflight");

        Assert.Equal(1, code);
        Assert.Contains("The ruleset \"Protect master\" of the branch master requires pull_request.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ChecksGeneratedNotesFromTheCommandLine()
    {
        fixture.Commit("npr.json", """{"changelog-format": "github-release-notes", "github-repository": "example/widget"}""");

        var (code, output, error) = fixture.Cli("preflight");

        Assert.True(code == 0, error);
        Assert.Contains("GitHub generates the release notes when the release runs.", output, StringComparison.Ordinal);
        Assert.Empty(fixture.GitHub.GeneratedNotesRequests);
    }

    [Fact]
    public void WarnsAboutBranchProtection()
    {
        fixture.GitHub.ProtectedBranches.Add("master");

        var result = Preflight();

        Assert.Contains("The branch master has branch protection. Reading it needs admin access, so make sure that the workflow may push to it. A dry run cannot confirm it, and a refused push fails after publication. If the protection requires pull requests or status checks, set \"branch-updates\" to \"pull-request\", grant pull-requests: write to the release job, and turn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General. A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.", result.Checks);
    }

    [Fact]
    public void SkipsWhatItCannotCheck()
    {
        var result = new ReleaseEngine(fixture.Options()).Preflight();

        Assert.Contains("Skipped the nuget.org credentials, because no check is configured.", result.Checks);
        Assert.Contains("Skipped the GitHub rulesets, because origin is not on GitHub.", result.Checks);
    }

    [Fact]
    public void ReportsGeneratedNotes()
    {
        var result = new ReleaseEngine(Options(new Configuration { Validation = [], ChangelogFormat = ChangelogFormat.GitHubReleaseNotes }) with { ReleaseNotes = new FixedNotes() }).Preflight();
        Assert.Contains("GitHub generates the release notes when the release runs.", result.Checks);
    }

    [Fact]
    public void ReportsAMissingChangelog()
    {
        using var unlogged = new ReleaseFixture(changelog: null);
        var result = new ReleaseEngine(unlogged.Options()).Preflight();
        Assert.Contains("There is no changelog to release.", result.Checks);
    }

    [Fact]
    public void ReportsAPreparedRelease()
    {
        fixture.Run(ReleaseMode.Prepare);
        var result = Preflight();
        Assert.Contains("v1.2.3 is already at HEAD, so a release reuses its commit.", result.Checks);
        Assert.Contains("origin would accept pushing master and v1.2.3.", result.Checks);
    }

    [Fact]
    public void FailsTheGuardBeforeAnyCheck()
    {
        fixture.Write("dirty.txt", "dirty");
        var error = Assert.Throws<ReleaseException>(() => Preflight());
        Assert.StartsWith("The work tree has uncommitted changes.", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.GitHub.Requests);
    }

    [Fact]
    public void ChecksTheDownloadDirectories()
    {
        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(Options(new Configuration { Validation = [], Download = [new ArtifactDownload("binary", "tracked")] })).Preflight());
        Assert.StartsWith("The preflight found a problem:\nThe download directory tracked must be ignored by Git", error.Message, StringComparison.Ordinal);

        fixture.Commit(".gitignore", "bin/\nobj/\nout/\n");
        var result = new ReleaseEngine(Options(new Configuration { Validation = [], Download = [new ArtifactDownload("binary", "out/binaries")] })).Preflight();
        Assert.Equal("master is clean and at the tip of origin/master, and v1.2.3 is not taken. The download directories are ignored by Git and empty.", result.Checks[0]);
    }

    [Theory]
    [InlineData(1, "release", "--phase", "preflight")]
    [InlineData(0, "preflight")]
    public void RunsTheFailureCommandOnlyForThePreflightOfARelease(int runs, params string[] arguments)
    {
        fixture.Commit("npr.json", """{"failure-command": ["git", "no-such-command"]}""");
        fixture.Git.Run("tag", "v1.2.3", "HEAD~1");

        var (code, _, error) = fixture.Cli(arguments);

        Assert.Equal(1, code);
        Assert.Equal(runs, error.Split('\n').Count(line => line.StartsWith("Running git no-such-command", StringComparison.Ordinal)));
    }

    [Fact]
    public void RunsNoFailureCommandWhenThePreflightOfAReleasePasses()
    {
        fixture.Commit("npr.json", """{"failure-command": ["git", "no-such-command"]}""");

        var (code, _, error) = fixture.Cli("release", "--phase", "preflight");

        Assert.True(code == 0, error);
        Assert.DoesNotContain("no-such-command", error, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.LocalTag("v1.2.3"));
    }

    [Fact]
    public void StartsTheRunnerForThePreflightOfARelease()
    {
        fixture.Commit("npr.json", """{"runner": ["git", "no-such-command"]}""");

        var (code, _, error) = fixture.Cli("release", "--phase", "preflight");

        Assert.NotEqual(0, code);
        Assert.Contains("Running git no-such-command", error, StringComparison.Ordinal);
    }

    [Fact]
    public void RunsInGitHubActionsFromTheCommandLine()
    {
        fixture.Environment.Remove("NUGET_API_KEY");
        fixture.Environment["GITHUB_ACTIONS"] = "true";
        fixture.Environment["GITHUB_REPOSITORY"] = "example/widget";
        fixture.Environment["NUGET_USER"] = "example";
        fixture.Environment["ACTIONS_ID_TOKEN_REQUEST_URL"] = SimulatedServices.TokenRequestUrl.AbsoluteUri;
        fixture.Environment["ACTIONS_ID_TOKEN_REQUEST_TOKEN"] = "request-token";
        fixture.Commit("npr.json", """{"runner": ["git", "no-such-command"]}""");

        var (code, output, error) = fixture.Cli("preflight");

        Assert.True(code == 0, error);
        using var json = JsonDocument.Parse(output);
        var result = json.RootElement;
        Assert.Equal("preflight", result.GetProperty("operation").GetString());
        Assert.Equal("1.2.3", result.GetProperty("version").GetString());
        Assert.Equal("v1.2.3", result.GetProperty("tag").GetString());
        Assert.Equal("master", result.GetProperty("branch").GetString());
        Assert.Contains("nuget.org exchanged the GitHub OpenID Connect token for an API key of example.", result.GetProperty("checks").EnumerateArray().Select(check => check.GetString()));
        Assert.Single(fixture.TokenRequests);
        Assert.Empty(fixture.Feed.Packages);
        Assert.DoesNotContain("Running git no-such-command", error, StringComparison.Ordinal);

        // The log hides the key that nuget.org issued.
        Assert.Single(error.Split('\n'), line => line.StartsWith("::add-mask::", StringComparison.Ordinal));
        Assert.DoesNotContain("::add-mask::", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ExitsWithOneWhenACheckFails()
    {
        fixture.Environment.Remove("NUGET_API_KEY");

        var (code, output, error) = fixture.Cli("preflight", "--release-version", "1.2.3");

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("The preflight found a problem:\nPublishing needs NUGET_USER for trusted publishing, or NUGET_API_KEY.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TakesNoArtifactDirectory()
    {
        var (code, _, error) = fixture.Cli("preflight", "--artifact-directory", "out");

        Assert.Equal(NprCli.UsageError, code);
        Assert.StartsWith("preflight writes no files and takes no --artifact-directory.", error, StringComparison.Ordinal);
    }

    public void Dispose() => fixture.Dispose();

    private PreflightResult Preflight(Func<string>? credentials = null) => new ReleaseEngine(Options() with { CredentialsCheck = credentials }).Preflight();

    private ReleaseOptions Options(Configuration? config = null)
    {
        var options = fixture.Options(config);
        return options with { Rulesets = options.Host };
    }

    private sealed class FixedNotes : IReleaseNotesProvider
    {
        public string Generate(ReleaseNotesRequest request) => "Notes.";
    }
}
