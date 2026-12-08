# nuget-package-release

[![Test](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/test.yml) [![Lint](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/lint.yml) [![Package](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml/badge.svg)](https://github.com/dblock/nuget-package-release/actions/workflows/package.yml) [![Coverage Status](https://coveralls.io/repos/github/dblock/nuget-package-release/badge.svg?branch=master)](https://coveralls.io/github/dblock/nuget-package-release?branch=master)

Release NuGet packages from a manually dispatched GitHub workflow. `npr` validates the packages, publishes the exact validated packages to nuget.org with trusted publishing, tags, creates the GitHub Release, and advances to the next development version. It is the .NET sibling of [npm-package-release](https://github.com/dblock/npm-package-release), [ruby-gem-release](https://github.com/dblock/ruby-gem-release), and [rust-crate-release](https://github.com/dblock/rust-crate-release).

## Installation

The tool is not published yet. It will install as a local .NET tool.

```sh
dotnet new tool-manifest
dotnet tool install nuget-package-release
```

## Usage

`npr prepare` validates, packs, and creates the release commit and tag locally. `npr release` also publishes the packages to nuget.org, pushes the commit and tag, creates the GitHub Release, and advances to the next development version. The workflows that run it are not written yet.

```sh
dotnet npr prepare
dotnet npr release --release-version 1.2.0
```

`npr verify --release-version 1.2.0 --artifact-directory PATH` checks later that nuget.org serves the packages the release kept in its artifact directory.

Each command writes one JSON object with the result to standard output, and progress to standard error.

```json
{"operation":"release","version":"1.2.0","tag":"v1.2.0","packages":[{"id":"Example.Widget","file-name":"Example.Widget.1.2.0.nupkg","outcome":"published"}],"next-version":"1.2.1","verification":"verified"}
```

The JSON above leaves out some fields. Run `dotnet npr --help` for every option.

## Configuration

An optional `npr.json` in the repository root changes the defaults. To run custom code around the release steps, point `runner` at a console project that calls `NprCli.Run` with its own hooks.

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

## Contributing

See [Contributing](CONTRIBUTING.md), [Design](DESIGN.md), [Releasing](RELEASING.md), [Security](SECURITY.md), and the [Changelog](CHANGELOG.md).

## License

[MIT](LICENSE)
