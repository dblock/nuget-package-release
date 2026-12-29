namespace NuGetPackageRelease.Tests;

/// <summary>
/// The checks before a release changes anything, and the hooks around each step.
/// </summary>
public sealed class ReleaseEngineGuardTests : IDisposable
{
    private readonly ReleaseFixture fixture = new();

    [Fact]
    public void RequiresTheDefaultBranch()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "topic");

        Assert.Equal("Releases run on the default branch master, not on topic.", fixture.Fails().Message);
    }

    [Fact]
    public void RefusesADetachedHead()
    {
        fixture.Git.Run("switch", "--quiet", "--detach");

        Assert.Equal("Releases run on the default branch master, not on a detached HEAD.", fixture.Fails().Message);
    }

    [Fact]
    public void UsesTheConfiguredDefaultBranch()
    {
        var error = fixture.Fails(config: new Configuration { Validation = [], DefaultBranch = "main" });

        Assert.Equal("Releases run on the default branch main, not on master.", error.Message);
    }

    [Fact]
    public void PrefersTheDefaultBranchOption()
    {
        var options = fixture.Options(new Configuration { Validation = [], DefaultBranch = "master" }) with { DefaultBranch = "trunk" };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.Equal("Releases run on the default branch trunk, not on master.", error.Message);
    }

    [Fact]
    public void RequiresTheRemoteDefaultBranchToBeKnown()
    {
        fixture.Git.Runner.Check(["git", "--git-dir", fixture.Git.Remote, "symbolic-ref", "HEAD", "refs/heads/missing"], fixture.Git.Temporary);

        Assert.Equal("Could not find the default branch of origin. Set \"default-branch\" in npr.json.", fixture.Fails().Message);
    }

    [Fact]
    public void RequiresTheBranchOnTheRemote()
    {
        fixture.Git.Run("switch", "--quiet", "-c", "trunk");
        var options = fixture.Options() with { DefaultBranch = "trunk" };

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Prepare));

        Assert.Equal("origin has no branch trunk.", error.Message);
    }

    [Fact]
    public void RequiresACleanWorkTree()
    {
        fixture.Write("Widget/Widget.cs", "// Changed.\n");

        Assert.Contains("Widget/Widget.cs", fixture.Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresTheRemoteTip()
    {
        fixture.Git.PushElsewhere();
        var head = fixture.Git.Git.Commit("HEAD");

        var error = fixture.Fails();

        Assert.StartsWith($"master is at {head}, not at the tip of origin/master,", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("Pull or reset to origin/master first.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresUnpushedCommitsToBeATaggedRelease()
    {
        fixture.Write("NOTES.md", "Notes.\n");
        fixture.Git.Run("add", "NOTES.md");
        fixture.Git.Run("commit", "--quiet", "-m", "Add notes.");

        Assert.Contains("not at the tip of origin/master", fixture.Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesALocalTagElsewhere()
    {
        fixture.Git.Run("tag", "v1.2.3", "HEAD~1");

        Assert.StartsWith("The tag v1.2.3 already points to ", fixture.Fails().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesARemoteTagOfAnotherRelease()
    {
        fixture.Git.Run("tag", "v1.2.3", "HEAD~1");
        fixture.Git.Run("push", "--quiet", "origin", "refs/tags/v1.2.3");
        fixture.Git.Run("tag", "--delete", "v1.2.3");

        Assert.Equal("The tag v1.2.3 already exists on origin.", fixture.Fails().Message);
    }

    [Fact]
    public void RefusesAnOverriddenVersionOnATaggedRelease()
    {
        fixture.Run(ReleaseMode.Prepare);
        var options = fixture.Options() with { Version = ReleaseVersion.Parse("1.3.0") };
        fixture.Git.Run("tag", "v1.3.0", "HEAD");

        var error = Assert.Throws<ReleaseException>(() => new ReleaseEngine(options).Run(ReleaseMode.Release));

        Assert.Equal("The tag v1.3.0 is at HEAD, but Directory.Build.props has version 1.2.3.", error.Message);
    }

    [Fact]
    public void RunsHooksAroundEachStepInOrder()
    {
        var calls = new List<string>();
        var hooks = new LifecycleHooks();
        foreach (var step in Enum.GetValues<ReleaseStep>())
        {
            hooks.Before(step, context => calls.Add($"before {context.Step} after [{string.Join(",", context.Completed)}]"));
            hooks.Before(step, context => calls.Add($"second before {context.Step}"));
            hooks.After(step, context => calls.Add($"after {context.Step} packed {context.Packages is not null}"));
        }

        fixture.Run(hooks: hooks);

        Assert.Equal(
        [
            "before Capture after []", "second before Capture", "after Capture packed False",
            "before Prepare after [Capture]", "second before Prepare", "after Prepare packed False",
            "before Validate after [Capture,Prepare]", "second before Validate", "after Validate packed False",
            "before Commit after [Capture,Prepare,Validate]", "second before Commit", "after Commit packed False",
            "before Build after [Capture,Prepare,Validate,Commit]", "second before Build", "after Build packed True",
            "before Tag after [Capture,Prepare,Validate,Commit,Build]", "second before Tag", "after Tag packed True",
            "before Publish after [Capture,Prepare,Validate,Commit,Build,Tag]", "second before Publish", "after Publish packed True",
            "before Push after [Capture,Prepare,Validate,Commit,Build,Tag,Publish]", "second before Push", "after Push packed True",
            "before Host after [Capture,Prepare,Validate,Commit,Build,Tag,Publish,Push]", "second before Host", "after Host packed True",
            "before Next after [Capture,Prepare,Validate,Commit,Build,Tag,Publish,Push,Host]", "second before Next", "after Next packed True",
            "before Verify after [Capture,Prepare,Validate,Commit,Build,Tag,Publish,Push,Host,Next]", "second before Verify", "after Verify packed True",
        ], calls);
    }

    [Fact]
    public void GivesHooksTheVersions()
    {
        ReleaseHookContext? seen = null;
        var hooks = new LifecycleHooks().Before(ReleaseStep.Tag, context => seen = context);

        fixture.Run(ReleaseMode.Prepare, hooks: hooks);

        Assert.Equal(ReleaseFixture.Version, seen!.Version);
        Assert.Equal(ReleaseVersion.Parse("1.2.4"), seen.NextVersion);
        Assert.Equal(fixture.Git.Git.Root, seen.Root);
        Assert.Equal("Example.Widget", seen.Packages!.Packages.Single().Id);
    }

    [Fact]
    public void SkipsPrepareAndCommitHooksWhenReusingTheReleaseCommit()
    {
        fixture.Run(ReleaseMode.Prepare);
        var calls = new List<ReleaseStep>();
        var hooks = new LifecycleHooks();
        foreach (var step in Enum.GetValues<ReleaseStep>())
        {
            hooks.Before(step, context => calls.Add(context.Step));
        }

        fixture.Run(ReleaseMode.Prepare, hooks: hooks);

        Assert.Equal([ReleaseStep.Capture, ReleaseStep.Validate, ReleaseStep.Build, ReleaseStep.Tag], calls);
    }

    [Fact]
    public void CommitsFilesThatPrepareHooksChange()
    {
        var hooks = new LifecycleHooks()
            .Before(ReleaseStep.Prepare, _ => fixture.Write("BEFORE.md", "Before.\n"))
            .After(ReleaseStep.Prepare, _ => fixture.Write("AFTER.md", "After.\n"));

        fixture.Run(hooks: hooks);

        Assert.Equal("Before.", fixture.Remote("v1.2.3", "BEFORE.md"));
        Assert.Equal("After.", fixture.Remote("v1.2.3", "AFTER.md"));
    }

    [Fact]
    public void CommitsFilesThatHooksBeforeTheNextStepChange()
    {
        var hooks = new LifecycleHooks().Before(ReleaseStep.Next, _ => fixture.Write("Directory.Build.props", fixture.Read("Directory.Build.props").Replace("<Authors>Example</Authors>", "<Authors>Example Team</Authors>", StringComparison.Ordinal)));

        fixture.Run(hooks: hooks);

        var props = fixture.Remote("master", "Directory.Build.props");
        Assert.Contains("<Authors>Example Team</Authors>", props, StringComparison.Ordinal);
        Assert.Contains("<Version>1.2.4</Version>", props, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ReleaseStep.Prepare, true, "before the prepare")]
    [InlineData(ReleaseStep.Prepare, false, "after the prepare")]
    [InlineData(ReleaseStep.Commit, false, "after the commit")]
    [InlineData(ReleaseStep.Build, false, "after the build")]
    [InlineData(ReleaseStep.Tag, false, "after the tag")]
    public void RefusesHooksThatCommit(ReleaseStep step, bool before, string where)
    {
        var hooks = new LifecycleHooks();
        void Commit(ReleaseHookContext context) => fixture.Commit("HOOK.md", "Hook.\n");
        _ = before ? hooks.Before(step, Commit) : hooks.After(step, Commit);

        var error = fixture.Fails(hooks: hooks);

        Assert.StartsWith($"A hook {where} step moved HEAD from ", error.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Empty(fixture.Feed.Requests);
    }

    [Theory]
    [InlineData("switch --quiet -c other", "other")]
    [InlineData("checkout --quiet --detach", "a detached HEAD")]
    public void RefusesHooksThatSwitchBranches(string command, string branch)
    {
        var hooks = new LifecycleHooks().After(ReleaseStep.Build, _ => fixture.Git.Run(command.Split(' ')));

        var error = fixture.Fails(hooks: hooks);

        Assert.Equal($"A hook after the build step switched from master to {branch}. Commands and hooks must not switch branches.", error.Message);
        Assert.Null(fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
    }

    [Fact]
    public void AllowsAHookBeforeTheNextStepToCommit()
    {
        var release = string.Empty;
        var hooks = new LifecycleHooks().Before(ReleaseStep.Next, _ =>
        {
            release = fixture.Git.Git.Commit("HEAD")!;
            fixture.Commit("HOOK.md", "Hook.\n");
        });

        fixture.Run(hooks: hooks);

        Assert.Equal(release, fixture.Git.Git.RemoteTag("origin", "v1.2.3"));
        Assert.Equal("Hook.", fixture.Remote("master", "HOOK.md"));
    }

    [Theory]
    [InlineData(ReleaseStep.Capture, true, "before the capture")]
    [InlineData(ReleaseStep.Validate, false, "after the validate")]
    [InlineData(ReleaseStep.Commit, false, "after the commit")]
    [InlineData(ReleaseStep.Build, true, "before the build")]
    [InlineData(ReleaseStep.Publish, false, "after the publish")]
    [InlineData(ReleaseStep.Next, false, "after the next")]
    [InlineData(ReleaseStep.Verify, true, "before the verify")]
    public void RefusesHooksThatChangeFilesOutsideThePrepareAndNextSteps(ReleaseStep step, bool before, string where)
    {
        var hooks = new LifecycleHooks();
        void Edit(ReleaseHookContext context) => fixture.Write("HOOK.md", "Hook.\n");
        _ = before ? hooks.Before(step, Edit) : hooks.After(step, Edit);

        var error = fixture.Fails(hooks: hooks);

        Assert.Equal($"A hook {where} step changed files. Only hooks of the prepare step and hooks before the next step may change files.", error.Message);
    }

    [Fact]
    public void RequiresHooks()
    {
        Assert.Throws<ArgumentNullException>(() => new LifecycleHooks().Before(ReleaseStep.Capture, null!));
        Assert.Throws<ArgumentNullException>(() => new LifecycleHooks().After(ReleaseStep.Capture, null!));
    }

    [Fact]
    public void RequiresOptions() => Assert.Throws<ArgumentNullException>(() => new ReleaseEngine(null!).Run(ReleaseMode.Release));

    public void Dispose() => fixture.Dispose();
}
