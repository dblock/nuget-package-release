using System.Globalization;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// The changelog formats npr can update.
/// </summary>
public enum ChangelogFormat
{
    /// <summary>
    /// Detect the format from the file, and skip a missing file.
    /// </summary>
    Automatic,

    /// <summary>
    /// Intridea: <c>## 1.2.3 (Next)</c> becomes <c>## 1.2.3 (2026/12/07)</c>.
    /// </summary>
    Intridea,

    /// <summary>
    /// Keep a Changelog: <c>## [Unreleased]</c> becomes <c>## [1.2.3] - 2026-12-07</c>.
    /// </summary>
    KeepAChangelog,

    /// <summary>
    /// Never read or change a changelog.
    /// </summary>
    Disabled,

    /// <summary>
    /// Never read or change a changelog, and use the release notes that GitHub generates from merged pull requests.
    /// </summary>
    GitHubReleaseNotes,
}

/// <summary>
/// The result of releasing a changelog: the updated source and the release notes.
/// </summary>
/// <param name="Source">The updated changelog.</param>
/// <param name="Notes">The release notes, without the heading.</param>
public sealed record ChangelogRelease(string Source, string Notes);

/// <summary>
/// Updates a changelog for a release and for the next development version.
/// </summary>
public abstract class Changelog
{
    /// <summary>
    /// The format this changelog edits.
    /// </summary>
    public abstract ChangelogFormat Format { get; }

    /// <summary>
    /// Dates the pending section as the given version and returns its notes. A section already released as that version is reused unchanged, so a repeated release gets the same result.
    /// </summary>
    /// <param name="source">The changelog.</param>
    /// <param name="version">The version being released.</param>
    /// <param name="date">The release date.</param>
    /// <returns>The updated changelog and the release notes.</returns>
    public abstract ChangelogRelease Release(string source, ReleaseVersion version, DateOnly date);

    /// <summary>
    /// Adds a pending section for the next development version above the released one, unless it already exists.
    /// </summary>
    /// <param name="source">The changelog after the release.</param>
    /// <param name="released">The released version.</param>
    /// <param name="next">The next development version.</param>
    /// <returns>The updated changelog.</returns>
    public abstract string Next(string source, ReleaseVersion released, ReleaseVersion next);

    /// <summary>
    /// Creates the changelog for a format. Automatic detection uses <see cref="Detect"/>.
    /// </summary>
    /// <param name="format">An explicit format.</param>
    /// <param name="placeholder">The contribution prompt, or null for the default.</param>
    /// <returns>The changelog.</returns>
    public static Changelog For(ChangelogFormat format, string? placeholder = null) => format switch
    {
        ChangelogFormat.Intridea => new IntrideaChangelog(placeholder ?? IntrideaChangelog.DefaultPlaceholder),
        ChangelogFormat.KeepAChangelog => new KeepAChangelog(),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Only Intridea and Keep a Changelog can be created directly."),
    };

    /// <summary>
    /// Detects Intridea or Keep a Changelog from the release headings in a changelog.
    /// </summary>
    /// <param name="source">The changelog.</param>
    /// <returns>The detected format.</returns>
    /// <exception cref="ReleaseException">The format is unknown or mixed.</exception>
    public static ChangelogFormat Detect(string source)
    {
        var lines = new MarkdownLines(source);
        var headings = lines.SectionHeadings().Select(index => lines.Lines[index]).ToList();
        var intridea = headings.Any(IntrideaChangelog.IsReleaseHeading);
        var keep = headings.Any(KeepAChangelog.IsReleaseHeading);
        return (intridea, keep) switch
        {
            (true, false) => ChangelogFormat.Intridea,
            (false, true) => ChangelogFormat.KeepAChangelog,
            (true, true) => throw new ReleaseException("The changelog mixes Intridea and Keep a Changelog headings. Set changelog-format to choose one."),
            _ => throw new ReleaseException("The changelog has no \"## 1.2.3 (Next)\" or \"## [Unreleased]\" heading. Add one, or set changelog-format to \"disabled\"."),
        };
    }

    private protected static int SinglePending(MarkdownLines lines, Func<string, bool> pending, string description)
    {
        var found = lines.SectionHeadings().Where(index => pending(lines.Lines[index])).ToList();
        return found.Count switch
        {
            0 => -1,
            1 => found[0],
            _ => throw new ReleaseException($"The changelog has more than one {description} section."),
        };
    }

    private protected static int Released(MarkdownLines lines, Regex heading, ReleaseVersion version)
    {
        var found = lines.SectionHeadings()
            .Where(index => heading.Match(lines.Lines[index]) is { Success: true } match && match.Groups["version"].Value == version.ToString())
            .ToList();
        return found.Count switch
        {
            0 => -1,
            1 => found[0],
            _ => throw new ReleaseException($"The changelog has more than one {version} section."),
        };
    }

    /// <summary>
    /// Whether release notes have a line that is neither blank nor a heading.
    /// </summary>
    internal static bool HasNotes(string notes) => notes.Split('\n').Any(line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'));

    private protected static string RequireNotes(MarkdownLines lines, int heading, ReleaseVersion version)
    {
        var notes = lines.Body(heading);
        return HasNotes(notes) ? notes : throw new ReleaseException($"The changelog has no notes for {version}. Add them before releasing.");
    }
}

/// <summary>
/// An Intridea changelog, with <c>## 1.2.3 (Next)</c> pending sections and a contribution prompt.
/// </summary>
/// <param name="placeholder">The contribution prompt line, such as <c>- Your contribution here.</c>.</param>
public sealed partial class IntrideaChangelog(string placeholder) : Changelog
{
    /// <summary>
    /// The default contribution prompt.
    /// </summary>
    public const string DefaultPlaceholder = "- Your contribution here.";

    /// <summary>
    /// The contribution prompt line.
    /// </summary>
    public string Placeholder { get; } = string.IsNullOrWhiteSpace(placeholder) || placeholder.Contains('\n', StringComparison.Ordinal)
        ? throw new ReleaseException("The changelog placeholder must be a single non-empty line.")
        : placeholder.Trim();

    /// <inheritdoc />
    public override ChangelogFormat Format => ChangelogFormat.Intridea;

    /// <inheritdoc />
    public override ChangelogRelease Release(string source, ReleaseVersion version, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(version);
        var lines = new MarkdownLines(source);
        var pending = SinglePending(lines, line => PendingHeading().IsMatch(line), "\"(Next)\"");
        if (pending < 0)
        {
            var released = Released(lines, ReleasedHeading(), version);
            return released < 0
                ? throw new ReleaseException($"The changelog has no \"## {version} (Next)\" section.")
                : new ChangelogRelease(source, RequireNotes(lines, released, version));
        }

        var match = PendingHeading().Match(lines.Lines[pending]);
        var pendingVersion = ReleaseVersion.Parse(match.Groups["version"].Value);

        // A section that is already dated is released as it is, below the pending section of a later version.
        if (pendingVersion > version && Released(lines, ReleasedHeading(), version) is >= 0 and var dated)
        {
            return new ChangelogRelease(source, RequireNotes(lines, dated, version));
        }

        // A prerelease may date the section of its final version, such as 1.2.0 for 1.2.0-rc.1.
        if (pendingVersion > version && !(version.IsPrerelease && pendingVersion == new ReleaseVersion(version.Major, version.Minor, version.Patch)))
        {
            throw new ReleaseException($"The changelog's pending version {match.Groups["version"].Value} is higher than the release version {version}.");
        }

        if (Released(lines, ReleasedHeading(), version) >= 0)
        {
            throw new ReleaseException($"The changelog already has a released {version} section.");
        }

        var end = lines.SectionEnd(pending);
        for (var index = end - 1; index > pending; index--)
        {
            if (!lines.IsFenced(index) && lines.Lines[index].Trim() == Placeholder)
            {
                lines.RemoveAt(index);
                if (index < lines.Lines.Count && index - 1 > pending && lines.Lines[index - 1].Trim().Length == 0 && lines.Lines[index].Trim().Length == 0)
                {
                    lines.RemoveAt(index);
                }
            }
        }

        lines.Replace(pending, $"## {version} ({date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)})");
        return new ChangelogRelease(lines.ToString(), RequireNotes(lines, pending, version));
    }

    /// <inheritdoc />
    public override string Next(string source, ReleaseVersion released, ReleaseVersion next)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(next);
        if (next <= released)
        {
            throw new ReleaseException($"The next version {next} must be higher than the released version {released}.");
        }

        var lines = new MarkdownLines(source);
        var pending = SinglePending(lines, line => PendingHeading().IsMatch(line), "\"(Next)\"");
        if (pending >= 0)
        {
            return PendingHeading().Match(lines.Lines[pending]).Groups["version"].Value == next.ToString()
                ? source
                : throw new ReleaseException($"The changelog already has a pending section other than {next}.");
        }

        var heading = Released(lines, ReleasedHeading(), released);
        if (heading < 0)
        {
            throw new ReleaseException($"The changelog has no released {released} section.");
        }

        lines.Insert(heading, [$"## {next} (Next)", string.Empty, Placeholder, string.Empty]);
        return lines.ToString();
    }

    internal static bool IsReleaseHeading(string line) => PendingHeading().IsMatch(line) || ReleasedHeading().IsMatch(line);

    [GeneratedRegex(@"\A## (?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?) \(Next\)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PendingHeading();

    [GeneratedRegex(@"\A## (?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?) \(\d{4}/\d{2}/\d{2}\)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleasedHeading();
}

/// <summary>
/// A Keep a Changelog changelog, with an <c>## [Unreleased]</c> pending section.
/// </summary>
public sealed partial class KeepAChangelog : Changelog
{
    /// <inheritdoc />
    public override ChangelogFormat Format => ChangelogFormat.KeepAChangelog;

    /// <inheritdoc />
    public override ChangelogRelease Release(string source, ReleaseVersion version, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(version);
        var lines = new MarkdownLines(source);
        var pending = SinglePending(lines, line => PendingHeading().IsMatch(line), "\"[Unreleased]\"");
        var released = Released(lines, ReleasedHeading(), version);
        if (released >= 0)
        {
            return new ChangelogRelease(source, RequireNotes(lines, released, version));
        }

        if (pending < 0)
        {
            throw new ReleaseException("The changelog has no \"## [Unreleased]\" section.");
        }

        var notes = RequireNotes(lines, pending, version);
        lines.Replace(pending, $"## [{version}] - {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        UpdateLinks(lines, version);
        return new ChangelogRelease(lines.ToString(), notes);
    }

    /// <inheritdoc />
    public override string Next(string source, ReleaseVersion released, ReleaseVersion next)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(next);
        if (next <= released)
        {
            throw new ReleaseException($"The next version {next} must be higher than the released version {released}.");
        }

        var lines = new MarkdownLines(source);
        if (SinglePending(lines, line => PendingHeading().IsMatch(line), "\"[Unreleased]\"") >= 0)
        {
            return source;
        }

        var heading = Released(lines, ReleasedHeading(), released);
        if (heading < 0)
        {
            throw new ReleaseException($"The changelog has no released {released} section.");
        }

        lines.Insert(heading, ["## [Unreleased]", string.Empty]);
        return lines.ToString();
    }

    internal static bool IsReleaseHeading(string line) => PendingHeading().IsMatch(line) || ReleasedHeading().IsMatch(line);

    private static void UpdateLinks(MarkdownLines lines, ReleaseVersion version)
    {
        for (var index = 0; index < lines.Lines.Count; index++)
        {
            var match = UnreleasedLink().Match(lines.Lines[index]);
            if (lines.IsFenced(index) || !match.Success)
            {
                continue;
            }

            var prefix = match.Groups["prefix"].Value;
            var tag = $"{prefix}{version}";
            lines.Replace(index, $"[Unreleased]: {match.Groups["base"].Value}{tag}...{match.Groups["head"].Value}");
            lines.Insert(index + 1, [$"[{version}]: {match.Groups["base"].Value}{match.Groups["old"].Value}...{tag}"]);
            return;
        }
    }

    [GeneratedRegex(@"\A## \[Unreleased\]\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PendingHeading();

    [GeneratedRegex(@"\A## \[(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\] - \d{4}-\d{2}-\d{2}\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleasedHeading();

    [GeneratedRegex(@"\A\[Unreleased\]: (?<base>https?://\S+/compare/)(?<old>(?<prefix>[^.\d]*)\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.\.\.(?<head>\S+)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnreleasedLink();
}
