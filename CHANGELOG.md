# Changelog

## 0.3.0 (Next)

- [#44](https://github.com/dblock/nuget-package-release/pull/44): Add `containers` and the `container` destination, which push the images of release assets to container registries, without Docker. The GitHub token goes only to `ghcr.io` - [@dblock](https://github.com/dblock).
- Your contribution here.

## 0.2.0 (2026/12/19)

- [#23](https://github.com/dblock/nuget-package-release/pull/23): Correct the first release steps: the policy names `release.yml` and lists the package IDs, and new packages take minutes to appear - [@dblock](https://github.com/dblock).
- [#24](https://github.com/dblock/nuget-package-release/pull/24): Add the `branches` setting, which releases patch versions from listed maintenance branches without replacing the latest GitHub Release - [@dblock](https://github.com/dblock).
- [#25](https://github.com/dblock/nuget-package-release/pull/25): Add `changelog-format` `github-release-notes`, which publishes the release notes that GitHub generates from merged pull requests instead of a changelog, and keeps them in the release tag for reruns - [@dblock](https://github.com/dblock).
- [#26](https://github.com/dblock/nuget-package-release/pull/26): Add `assets`, `assets-command`, and `artifact-check-command`, which build, check, and attach project-built files to the GitHub Release, with a SHA-256 inventory, and never replace a differing attached file - [@dblock](https://github.com/dblock).
- [#27](https://github.com/dblock/nuget-package-release/pull/27): Add `download`, which downloads workflow artifacts, release assets, and pinned files before packing, so packages and release assets can include files built elsewhere. The reusable `release.yml` now requests `actions: read`, which breaks callers that set their permissions until they grant it too - [@dblock](https://github.com/dblock).
- [#29](https://github.com/dblock/nuget-package-release/pull/29): Add the `runs-on`, `container`, and `system-setup-command` inputs to the reusable `release.yml`, which run the release job on a pinned runner and container image - [@dblock](https://github.com/dblock).
- [#30](https://github.com/dblock/nuget-package-release/pull/30): Add `npr preflight` and the `dry-run` input of `release.yml`, which check the guard, the changelog, push access, nuget.org trusted publishing, and GitHub rulesets without changing anything - [@dblock](https://github.com/dblock).
- [#31](https://github.com/dblock/nuget-package-release/pull/31): Audit each package against Git at the release commit: every file that is neither build output nor NuGet metadata must be committed or downloaded, or listed in `content-audit-allow`, and `["**"]` turns the audit off - [@dblock](https://github.com/dblock).
- [#32](https://github.com/dblock/nuget-package-release/pull/32): Add `success-command` and `failure-command`, and the `OnSuccess` and `OnFailure` hooks, which run once after a release succeeds or fails - [@dblock](https://github.com/dblock).
- [#33](https://github.com/dblock/nuget-package-release/pull/33): Stop a release when validation leaves files in the checkout, which the release commit would include, and name the `.gitignore` lines to add - [@dblock](https://github.com/dblock).
- [#34](https://github.com/dblock/nuget-package-release/pull/34): Add `"workflow": "semantic"`, which chooses the release version from the Conventional Commits since the last release tag - [@dblock](https://github.com/dblock).
- [#35](https://github.com/dblock/nuget-package-release/pull/35): Add `version-references` and `release-references`, which keep the version in other files in step with the release - [@dblock](https://github.com/dblock).
- [#36](https://github.com/dblock/nuget-package-release/pull/36): Release in two phases in GitHub Actions: the action prepares, uploads the `npr-release-*` artifact, downloads it again through the REST API, and publishes only when its run, attempt, digest, and bytes match the prepared files. `npr release --phase prepare|publish` runs the phases locally - [@dblock](https://github.com/dblock).
- [#37](https://github.com/dblock/nuget-package-release/pull/37): Add the `attestations` input of the reusable workflow and the composite action. With `build-provenance`, it attests every package, release asset, and the inventory before publication. `npr verify --attestations build-provenance` checks them with `gh attestation verify`. The reusable `release.yml` no longer declares permissions, so callers must declare `actions: read`, `contents: write`, and `id-token: write`, plus `attestations: write` with `attestations` - [@dblock](https://github.com/dblock).
- [#38](https://github.com/dblock/nuget-package-release/pull/38): Release SemVer prerelease versions, such as `1.2.0-rc.1`, as nuget.org prereleases and GitHub prereleases that never become the latest, with their own changelog section and `1.2.0-rc.2` as the next version - [@dblock](https://github.com/dblock).
- [#39](https://github.com/dblock/nuget-package-release/pull/39): Add `channels`, which release a GitHub prerelease such as `1.2.0-next.14` from each passing build of the default branch when the release version is a channel name, such as `next`. The tag is on a release commit that is never pushed to a branch, and the changelog stays unchanged - [@dblock](https://github.com/dblock).
- [#40](https://github.com/dblock/nuget-package-release/pull/40): Add the `destinations` of a channel, so a channel can publish its prereleases to nuget.org, besides or instead of GitHub - [@dblock](https://github.com/dblock).
- [#41](https://github.com/dblock/nuget-package-release/pull/41): Add the `keep` setting of a channel, which deletes the GitHub prereleases and tags of older builds - [@dblock](https://github.com/dblock).
- [#42](https://github.com/dblock/nuget-package-release/pull/42): Record in `AGENTS.md` that public parameters take values that say what they mean, not booleans - [@dblock](https://github.com/dblock).
- [#43](https://github.com/dblock/nuget-package-release/pull/43): Replace `github-release` in `npr.json` with `destinations`, which defaults to `["nuget", "github"]`. This is a breaking change: replace `"github-release": false` with `"destinations": ["nuget"]`, and remove `"github-release": true`. In the library, use `NprConfig.Destinations` or `ReleasesOnGitHub` instead of `NprConfig.GitHubRelease` - [@dblock](https://github.com/dblock).

## 0.1.0 (2026/12/08)

- [#2](https://github.com/dblock/nuget-package-release/pull/2): Add stable versions, Intridea and Keep a Changelog editing, `<Version>` file discovery, and strict `npr.json` settings - [@dblock](https://github.com/dblock).
- [#4](https://github.com/dblock/nuget-package-release/pull/4): Add the Git operations a release needs, including atomic branch and tag pushes and recovery bundles - [@dblock](https://github.com/dblock).
- [#5](https://github.com/dblock/nuget-package-release/pull/5): Pack once, read package metadata and content digests, and verify packages in a temporary consumer - [@dblock](https://github.com/dblock).
- [#6](https://github.com/dblock/nuget-package-release/pull/6): Add a nuget.org client that pushes packages, exchanges trusted publishing tokens, and waits for published versions - [@dblock](https://github.com/dblock).
- [#7](https://github.com/dblock/nuget-package-release/pull/7): Add a GitHub client that creates or reconciles the GitHub Release and its assets - [@dblock](https://github.com/dblock).
- [#8](https://github.com/dblock/nuget-package-release/pull/8): Add the release engine with hooks around each step, reruns that reconcile Git and nuget.org, and simulated nuget.org and GitHub in tests - [@dblock](https://github.com/dblock).
- [#9](https://github.com/dblock/nuget-package-release/pull/9): Add the `npr prepare` and `npr release` commands with JSON results and trusted publishing credentials - [@dblock](https://github.com/dblock).
- [#10](https://github.com/dblock/nuget-package-release/pull/10): Add the read-only `npr verify` command, which checks that nuget.org serves the retained packages of a release - [@dblock](https://github.com/dblock).
- [#11](https://github.com/dblock/nuget-package-release/pull/11): Add the `runner` setting, which starts a project that runs npr with its own hooks - [@dblock](https://github.com/dblock).
- [#12](https://github.com/dblock/nuget-package-release/pull/12): Add the composite `action.yml` and the reusable `release.yml` workflow - [@dblock](https://github.com/dblock).
- [#13](https://github.com/dblock/nuget-package-release/pull/13): Publish the library as the `NuGetPackageRelease` package, so a runner can reference it - [@dblock](https://github.com/dblock).
- [#14](https://github.com/dblock/nuget-package-release/pull/14): Add the `NuGetPackageRelease.Testing` package, which releases a project against a local Git remote and simulated nuget.org and GitHub - [@dblock](https://github.com/dblock).
- [#15](https://github.com/dblock/nuget-package-release/pull/15): Release npr with its own `Publish` workflow - [@dblock](https://github.com/dblock).
- [#16](https://github.com/dblock/nuget-package-release/pull/16): Add a logo - [@dblock](https://github.com/dblock).
- [#17](https://github.com/dblock/nuget-package-release/pull/17): Check the code examples in the documentation - [@dblock](https://github.com/dblock).
- [#18](https://github.com/dblock/nuget-package-release/pull/18): Add benchmarks - [@dblock](https://github.com/dblock).
- [#19](https://github.com/dblock/nuget-package-release/pull/19): Find the version file faster by not walking into build output, Node.js packages, and hidden directories - [@dblock](https://github.com/dblock).
- [#20](https://github.com/dblock/nuget-package-release/pull/20): Rewrite the README for first-time users, with the steps of a first release, and move the settings, hooks, and limitations into `docs/` - [@dblock](https://github.com/dblock).
- [#21](https://github.com/dblock/nuget-package-release/pull/21): Add examples of hooks that update version pins, audit packages, and send notifications, as documentation and as a tested `examples/` project - [@dblock](https://github.com/dblock).
- [#22](https://github.com/dblock/nuget-package-release/pull/22): Send the client version that nuget.org requires to push packages, and enforce it in the simulated nuget.org - [@dblock](https://github.com/dblock).
