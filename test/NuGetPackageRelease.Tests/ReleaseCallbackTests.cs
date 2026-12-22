namespace NuGetPackageRelease.Tests;

/// <summary>
/// The success and failure callbacks of a release.
/// </summary>
public sealed class ReleaseCallbackTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    private string Output => Path.Combine(fixture.Git.Temporary, "callback.txt");

    [Fact]
    public void RunsTheSuccessCallbacksOnceAfterTheRelease()
    {
        var steps = new List<ReleaseStep>();
        ReleaseResult? seen = null;
        var hooks = new LifecycleHooks()
            .After(ReleaseStep.Verify, context => steps.Add(context.Step))
            .OnSuccess(result => seen = result)
            .OnFailure(error => throw new InvalidOperationException("A failure hook ran."));

        var result = fixture.Run(config: new Configuration { Validation = [], SuccessCommand = Echo("$NPR_STATUS $NPR_TAG $NPR_RELEASE_VERSION $NPR_NEXT_VERSION $NPR_VERIFICATION", "%NPR_STATUS% %NPR_TAG% %NPR_RELEASE_VERSION% %NPR_NEXT_VERSION% %NPR_VERIFICATION%") }, hooks: hooks);

        Assert.Same(result, seen);
        Assert.Equal([ReleaseStep.Verify], steps);
        Assert.Equal("success v1.2.3 1.2.3 1.2.4 verified", File.ReadAllText(Output).Trim());
    }

    [Fact]
    public void ReportsAFailingSuccessCommandAfterACompleteRelease()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], SuccessCommand = ["git", "no-such-command"] });

        Assert.StartsWith("The release of v1.2.3 succeeded, but the success-command failed. git no-such-command failed", error.Message, StringComparison.Ordinal);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void RunsTheFailureCallbacksWithTheError()
    {
        fixture.Feed.PushStatus = fileName => System.Net.HttpStatusCode.Forbidden;
        Exception? seen = null;
        var hooks = new LifecycleHooks().OnFailure(error => seen = error).OnSuccess(result => throw new InvalidOperationException("A success hook ran."));

        var error = fixture.Fails(config: new Configuration { Validation = [], FailureCommand = Echo("$NPR_STATUS $NPR_RELEASE_VERSION", "%NPR_STATUS% %NPR_RELEASE_VERSION%") }, hooks: hooks);

        Assert.Same(error, seen);
        Assert.Equal("failure 1.2.3", File.ReadAllText(Output).Trim());
    }

    [Fact]
    public void PassesTheErrorToTheFailureCommand()
    {
        // The guard fails with a message of one line, which cmd can echo.
        fixture.Git.Run("switch", "--quiet", "--create", "feature");

        fixture.Fails(config: new Configuration { Validation = [], FailureCommand = Echo("$NPR_ERROR", "%NPR_ERROR%") });

        Assert.Equal("Releases run on the default branch master, not on feature.", File.ReadAllText(Output).Trim());
    }

    [Fact]
    public void KeepsTheErrorOfTheReleaseWhenAFailureCallbackFails()
    {
        fixture.Write("dirty.txt", "dirty");
        var hooks = new LifecycleHooks().OnFailure(error => throw new ReleaseException("The notification failed."));

        var error = fixture.Fails(config: new Configuration { Validation = [], FailureCommand = ["git", "no-such-command"] }, hooks: hooks);

        Assert.StartsWith("The work tree has uncommitted changes.", error.Message, StringComparison.Ordinal);
        Assert.Contains("A failure hook failed: The notification failed.", fixture.Progress);
        Assert.Contains(fixture.Progress, line => line.StartsWith("The failure-command failed: git no-such-command failed", StringComparison.Ordinal));
    }

    [Fact]
    public void RunsTheFailureCallbacksForAnyErrorOfAHook()
    {
        Exception? seen = null;
        var hooks = new LifecycleHooks()
            .After(ReleaseStep.Push, context => throw new InvalidOperationException("The hook broke."))
            .OnFailure(error => seen = error)
            .OnFailure(error => throw new ArgumentException("The notification broke."));

        var error = Assert.Throws<InvalidOperationException>(() => fixture.Run(config: new Configuration { Validation = [] }, hooks: hooks));

        Assert.Same(error, seen);
        Assert.Contains("A failure hook failed: The notification broke.", fixture.Progress);
    }

    [Fact]
    public void ReportsAFailingSuccessHookAfterACompleteRelease()
    {
        var hooks = new LifecycleHooks().OnSuccess(result => throw new InvalidOperationException("The webhook is down."));

        var error = fixture.Fails(config: new Configuration { Validation = [] }, hooks: hooks);

        Assert.Equal("The release of v1.2.3 succeeded, but an OnSuccess hook failed. The webhook is down.", error.Message);
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public void ExitsWithOneWhenTheSuccessCommandFails()
    {
        fixture.Commit("npr.json", """{"validation": [], "success-command": ["git", "no-such-command"]}""");

        var (code, output, error) = fixture.Cli("release", "--artifact-directory", Path.Combine(fixture.Git.Temporary, "cli-artifacts"));

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Contains("The release of v1.2.3 succeeded, but the success-command failed.", error, StringComparison.Ordinal);
        Assert.NotNull(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void RunsNoCallbacksWhenPreparing()
    {
        var hooks = new LifecycleHooks().OnSuccess(result => throw new InvalidOperationException("A success hook ran."));

        fixture.Run(ReleaseMode.Prepare, new Configuration { Validation = [], SuccessCommand = ["git", "no-such-command"] }, hooks);

        Assert.DoesNotContain(fixture.Progress, line => line.Contains("no-such-command", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("success-command")]
    [InlineData("failure-command")]
    public void ParsesTheCommands(string setting)
    {
        var config = Configuration.Parse($$"""{"{{setting}}": ["dotnet", "run", "--project", "notify"]}""");
        Assert.Equal(["dotnet", "run", "--project", "notify"], setting == "success-command" ? config.SuccessCommand : config.FailureCommand);
        Assert.Equal($"npr.json setting \"{setting}\" must be a non-empty array of non-empty strings, such as [\"dotnet\", \"test\"].", Assert.Throws<ReleaseException>(() => Configuration.Parse($$"""{"{{setting}}": []}""")).Message);
    }

    public void Dispose() => fixture.Dispose();

    private string[] Echo(string unix, string windows) => OperatingSystem.IsWindows()
        ? ["cmd", "/c", $"echo {windows}> {Output}"]
        : ["sh", "-c", $"echo \"{unix}\" > \"$0\"", Output];
}
