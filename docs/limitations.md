# Limitations

- Every package shares one version, `MAJOR.MINOR.PATCH` with an optional SemVer [prerelease](configuration.md#prereleases) and no build metadata. The semantic workflow releases only stable versions.
- npr publishes packages to nuget.org only, and does not sign them or container images. It pushes [container images](configuration.md#container-images) from image files, but does not build them. `npr verify` checks registries only with [`--attestations`](command-line.md#verify).
- A trusted publishing policy lists the packages it covers, so add the ID of every package, or a glob such as `Example.*`, to the policy before its first release. nuget.org accepts IDs that do not exist yet.
- npr cannot create or change [trusted publishing policies](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing), which are added on the nuget.org website, and cannot reserve package IDs. No package needs to exist first, because the first release creates it. An [ID prefix](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) is reserved by email.
- nuget.org matches a policy against the workflow that runs the publishing. When you call the reusable `release.yml`, the policy's workflow file is `release.yml`. When you use the action in your own job, it is that job's workflow file.
- nuget.org validates new packages before it serves them, so a release can report them as `not-visible` for several minutes. Run [`npr verify`](command-line.md#verify) later to check.
