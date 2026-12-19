# Command Line

Install `npr` as a local .NET tool, as the [README](../README.md#installation) shows.

`npr prepare` tests, packs, and creates the release commit and tag locally, without pushing or publishing. With [GitHub Release Notes](configuration.md#github-release-notes), it also asks GitHub for the notes, which needs a GitHub token. `npr release` also publishes to nuget.org, pushes, creates the GitHub Release, and advances the version.

```sh
dotnet npr prepare
dotnet npr release --release-version 1.2.0
```

`npr verify` checks later that nuget.org serves the packages that a release kept in its artifact directory, such as the downloaded workflow artifact.

```sh
dotnet npr verify --release-version 1.2.0 --artifact-directory npr-release
```

Each command writes one JSON object to standard output, and progress to standard error. It exits with 0 on success, 1 when the release fails, and 2 for a usage error. A release that nuget.org does not show in time still succeeds, with `"verification":"not-visible"`. Run `dotnet npr --help` for every option.

## Result

A release writes a result like this one.

```json
{"operation":"release","version":"1.2.0","tag":"v1.2.0","packages":[{"id":"Example.Widget","file-name":"Example.Widget.1.2.0.nupkg","outcome":"published"}],"next-version":"1.2.1","verification":"verified"}
```

With [release assets](configuration.md#release-assets), the result also lists each attached file under `assets`, with its `name`, `size`, and `sha256`, ending with the inventory.
