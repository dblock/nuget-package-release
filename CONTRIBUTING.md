# Contributing

Read [Design](DESIGN.md) and [Automated Contributor Instructions](AGENTS.md) before changing code.

## Setup and Validation

Use the .NET SDK from `global.json`, 10.0.100 or newer, and Node.js `26.14.0` from `.nvmrc` for documentation lint. The tool targets .NET 10 and rolls forward to newer major runtimes. Verify and prefer current stable releases when selecting or updating dependencies, tools, and GitHub Actions, while keeping the supported runtime floor separate from development tool requirements.

```sh
npm ci
dotnet test
npm run lint
dotnet test --coverage --coverage-settings coverage.xml --coverage-output-format cobertura --coverage-output coverage.cobertura.xml
dotnet pack -c Release -o artifacts/package
dotnet run scripts/check-package.cs artifacts/package
```

Run `dotnet test` and `npm run lint` before every push, including PR updates, and the package commands when packaging or the public command line changes. With only a newer .NET runtime installed, set `DOTNET_ROLL_FORWARD=Major` to run the .NET 10 tests on it. CI tests .NET 10 and 11 separately.

`npm run lint` runs three checks. The last one needs `actionlint` on the `PATH`.

- `npm run lint:code` checks C# formatting and code style with `dotnet format --verify-no-changes`. Builds also treat warnings as errors.
- `npm run lint:markdown` checks Markdown structure, links, title-case headings, single-line paragraphs, and US English spelling with software terms and the reviewed `.spellcheck.txt`. Fix typos rather than adding them to the vocabulary.
- `npm run lint:examples` runs `scripts/check-docs.cs`, which checks the code examples in the Markdown files. It compiles C# examples against the library and testing projects, parses JSON and loads `npr.json` examples with the real settings parser, runs `actionlint` on workflow examples and checks their `release.yml` inputs, and checks the commands and options of `npr` command lines and the scripts they run.

Keep Markdown paragraphs on one source line. Use title case for Markdown headings and for YAML workflow, job, and step display names, preserving proper names, acronyms, identifiers, and expressions. YAML display names are a convention without a checker.

Continuous integration has these conventions:

- The Lint workflow also checks workflows with `actionlint`. Run `actionlint` locally when you change them. The Test workflow checks and prepares a release of a local repository with the composite action on Linux, on Windows, and in the .NET SDK container.
- Test, Lint, and Package are separate GitHub Actions workflows with least-privilege permissions, NuGet and npm caching, and a concurrency group that cancels superseded pull request runs but never default-branch runs. Each push to `master` has its own group, so that runs do not wait for each other.
- Each matrix uses one `matrix.entry` array of explicit inline combinations, without `include` or `exclude`.
- Test runs on .NET 10 and 11, and on Linux, macOS, and Windows, and reports coverage to Coveralls.
- The macOS tests run in two shards and the Windows tests in three, split by test class with `scripts/test-shards.cs`. The first shard also runs the examples. The `Check the Test Shards` job fails unless the shards of each operating system together ran every class exactly once and the examples ran. It also fails when the solution has another test project, so add a new one to the shards. The weights in the script only balance the shards, so update them when one shard gets much slower than the others.
- On Windows, the Test workflow puts temporary files on `D:` and excludes them and the checkout from Microsoft Defender.
- Package packs once and validates that exact package by installing it as a local tool in a temporary consumer.
- Test also runs the quick benchmark profile once and writes its tables to the job summary, without thresholds, because runner speed varies.
- No Danger checks are configured.

## Tests

Tests live in `test/NuGetPackageRelease.Tests` and use xUnit v3 on Microsoft.Testing.Platform. They call `NprCli.Run` directly and also run the built `npr.dll` in a subprocess. `scripts/check-package.cs` checks the tool, library, and testing packages, installs the tool from a local feed into a temporary tool manifest and runs it, runs npr from a console project that references the library, and runs a `ReleaseTestProject` from a console project that references the testing package.

The simulators of `NuGetPackageRelease.Testing` answer only their `example.com` hosts and throw for any other, and `ReleaseTestProject` never runs `gh`. Never run the real `gh auth token` or `gh attestation verify` in a test.

Release tests run real `git` against isolated bare remotes in temporary directories, and real `dotnet pack`, and simulate only nuget.org and GitHub with the public simulators of `NuGetPackageRelease.Testing`. They never contact nuget.org or publish. They cover hook ordering, failed remote pushes, delayed registry visibility and timeouts, and verification after the version advances.

Add focused behavioral tests for new or fixed behavior, including errors and edge cases, and prefer real subprocesses and installed-package fixtures over mocks. Aim for coverage close to 100% of runtime code, inspect line and branch coverage with the coverage command above, and report gaps rather than adding trivial assertions or excluding real code. Use `example.com` addresses in fixtures.

## Examples

The hooks of [Examples](docs/examples.md) live in `examples/Release`, and `examples/Release.Tests` runs whole releases with them using `ReleaseTestProject`. `dotnet test` runs them with the other tests. Keep the code in the documentation and in `examples/` in step when you change hooks or their API. `npm run lint:examples` checks the code in the documentation, so write complete examples.

## Benchmarks

Benchmarks live in `bench/NuGetPackageRelease.Benchmarks` and use BenchmarkDotNet. They generate their inputs from a fixed seed in temporary directories, at several sizes:

- `ChangelogBenchmarks` dates the Next section and adds the next one, in both changelog formats, with 100, 1,000, and 5,000 released sections.
- `VersionFileBenchmarks` finds the version file in a repository with 100, 1,000, and 5,000 projects, each with build output in `bin` and `obj`, and with packages in `node_modules`.
- `PackageFileBenchmarks` reads a package and its content digest with 100, 1,000, and 5,000 files.
- `VerifyBenchmarks` runs `npr verify` end to end with `ReleaseTestProject`, against a local remote and the simulated nuget.org, with 1, 10, and 50 packages.

Each benchmark checks its result once before timing, and the command exits with 1 when a benchmark fails. The full run measures 10 iterations of each benchmark after 3 warmups and takes about four minutes. Run the full benchmarks, or one class, or the quick profile that CI runs:

```sh
dotnet run -c Release --project bench/NuGetPackageRelease.Benchmarks -- --filter '*'
dotnet run -c Release --project bench/NuGetPackageRelease.Benchmarks -- --filter '*Changelog*'
dotnet run -c Release --project bench/NuGetPackageRelease.Benchmarks -- --filter '*' --job dry
```

Results go to `BenchmarkDotNet.Artifacts/results`, with a Markdown table in each `*-report-github.md` file. The benchmarks run in process, so they also run on .NET 11 with `DOTNET_ROLL_FORWARD=Major`. To compare a change, run the same command on the base branch and on the change, on the same idle machine, and put both tables in the PR. The quick profile runs each benchmark once, so use it only to check that the benchmarks work. Benchmarks must check their results. For a performance change, report before-and-after numbers from the full benchmarks.

## Pull Requests

- Work on a `<username>/<topic>` topic branch, such as `dblock/implementation`, in the main checkout. Use a sibling worktree only for work that runs in parallel, and never nest worktrees inside a checkout.
- Split multiple changes into small stacked PRs, each targeting the branch below it, and register stacks with `gh stack link`.
- Keep each PR to one coherent commit relative to its base. Amend task-owned branches and push with `--force-with-lease`. Never force-push `master` or another contributor's branch.
- PRs are merged with rebase merges only. Do not merge without approval. After a merge, delete the merged branch and remove only clean worktrees it used.
- Update affected documentation.
- Add a changelog entry for features, improvements, and fixes, but not minor typos, as `- [#123](https://github.com/dblock/nuget-package-release/pull/123): Description - [@username](https://github.com/username).`, above `- Your contribution here.` in the Next section, oldest first. Verify the PR number after opening and correct the entry if needed.
- Features increment the minor version in `Directory.Build.props` and the changelog heading in the same PR, resetting patch while in `0.x`. Keep an unreleased version unchanged.
- Use closing issue references, include an AI co-author trailer in AI-assisted commits, and disclose AI authorship in AI-written PR descriptions and comments.

The release workflow pushes the release commit and the next development version straight to `master`, so the ruleset does not require PRs once releases are set up. That lets every writer push to `master`, but changes still go through PRs. See [Releasing](RELEASING.md).
