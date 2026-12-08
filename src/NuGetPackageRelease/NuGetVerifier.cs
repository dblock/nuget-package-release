namespace NuGetPackageRelease;

/// <summary>
/// Checks that nuget.org serves packages with the same contents as the retained files.
/// </summary>
/// <param name="nuget">The nuget.org client.</param>
/// <param name="sleep">Waits between attempts.</param>
/// <param name="progress">Receives progress messages.</param>
public sealed class NuGetVerifier(NuGetClient nuget, Action<TimeSpan> sleep, Action<string> progress)
{
    /// <summary>
    /// Whether nuget.org lists and serves the package's version with the same contents.
    /// </summary>
    /// <param name="package">The retained package.</param>
    /// <param name="downloads">The directory for the downloaded package, which is deleted after the comparison.</param>
    /// <returns>True when nuget.org serves the package, and false when it does not serve it yet.</returns>
    /// <exception cref="ReleaseException">nuget.org serves the version with other contents.</exception>
    public bool Published(PackageFile package, string downloads)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!nuget.Versions(package.Id).Contains(package.Version))
        {
            return false;
        }

        Directory.CreateDirectory(downloads);
        var path = Path.Combine(downloads, package.FileName);
        if (!nuget.Download(package.Id, package.Version, path))
        {
            return false;
        }

        if (PackageFile.Read(path).ContentDigest != package.ContentDigest)
        {
            throw new ReleaseException($"nuget.org already has {package.Id} {package.Version} with other contents. nuget.org never replaces a version, so release a new version instead.");
        }

        File.Delete(path);
        return true;
    }

    /// <summary>
    /// Looks for each package a fixed number of times, with a fixed delay between looks.
    /// </summary>
    /// <param name="packages">The retained packages, without symbol packages, which nuget.org does not serve.</param>
    /// <param name="attempts">How many times to look for each package.</param>
    /// <param name="delay">The delay between looks.</param>
    /// <param name="downloads">The directory for downloaded packages.</param>
    /// <returns>Whether every package was served, and how many looks it took.</returns>
    /// <exception cref="ReleaseException">nuget.org serves a version with other contents.</exception>
    public (VerificationStatus Status, int Attempts) Verify(IEnumerable<PackageFile> packages, int attempts, TimeSpan delay, string downloads)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
        var total = 0;
        foreach (var package in packages)
        {
            var visible = false;
            for (var attempt = 1; attempt <= attempts && !visible; attempt++)
            {
                total++;
                visible = Published(package, downloads);
                if (!visible && attempt < attempts)
                {
                    sleep(delay);
                }
            }

            if (!visible)
            {
                progress($"nuget.org did not serve {package.Id} {package.Version} after {attempts} attempts.");
                return (VerificationStatus.NotVisible, total);
            }
        }

        progress("nuget.org serves every package with the released contents.");
        return (VerificationStatus.Verified, total);
    }
}
