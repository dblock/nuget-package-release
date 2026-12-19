namespace NuGetPackageRelease.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("0.0.0", 0, 0, 0)]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("10.20.30", 10, 20, 30)]
    public void ParsesStableVersions(string text, int major, int minor, int patch)
    {
        var version = ReleaseVersion.Parse(text);
        Assert.Equal(new ReleaseVersion(major, minor, patch), version);
        Assert.Equal(text, version.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-rc..1")]
    [InlineData("1.2.3-rc.01")]
    [InlineData("1.2.3-rc_1")]
    [InlineData("1.2.3-rc.1+build")]
    [InlineData("1.2.3+build")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3\n")]
    [InlineData("v1.2.3")]
    public void RejectsOtherVersions(string text)
    {
        var exception = Assert.Throws<ReleaseException>(() => ReleaseVersion.Parse(text));
        Assert.Equal($"\"{text}\" is not a MAJOR.MINOR.PATCH version, with an optional prerelease such as 1.2.0-rc.1.", exception.Message);
    }

    [Theory]
    [InlineData("1.2.0-rc.1", "rc.1")]
    [InlineData("1.2.0-beta", "beta")]
    [InlineData("1.2.0-0.3.7", "0.3.7")]
    [InlineData("1.2.0-x.7.z.92", "x.7.z.92")]
    [InlineData("1.2.0-alpha-1.01a", "alpha-1.01a")]
    public void ParsesPrereleases(string text, string prerelease)
    {
        var version = ReleaseVersion.Parse(text);
        Assert.Equal(new ReleaseVersion(1, 2, 0, prerelease), version);
        Assert.True(version.IsPrerelease);
        Assert.Equal(text, version.ToString());
        Assert.False(ReleaseVersion.Parse("1.2.0").IsPrerelease);
    }

    [Fact]
    public void OrdersBySemVerPrecedence()
    {
        // The example of the SemVer specification, in ascending order.
        string[] ordered = ["1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1-rc.1", "1.0.1"];
        var versions = ordered.Select(ReleaseVersion.Parse).ToList();
        for (var index = 1; index < versions.Count; index++)
        {
            Assert.True(versions[index - 1] < versions[index], $"{versions[index - 1]} < {versions[index]}");
            Assert.True(versions[index] > versions[index - 1]);
        }

        Assert.Equal(0, ReleaseVersion.Parse("1.0.0-rc.1").CompareTo(ReleaseVersion.Parse("1.0.0-rc.1")));
        Assert.Equal(ordered, versions.OrderByDescending(version => version).Reverse().Select(version => version.ToString()));
    }

    [Theory]
    [InlineData("1.2.3", "1.2.4")]
    [InlineData("1.2.0-rc.1", "1.2.0-rc.2")]
    [InlineData("1.2.0-rc.9", "1.2.0-rc.10")]
    [InlineData("1.2.0-beta", "1.2.0-beta.1")]
    [InlineData("1.2.0-1.beta", "1.2.0-2.beta")]
    [InlineData("1.2.0-rc.2147483647", "1.2.0-rc.2147483647.1")]
    [InlineData("1.2.0-rc.99999999999", "1.2.0-rc.99999999999.1")]
    public void AdvancesToTheNextPatchOrPrerelease(string released, string next) =>
        Assert.Equal(next, ReleaseVersion.Parse(released).NextPatch.ToString());

    [Fact]
    public void RejectsAnInvalidPrerelease()
    {
        var exception = Assert.Throws<ReleaseException>(() => new ReleaseVersion(1, 2, 0, "rc..1"));
        Assert.Equal("\"rc..1\" is not a SemVer prerelease, such as rc.1.", exception.Message);
    }

    [Fact]
    public void RejectsOverflow()
    {
        var exception = Assert.Throws<ReleaseException>(() => ReleaseVersion.Parse("1.99999999999.0"));
        Assert.Equal("\"1.99999999999.0\" has a version number that is too large.", exception.Message);
    }

    [Fact]
    public void RejectsNegativeNumbers() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReleaseVersion(0, -1, 0));

    [Fact]
    public void AdvancesThePatch() =>
        Assert.Equal(new ReleaseVersion(1, 2, 4), new ReleaseVersion(1, 2, 3).NextPatch);

    [Fact]
    public void ComparesNumerically()
    {
        var versions = new[] { "1.10.0", "1.2.0", "0.9.9", "1.2.10", "1.2.2" }.Select(ReleaseVersion.Parse).Order().Select(version => version.ToString());
        Assert.Equal(["0.9.9", "1.2.0", "1.2.2", "1.2.10", "1.10.0"], versions);
        Assert.True(ReleaseVersion.Parse("1.0.0") < ReleaseVersion.Parse("1.0.1"));
        Assert.True(ReleaseVersion.Parse("1.0.1") > ReleaseVersion.Parse("1.0.0"));
        Assert.True(ReleaseVersion.Parse("1.0.0") <= ReleaseVersion.Parse("1.0.0"));
        Assert.True(ReleaseVersion.Parse("1.0.0") >= ReleaseVersion.Parse("1.0.0"));
        Assert.Equal(1, ReleaseVersion.Parse("0.0.1").CompareTo(null));
    }
}
