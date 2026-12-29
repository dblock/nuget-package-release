namespace NuGetPackageRelease.Tests;

public class ChangelogTests
{
    private static readonly DateOnly Date = new(2026, 12, 7);
    private static readonly ReleaseVersion V010 = ReleaseVersion.Parse("0.1.0");
    private static readonly ReleaseVersion V011 = ReleaseVersion.Parse("0.1.1");

    private const string Intridea = """
        # Changelog

        ## 0.1.0 (Next)

        - [#1](https://github.com/example/widget/pull/1): Add a widget - [@example](https://github.com/example).
        - Your contribution here.

        ## 0.0.1 (2026/01/02)

        - Initial release.

        """;

    private const string Keep = """
        # Changelog

        ## [Unreleased]

        ### Added

        - A widget.

        ## [0.0.1] - 2026-01-02

        - Initial release.

        [Unreleased]: https://github.com/example/widget/compare/v0.0.1...HEAD
        [0.0.1]: https://github.com/example/widget/releases/tag/v0.0.1

        """;

    [Fact]
    public void ReleasesIntridea()
    {
        var release = Changelog.For(ChangelogFormat.Intridea).Release(Intridea, V010, Date);
        Assert.Equal("""
            # Changelog

            ## 0.1.0 (2026/12/07)

            - [#1](https://github.com/example/widget/pull/1): Add a widget - [@example](https://github.com/example).

            ## 0.0.1 (2026/01/02)

            - Initial release.

            """, release.Source);
        Assert.Equal("- [#1](https://github.com/example/widget/pull/1): Add a widget - [@example](https://github.com/example).", release.Notes);
    }

    [Fact]
    public void ReleasesIntrideaAsAHigherVersion()
    {
        var release = Changelog.For(ChangelogFormat.Intridea).Release(Intridea, ReleaseVersion.Parse("0.2.0"), Date);
        Assert.Contains("## 0.2.0 (2026/12/07)", release.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatsAnIntrideaReleaseUnchanged()
    {
        var changelog = Changelog.For(ChangelogFormat.Intridea);
        var first = changelog.Release(Intridea, V010, Date);
        Assert.Equal(first, changelog.Release(first.Source, V010, Date.AddDays(1)));
    }

    [Fact]
    public void RemovesACustomPlaceholderOnly()
    {
        var source = "## 1.0.0 (Next)\n\n* Your change.\n* Fix.\n\n```\n* Your change.\n```\n";
        var release = Changelog.For(ChangelogFormat.Intridea, "* Your change.").Release(source, ReleaseVersion.Parse("1.0.0"), Date);
        Assert.Equal("## 1.0.0 (2026/12/07)\n\n* Fix.\n\n```\n* Your change.\n```\n", release.Source);
    }

    [Fact]
    public void RemovesAPlaceholderAndItsBlankLine()
    {
        var source = "## 1.0.0 (Next)\n\n- Fix.\n\n- Your contribution here.\n\n## 0.9.0 (2026/01/01)\n\n- Old.\n";
        var release = Changelog.For(ChangelogFormat.Intridea).Release(source, ReleaseVersion.Parse("1.0.0"), Date);
        Assert.Equal("## 1.0.0 (2026/12/07)\n\n- Fix.\n\n## 0.9.0 (2026/01/01)\n\n- Old.\n", release.Source);
    }

    [Fact]
    public void KeepsCrlfLineEndings()
    {
        var release = Changelog.For(ChangelogFormat.Intridea).Release(Intridea.ReplaceLineEndings("\r\n"), V010, Date);
        Assert.DoesNotContain("\n", release.Source.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.StartsWith("# Changelog\r\n\r\n## 0.1.0 (2026/12/07)\r\n", release.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsAMissingFinalNewLine()
    {
        var release = Changelog.For(ChangelogFormat.Intridea).Release("## 1.0.0 (Next)\n\n- Fix.", ReleaseVersion.Parse("1.0.0"), Date);
        Assert.Equal("## 1.0.0 (2026/12/07)\n\n- Fix.", release.Source);
    }

    [Theory]
    [InlineData("a\r\nb\nc\n")]
    [InlineData("a\rb\n")]
    public void RejectsMixedLineEndings(string source)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.Detect(source));
        Assert.Equal("The changelog mixes line endings. Use only LF or only CRLF.", exception.Message);
    }

    [Theory]
    [InlineData("## 1.0.0 (Next)\n\n- Your contribution here.\n", "The changelog has no notes for 1.0.0. Add them before releasing.")]
    [InlineData("## 1.0.0 (Next)\n\n### Added\n\n- Your contribution here.\n", "The changelog has no notes for 1.0.0. Add them before releasing.")]
    [InlineData("## 0.9.0 (2026/01/01)\n\n- Old.\n", "The changelog has no \"## 1.0.0 (Next)\" section.")]
    [InlineData("## 1.0.0 (Next)\n\n- A.\n\n## 1.0.1 (Next)\n\n- B.\n", "The changelog has more than one \"(Next)\" section.")]
    [InlineData("## 1.1.0 (Next)\n\n- A.\n", "The changelog's pending version 1.1.0 is higher than the release version 1.0.0.")]
    [InlineData("## 1.0.0 (Next)\n\n- A.\n\n## 1.0.0 (2026/01/01)\n\n- B.\n", "The changelog already has a released 1.0.0 section.")]
    [InlineData("## 1.0.0 (2026/01/01)\n\n- A.\n\n## 1.0.0 (2026/01/02)\n\n- B.\n", "The changelog has more than one 1.0.0 section.")]
    [InlineData("## 1.0.0 (2026/01/01)\n\n", "The changelog has no notes for 1.0.0. Add them before releasing.")]
    public void RejectsUnreleasableIntridea(string source, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.For(ChangelogFormat.Intridea).Release(source, ReleaseVersion.Parse("1.0.0"), Date));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("1.0.0", "## 1.0.1 (Next)\n\n- Your contribution here.\n\n## 1.0.0 (2026/01/01)\n\n- A.\n")]
    [InlineData("1.0.0-rc.1", "## 1.0.0 (Next)\n\n- B.\n\n## 1.0.0-rc.1 (2026/01/01)\n\n- A.\n")]
    public void KeepsADatedIntrideaSectionBelowTheNextOne(string version, string source)
    {
        var release = Changelog.For(ChangelogFormat.Intridea).Release(source, ReleaseVersion.Parse(version), Date);

        Assert.Equal(source, release.Source);
        Assert.Equal("- A.", release.Notes.Trim());
    }

    [Fact]
    public void IgnoresHeadingsInFencedCode()
    {
        var source = "## 1.0.0 (Next)\n\n- Fix.\n\n~~~~markdown\n## 2.0.0 (Next)\n~~~\n## still fenced\n~~~~\n\n## 0.9.0 (2026/01/01)\n";
        var release = Changelog.For(ChangelogFormat.Intridea).Release(source, ReleaseVersion.Parse("1.0.0"), Date);
        Assert.Equal("- Fix.\n\n~~~~markdown\n## 2.0.0 (Next)\n~~~\n## still fenced\n~~~~", release.Notes);
    }

    [Fact]
    public void AddsTheNextIntrideaSection()
    {
        var changelog = Changelog.For(ChangelogFormat.Intridea);
        var released = changelog.Release(Intridea, V010, Date).Source;
        var next = changelog.Next(released, V010, V011);
        Assert.StartsWith("# Changelog\n\n## 0.1.1 (Next)\n\n- Your contribution here.\n\n## 0.1.0 (2026/12/07)\n", next, StringComparison.Ordinal);
        Assert.Equal(next, changelog.Next(next, V010, V011));
    }

    [Theory]
    [InlineData("## 0.2.0 (Next)\n\n- A.\n", "0.1.1", "The changelog already has a pending section other than 0.1.1.")]
    [InlineData("## 0.0.1 (2026/01/01)\n\n- A.\n", "0.1.1", "The changelog has no released 0.1.0 section.")]
    [InlineData("## 0.1.0 (2026/01/01)\n\n- A.\n", "0.1.0", "The next version 0.1.0 must be higher than the released version 0.1.0.")]
    public void RejectsAnUnpreparableIntridea(string source, string next, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.For(ChangelogFormat.Intridea).Next(source, V010, ReleaseVersion.Parse(next)));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("- two\n- lines")]
    public void RejectsABadPlaceholder(string placeholder)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.For(ChangelogFormat.Intridea, placeholder));
        Assert.Equal("The changelog placeholder must be a single non-empty line.", exception.Message);
    }

    [Fact]
    public void ReleasesKeepAChangelog()
    {
        var release = Changelog.For(ChangelogFormat.KeepAChangelog).Release(Keep, V010, Date);
        Assert.Equal("### Added\n\n- A widget.", release.Notes);
        Assert.Equal("""
            # Changelog

            ## [0.1.0] - 2026-12-07

            ### Added

            - A widget.

            ## [0.0.1] - 2026-01-02

            - Initial release.

            [Unreleased]: https://github.com/example/widget/compare/v0.1.0...HEAD
            [0.1.0]: https://github.com/example/widget/compare/v0.0.1...v0.1.0
            [0.0.1]: https://github.com/example/widget/releases/tag/v0.0.1

            """, release.Source);
    }

    [Fact]
    public void LeavesFencedAndMissingLinksAlone()
    {
        var source = "## [Unreleased]\n\n- A.\n\n```\n[Unreleased]: https://github.com/example/widget/compare/v0.0.1...HEAD\n```\n";
        var release = Changelog.For(ChangelogFormat.KeepAChangelog).Release(source, V010, Date);
        Assert.Equal(source.Replace("## [Unreleased]", "## [0.1.0] - 2026-12-07", StringComparison.Ordinal), release.Source);
    }

    [Fact]
    public void RepeatsAKeepAChangelogReleaseUnchanged()
    {
        var changelog = Changelog.For(ChangelogFormat.KeepAChangelog);
        var first = changelog.Release(Keep, V010, Date);
        Assert.Equal(first, changelog.Release(first.Source, V010, Date));
        var next = changelog.Next(first.Source, V010, V011);
        Assert.Equal(first.Notes, changelog.Release(next, V010, Date).Notes);
    }

    [Fact]
    public void AddsTheNextKeepAChangelogSection()
    {
        var changelog = Changelog.For(ChangelogFormat.KeepAChangelog);
        var next = changelog.Next(changelog.Release(Keep, V010, Date).Source, V010, V011);
        Assert.StartsWith("# Changelog\n\n## [Unreleased]\n\n## [0.1.0] - 2026-12-07\n", next, StringComparison.Ordinal);
        Assert.Equal(next, changelog.Next(next, V010, V011));
    }

    [Theory]
    [InlineData("## [0.0.1] - 2026-01-01\n\n- A.\n", "The changelog has no \"## [Unreleased]\" section.")]
    [InlineData("## [Unreleased]\n\n### Added\n\n## [0.0.1] - 2026-01-01\n", "The changelog has no notes for 0.1.0. Add them before releasing.")]
    [InlineData("## [Unreleased]\n\n- A.\n\n## [Unreleased]\n\n- B.\n", "The changelog has more than one \"[Unreleased]\" section.")]
    public void RejectsUnreleasableKeepAChangelog(string source, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.For(ChangelogFormat.KeepAChangelog).Release(source, V010, Date));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData("## [0.0.1] - 2026-01-01\n\n- A.\n", "0.1.1", "The changelog has no released 0.1.0 section.")]
    [InlineData("## [0.1.0] - 2026-01-01\n\n- A.\n", "0.0.9", "The next version 0.0.9 must be higher than the released version 0.1.0.")]
    public void RejectsAnUnpreparableKeepAChangelog(string source, string next, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.For(ChangelogFormat.KeepAChangelog).Next(source, V010, ReleaseVersion.Parse(next)));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData(Intridea, ChangelogFormat.Intridea)]
    [InlineData(Keep, ChangelogFormat.KeepAChangelog)]
    [InlineData("## 0.0.1 (2026/01/02)\n\n```\n## [Unreleased]\n```\n", ChangelogFormat.Intridea)]
    public void DetectsTheFormat(string source, ChangelogFormat format) => Assert.Equal(format, Changelog.Detect(source));

    [Theory]
    [InlineData("## [Unreleased]\n\n## 0.0.1 (2026/01/02)\n", "The changelog mixes Intridea and Keep a Changelog headings. Set changelog-format to choose one.")]
    [InlineData("# Changelog\n\n## Version 1\n", "The changelog has no \"## 1.2.3 (Next)\" or \"## [Unreleased]\" heading. Add one, or set changelog-format to \"disabled\".")]
    [InlineData("", "The changelog has no \"## 1.2.3 (Next)\" or \"## [Unreleased]\" heading. Add one, or set changelog-format to \"disabled\".")]
    public void RejectsUnknownFormats(string source, string message)
    {
        var exception = Assert.Throws<ReleaseException>(() => Changelog.Detect(source));
        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData(ChangelogFormat.Automatic)]
    [InlineData(ChangelogFormat.Disabled)]
    public void CreatesOnlyExplicitFormats(ChangelogFormat format) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Changelog.For(format));

    [Fact]
    public void ReportsTheFormat()
    {
        Assert.Equal(ChangelogFormat.Intridea, Changelog.For(ChangelogFormat.Intridea).Format);
        Assert.Equal(ChangelogFormat.KeepAChangelog, Changelog.For(ChangelogFormat.KeepAChangelog).Format);
    }
}
