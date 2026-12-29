# Design

`npr` releases every NuGet package of a .NET repository. It follows the [common design of Releases as Code](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md). This document has only what is particular to .NET and nuget.org, and where npr differs.

## Architecture

The `NuGetPackageRelease` library implements the release in `ReleaseEngine`. The `npr` command of the `nuget-package-release` tool is a `Program.cs` that calls `NprCli.Run`, because NuGet cannot reference a tool package as a library, and a runner needs the library to add hooks. `NuGetPackageRelease.Testing` holds the release test helpers. All three packages share one version, so npr releases itself. The composite `action.yml` and the reusable `release.yml` workflow run `npr` in GitHub Actions.

## Scope

- Every packable project shares one version, read from the single `<Version>` in `Directory.Build.props` or in the only project file that has one.
- One release publishes every `.nupkg`, and its `.snupkg` when there is one, under one tag and one GitHub Release.
- Publication uses nuget.org [trusted publishing](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#trusted-publishing), with a `nuget-api-key` secret as the fallback.

Non-goals are author signing, independent versions per package, private or alternative feeds, building container images, reserving package IDs, and managing nuget.org trusted publishing policies.

There are no [new package](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#new-packages) commands. nuget.org has [no API or command for trusted publishing policies](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing), and its [API](https://learn.microsoft.com/en-us/nuget/api/overview) has no resource for them or for reserving IDs. A policy that allows pushing new packages, with glob patterns, covers packages that do not exist yet. An [ID prefix](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) is reserved by email, and nuget.org [does not allow squatting an ID](https://learn.microsoft.com/en-us/nuget/nuget-org/policies/deleting-packages) with an empty package.

## Release Engine

`ReleaseEngine` runs the steps of the common [release order](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#release-order) as Capture, Prepare, Validate, Commit, Build, Tag, Publish, Push, Host, FloatingTags, Next, and Verify. Container registries are checked at the end of Build, and their images are published in Host after the GitHub Release. The push of the release commit and tag is one atomic push.

| Mode | Behavior |
| --- | --- |
| Release | All steps. On a commit that already has its tag, it skips Prepare and Commit and reuses that commit. |
| Prepare | Stops after Tag and leaves the release commit and tag local. |
| PreparePhase | Like Prepare, but the first half of a release, so a failure runs the failure callbacks. |
| PublishPhase | Continues in the same checkout. It requires the tag at HEAD, repeats the capture checks, checks every file against the manifest, rejects other files in `packages` and `assets`, reads the packages with `Packer.Read`, and runs Publish through Verify without packing again. Hooks of earlier steps do not run again. |

The Tag step writes `release.json`, a manifest of the version, release commit, branch, and the SHA-256 of every package, release asset, and the Git bundle.

The artifact directory holds the packages, the consumer project, the release assets, the bundle, the manifest, and downloaded packages. It must be empty and outside the repository, except that the publish phase reads the directory of the prepare phase. npr compares the paths, and also asks Git for the repository of the closest existing parent, which catches a path that reaches the repository through a symbolic link.

## Versions and Changelogs

[Versions](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#versions) are `MAJOR.MINOR.PATCH` with an optional SemVer prerelease, compared by SemVer precedence in `ReleaseVersion`. nuget.org ignores build metadata. The version file is `version-file` in `npr.json`, or else the single `Directory.Build.props` or project file that sets `<Version>`. The search prunes `bin`, `obj`, `node_modules`, and hidden directories, because they can hold many times more files than the projects. npr fails when more than one file sets a version, or when the version has a condition or is computed from properties. Updates replace only the version text and keep the rest of the file byte for byte.

A [version or release reference](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#version-and-release-references) is a file and a regular expression with one capture group, not a template, so a C# constant, a README command, and a YAML snippet are handled alike. Each line is matched on its own, which keeps line endings and makes `^` and `$` mean a line. A file keeps its encoding and byte order mark. A [glob](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#file-globs) skips files that are not UTF-8, while a file named literally may also be UTF-16 or UTF-32 with a byte order mark, and does not have to be tracked by Git. Unlike the common design, a release also sets release references for a prerelease, so one in a workflow file stops a prerelease too. A channel does not set them, so it does not stop.

The [semantic workflow](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#semantic-releases) chooses the version in Capture, so every later step is the same as in a numeric release. `ConventionalCommits` reads the commits with case-sensitive types, revert pairs, and topological order. A rerun on the release commit keeps the version of its tag, so it never chooses again from history that now includes the release. Without a release tag it releases `1.0.0`, and `next-version` defaults to `disabled`.

Capture refuses a new version that is not higher than every release tag in the history of the branch, in every workflow. A tag at HEAD makes the run a rerun, which skips the check.

A workflow rerun checks out the commit that the release started from, not the release commit that the failed run pushed. npr recognizes it when the remote has the tag of the version, the branch contains the tagged commit, and that commit is `Release <version>.` made from HEAD. It moves the local branch to the release commit and finishes the release. A branch that has moved past the release commit is allowed only then, and only without a higher release tag. Any other tag is refused. No next development version is committed when the branch already has another version after the release commit, and its `Next` hooks then do not run. When the branch has other commits and still has the released version, the rerun publishes and creates the release, then fails at the next development version, as a first run does. A run that succeeded can be rerun in the same way. It builds again and runs validation, hooks, and callbacks again, keeps the published packages, pushes symbols again, and brings the GitHub Release title, notes, and packages up to date. Like `prepare`, it leaves the local branch at the release commit. Tags on other branches belong to other lines, and channel tags belong to no branch. A new channel prerelease is compared in the same way with the stable releases only, up to the tip of the branch, since its source may be an older commit.

[Tag-only releases](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#tag-only-releases) follow the common design. `Git.SourceOf` reads the `Branch-Updates` trailer and is the one place that decides which commit of the branch a release was made from. Version comparison, the start of notes and semantic commits, and reruns all use it. A tag-only release pushes its tag with the code of a channel build. Its semantic workflow also needs a dated changelog section, because npr takes the notes of a semantic release from the changelog or from GitHub, not from the commits.

[Releases through pull requests](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#releases-through-tags-and-pull-requests) use the same code with the `Branch-Updates: pull-request` trailer. `ReleasePullRequests` has all that they add: the wait for the last pull request, the `release/` branch, and the pull request itself. It has its own GitHub client in `ReleaseOptions`, because a release may need it without a GitHub Release. The release commit and the next version commit are made in the checkout, which then returns to the commit it started from.

With `github-release-notes`, the engine asks an `IReleaseNotesProvider` in `ReleaseOptions` for the [notes](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#github-release-notes), before it changes a file. Another generator can plug in the same way. The notes follow the `Release X.Y.Z.` subject and an empty line in the annotated tag message, which npr passes to Git in a file so they survive exactly, also on Windows and when long. A tag without notes is refused when a provider is set, and a tag with notes is refused without one, rather than mixing sources.

`MarkdownSection` is a public helper for hooks, which the release never calls. It finds headings with its own line scan rather than a CommonMark parser, to avoid a dependency. The scan skips fenced and indented code, block quotes, list items, and HTML blocks, and counts setext headings as section ends.

## Validation, Hooks, and Callbacks

Prepare leaves its changes uncommitted, and validation runs on them. A failure before the release commit puts back the files that Prepare and its hooks changed, from HEAD. Other changes, such as new files, stay for a person to look at, since npr cannot tell whether they are wanted. The engine compares the contents of changed files around validation, and around hooks that may not change files, since the status of an edited file does not change when it is edited again.

The release and development commits add every file, so Validate fails when its commands left changes. For new files the error names the `.gitignore` lines to add: one unanchored line for a known output directory at any depth, such as `bin/` or `TestResults/`, and an anchored, escaped line for any other path. The check reads `git status -z`, so paths that Git quotes are exact.

npr checks the working tree after every [hook](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#hooks-and-callbacks) that may not change files. `OnSuccess` and `OnFailure` hooks run before the `success-command` and `failure-command` settings, which get the outcome in `NPR_` variables. A prepare phase runs only the failure callbacks. A failing success callback fails the command, so a lost notification is seen, and its message says that the release is complete. The workflows take no callback inputs, so an error before the engine runs, such as setting up .NET or reading `npr.json`, runs no callback.

## Command Line

`--root` is relative to the working directory, and `--config` and `--artifact-directory` are relative to the root. Without `--artifact-directory`, npr creates an `npr-<guid>` directory in `RUNNER_TEMP`, or in the system temporary directory outside Actions.

A successful `npr prepare` or `npr release` writes one JSON object to standard output, and progress and errors go to standard error. The exit code is 0 on success, including a version that nuget.org did not show in time, 1 when the release fails, and 2 for a usage error. Unlike `npr release`, `npr verify` exits with 1 when nuget.org does not serve a package in time, because checking is its only job.

In GitHub Actions, npr reads the repository from `GITHUB_REPOSITORY`. Release reads `NUGET_API_KEY` when it is set and not empty, and otherwise exchanges an OpenID Connect token for the `NUGET_USER` account, only when it first publishes. A remote that is not on GitHub releases without a GitHub Release, with a message on standard error.

`npr preflight` runs the Capture step and the [preflight](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#preflight) checks, including the changelog notes. It reports all problems at once. It runs no hooks and never starts the runner, so it checks the download directories outside Capture. An API key cannot be checked, since nuget.org has no endpoint that only checks a key. Branch rules come from `rules/branches/{branch}`, which lists only active rules, and npr matches tag rulesets against `refs/tags/vX`. The rulesets come from `github-repository` or the remote's repository, not from `GITHUB_REPOSITORY`, since they apply to the remote that a release pushes to.

`npr verify` does not read the version file, so it works after the next development version is pushed. It reports symbol packages as `not-checked`, since nuget.org does not serve them. It reads `floating-tags` from the `npr.json` of the release commit, because the artifact directory keeps no record of a finished release.

`NprCli.Run` takes an `NprHost` with the environment, working directory, process runner, HTTP client, service addresses, clock, and hooks, so a runner can add hooks and tests can run the command against simulated services.

When `npr.json` names a `runner`, `npr prepare` and `npr release` start it in the repository root instead of releasing, with the command, the absolute `--root`, and the other options. npr passes its standard output and exit code through, and forwards standard error line by line. The runner's environment has `NPR_RUNNER=1`, so a runner that calls `NprCli.Run` releases instead of starting itself again. A runner is an argument list for a consumer's console project, for custom code that commands cannot express.

## GitHub Actions

The composite `action.yml` sets up .NET, builds `npr` from the action's own checkout with the action's `global.json`, and runs `npr prepare`, `npr preflight`, both for a dry run, `npr release --phase preflight`, or `npr release --phase prepare`, with the artifact directory `npr-release` in `RUNNER_TEMP`, so it runs once per job. It then uploads the `npr-release-<run>-<attempt>` artifact, kept for 30 days, also when preparation fails, without compression because packages are compressed. A release ends with `npr release --phase publish` and the artifact ID of the upload. The action passes its token to every command, because preparing GitHub release notes needs it.

The action is split into phases because only actions get the credentials to upload an artifact. `PreservedArtifact` then [checks the upload](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#preservation) through the public REST API: its name, run, size, and `sha256:` digest, and every ZIP entry against the manifest, both ways. GitHub may not find an artifact right after its upload finished, so a 404 for the artifact or its ZIP is tried 6 times, 5 seconds apart. Nothing else is retried. The name includes the attempt, and the run must match, because jobs of one run may upload artifacts with the same name. The artifact may be at most 1 GiB, the download limit. The publish step runs unless the job was canceled, and fails inside the engine without an artifact ID, so a failed upload runs the failure callbacks. Outside Actions the publish phase needs no artifact ID and checks only the manifest. It reads the packages again by path after the checks, a window that only the job's own steps can write to.

[Attestations](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#attestations) run `actions/attest` after the upload and before publishing. The action passes names and SHA-256 from `release.json` as `subject-checksums`, not paths, because the attest action splits and globs paths, and an asset name may hold a comma or a glob character. The publish phase fails when attestations are asked for without an attestation ID. The bundle is not attested, because it is not published. `release.json` also lists each container image that the release will publish, with the digest of the index that the registry will get. Prereleases and channels publish no image, so they list none. The publish phase builds each index again from the retained files, and publishes nothing when it differs from the attested one. `npr verify` never builds an index again, because another .NET runtime can compress plain layers to other bytes. It downloads the manifest under the version tag, checks that the SHA-256 of the bytes is the digest in `release.json`, and gives `gh` those bytes as a file, so `gh` needs no registry login. The images in `release.json` must be exactly those that the configuration of the release commit publishes, so an older or edited `release.json` cannot skip one. With attestations, `npr verify` therefore does not fall back to the current configuration. The library of a custom `runner` writes `release.json`, so images are attested only when the runner also uses 0.4.0. The action does not fail without `images`, so that an older runner keeps working. The reusable workflow declares no permissions, because GitHub checks a declared block against every caller, and `attestations: write` would then fail callers that do not attest.

`actions/attest` takes one `sbom-path`, so the `sbom` kind is a second step with the same subjects. With an empty path, that action signs provenance instead. The prepare step therefore fails when `release.json` names no SBOM, and the second step does not run without a path. The publish phase needs an ID for each kind that was asked for. The action passes `--attestations` to the preflight and prepare phases only for `sbom`, so a project whose `runner` still has an older npr keeps working with `build-provenance` alone.

The phases are `--phase prepare|publish` of `npr release`, since `npr prepare` has its own meaning and runs no callbacks. The action passes every input through environment variables.

`release.yml` checks out the calling repository with full history and the workflow token, and the release tool at `tool-ref` without credentials. GitHub gives a called workflow no reliable way to read its own ref, so the caller passes its tag as `tool-ref`. A concurrency group per repository queues releases. A `release-preflight` step runs before the release step, except in a dry run, which runs its own. It is `release --phase preflight`, so a problem runs the failure callbacks once, and the release step is skipped. The nuget.org documentation does not say whether a trusted publishing policy matches the caller's workflow or `release.yml`. The composite action, used in the caller's job, avoids the question.

The workflow has no branch condition, since the engine checks the branch, remote tip, and tag, so a release from a [maintenance branch](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#release-branches) needs no workflow change. The Test workflow runs the action in preflight, and then dry-run or prepare, against a local repository on Linux, on Windows, and in the .NET SDK container, without contacting nuget.org.

## Configuration

`npr.json` is an optional data-only [configuration](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#configuration) file. [Configuration](docs/configuration.md) lists every setting. Parsing is strict, so a typo never falls back to a default. Paths stay inside the repository and never pass through symbolic links. On a listed branch other than the default, the tip check, the bundle, and every push use that branch, and versions come from its own version file.

## Release Assets and Downloads

[Release assets](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#release-assets) use `assets`, `package-command`, and `artifact-check-command`. The `pack` setting builds the NuGet packages, and `package-command` builds the other files. It runs in the Build step, after the consumer check, with `SOURCE_DATE_EPOCH` set to the time of the commit the release started from. The inventory is `<id>-<version>.assets.json`, named after the first package ID, since a release may have many packages. Attached packages are replaced when their bytes differ, because nuget.org decides package identity by contents and every pack differs in bytes. A stable release without `nuget` has no other copy, so it never replaces a package with other contents.

The [SBOM](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#sbom) is one more asset, named or generated by `sbom`. Unlike `assets`, a path needs no `artifact-check-command`, since npr checks its format. The checks are those of `actions/attest`, so the attestation does not fail on a file that the release accepted. The release checks, attaches, and signs the retained copy, and `release.json` names it. Every release and channel publishes packages, so with `sbom` every one has an SBOM. An SBOM is never an image, even when an image glob such as `*` matches it. `npr verify` reads the predicate type from the SBOM in the artifact directory, and one attestation of each file and image must hold that SBOM. The others can come from a release that failed and ran again. It compares JSON values and not bytes, because signing goes through JavaScript, which writes `10.0` as `10`. For the same reason it compares numbers as doubles, which `JsonElement.DeepEquals` does not. `gh` fetches only 30 attestations by default, so npr asks for 1000, the most it allows. It also removes `CLICOLOR_FORCE` and `GH_FORCE_TTY` for `gh`, which color the JSON even in a pipe.

A [generated SBOM](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#generated-sbom) comes from the `CycloneDX` .NET tool, which npr installs with `dotnet tool install` at one exact version, so npr itself keeps no dependencies. The tool runs once for each package in the Build step, on a copy of the `project.assets.json` that `pack` restored, next to an empty project. It would otherwise restore again, write into `obj`, or skip a project that looks like a test. It contacts nuget.org at every start, also when it needs nothing from there, so npr gives it an empty directory as its source. `NUGET_PACKAGES` is the folder from the restore. With fallback folders, npr copies the descriptions of the packages into one folder, because the tool reads only one. npr removes the packages that only the build used from the copy. The tool can do that too, but it keeps an analyzer that has a dependency, and drops one that the `.nuspec` names. It gets no publishing credentials. The installation keeps the environment, because a private NuGet source may need a token from it. npr finds the restore by package ID, so a package without exactly one project in the checkout stops the release. A file that is not a restore, such as a test fixture, matters only when a package has none.

The .NET runtime of a self-contained tool is not among the restored packages. NuGet lists runtime packs as downloads, but also those that the package does not ship, and not those that the SDK contains. The `.deps.json` file in the package names exactly what it ships, so npr reads that. When a tool ships a runtime that no file names, the release stops, because an SBOM without it would be wrong and nothing would say so.

npr then merges the documents, sorts them, and sets the time and serial number. It marks every component as `required`. The tool marks what an analyzer depends on as `excluded`, although the package can ship it. The analyzers that only the build used are already gone from the copy of the restore. The serial number is a version 8 UUID from the SHA-256 of the rest. A referenced project that is also released becomes a reference to its package. `npr.json` does not list the packages, so the main component is the first by package ID, as in the inventory of the assets. Every npr release publishes packages, so there is always something to describe. Images and assets are refused, because npr does not know what they contain. That also means that no other asset can take the name `sbom.cdx.json`.

[Downloads](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#downloads) run at the start of the Build step, so a project item with `Pack="true"` can package them and `assets` can select them. Unlike the common design, every run downloads again, even in the same attempt, and each `into` must be empty. Capture checks every `into` with `git check-ignore` on a probe file inside it, so directory patterns work before the directory exists. Build checks again, since a hook may have changed them.

Each source is a `Download` subtype, `ArtifactDownload`, `ReleaseAssetDownload`, or `UrlDownload`, and a shared writer creates files with `CreateNew`. `FileDownloader` follows redirects by hand: GitHub redirects downloads to signed storage, and the next request goes without the token, only to HTTPS, at most five times. The default HTTP client follows redirects itself, so downloads use a second one that does not. Downloads stream into the artifact directory with a size limit, are checked against GitHub's size and digest, then move or extract into place. The artifact listing is paged and must report only the current run.

## Prerelease Channels

npr releases [channels](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#prerelease-channels) through the same engine and workflow as releases.

- A channel also builds listed maintenance branches. A detached HEAD builds the branch that started the run when it is a release branch, and the default branch otherwise, as in `npm-package-release`. When `branches` leaves out the default branch, the first listed branch takes its place. That branch is `workflow_run.head_branch` of the event payload after CI, and the ref otherwise. The library takes it as `ReleaseOptions.SourceBranch`.
- npr detaches HEAD before any hook runs, commits the version file and version references, tags, and pushes only the tag.
- The tag's commit has the built commit as its parent. That is how a rerun finds its tag instead of taking a new number. It is also how npr refuses a commit older than the newest build of the channel, of any base version, which a late CI run would otherwise number after newer code. A build of another release branch belongs to another line and does not count. The parents come from one `git rev-list` call, and tags from `git ls-remote`, since a checkout's tags may be stale.
- Names exclude `major`, `minor`, and `patch`, which a version may mean.
- The workflow checks out the `head_sha` of a triggering `workflow_run`, because the event's ref is the newest commit of the branch, which CI may not have tested.
- The concurrency group is keyed by the version input, so a channel run never cancels a pending release. A version has a dot and a channel name never does. A release and a channel build may overlap, and each capture step catches a tag that the other pushed.
- GitHub generates notes from the previous tag of the channel, or the last stable tag when higher, and accepts notes without merged pull requests, since every push builds.
- `keep` runs after the release succeeds, so a failed deletion leaves a complete release. It looks up releases by tag, from the highest older build down, at most 20 per run, to stay below GitHub's rate limits.
- A channel that publishes to nuget.org keeps its tags, because the packages point at the tagged commits, which are on no branch. Its pruning therefore only ever looks at the 20 highest older builds.

## Git

npr runs `git` with argument lists and turns off credential prompts. It uses the [Git identity](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#git-and-tags) of the GitHub Actions bot only in Actions, and Git's own elsewhere. Before publishing, it writes a Git bundle with the branch and tag, so a failed push never loses the release commit.

[Floating tags](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#floating-tags) are lightweight and pushed in one atomic push, with a `--force-with-lease` for each that names the object npr read, or no object for a new tag.

## Packages

npr adds `--output` to the pack command and packs once into an empty directory. Every `.nupkg` and `.snupkg` must have the release version, package IDs must be unique, and each symbol package needs a matching package.

`dotnet pack` writes the build time into zip entries, and nuget.org adds a `.signature.p7s` entry to every package. npr therefore compares packages by a content digest: the SHA-256 of every entry name and its contents' SHA-256, sorted by name, without the signature.

The content audit compares each `.nupkg` with Git at the release commit. A NuGet package holds build output, so it skips `lib/`, `ref/`, `runtimes/`, `analyzers/`, `tools/`, and `tasks/`, compiled files anywhere, and NuGet metadata. A package does not record the source of each entry, so npr matches by Git object ID, computed in the repository's object format, also trying the bytes without carriage returns before line feeds. Any blob with the same bytes passes, so the audit proves where the bytes came from but not from which path. It does not require every Git file in the package. `generated-files` of `["**"]` turns it off.

The consumer check copies the packages into a local feed outside the repository, with its own NuGet packages folder and empty MSBuild files that stop settings from parent directories. A console project references every library at its exact version and builds, and a tool manifest installs every tool. Other package types are reported as skipped. In a release, nuget.org stays a second source for outside dependencies, and tests use the local feed alone.

## nuget.org

- Packages are pushed with `PUT /api/v2/package` and symbols with `PUT /api/v2/symbolpackage`, with the `X-NuGet-ApiKey` header and `X-NuGet-Client-Version: 4.1.0`, which nuget.org requires. 201 and 202 mean published, and 409 means the version exists, which the release reconciles by comparing contents. nuget.org never overwrites or deletes a version.
- Trusted publishing requests an OpenID Connect token for the `https://www.nuget.org` audience, as [NuGet/login](https://github.com/NuGet/login) does, and exchanges it at `POST /api/v2/token` with the username of the policy's creator for a short-lived key. nuget.org matches the policy against the workflow that requested the token. Errors never include tokens or keys.
- Visibility is read from the flat container, `https://api.nuget.org/v3-flatcontainer/<id>/index.json`, where an unknown package is a 404 and versions are lowercase.

## GitHub

npr uses the REST API, not `gh`, so responses are structured and tests can answer them in process. The token comes from `GH_TOKEN`, then `GITHUB_TOKEN`, then `gh auth token`. The repository comes from `GITHUB_REPOSITORY` in Actions, or from a GitHub remote URL.

A rerun finds the [GitHub Release](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#github-releases) by tag, and only a 404 creates one. Before creating one, npr waits until GitHub shows the pushed tag, up to 6 times 5 seconds apart, since GitHub would create a missing tag on the default branch. It does not send `target_commitish`, which needs workflow permission when the workflows of the commit differ from the default branch. It updates a changed title or notes, reuses an asset with a matching SHA-256 digest, deletes and uploads again any other package with the same name, stops on a differing release asset, and leaves other assets. A release from a listed non-default branch is created with `make_latest` set to `false`, and a rerun does not change that on an existing release.

`GitHubReleaseNotes` calls `POST /repos/{owner}/{repo}/releases/generate-notes` with the new tag, the commit the release starts from, and the highest stable `vX.Y.Z` tag reachable from it, from the checkout's tags. GitHub always appends a `**Full Changelog**` link, so npr ignores that line when it checks for empty notes, and keeps the body unchanged.

## Container Images

[Container images](https://github.com/dblock/releases-as-code/blob/master/DESIGN.md#container-images) are set by `containers` with an explicit `container` destination, so `destinations` names every place a release goes. npr is its own OCI registry client, so a release job needs only `packages: write`, with no Docker or Podman.

`ContainerImage` reads a `docker save` or OCI layout archive through its `manifest.json`, checks the digests, and writes the manifest and index itself, so the same files give the same digests. It compresses plain layers with gzip without a time or a system, and pushes compressed layers as they are. Another .NET runtime may compress plain layers to other bytes, so a rerun on it stops, because the version tag holds another digest.

The check builds each index at the end of packing, in every mode. In each registry npr writes the missing blobs, the manifests, and the index, plans the tags again because uploads take a while, writes them, and reads each back. Tags are not atomic, so a release that lands between that plan and a tag write is not detected. The workflow's concurrency group queues the releases of a repository.

`ContainerRegistry` sends a login only to the registry origin, with `Basic`, and to the HTTPS token service that a `Bearer` challenge names. Both parsing and the publisher refuse `github-token` for a host other than `ghcr.io`, so settings built in code are covered too. GitHub Enterprise Server is not supported. Upload locations and tag pages must be on the registry origin, the HTTP client uses no proxy, a response body over 4 MiB is not read, the only retry is one login after a 401, and errors hold no URL or secret. Only a 404 means a repository has no tags. A login asks for `pull,push`, and only `npr verify` asks for `pull`. `ghcr.io` gives an anonymous client a token for `pull` and refuses one for `pull,push`, so a public image can be verified without a login. The preflight and the check before publishing ask for `pull,push` although they only read. So `ghcr.io` stops a release without a login before the packages are published. Docker Hub and Quay answer an anonymous request for `pull,push` with a token that only allows `pull`, so npr itself refuses to ask for `pull,push` when a variable that an entry names is not set.

## Testing Package

`ReleaseTestProject` creates a checkout with a bare `origin`, its own Git configuration, and a fixed clock, and runs `NprCli.Run` in process with hooks. Its environment simulates GitHub Actions with a workflow token and an API key, with a new artifact directory for each run. `SimulatedServices` routes requests by host to `SimulatedRegistry`, `SimulatedReleaseHost`, a token endpoint, and `files.example.com`, and throws for any other host. `SimulatedReleaseHost` redirects downloads to `storage.example.com`, which refuses a token. The `gh` command is replaced with a Git command that fails, so a missing token fails instead of reading the user's credentials. The tests of npr use the same simulators.

## Dependencies

npr uses only the .NET base class library at run time. A small client of the few nuget.org endpoints keeps the 201, 202, and 409 outcomes, which `dotnet nuget push` and `NuGet.Protocol` hide or report differently. The simulated nuget.org encodes what is known about the real one, so an unknown rule is found only by a real release. npr runs `dotnet` and `git` as subprocesses, and `gh` only to read the token of a signed-in user and to verify attestations.

## Benchmarks

The benchmarks use BenchmarkDotNet and measure the phases that grow with a repository: editing a long changelog, finding the version file, reading packages, and `npr verify` end to end. `npr release` is not measured, because `dotnet build` and `dotnet pack` dominate it. They run in process, because BenchmarkDotNet cannot yet build a separate benchmark process for .NET 11. Inputs come from a fixed seed, so runs are comparable.

## Logo

`assets/logo.svg` is an original drawing of a package with an arrow rising above it. It is the editable source, and the README shows it directly.
