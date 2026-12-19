namespace NuGetPackageRelease;

/// <summary>
/// Where a release goes, in the <c>destinations</c> of <c>npr.json</c> and of its channels.
/// </summary>
public enum Destination
{
    /// <summary>
    /// nuget.org, written <c>nuget</c>: npr publishes the packages and verifies that they are visible.
    /// </summary>
    NuGet,

    /// <summary>
    /// GitHub, written <c>github</c>: npr creates or reconciles the GitHub Release, with the packages and the release assets.
    /// </summary>
    GitHub,
}
