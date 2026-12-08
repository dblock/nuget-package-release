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
    [InlineData("1.2.3-beta")]
    [InlineData("1.2.3+build")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3\n")]
    [InlineData("v1.2.3")]
    public void RejectsOtherVersions(string text)
    {
        var exception = Assert.Throws<ReleaseException>(() => ReleaseVersion.Parse(text));
        Assert.Equal($"\"{text}\" is not a stable MAJOR.MINOR.PATCH version.", exception.Message);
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
