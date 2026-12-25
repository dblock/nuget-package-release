using System.Net;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The tags of a release, and what npr writes to a registry.
/// </summary>
public sealed class ContainerPublisherTests : IDisposable
{
    private readonly TemporaryDirectory directory = new();
    private readonly FakeContainerRegistry registry = new();
    private readonly List<string> progress = [];
    private readonly ReleaseAssets assets;

    public ContainerPublisherTests()
    {
        Directory.CreateDirectory(Path.Combine(directory.Path, "out"));
        foreach (var architecture in (string[])["amd64", "arm64"])
        {
            File.WriteAllBytes(Path.Combine(directory.Path, "out", $"widget-{architecture}.tar"), ImageArchive.Save(architecture));
        }

        directory.Write("out/widget.txt", "not an image");
        assets = ReleaseAssets.Retain(directory.Path, ["out/*"], null, Path.Combine(directory.Path, "kept"), "Widget", ReleaseFixture.Version, "commit", []);
    }

    private static ReleaseVersion Version => ReleaseFixture.Version;

    private static ContainerTarget Settings(string registry = "registry.example.com", string images = "widget-*.tar") => new() { Registry = registry, Repository = "widget", Images = [images] };

    private ContainerPublisher Publisher => new((_, _) => registry);

    private void Publish(ReleaseVersion? version = null) => Publisher.Publish([Settings()], assets, version ?? Version, progress.Add);

    private void Check(ReleaseVersion? version = null) => Publisher.Check([Settings()], assets, version ?? Version, !(version ?? Version).IsPrerelease, progress.Add);

    private string Fails(Action action) => Assert.Throws<ReleaseException>(action).Message;

    [Theory]
    [InlineData("", "1.2.3 1.2 latest")]
    [InlineData("1.2.4 1.1.9", "1.2.3")]
    [InlineData("1.3.0", "1.2.3 1.2")]
    [InlineData("2.0.0 1.2.1", "1.2.3 1.2")]
    [InlineData("1.2.2 1.1.0 0.9.0 latest 1.2 nightly", "1.2.3 1.2 latest")]
    [InlineData("1.2.3 1.2.2", "1.2.3 1.2 latest")]
    [InlineData("1.2.4-rc.1 2.0.0-rc.1", "1.2.3 1.2 latest")]
    public void NeverMovesATagBack(string published, string expected) => Assert.Equal(expected.Split(' '), ContainerPublisher.Tags(Version, published.Split(' ')));

    [Fact]
    public void GivesAPrereleaseNoTags() => Assert.Empty(ContainerPublisher.Tags(ReleaseVersion.Parse("1.2.3-rc.1"), []));

    [Fact]
    public void WritesBlobsThenManifestsThenTheIndexThenTags()
    {
        Publish();

        var order = registry.Writes.Select(write => write.StartsWith("blob ", StringComparison.Ordinal) ? "blob" : write.StartsWith("manifest sha256:", StringComparison.Ordinal) ? "manifest" : write[9..]);
        // Two configurations, the shared layer once, and a layer of each image.
        Assert.Equal(["blob", "blob", "blob", "blob", "blob", "manifest", "manifest", "manifest", "1.2.3", "1.2", "latest"], order);
        Assert.Equal(["Pushed registry.example.com/widget:1.2.3.", "Pushed registry.example.com/widget:1.2.", "Pushed registry.example.com/widget:latest."], progress);
    }

    [Fact]
    public void PublishesNothingForAPrerelease()
    {
        Publish(ReleaseVersion.Parse("1.2.3-rc.1"));

        Assert.Empty(registry.Writes);
        Assert.Empty(progress);
    }

    [Fact]
    public void WritesNothingOnARerun()
    {
        Publish();
        registry.Writes.Clear();

        Publish();

        Assert.Empty(registry.Writes);
        Assert.Equal("Reused registry.example.com/widget:latest.", progress[^1]);
    }

    [Fact]
    public void WritesOnlyTheMissingTagAfterAFailedPush()
    {
        registry.BeforeWrite = write => _ = write == "manifest latest" ? throw new ReleaseException("The registry manifest upload failed with HTTP 500.") : 0;
        Assert.Contains("failed with HTTP 500.", Fails(() => Publish()), StringComparison.Ordinal);
        registry.BeforeWrite = _ => { };
        registry.Writes.Clear();

        Publish();

        Assert.Equal(["manifest latest"], registry.Writes);
    }

    [Fact]
    public void NeverReplacesAVersionTag()
    {
        registry.Tag("1.2.3", "sha256:other");

        var error = Fails(() => Publish());

        Assert.StartsWith("Container publication failed for 1 of 1 registries. Read each registry before retrying.\nregistry.example.com/widget: registry.example.com/widget:1.2.3 already holds sha256:other, not sha256:", error, StringComparison.Ordinal);
        Assert.EndsWith(", and a published version is never replaced.", error, StringComparison.Ordinal);
        Assert.Empty(registry.Writes);
    }

    [Fact]
    public void KeepsLatestOnAReleaseThatLandsDuringTheUploads()
    {
        registry.BeforeWrite = write => registry.Tag("1.3.0", "sha256:newer");

        Publish();

        Assert.False(registry.Manifests.ContainsKey("latest"));
        Assert.True(registry.Manifests.ContainsKey("1.2"));
    }

    [Fact]
    public void KeepsAVersionTagThatIsTakenDuringTheUploads()
    {
        registry.BeforeWrite = write => registry.Tag("1.2.3", "sha256:other");

        Assert.Contains("already holds sha256:other", Fails(() => Publish()), StringComparison.Ordinal);
        Assert.Equal("sha256:other", registry.Manifests["1.2.3"]);
        Assert.DoesNotContain(registry.Writes, write => write is "manifest 1.2.3" or "manifest latest");
    }

    [Fact]
    public void KeepsAVersionTagThatIsTakenAfterTheLastPlan()
    {
        var lookups = 0;
        registry.BeforeLookup = reference =>
        {
            // The two plans look up the version tag first, and the third lookup is just before its write.
            if (reference == "1.2.3" && ++lookups == 3)
            {
                registry.Tag("1.2.3", "sha256:other");
            }
        };

        Assert.Contains("already holds sha256:other", Fails(() => Publish()), StringComparison.Ordinal);
        Assert.Equal("sha256:other", registry.Manifests["1.2.3"]);
    }

    [Fact]
    public void FailsWhenATagDoesNotHoldTheIndex()
    {
        registry.DropTags = true;

        Assert.Contains("The tag 1.2.3 doesn't hold sha256:", Fails(() => Publish()), StringComparison.Ordinal);
    }

    [Fact]
    public void ChecksWithoutWriting()
    {
        Check();
        Assert.Empty(registry.Writes);
        Assert.StartsWith("registry.example.com/widget can take 1.2.3 as sha256:", progress.Single(), StringComparison.Ordinal);

        registry.Tag("1.2.3", "sha256:other");

        Assert.StartsWith("The container check failed for 1 of 1 registries.", Fails(() => Check()), StringComparison.Ordinal);
    }

    [Fact]
    public void DoesNotReadTheRegistryForAPrerelease()
    {
        registry.Unreachable = new ReleaseException("unreachable.");

        Check(ReleaseVersion.Parse("1.2.3-rc.1"));

        Assert.Equal(0, registry.Reads);
        Assert.Equal(["The images of registry.example.com/widget are readable. 1.2.3-rc.1 publishes no image."], progress);
    }

    [Fact]
    public void TriesEveryRegistry()
    {
        var other = new FakeContainerRegistry { Unreachable = new ReleaseException("The registry requires credentials.") };
        var publisher = new ContainerPublisher((settings, _) => settings.Registry == "other.example.com" ? other : registry);

        var error = Fails(() => publisher.Publish([Settings("other.example.com"), Settings()], assets, Version, progress.Add));

        Assert.Equal("Container publication failed for 1 of 2 registries. Read each registry before retrying.\nother.example.com/widget: The registry requires credentials.", error);
        Assert.True(registry.Manifests.ContainsKey("latest"));
    }

    [Fact]
    public void NamesAnImageThatIsMissingOrUnreadable()
    {
        Assert.Contains("No release asset matches the images of registry.example.com/widget.", Fails(() => Publisher.Publish([Settings(images: "*.oci")], assets, Version, progress.Add)), StringComparison.Ordinal);
        Assert.Contains("Reading widget.txt failed. The image file", Fails(() => Publisher.Publish([Settings(images: "*.txt")], assets, Version, progress.Add)), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsTheTagsInAPreflight()
    {
        Assert.Equal("registry.example.com/widget is readable and has no 1.2.3. The images are checked after they are built.", Publisher.Preflight([Settings()], Version));

        registry.Tag("1.2.3", "sha256:other");

        Assert.Equal("registry.example.com/widget already has 1.2.3, so the release succeeds only if it builds the same images.", Publisher.Preflight([Settings()], Version));
        Assert.Empty(registry.Writes);
    }

    // Like ghcr.io, this gives an anonymous client a token to pull and none to push.
    [Fact]
    public void AsksOnlyToPullWhenItVerifiesAndAlsoToPushForARelease()
    {
        byte[] index = [1, 2, 3];
        var handler = new FakeHandler
        {
            Respond = request =>
            {
                if (request.RequestUri!.AbsolutePath == "/token")
                {
                    return request.RequestUri.Query.EndsWith("%3Apull", StringComparison.Ordinal) ? FakeHandler.Json("""{"token":"anonymous"}""") : new HttpResponseMessage(HttpStatusCode.Forbidden);
                }

                if (request.Headers.Authorization is not null)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(index) };
                }

                var refused = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                refused.Headers.WwwAuthenticate.ParseAdd("Bearer realm=\"https://registry.example.com/token\"");
                return refused;
            },
        };
        using var http = new HttpClient(handler);
        // Verification has no login. A release has one that may not push.
        var login = false;
        var publisher = new ContainerPublisher(_ => login ? "set" : null, http);
        ContainerTarget[] containers = [Settings() with { Auth = ContainerAuth.Variables, UsernameVariable = "USER_NAME", TokenVariable = "USER_TOKEN" }];
        IEnumerable<string> Tokens() => handler.Requests.Select(request => request.Line).Where(line => line.Contains("/token", StringComparison.Ordinal));

        var (name, verified) = Assert.Single(publisher.Verify(containers, [new ReleaseImage("registry.example.com/widget", ImageArchive.Digest(index))], Version));

        Assert.Equal("registry.example.com/widget", name);
        Assert.Equal(index, verified.Bytes);
        Assert.Equal(["GET https://registry.example.com/token?scope=repository%3Awidget%3Apull"], Tokens());

        login = true;
        foreach (var action in (Action[])[
            () => publisher.Preflight(containers, Version),
            () => publisher.Check(containers, assets, Version, true, progress.Add),
            () => publisher.Publish(containers, assets, Version, progress.Add)])
        {
            handler.Requests.Clear();
            Assert.Contains("The registry token request failed with HTTP 403.", Fails(action), StringComparison.Ordinal);
            Assert.Equal(["GET https://registry.example.com/token?scope=repository%3Awidget%3Apull%2Cpush"], Tokens());
        }
    }

    // Docker Hub and Quay let anyone read a public repository, so only the push would fail there.
    [Theory]
    [InlineData(null, null, "USER_NAME and USER_TOKEN")]
    [InlineData("user", null, "USER_TOKEN")]
    [InlineData("user", "", "USER_TOKEN")]
    [InlineData("", "secret", "USER_NAME")]
    public void RefusesAReleaseWithoutTheLoginVariables(string? username, string? token, string missing)
    {
        var handler = new FakeHandler { Respond = _ => FakeHandler.Json("""{"tags":[]}""") };
        using var http = new HttpClient(handler);
        var publisher = new ContainerPublisher(name => name == "USER_NAME" ? username : token, http);
        ContainerTarget[] containers = [Settings() with { Auth = ContainerAuth.Variables, UsernameVariable = "USER_NAME", TokenVariable = "USER_TOKEN" }];

        foreach (var action in (Action[])[
            () => publisher.Preflight(containers, Version),
            () => publisher.Check(containers, assets, Version, true, progress.Add),
            () => publisher.Publish(containers, assets, Version, progress.Add)])
        {
            Assert.EndsWith($"\nregistry.example.com/widget: Set {missing} to log in to the registry.", Fails(action), StringComparison.Ordinal);
        }

        // A prerelease publishes no image, so it needs no login.
        publisher.Check(containers, assets, ReleaseVersion.Parse("1.2.3-rc.1"), false, progress.Add);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ReadsTheLoginFromTheEnvironment()
    {
        Dictionary<string, string> environment = new() { ["GITHUB_ACTOR"] = "actor", ["GITHUB_TOKEN"] = "secret", ["USER_NAME"] = "user", ["USER_TOKEN"] = "other" };
        string? Read(string name) => environment.GetValueOrDefault(name);
        var variables = Settings() with { Auth = ContainerAuth.Variables, UsernameVariable = "USER_NAME", TokenVariable = "USER_TOKEN" };

        Assert.Equal(Convert.ToBase64String("actor:secret"u8), ContainerPublisher.Credentials(Settings("ghcr.io"), Read)!.Basic);
        Assert.Equal(Convert.ToBase64String("user:other"u8), ContainerPublisher.Credentials(variables, Read)!.Basic);
        environment["GH_TOKEN"] = "first";
        Assert.Equal(Convert.ToBase64String("actor:first"u8), ContainerPublisher.Credentials(Settings("ghcr.io"), Read)!.Basic);
        Assert.Equal("RegistryCredentials([REDACTED])", ContainerPublisher.Credentials(Settings("ghcr.io"), Read)!.ToString());
        environment["USER_TOKEN"] = string.Empty;
        Assert.Null(ContainerPublisher.Credentials(variables, Read));
        environment.Remove("GITHUB_ACTOR");
        Assert.Null(ContainerPublisher.Credentials(Settings("ghcr.io"), Read));
    }

    [Theory]
    [InlineData("registry.example.com")]
    [InlineData("ghrc.io")]
    [InlineData("ghcr.io.example.com")]
    [InlineData("ghcr.io:443")]
    public void RefusesTheGitHubTokenForOtherRegistriesInSettingsFromCode(string registry)
    {
        var error = Assert.Throws<ReleaseException>(() => ContainerPublisher.Credentials(Settings(registry), _ => "secret"));

        Assert.Equal($"The container entry {registry}/widget can't use \"github-token\" with {registry}, because it is only for ghcr.io. Set \"auth\": \"variables\".", error.Message);
    }

    public void Dispose() => directory.Dispose();
}
