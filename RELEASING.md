# Releasing

This document is provisional. Release automation does not exist yet, and nothing here authorizes publishing.

`npr` will release itself with its own workflow. Until then, no version of `nuget-package-release`, `NuGetPackageRelease`, or `NuGetPackageRelease.Testing` is published to nuget.org.

## Version

The version lives in `Directory.Build.props`. The `## <version> (Next)` heading in the changelog carries the same version.

## Validation

Run the commands in [Contributing](CONTRIBUTING.md), including packing and checking the exact packages with `scripts/check-package.cs`.

## Publication

Publishing, tags, trusted publishing setup, and credentials each need explicit authorization from the maintainer. Never overwrite or move an existing tag. nuget.org never overwrites or deletes a version, it can only hide one from search.
