using System.Globalization;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A stable <c>MAJOR.MINOR.PATCH</c> version. Prereleases and build metadata are not supported.
/// </summary>
public sealed partial record ReleaseVersion : IComparable<ReleaseVersion>
{
    /// <summary>
    /// Creates a version from its parts.
    /// </summary>
    /// <param name="major">The major version.</param>
    /// <param name="minor">The minor version.</param>
    /// <param name="patch">The patch version.</param>
    public ReleaseVersion(int major, int minor, int patch)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    /// <summary>
    /// The major version.
    /// </summary>
    public int Major { get; }

    /// <summary>
    /// The minor version.
    /// </summary>
    public int Minor { get; }

    /// <summary>
    /// The patch version.
    /// </summary>
    public int Patch { get; }

    /// <summary>
    /// The next patch version.
    /// </summary>
    public ReleaseVersion NextPatch => new(Major, Minor, Patch + 1);

    /// <summary>
    /// Parses a stable version, such as <c>1.2.3</c>.
    /// </summary>
    /// <param name="text">The version text.</param>
    /// <returns>The version.</returns>
    /// <exception cref="ReleaseException">The text is not a stable version.</exception>
    public static ReleaseVersion Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var match = Pattern().Match(text);
        if (!match.Success)
        {
            throw new ReleaseException($"\"{text}\" is not a stable MAJOR.MINOR.PATCH version.");
        }

        try
        {
            return new ReleaseVersion(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        }
        catch (OverflowException error)
        {
            throw new ReleaseException($"\"{text}\" has a version number that is too large.", error);
        }
    }

    /// <inheritdoc />
    public int CompareTo(ReleaseVersion? other) =>
        other is null ? 1
        : Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Patch.CompareTo(other.Patch);

    /// <summary>
    /// Whether the left version is lower than the right one.
    /// </summary>
    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Whether the left version is higher than the right one.
    /// </summary>
    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Whether the left version is lower than or equal to the right one.
    /// </summary>
    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Whether the left version is higher than or equal to the right one.
    /// </summary>
    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    /// <summary>
    /// Parses a stable version, or returns null when the text is not one.
    /// </summary>
    internal static ReleaseVersion? TryParse(string text)
    {
        try
        {
            return Parse(text);
        }
        catch (ReleaseException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
