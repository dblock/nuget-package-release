# Hooks

To run C# code around the release steps, point `runner` at a console project that references the `NuGetPackageRelease` package at the same version as the tool, and calls `NprCli.Run` with its own hooks.

```json
{ "runner": ["dotnet", "run", "--project", "build/Release", "--"] }
```

```csharp
using NuGetPackageRelease;

return NprCli.Run(args, Console.Out, Console.Error, new NprHost
{
    Hooks = new ReleaseHooks().Before(ReleaseStep.Prepare, context => Console.Error.WriteLine($"Preparing {context.Version}.")),
});
```

`OnSuccess` adds a hook that runs once after a whole release succeeds, with the result, and `OnFailure` one that runs once after a release fails, with the error. Neither runs for `npr prepare`. When a success hook throws, npr reports that the release succeeded but the hook failed, and exits with 1. An exception in a failure hook is reported, and never replaces the error of the release.

The `FloatingTags` step runs only for a stable release with [`floating-tags`](configuration.md#floating-tags), between `Host` and `Next`.

A [channel prerelease](configuration.md#prerelease-channels) runs no `Next` step, and no `Publish` or `Verify` step unless the channel publishes to nuget.org. Their hooks then do not run, and neither do those of a [release without nuget.org](configuration.md#releases-without-nuget). A channel runs `Push`, which pushes only its tag, before `Publish`. Its hooks run on a detached HEAD.

Hooks before or after `Prepare` may change files, which go into the release commit, and so may hooks before `Next`, whose changes go into the development commit. Other hooks must leave files unchanged.

Use [`MarkdownSection`](markdown.md) to replace one section of a Markdown file.

See [Examples](examples.md) for hooks that update version pins, audit packages, and send notifications.
