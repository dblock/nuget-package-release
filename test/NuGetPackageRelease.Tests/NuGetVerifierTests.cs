namespace NuGetPackageRelease.Tests;

public sealed class NuGetVerifierTests : IDisposable
{
    private readonly SimulatedNuGetFeed feed = new();
    private readonly HttpClient http;

    public NuGetVerifierTests()
    {
        http = new HttpClient(feed);
    }

    [Fact]
    public void RequiresArguments()
    {
        var verifier = new NuGetVerifier(SimulatedNuGetFeed.Client(http), _ => { }, _ => { });

        Assert.Throws<ArgumentNullException>(() => verifier.Published(null!, "downloads"));
        Assert.Throws<ArgumentNullException>(() => verifier.Verify(null!, 1, TimeSpan.Zero, "downloads"));
        Assert.Throws<ArgumentOutOfRangeException>(() => verifier.Verify([], 0, TimeSpan.Zero, "downloads"));
    }

    public void Dispose()
    {
        http.Dispose();
        feed.Dispose();
    }
}
