using System.Globalization;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// A <c>MAJOR.MINOR.PATCH</c> version, with an optional SemVer prerelease, such as <c>1.2.0-rc.1</c>. Build metadata is not supported.
/// </summary>
public sealed partial record ReleaseVersion : IComparable<ReleaseVersion>
{
    /// <summary>
    /// Creates a stable version from its parts.
    /// </summary>
    /// <param name="major">The major version.</param>
    /// <param name="minor">The minor version.</param>
    /// <param name="patch">The patch version.</param>
    public ReleaseVersion(int major, int minor, int patch)
        : this(major, minor, patch, null)
    {
    }

    /// <summary>
    /// Creates a version from its parts.
    /// </summary>
    /// <param name="major">The major version.</param>
    /// <param name="minor">The minor version.</param>
    /// <param name="patch">The patch version.</param>
    /// <param name="prerelease">The SemVer prerelease identifiers, such as <c>rc.1</c>, or null for a stable version.</param>
    /// <exception cref="ReleaseException">The prerelease is not valid SemVer.</exception>
    public ReleaseVersion(int major, int minor, int patch, string? prerelease)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);
        if (prerelease is not null && !PrereleasePattern().IsMatch(prerelease))
        {
            throw new ReleaseException($"\"{prerelease}\" is not a SemVer prerelease, such as rc.1.");
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = prerelease;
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
    /// The prerelease identifiers, such as <c>rc.1</c>, or null for a stable version.
    /// </summary>
    public string? Prerelease { get; }

    /// <summary>
    /// Whether this is a prerelease, which nuget.org and GitHub do not offer as the latest version.
    /// </summary>
    public bool IsPrerelease => Prerelease is not null;

    /// <summary>
    /// The next patch version, <c>1.2.4</c> after <c>1.2.3</c>. After a prerelease, it is the next prerelease: <c>1.2.0-rc.2</c> after <c>1.2.0-rc.1</c>, and <c>1.2.0-beta.1</c> after <c>1.2.0-beta</c>.
    /// </summary>
    public ReleaseVersion NextPatch => Prerelease is null ? new(Major, Minor, Patch + 1) : new(Major, Minor, Patch, NextPrerelease(Prerelease));

    /// <summary>
    /// Parses a version, such as <c>1.2.3</c> or <c>1.2.0-rc.1</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The version.</returns>
    /// <exception cref="ReleaseException">The text is not a version.</exception>
    public static ReleaseVersion Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var match = Pattern().Match(text);
        if (!match.Success)
        {
            throw new ReleaseException($"\"{text}\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1.");
        }

        try
        {
            return new ReleaseVersion(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
                match.Groups[4].Success ? match.Groups[4].Value : null);
        }
        catch (OverflowException error)
        {
            throw new ReleaseException($"\"{text}\" has a version number that is too large.", error);
        }
    }

    /// <summary>
    /// Compares by SemVer precedence: a prerelease is lower than its stable version, and prerelease identifiers compare numerically when they are numbers and by ASCII order otherwise.
    /// </summary>
    /// <param name="other">The other version.</param>
    /// <returns>A negative number, zero, or a positive number.</returns>
    public int CompareTo(ReleaseVersion? other) =>
        other is null ? 1
        : Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Patch != other.Patch ? Patch.CompareTo(other.Patch)
        : ComparePrerelease(Prerelease, other.Prerelease);

    /// <summary>
    /// Whether a version is lower.
    /// </summary>
    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Whether a version is higher.
    /// </summary>
    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Whether a version is lower or the same.
    /// </summary>
    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Whether a version is higher or the same.
    /// </summary>
    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// The version, such as <c>1.2.3</c> or <c>1.2.0-rc.1</c>.
    /// </summary>
    /// <returns>The text.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (Prerelease is null ? string.Empty : $"-{Prerelease}");

    /// <summary>
    /// Parses a version, or returns null when the text is not one.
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

    // The last numeric identifier goes up by one, or a numeric identifier 1 follows the last one.
    private static string NextPrerelease(string prerelease)
    {
        var identifiers = prerelease.Split('.');
        var last = Array.FindLastIndex(identifiers, identifier => identifier.All(char.IsAsciiDigit));
        if (last < 0 || !int.TryParse(identifiers[last], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == int.MaxValue)
        {
            return $"{prerelease}.1";
        }

        identifiers[last] = (number + 1).ToString(CultureInfo.InvariantCulture);
        return string.Join('.', identifiers);
    }

    private static int ComparePrerelease(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null ? (right is null ? 0 : 1) : -1;
        }

        var a = left.Split('.');
        var b = right.Split('.');
        for (var index = 0; index < Math.Min(a.Length, b.Length); index++)
        {
            var numeric = (A: a[index].All(char.IsAsciiDigit), B: b[index].All(char.IsAsciiDigit));
            var order = numeric switch
            {
                (true, true) => a[index].Length != b[index].Length ? a[index].Length.CompareTo(b[index].Length) : string.CompareOrdinal(a[index], b[index]),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[index], b[index]),
            };
            if (order != 0)
            {
                return Math.Sign(order);
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-((?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex(@"\A(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PrereleasePattern();
}
