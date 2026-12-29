using System.Globalization;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The versions and tags of a prerelease channel, such as <c>next</c>, which releases <c>0.2.0-next.14</c> from a build of the default branch.
/// </summary>
public static partial class PrereleaseChannel
{
    /// <summary>
    /// The words that a channel cannot be named, because a release version may mean them.
    /// </summary>
    public static IReadOnlyList<string> Reserved { get; } = ["major", "minor", "patch"];

    /// <summary>
    /// Whether a channel name is lowercase letters, digits, and hyphens, starting with a letter, and not one of <see cref="Reserved"/>.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>True for a valid name.</returns>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name) && !Reserved.Contains(name);

    /// <summary>
    /// The version of a channel build: <c>0.2.0-next.14</c> for the base <c>0.2.0</c>, the channel <c>next</c>, and the number 14.
    /// </summary>
    /// <param name="stable">The next stable version, which the build precedes.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="number">The build number, from 1.</param>
    /// <returns>The version.</returns>
    /// <exception cref="ReleaseException">The base is a prerelease, or the channel name is not valid.</exception>
    public static ReleaseVersion Version(ReleaseVersion stable, string channel, int number)
    {
        ArgumentNullException.ThrowIfNull(stable);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        if (stable.IsPrerelease)
        {
            throw new ReleaseException($"A channel prerelease needs a stable base version, not {stable}.");
        }

        return IsValidName(channel)
            ? new ReleaseVersion(stable.Major, stable.Minor, stable.Patch, string.Create(CultureInfo.InvariantCulture, $"{channel}.{number}"))
            : throw new ReleaseException($"The prerelease channel \"{channel}\" must be lowercase letters, digits, and hyphens, starting with a letter, and not {string.Join(", ", Reserved)}.");
    }

    /// <summary>
    /// Reads a tag of a channel, such as <c>v0.2.0-next.14</c>, or returns null for any other tag, including stable tags, other channels, and other prereleases.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The base version and the build number, or null.</returns>
    public static (ReleaseVersion Stable, int Number)? Parse(string tag, string channel)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (!IsValidName(channel))
        {
            return null;
        }

        var match = TagPattern().Match(tag);
        if (!match.Success || match.Groups[4].Value != channel
            || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            || !int.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        return (new ReleaseVersion(major, minor, patch), number);
    }

    // The declared channel that an exact version is a build of, or null for an ordinary release or prerelease.
    internal static string? Of(ReleaseVersion? version, Configuration config) =>
        version is null ? null : config.Channels.Keys.FirstOrDefault(channel => Parse($"v{version}", channel) is not null);

    [GeneratedRegex(@"\A[a-z][a-z0-9-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-([a-z][a-z0-9-]*)\.([1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
