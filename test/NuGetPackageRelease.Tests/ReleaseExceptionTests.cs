namespace NuGetPackageRelease.Tests;

public class ReleaseExceptionTests
{
    [Fact]
    public void CarriesAMessageAndCause()
    {
        var cause = new InvalidOperationException("Cause.");
        Assert.NotEmpty(new ReleaseException().Message);
        Assert.Equal("Failed.", new ReleaseException("Failed.").Message);
        Assert.Same(cause, new ReleaseException("Failed.", cause).InnerException);
    }
}
