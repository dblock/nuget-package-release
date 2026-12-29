# Hooks

To run C# code around the release steps, point `runner` at a console project that references the `NuGetPackageRelease` package at the same version as the tool, and calls `NprCli.Run` with its own hooks.

```json
{ "runner": ["dotnet", "run", "--project", "build/Release", "--"] }
```

```csharp
using NuGetPackageRelease;

return NprCli.Run(args, Console.Out, Console.Error, new NprHost
{
    Hooks = new LifecycleHooks().Before(ReleaseStep.Prepare, context => Console.Error.WriteLine($"Preparing {context.Version}.")),
});
```

The type and step names here need 0.3.0. With v0.2.0, use the old names in [Upgrading](../UPGRADING.md).

`OnSuccess` adds a hook that runs once after a release succeeds, with the result. `OnFailure` adds one that runs once after a release fails, with the error. They run like the [callbacks](configuration.md#callbacks), before the commands. The preflight step of the reusable workflow is part of the release, so a problem that it finds runs `OnFailure` too, and the release step is skipped.

The steps are `Capture`, `Prepare`, `Validate`, `Commit`, `Build`, `Tag`, `Publish`, `Push`, `Host`, `FloatingTags`, `Next`, and `Verify`. `FloatingTags` runs only for a stable release with [`floating-tags`](configuration.md#floating-tags).

A [channel prerelease](configuration.md#prerelease-channels) runs no `Next` step, and no `Publish` or `Verify` step unless the channel publishes to nuget.org. Their hooks then do not run, and neither do those of a [release without nuget.org](configuration.md#releases-without-nuget). A channel runs `Push`, which pushes only its tag, before `Publish`. Its hooks run on a detached HEAD.

A hook that builds a file, such as your own [SBOM](configuration.md#sbom), can pass `context.SourceDateEpoch` to its command as `SOURCE_DATE_EPOCH`. It has the same value in a rerun. This needs 0.4.0, which is not released yet.

Only hooks before or after `Prepare`, and before `Next`, may change files. The changes go into the release commit or the next development commit. Leave the changes uncommitted, because npr commits them. A hook that makes a commit or switches branches stops the release.

Use [`MarkdownSection`](markdown.md) to replace one section of a Markdown file.

See [Examples](examples.md) for hooks that update version pins, audit packages, and send notifications.
