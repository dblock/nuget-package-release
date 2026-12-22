# Examples

These examples customize a release with [hooks](hooks.md). Each one is a complete runner program, and the [examples](../examples) directory holds them as a console project with tests that run whole releases against a local Git remote and simulated nuget.org and GitHub services. The same checks run in CI, so the code here works. The type and step names need 0.3.0; see [Upgrading](../UPGRADING.md).

## Update Version Pins After Prepare

Files that hold a version, such as the install command in the README, go stale unless the release updates them. When a regular expression can find the version, use [`release-references` or `version-references`](configuration.md#version-references) instead. For anything else, a hook after `Prepare` may change files, and the release commit includes the changes.

```csharp
using System.Text.RegularExpressions;
using NuGetPackageRelease;

var hooks = new LifecycleHooks().After(ReleaseStep.Prepare, context =>
{
    var path = Path.Combine(context.Root, "README.md");
    var text = File.ReadAllText(path);
    File.WriteAllText(path, Regex.Replace(text, @"(Example\.Widget --version )\S+", $"${{1}}{context.Version}"));
});

return NprCli.Run(args, Console.Out, Console.Error, new NprHost { Hooks = hooks });
```

## Audit the Packages After Build

A hook after `Build` sees every package file, before anything is published. Throwing a `ReleaseException` stops the release there, and nothing reaches nuget.org. This one requires a symbols package for each library.

```csharp
using NuGetPackageRelease;

var hooks = new LifecycleHooks().After(ReleaseStep.Build, context =>
{
    var packed = context.Packages!;
    var missing = packed.Packages.Where(package => package.IsLibrary && !packed.Symbols.Any(symbols => symbols.Id == package.Id)).Select(package => package.Id).ToList();
    if (missing.Count > 0)
    {
        throw new ReleaseException($"Nothing was published, because {string.Join(", ", missing)} has no symbols package.");
    }
});

return NprCli.Run(args, Console.Out, Console.Error, new NprHost { Hooks = hooks });
```

## Notify After the Release

An `OnSuccess` hook runs once after the whole release succeeds, when every step, including `Verify`, is done. This one posts to a webhook that the workflow provides in `RELEASE_WEBHOOK`.

```csharp
using System.Net.Http.Json;
using NuGetPackageRelease;

using var http = new HttpClient();
var webhook = Environment.GetEnvironmentVariable("RELEASE_WEBHOOK");

var hooks = new LifecycleHooks().OnSuccess(result =>
{
    if (webhook is null)
    {
        return;
    }

    var text = $"Released {string.Join(", ", result.Packages.Where(package => package.FileName.EndsWith(".nupkg", StringComparison.Ordinal)).Select(package => $"{package.Id} {result.Version}"))}.";
    using var response = http.PostAsJsonAsync(webhook, new { text }).GetAwaiter().GetResult();
    response.EnsureSuccessStatusCode();
});

return NprCli.Run(args, Console.Out, Console.Error, new NprHost { Hooks = hooks });
```

## Notify on Failure

An `OnFailure` hook runs once when a release fails, with the error. An exception in the hook is reported, and never replaces the error of the release.

```csharp
using NuGetPackageRelease;

var hooks = new LifecycleHooks().OnFailure(error => Console.WriteLine($"The release failed: {error.Message}"));

return NprCli.Run(args, Console.Out, Console.Error, new NprHost { Hooks = hooks });
```

To run a command instead of C# code, use the `success-command` and `failure-command` settings. See [Callbacks](configuration.md#callbacks).

## Test a Customized Release

`ReleaseTestProject` runs the whole release with your hooks in a test, so a hook that changes files or stops a release is tested before a real release depends on it. This test checks that the pin is in the commit that the tag points to.

```csharp
using NuGetPackageRelease;
using NuGetPackageRelease.Testing;

using var project = ReleaseTestProject.Create();
project.Write("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <Version>2.0.0</Version>\n    <TargetFramework>net10.0</TargetFramework>\n    <Authors>Example</Authors>\n    <Description>An example.</Description>\n  </PropertyGroup>\n</Project>\n");
project.Write("Widget/Example.Widget.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
project.Write("Widget/Widget.cs", "namespace Example;\n\npublic static class Widget;\n");
project.Write("README.md", "dotnet add package Example.Widget --version 1.0.0\n");
project.Write("npr.json", "{ \"validation\": [] }\n");
project.Commit();

var hooks = new LifecycleHooks().After(ReleaseStep.Prepare, context => File.WriteAllText(Path.Combine(context.Root, "README.md"), $"dotnet add package Example.Widget --version {context.Version}\n"));
var run = project.Run(hooks, "release");

Console.WriteLine(run.ExitCode);
Console.WriteLine(project.RemoteFile("v2.0.0", "README.md"));
```
