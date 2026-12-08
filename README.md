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

Releasing is not implemented yet. The `npr` command prints its version and usage.

```sh
dotnet npr --version
```

## Contributing

See [Contributing](CONTRIBUTING.md), [Design](DESIGN.md), [Releasing](RELEASING.md), [Security](SECURITY.md), and the [Changelog](CHANGELOG.md).

## License

[MIT](LICENSE)
