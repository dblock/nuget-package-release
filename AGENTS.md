# Working on nuget-package-release

Read [Contributing](CONTRIBUTING.md) for setup, commands, tests, and PR rules, and [Design](DESIGN.md) for the design. `npr` releases every NuGet package of a .NET repository from a manually dispatched GitHub workflow: it validates, publishes the exact validated packages to nuget.org, tags, creates the GitHub Release, pushes the configured container images to their registries, and advances to the next development version. It does not sign packages, version packages independently, publish to other package feeds, build container images, or manage nuget.org trusted publishing policies.

## Rules to Keep

- The library is in `src/NuGetPackageRelease`, the testing package in `src/NuGetPackageRelease.Testing`, the `npr` command in `src/NuGetPackageRelease.Tool`, tests in `test/NuGetPackageRelease.Tests`, benchmarks in `bench/NuGetPackageRelease.Benchmarks`, and scripts in `scripts/`. The solution is `NuGetPackageRelease.slnx`, the version lives in `Directory.Build.props`, and package versions in `Directory.Packages.props`.
- The tool package is `nuget-package-release` with the command `npr`, the library package is `NuGetPackageRelease`, and the testing package is `NuGetPackageRelease.Testing`. All three share one version. Keep the tool project to `Program.cs` and all behavior in the library. Target `net10.0`, with `RollForward=Major` for the tool, and use only the .NET base class library at run time unless DESIGN records a reason.
- The simulated nuget.org and GitHub in `NuGetPackageRelease.Testing` answer only their `example.com` hosts and throw for any other host, and `ReleaseTestProject` never runs `gh`. Keep it that way, so tests, including consumers' tests, never reach a real service.
- Follow the [common design](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md), including its command names, workflow inputs, environment variables, artifact names, and the [public parameter rule](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#public-parameters): no new booleans except `dry-run`. Record every difference, with its reason, in [Design](DESIGN.md).
- Pack once, validate those exact files, and publish the same files. Never re-pack in a later step.
- Keep the common [release order](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#release-order), [tag rules](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#git-and-tags), [container image rules](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#container-images), and [security invariants](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#security-invariants).
- nuget.org signs every package it accepts. Compare package contents, not raw bytes, when reusing a published version or verifying visibility, and fail when contents differ.
- `npr` writes only its JSON result to standard output, and progress and errors to standard error. It exits with 0 on success, 1 when the release fails, `npr preflight` finds a problem, or `npr verify` does not see every package, and 2 for a usage error.
- `action.yml` builds `npr` from its own checkout and passes every input through environment variables, never by expanding expressions inside `run` scripts. `release.yml` checks out the release tool without credentials. Run `actionlint` after changing workflows.
- A configured runner starts with `NPR_RUNNER=1`, and npr releases in process when it sees that variable, so a runner never starts itself again. Keep the runner's standard output and exit code passing through unchanged.
- Verify registry visibility against the released version and the retained packages, never against the advanced development version.
- Follow the [test rules](CONTRIBUTING.md#tests): no test reaches a real service, and runtime code stays close to fully covered.
- npr releases itself with `.github/workflows/publish.yml`, which calls the local `release.yml` with `tool-ref` set to the dispatched commit. Keep it working with the defaults, without an `npr.json`.
- Keep the README to what a first release needs, which is the version file, the workflow, and the setup steps, and to the Features list, with one line and a link for each feature. A change that adds a feature or a documentation page updates the README. Settings, hooks, testing, command details, and limitations go in `docs/`, linked from the README.
- Keep the [examples](CONTRIBUTING.md#examples) and [benchmarks](CONTRIBUTING.md#benchmarks) working.
- Validate as in [Contributing](CONTRIBUTING.md#setup-and-validation) before every push.

## Safety

- Do not merge, publish, create release tags, configure trusted publishing, handle credentials, or change repository protections without authorization. See RELEASING.
- Never force-push `master`.
- Once release setup removes the pull request rule from the ruleset, every writer can push to `master` directly, not only the workflow. Ordinary development still goes through PRs.
- Preserve unrelated changes, and never discard work to clean up.
- Keep `assets/logo.svg` as the editable source of the logo, and check changes at the 107-pixel README size.

## Sibling Projects

This is one of several [Releases as Code](https://code.dblock.org/2026/11/12/releases-as-code.html) libraries, whose features we keep uniform. Before you add, change or remove a feature, or fix a bug the others may share, read and follow <https://raw.githubusercontent.com/dblock/releases-as-code/master/CONVENTIONS.md>. If you cannot read it, tell the user.
