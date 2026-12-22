# Working on nuget-package-release

Read [Contributing](CONTRIBUTING.md) for setup, commands, tests, and PR rules, and [Design](DESIGN.md) for the design. `npr` releases every NuGet package of a .NET repository from a manually dispatched GitHub workflow: it validates, publishes the exact validated packages to nuget.org, tags, creates the GitHub Release, pushes the configured container images to their registries, and advances to the next development version. It does not sign packages, version packages independently, publish to other package feeds, build container images, or manage nuget.org trusted publishing policies.

## Rules to Keep

- The library is in `src/NuGetPackageRelease`, the testing package in `src/NuGetPackageRelease.Testing`, the `npr` command in `src/NuGetPackageRelease.Tool`, tests in `test/NuGetPackageRelease.Tests`, benchmarks in `bench/NuGetPackageRelease.Benchmarks`, and scripts in `scripts/`. The solution is `NuGetPackageRelease.slnx`, the version lives in `Directory.Build.props`, and package versions in `Directory.Packages.props`.
- The tool package is `nuget-package-release` with the command `npr`, the library package is `NuGetPackageRelease`, and the testing package is `NuGetPackageRelease.Testing`. All three share one version. Keep the tool project to `Program.cs` and all behavior in the library. Target `net10.0`, with `RollForward=Major` for the tool, and use only the .NET base class library at run time unless DESIGN records a reason.
- The simulated nuget.org and GitHub in `NuGetPackageRelease.Testing` answer only their `example.com` hosts and throw for any other host, and `ReleaseTestProject` never runs `gh`. Keep it that way, so tests, including consumers' tests, never reach a real service.
- Keep command names, workflow inputs, environment variables, artifact names, and the release order consistent with npm-package-release, ruby-gem-release, and rust-crate-release, unless .NET or nuget.org requires a difference recorded in DESIGN.
- Pack once, validate those exact files, and publish the same files. Never re-pack in a later step.
- Public parameters take values that say what they mean, not true/false switches. This covers workflow and action inputs, `npr.json` settings, `npr` options, and documented outputs. For example, `next-version` is `patch`, `disabled`, or a version. A release is a prerelease because its version is one, such as `1.2.0-rc.1`. A channel build is selected by the version `next`. A release and each channel list their `destinations`, such as `["nuget", "github"]`. Attestations are a list of kinds, such as `attestations: build-provenance`. None of these is a switch such as `"prerelease": true` or `attest: true`. `dry-run` is the exception and stays a boolean, like the `dry-run` input of the sibling projects. A boolean already released stays until a breaking release replaces it, as `destinations` replaced `github-release`. Never add a new one.
- Publish before pushing the tag, so a rejected version is never tagged. A channel prerelease is the exception: it pushes its tag first, because the tag reserves its number. Never move or delete a tag, except that a channel's `keep` deletes the tags of its older builds, and that `floating-tags` moves `vX` and `vX.Y`, and never retry publication automatically.
- Container images follow the GitHub Release, after a read-only check before the tag. Never replace a version tag in a registry, never move `latest` or `major.minor` to an older version, and send a registry login only to the registry and its HTTPS token service.
- nuget.org signs every package it accepts. Compare package contents, not raw bytes, when reusing a published version or verifying visibility, and fail when contents differ.
- `npr` writes only its JSON result to standard output, and progress and errors to standard error. It exits with 0 on success, 1 when the release fails, `npr preflight` finds a problem, or `npr verify` does not see every package, and 2 for a usage error.
- `action.yml` builds `npr` from its own checkout and passes every input through environment variables, never by expanding expressions inside `run` scripts. `release.yml` checks out the release tool without credentials. Run `actionlint` after changing workflows.
- A configured runner starts with `NPR_RUNNER=1`, and npr releases in process when it sees that variable, so a runner never starts itself again. Keep the runner's standard output and exit code passing through unchanged.
- Verify registry visibility against the released version and the retained packages, never against the advanced development version.
- Tests never contact nuget.org, GitHub, or a container registry. Use real `git` with isolated bare remotes and real `dotnet pack`, and simulate nuget.org, the GitHub API, and registries. Never run the real `gh auth token` or `gh attestation verify` in a test.
- Aim for close to full line and branch coverage of runtime code, including subprocess runs of `npr`, and report gaps with reasons.
- npr releases itself with `.github/workflows/publish.yml`, which calls the local `release.yml` with `tool-ref` set to the dispatched commit. Keep it working with the defaults, without an `npr.json`.
- Keep the README to what a first release needs: the version file, the workflow, and the setup steps. Settings, hooks, testing, command details, and limitations go in `docs/`, linked from the README.
- Keep `docs/examples.md` and the tested `examples/` project in step when changing hooks or their API.
- Keep the code examples in the documentation correct. `npm run lint:examples` compiles, parses, or lints them, so write complete examples that it can check.
- Keep the benchmarks working and checking their results. For a performance change, report measured before-and-after numbers from the full benchmarks, run the same way on the base and the change.
- Validate with `dotnet test` and `npm run lint` before every push, and with the package commands in CONTRIBUTING when packaging changes.

## Safety

- Do not merge, publish, create release tags, configure trusted publishing, handle credentials, or change repository protections without authorization. See RELEASING.
- Never force-push `master`.
- Once release setup removes the pull request rule from the ruleset, every writer can push to `master` directly, not only the workflow. Ordinary development still goes through PRs.
- Preserve unrelated changes, and never discard work to clean up.
- Keep `assets/logo.svg` as the editable source of the logo, and check changes at the 107-pixel README size.

## Sibling Projects

This is one of several [Releases as Code](https://code.dblock.org/2026/11/12/releases-as-code.html) libraries, whose features we keep uniform. Before you add, change or remove a feature, or fix a bug the others may share, read and follow <https://raw.githubusercontent.com/dblock/releases-as-code/master/CONVENTIONS.md>. If you cannot read it, tell the user.
