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

Hooks before or after `Prepare` may change files, which go into the release commit, and so may hooks before `Next`, whose changes go into the development commit. Other hooks must leave files unchanged.

See [Examples](examples.md) for hooks that update version pins, audit packages, and send notifications.
