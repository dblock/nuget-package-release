# Design

`npr` releases every NuGet package of a .NET repository from a manually dispatched GitHub workflow. It follows the design of its siblings, [npm-package-release](https://github.com/dblock/npm-package-release), [ruby-gem-release](https://github.com/dblock/ruby-gem-release), and [rust-crate-release](https://github.com/dblock/rust-crate-release), and keeps their command names, inputs, and release order where .NET allows.

The `NuGetPackageRelease` library implements the whole release in `ReleaseEngine`, and the `npr prepare` and `npr release` commands of the `nuget-package-release` tool run it. The tool is a `Program.cs` that calls `NprCli.Run`, because NuGet cannot reference a tool package as a library, and a runner needs the library to add hooks. The `NuGetPackageRelease.Testing` package holds the release test helpers. All three packages share one version, so npr releases itself. `npr verify` checks a release afterwards. The composite `action.yml` and the reusable `release.yml` workflow run `npr` in GitHub Actions.

## Scope

- One version, shared by every packable project, read from the single `<Version>` in `Directory.Build.props` or in the only project file that has one. More than one `<Version>` is an error.
- One release publishes every packable project's `.nupkg`, and its `.snupkg` when the project produces one, under one tag and one GitHub Release.
- Changelogs use the Intridea format (`## 1.2.3 (Next)`) or Keep a Changelog (`## [Unreleased]`), detected from the file. GitHub's generated release notes can replace the changelog.
- Publication uses nuget.org trusted publishing, exchanging the workflow's OpenID Connect token in `npr` itself. A `NUGET_API_KEY` secret is an optional fallback.
- Consumers call the reusable `release.yml` workflow, or the composite `action.yml` that it uses, at a release tag. Both build `npr` from that tag, so a consumer needs no tool manifest.
- The `NuGetPackageRelease.Testing` package lets consumers simulate a whole release, with a local Git remote, a simulated nuget.org feed, and a simulated GitHub API.

Non-goals are author signing, independent versions per package, private or alternative feeds, reserving package IDs with placeholder versions, and managing nuget.org trusted publishing policies, which nuget.org only allows on its website.

## Release Order

1. Guard: a clean working tree on the default branch, or on a branch listed in `branches`, at the remote tip, a version and tag that are not taken, and usable download directories.
2. Validate and test with the configured commands.
3. Update the version and the changelog, and commit.
4. Download the optional files of other jobs, earlier releases, or the web. Pack once and verify those exact packages by installing them into a temporary consumer. Build the optional release assets, keep copies with an inventory, and check the copies.
5. Create the tag locally and keep the packages, the release assets, and a Git bundle in the artifact directory, which the action uploads as a workflow artifact for recovery.
6. Publish the exact packages to nuget.org before pushing anything, so a rejected version is never tagged.
7. Push the release commit and tag together, then create the GitHub Release with the changelog notes, the packages, and the release assets.
8. Advance to the next development version, commit, and push. Validation already ran on the release commit, so it does not run again.
9. Wait, with a time limit, until nuget.org serves each released version. A timeout reports the release as unverified rather than failing it.

A rerun after a partial failure reconciles what already happened rather than trusting saved progress. nuget.org rejects an existing version with 409 Conflict and never overwrites or deletes versions. A package version that is already on nuget.org is reused only when its contents match the validated package, ignoring the repository signature that nuget.org adds to every package, and otherwise the release fails. Tags never move.

## Release Engine

`ReleaseEngine` runs the steps Guard, Validate, Prepare, Commit, Pack, Tag, Publish, Push, Host, Next, and Verify in that order. Prepare mode stops after Tag and leaves the release commit and tag local. Release mode on a commit that already has its tag skips Prepare and Commit and reuses that commit.

Hooks run before and after each step, in the order they were added. Only hooks before or after Prepare, whose changes go into the release commit, and hooks before Next, whose changes go into the development commit, may change files. npr checks the working tree after every other hook and fails when it changed, so a hook never alters what was validated or packed.

A rerun reads state from Git and nuget.org, not from saved progress. Published packages with the same contents are reused, a tag that is already on the remote at the release commit is pushed only with its branch, a branch that is gone from the remote is pushed again, and the GitHub Release is reconciled.

The artifact directory holds the packages, the consumer project, the release assets, the recovery bundle, and downloaded packages. It must be empty and outside the repository. npr compares the paths and also asks Git for the repository of the closest existing parent, because Git reports real paths and so catches a path that reaches the repository through a symbolic link.

## Command Line

`npr prepare` and `npr release` run the engine in Prepare or Release mode. `--root` is relative to the working directory, and `--config` and `--artifact-directory` are relative to the root. Without `--artifact-directory`, npr creates a fresh `npr-<guid>` directory in `RUNNER_TEMP`, or in the system temporary directory outside Actions, because the engine needs an empty directory outside the repository.

A successful command writes one JSON object to standard output with the version, tag, release commit, packages with their content digests and outcomes (`pending`, `published`, or `reused`), next version, development commit, verification status, number of visibility checks, and artifact directory. Progress and errors go to standard error. The exit code is 0 on success, including a version that nuget.org did not show in time, 1 when the release fails, and 2 for a usage error.

In GitHub Actions, where `GITHUB_ACTIONS` is `true`, npr commits and tags as `github-actions[bot]` and reads the repository from `GITHUB_REPOSITORY`. Prepare needs no credentials, unless it generates GitHub release notes, when it needs a GitHub token. The action passes its token to every command for that reason. Release reads `NUGET_API_KEY` when it is set and not empty, and otherwise exchanges a GitHub OpenID Connect token for the `NUGET_USER` account, only when it first publishes. A remote that is not on GitHub releases without a GitHub Release, with a message on standard error.

`npr verify --release-version X --artifact-directory PATH` is read-only. It checks that the remote has the `vX` tag, reads the retained packages of version X from the artifact directory, and looks for each on nuget.org with the configured attempts and delay, comparing contents. It does not read the version file, so it works after the next development version is pushed. Its JSON reports each package as `verified`, `not-verified`, or `not-checked` for symbol packages, which nuget.org does not serve. Unlike `npr release`, it exits with 1 when nuget.org does not serve a package in time, because checking is its only job.

`NprCli.Run` takes an `NprHost` with the environment, working directory, process runner, HTTP client, service addresses, clock, and hooks, so a consumer's runner can add hooks and tests can run the whole command against the simulated services.

When `npr.json` names a runner, `npr prepare` and `npr release` start it in the repository root instead of releasing, with the command, the absolute `--root`, and the other given options appended. npr passes the runner's standard output and exit code through, and forwards its standard error line by line. The runner's environment has `NPR_RUNNER=1`, and npr releases itself when it sees that, so a runner that calls `NprCli.Run` releases instead of starting itself again. `npr verify` runs no hooks, so it never starts the runner.

## GitHub Actions

The composite `action.yml` sets up .NET, builds `npr` from the action's own checkout with the action's `global.json`, and runs `npr prepare` or `npr release` with the artifact directory `npr-release` in `RUNNER_TEMP`, so it runs once per job. It writes the version, tag, verification status, and the whole JSON result as outputs. A later step uploads the packages and the recovery bundle as the `npr-release-<run>-<attempt>` artifact, also when the release fails, without compression because packages are already compressed.

The reusable `release.yml` workflow checks out the calling repository with its full history and the workflow token, so that `npr` can push, and checks out the release tool at `tool-ref` without credentials. It runs in the `release` environment, with `actions: read` for artifact downloads, `contents: write` for the push and the GitHub Release, and `id-token: write` for trusted publishing. A concurrency group per repository and branch queues releases instead of canceling them. The `runs-on`, `container`, and `system-setup-command` inputs come from rust-crate-release, so a project can release on the runner and image of its CI. The system setup runs first, before checkout, so a minimal image can install Git, Bash, `curl`, and `jq`, and it runs without the action inputs and the `ACTIONS_*` runner credentials, so it never sees a token. The defaults keep the job on `ubuntu-latest` without a container, so callers that do not set them are unaffected. GitHub gives a called workflow no reliable way to read its own ref, so the caller passes the same tag as `tool-ref`, as rust-crate-release does. The nuget.org trusted publishing documentation names only the workflow file, so whether a policy matches the caller's file or `release.yml` is not documented. The composite action, used directly in the caller's job, avoids the question.

The engine checks the branch, the remote tip, and the tag, so the workflow does not repeat those checks. The workflow checks out the ref it was started on and has no branch condition, so a release from a maintenance branch needs no workflow change. The Test workflow runs the action in prepare mode against a local repository on Linux, on Windows, and in the .NET SDK container, which checks the action without contacting nuget.org.

## Configuration

An optional data-only `npr.json` holds the version file, the changelog settings, the validation and pack commands as argument lists, the release assets with their build and check commands, the next-version policy, Git and GitHub settings, visibility checks, and a runner. [Configuration](docs/configuration.md) lists every setting with its default. The runner is an argument list for a consumer's console project that calls the public `NprCli.Run` with its own hooks, for custom code that commands cannot express.

Releases run from the default branch only, unless `branches` lists the exact names of the branches that may release. The list replaces the default rather than adding to it, and it has no patterns, so the setting shows every branch that can publish. On a listed branch other than the default branch, the tip check, the bundle, and every push use that branch, and the default branch is still discovered only to tell the two apart. Versions always come from the version file of the checked-out branch, never from default-branch history, so no release mode has to reject the setting.

Parsing is strict: unknown or repeated settings, wrong types, and out-of-range values are errors, so a typo never silently falls back to a default. Paths stay inside the repository and never pass through symbolic links.

## Release Assets

`assets`, `assets-command`, and `artifact-check-command` attach project-built files, such as self-contained executables, to the GitHub Release, as rust-crate-release does with `assets`, `package-command`, and `artifact-check-command`. npr calls the build command `assets-command`, because `pack` already builds the packages and a NuGet package is the `.nupkg`, so `package-command` would read as a second pack command.

The Pack step runs `assets-command` after the consumer check, on the release commit, before the tag and any publication, with `SOURCE_DATE_EPOCH` set to the time of the release commit. The assets are optional, and nothing changes without them. Each glob must match a regular file. npr rejects symbolic links, duplicate names, and names of the packages, the inventory, or the bundle, and allows only names that GitHub keeps unchanged, since a rerun finds assets by name. It copies the files into `assets` in the artifact directory and writes `<id>-<version>.assets.json` beside them, named after the first package ID, since a release has one version but may have many packages. The inventory binds the release commit to each file's size and SHA-256, and is a release asset too. `artifact-check-command` runs against the copies, with their directory, the version, and the commit in placeholders and `NPR_` variables, and npr checks the digests again afterwards and before uploading, so the checked files are the ones published. Both commands must leave `git status` unchanged, the same check that hooks get.

The GitHub Release attaches the assets after the packages. Packages are replaced when their bytes differ, because nuget.org decides package identity by contents and every pack differs in bytes, but a release asset is never replaced: an attached asset with the same name must have the same SHA-256, and a different one stops the release before it changes anything.

## Downloads

`download` lists files that npr fetches after the release commit and before it packs, as rust-crate-release does before its package command. The Pack step runs them first, so a project item with `Pack="true"` can put them into a package and `assets` can select them, and `assets-command` is optional when there are downloads. Each entry has one source: the artifacts of the current workflow run, the assets of a published release of this repository, or an HTTPS file with a SHA-256. Every `into` must be ignored by Git, which `git check-ignore` decides with a probe file inside it, so directory patterns work before the directory exists, and must be empty or absent. The Guard step checks every directory, so a misconfigured one fails before validation, and the Pack step checks them again before it downloads anything, since a hook may have changed them. Files are written with `CreateNew`, so two downloads never replace each other, and ZIP entries that are not regular files or that leave the directory fail.

Each source is its own `DownloadEntry` subtype, `ArtifactDownload`, `ReleaseAssetDownload`, or `UrlDownload`, which validates its own keys and downloads its own files, and a shared writer never replaces a file and keeps every name inside its directory. `FileDownloader` follows redirects by hand: GitHub answers artifact and asset downloads with a redirect to signed storage, and the next request is a new one without the token, only to HTTPS, at most five times. The default HTTP client of `NprHost` follows redirects by itself, so downloads use a second shared client that does not. A host with its own client, such as the tests, uses that client, and .NET drops the authorization header if it follows redirects. Downloads stream into the artifact directory with a size limit, are checked against GitHub's size and digest, then move or extract into place. The artifact listing is paged and must report only the current run, and the `npr-release-*` artifacts of npr never match.

The GitHub clients are created only when an entry needs them, so a missing token, repository, or workflow run is reported only then. Artifacts come from `GITHUB_REPOSITORY` and `GITHUB_RUN_ID`, and release assets from the configured or discovered repository. The reusable `release.yml` requests `actions: read`, as the one of rust-crate-release does, so artifact downloads work with the reusable workflow. A called workflow cannot get a permission that its caller did not grant, so a caller that sets its permissions must grant `actions: read` too. npr keeps nothing between runs, so every run downloads again.

The simulated GitHub answers the artifact listing, artifact and asset downloads with redirects to `storage.example.com`, which refuses requests with a token, and `SimulatedServices` serves `files.example.com` for `url` downloads. Tests run in process against them, rather than against a loopback HTTP server, like the other simulators.

## Versions and Changelogs

Releases use stable `MAJOR.MINOR.PATCH` versions only. One MSBuild file sets the shared `<Version>` for every package: `version-file` in `npr.json`, or else the single `Directory.Build.props` or project file that sets it, skipping `bin`, `obj`, `node_modules` and hidden directories. The search prunes those directories instead of walking into them, because build output and Node.js packages can hold many times more files than the projects. npr fails when more than one file sets a version, or when the version has a condition or is computed from properties, because it could not then tell what it releases. Updates replace only the version text and keep the rest of the file byte for byte.

Changelog editing ignores headings inside fenced code and keeps the file's line endings. Intridea and Keep a Changelog are detected from release headings, and a file with both or neither is an error. Releasing a section already dated as that version returns it unchanged, so a release that stops after the changelog commit can run again.

`changelog-format` `github-release-notes` replaces the changelog with notes from an `IReleaseNotesProvider` in `ReleaseOptions`. The engine knows only that interface, so another generator, such as a command or an AI model, can plug in the same way. The engine then never reads or writes the changelog. The Prepare step calls the provider once, before it changes any file and after validation, like the changelog that it replaces, with the release tag, the commit the release starts from, and the highest stable `vX.Y.Z` tag reachable from that commit. Empty notes stop the release. The notes go into the message of the annotated release tag, after its `Release X.Y.Z.` subject and an empty line, and the tag ends with one more line break. Git keeps the message verbatim, and npr passes it in a file and reads it back with the same encoding, so the notes survive exactly, also on Windows and when they are long. The tag is immutable and is pushed with the release commit, so `npr release` after `npr prepare`, and a rerun on a tagged commit, read the notes from it and never call the provider again. A tag without notes is refused when a provider is set, and a tag with notes after the `Release X.Y.Z.` subject that npr writes is refused without one, rather than mixing sources. A tag with another message keeps its old meaning. The previous tag comes from the checkout's tags, which the workflow fetches with the whole history.

## Git

npr runs the `git` command line with argument lists, never a shell, and turns off credential prompts. In GitHub Actions it commits and tags as `github-actions[bot]`. The release commit and its annotated `vX.Y.Z` tag are pushed in one atomic push, so if another commit reached the branch first the remote rejects both and nothing moves. Before publishing, npr writes a Git bundle with the branch and tag as a recovery artifact, so a failed push never loses the release commit.

## Packages

npr packs once into an empty directory by adding `--output` to the pack command, and later steps use only those files. Every `.nupkg` and `.snupkg` must have the release version, package IDs must be unique, and each symbol package needs a matching package. `dotnet pack` writes the build time into zip entries, so two packs of the same commit differ in bytes but not in entry contents, and nuget.org adds a `.signature.p7s` entry to every package it accepts. npr therefore compares packages by a content digest: the SHA-256 of every entry name and its contents' SHA-256, sorted by name, without the signature.

The consumer check copies the packages into a local feed in a temporary directory outside the repository, with its own NuGet packages folder and empty MSBuild files that stop settings from the parent directories. A console project for the framework of the installed SDK references every library at its exact version and builds, and a tool manifest installs every tool. Packages of other types, such as templates, are reported as skipped. In a release, nuget.org stays available as a second source for dependencies outside the release, and tests use the local feed alone.

## nuget.org

npr talks to nuget.org with `HttpClient`. It pushes packages with `PUT /api/v2/package` and symbol packages with `PUT /api/v2/symbolpackage`, with the key in the `X-NuGet-ApiKey` header and `X-NuGet-Client-Version: 4.1.0`, which nuget.org requires on pushes. 201 and 202 mean published, and 409 Conflict means the version already exists, which the release then reconciles by comparing contents. npr never retries a push, because a push may have succeeded when its response was lost.

For trusted publishing, npr requests a GitHub OpenID Connect token for the `https://www.nuget.org` audience with `ACTIONS_ID_TOKEN_REQUEST_URL` and `ACTIONS_ID_TOKEN_REQUEST_TOKEN`, as [NuGet/login](https://github.com/NuGet/login) does. nuget.org matches the policy against the workflow that requested the token, which is the reusable `release.yml` for a consumer that calls it. It exchanges the token at `POST /api/v2/token` with the nuget.org username that created the policy, for a short-lived API key. Error messages never include tokens or keys.

Visibility is read from the flat container, `https://api.nuget.org/v3-flatcontainer/<id>/index.json`, where an unknown package is a 404 and versions are lowercase. Waiting for a version looks a fixed number of times with a fixed delay between looks, and reports a version that never appears instead of failing.

## GitHub

npr creates GitHub Releases with the REST API, as rust-crate-release does, rather than with `gh release` commands, so responses are structured and tests can answer them in process. The token comes from `GH_TOKEN`, then `GITHUB_TOKEN`, then `gh auth token`. The repository comes from `GITHUB_REPOSITORY` in Actions, or from a remote URL on GitHub.

The release is created after the tag is on GitHub, with the tag as its title and the changelog section or the retained generated notes as its notes, and the packages, symbol packages, and release assets as assets. A release from a listed branch other than the default branch is created with `make_latest` set to `false`, because GitHub would otherwise mark a patch to an older line as the latest release. A rerun does not change that state on an existing release. A rerun finds the release by tag and only a 404 creates a new one. A changed title or notes is updated, an asset whose GitHub SHA-256 digest matches the file is reused, and any other package with the same name is deleted and uploaded again, while a differing release asset stops the release. Other assets stay. Changes are never retried, and the first failure stops the release so that a rerun reconciles it.

`GitHubReleaseNotes` generates notes with `POST /repos/{owner}/{repo}/releases/generate-notes`, with `tag_name` set to the new tag, `target_commitish` to the commit the release starts from, and `previous_tag_name` to the previous release tag when there is one. It creates nothing on GitHub. GitHub always appends a `**Full Changelog**` comparison link, so the provider ignores that line when it checks that the notes are not empty, and keeps the body unchanged otherwise. It uses the same client, token, and API address as the GitHub Release, so tests answer it with `SimulatedGitHub`, which only answers `example.com`.

## Testing Package

`ReleaseTestProject` creates a temporary checkout with a bare `origin`, its own Git configuration, and a fixed clock, and runs `NprCli.Run` in process with hooks, as a runner would. Its environment simulates GitHub Actions with a workflow token and an API key, so a release creates the GitHub Release and commits as `github-actions[bot]`, and it uses a new artifact directory for each run. `SimulatedServices` routes requests to `SimulatedNuGetFeed`, `SimulatedGitHub`, and a token endpoint by host, and throws for any other host. The `gh` command is replaced with a Git command that fails, so a missing token fails the release instead of reading the user's credentials. The tests of npr use the same simulators.

## Dependencies

`npr` uses the .NET base class library only: `System.Text.Json` for configuration and registry responses, `System.IO.Compression` to read packages, and `HttpClient` for nuget.org, the token exchange, and the GitHub API. A small client of the few nuget.org endpoints keeps the tool free of dependencies and keeps the 201, 202, and 409 outcomes that the release reconciles, which `dotnet nuget push` and `NuGet.Protocol` hide or report differently. The simulated nuget.org encodes what is known about the real one, so a rule that nobody knows yet is found only by a real release. It runs `dotnet` and `git` as subprocesses, and `gh` only to read the token of a signed-in user.

## Benchmarks

The benchmarks use BenchmarkDotNet, the standard .NET benchmark library, for warmup, statistics, and memory allocation counts. They measure the phases that grow with a repository: editing a long changelog, finding the version file among many projects, and reading packages. They also measure `npr verify` end to end, since it reads every package and downloads each one from the feed. They do not measure `npr release` end to end, because `dotnet build` and `dotnet pack` dominate it. The benchmarks run in process, because BenchmarkDotNet cannot yet build a separate benchmark process for .NET 11. Inputs come from a fixed seed, so runs are comparable.

## Logo

The logo in `assets/logo.svg` is an original drawing of a package with an arrow rising above it, for a release. The SVG is its editable source and the README shows it directly, so there is nothing to render. Edit the SVG by hand and check it at 107 pixels wide, the size the README uses.
