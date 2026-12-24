using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NuGetPackageRelease.Tests;

/// <summary>
/// The registry client against a server on this machine.
/// </summary>
public sealed class ContainerRegistryTests : IDisposable
{
    private readonly HttpListener listener;
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly Uri origin;
    private readonly List<string> requests = [];
    private readonly Dictionary<string, byte[]> blobs = [];
    private readonly Dictionary<string, byte[]> manifests = [];
    private int logins;
    private string token = string.Empty;

    public ContainerRegistryTests()
    {
        (listener, origin) = Listen(FreePort);
        _ = Task.Run(Serve);
    }

    /// <summary>
    /// The challenge of a refused request.
    /// </summary>
    private string? Challenge { get; set; }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    // HttpListener cannot bind port 0, and another test can take a free port before the listener does.
    private static (HttpListener Listener, Uri Origin) Listen(Func<int> port)
    {
        for (var attempt = 1; ; attempt++)
        {
            var origin = new Uri($"http://127.0.0.1:{port()}/");
            var listener = new HttpListener();
            listener.Prefixes.Add(origin.AbsoluteUri);
            try
            {
                listener.Start();
                return (listener, origin);
            }
            catch (HttpListenerException) when (attempt < 10)
            {
                listener.Close();
            }
        }
    }

    [Fact]
    public void ListensOnAnotherPortWhenTheFirstIsTaken()
    {
        var ports = new Queue<int>([origin.Port, FreePort()]);

        var (second, address) = Listen(ports.Dequeue);

        using (second)
        {
            Assert.NotEqual(origin.Port, address.Port);
            Assert.True(second.IsListening);
        }
    }

    /// <summary>
    /// Answers a request before the registry does, and returns true when it did.
    /// </summary>
    private Func<HttpListenerContext, bool> Override { get; set; } = _ => false;

    private static RegistryCredentials Credentials => new("user", "secret");

    private static string Basic => $"Basic {Convert.ToBase64String("user:secret"u8)}";

    private ContainerRegistry Client(RegistryCredentials? credentials, ContainerAccess access = ContainerAccess.Push) => new(http, origin, "owner/widget", credentials, access);

    private void RequireToken()
    {
        token = "token-1";
        Challenge = $"Bearer realm=\"{origin}token\",service=\"registry\"";
    }

    private static void Publish(ContainerRegistry registry)
    {
        var images = new[] { "amd64", "arm64" }.Select(architecture => ContainerImage.Read(new MemoryStream(ImageArchive.Save(architecture)))).ToList();
        foreach (var blob in images.SelectMany(image => image.Blobs).DistinctBy(blob => blob.Digest))
        {
            if (!registry.HasBlob(blob.Digest))
            {
                registry.PutBlob(blob);
            }
        }

        registry.PutManifest("1.2.3", ContainerImage.Index(images));
    }

    [Fact]
    public void LogsInOnceAndSendsTheCredentialsOnlyToTheTokenService()
    {
        RequireToken();
        var registry = Client(Credentials);

        Publish(registry);

        Assert.Equal(1, logins);
        Assert.Equal(5, blobs.Count);
        Assert.Equal(ImageArchive.Digest(manifests["1.2.3"]), registry.ManifestDigest("1.2.3"));
        Assert.Null(registry.ManifestDigest("9.9.9"));
        Assert.Equal(manifests["1.2.3"], registry.Manifest("1.2.3"));
        Assert.Null(registry.Manifest("9.9.9"));
        Assert.Equal([$"GET /token?service=registry&scope=repository%3Aowner%2Fwidget%3Apull%2Cpush {Basic}"], requests.Where(request => request.Contains("Basic", StringComparison.Ordinal)));
    }

    [Fact]
    public void AsksForATokenAnonymouslyWithoutCredentials()
    {
        RequireToken();

        Assert.False(Client(null).HasBlob("sha256:none"));

        Assert.Contains("GET /token?service=registry&scope=repository%3Aowner%2Fwidget%3Apull%2Cpush ", requests);
    }

    [Fact]
    public void AsksOnlyToPullWithALoginToo()
    {
        RequireToken();

        Assert.Null(Client(Credentials, ContainerAccess.Pull).Manifest("1.2.3"));

        Assert.Contains($"GET /token?service=registry&scope=repository%3Aowner%2Fwidget%3Apull {Basic}", requests);
    }

    [Fact]
    public void LogsInAgainWhenTheTokenExpires()
    {
        RequireToken();
        var registry = Client(Credentials);
        registry.HasBlob("sha256:none");
        token = "token-2";

        registry.HasBlob("sha256:none");

        Assert.Equal(2, logins);
    }

    [Fact]
    public void LogsInWithBasicWhenAsked()
    {
        Challenge = "Basic realm=\"registry\"";

        Assert.False(Client(Credentials).HasBlob("sha256:none"));
        Assert.Equal("The registry requires credentials.", Assert.Throws<ReleaseException>(() => Client(null).HasBlob("sha256:none")).Message);
    }

    [Theory]
    [InlineData(null, "The registry refused the request without a challenge.")]
    [InlineData("Digest realm=\"x\"", "The registry refused the request without a challenge.")]
    [InlineData("Bearer service=\"registry\"", "The registry named no HTTPS token service.")]
    [InlineData("Bearer realm=\"http://token.example.com/token\"", "The registry named no HTTPS token service.")]
    [InlineData("Bearer realm=\"https://user@token.example.com/token\"", "The registry named no HTTPS token service.")]
    public void RefusesAnUnsafeChallenge(string? challenge, string message)
    {
        Override = context =>
        {
            context.Response.StatusCode = 401;
            if (challenge is not null)
            {
                context.Response.Headers.Add("WWW-Authenticate", challenge);
            }

            return true;
        };

        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Client(Credentials).Tags()).Message);
        Assert.DoesNotContain(requests, request => request.Contains("Basic", StringComparison.Ordinal));
    }

    [Fact]
    public void RequiresHttpsAwayFromThisMachine() =>
        Assert.Equal("The container registry must use HTTPS.", Assert.Throws<ReleaseException>(() => new ContainerRegistry(http, new Uri("http://registry.example.com/"), "widget", null, ContainerAccess.Push)).Message);

    [Fact]
    public void FollowsTheTagPagesAndReportsAStatus()
    {
        Override = context =>
        {
            var last = context.Request.QueryString["last"];
            if (last is null)
            {
                context.Response.Headers.Add("Link", "</v2/owner/widget/tags/list?n=1000&last=1.0.0>; rel=\"next\"");
            }

            Reply(context, 200, last is null ? """{"tags":["1.0.0"]}""" : """{"tags":["2.0.0"]}""");
            return true;
        };
        Assert.Equal(["1.0.0", "2.0.0"], Client(null).Tags());

        Override = context =>
        {
            context.Response.StatusCode = 500;
            return true;
        };
        Assert.Equal("The registry tag listing failed with HTTP 500.", Assert.Throws<ReleaseException>(() => Client(null).Tags()).Message);
    }

    [Theory]
    [InlineData(404, true)]
    [InlineData(401, false)]
    [InlineData(403, false)]
    public void TreatsOnlyAMissingRepositoryAsEmpty(int status, bool empty)
    {
        Override = context =>
        {
            context.Response.StatusCode = status;
            return true;
        };

        if (empty)
        {
            Assert.Empty(Client(null).Tags());
        }
        else
        {
            Assert.Throws<ReleaseException>(() => Client(null).Tags());
        }
    }

    [Fact]
    public void RefusesAnotherOrigin()
    {
        Override = context =>
        {
            context.Response.Headers.Add("Link", "<https://other.example.com/v2/>; rel=\"next\"");
            context.Response.RedirectLocation = "https://other.example.com/upload";
            Reply(context, context.Request.HttpMethod == "POST" ? 202 : 200, """{"tags":[]}""");
            return true;
        };

        Assert.Equal("The registry returned a location on another origin.", Assert.Throws<ReleaseException>(() => Client(Credentials).Tags()).Message);
        Assert.Equal("The registry returned a location on another origin.", Assert.Throws<ReleaseException>(() => Client(Credentials).PutBlob(ContainerContent.Of("a/b", [1]))).Message);
    }

    [Fact]
    public void DoesNotFollowARedirect()
    {
        Override = context =>
        {
            context.Response.RedirectLocation = $"{origin}elsewhere";
            context.Response.StatusCode = 307;
            return true;
        };

        Assert.Equal("The registry blob lookup failed with HTTP 307.", Assert.Throws<ReleaseException>(() => Client(Credentials).HasBlob("sha256:none")).Message);
        Assert.Single(requests);
    }

    [Fact]
    public void KeepsTheQueryOfAnUploadLocation()
    {
        Client(null).PutBlob(ContainerContent.Of("a/b", [1]));

        Assert.Contains(requests, request => request.StartsWith("PUT /v2/owner/widget/blobs/uploads/1?state=a%2Fb&digest=sha256%3A", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectsAManifestThatTheRegistryStoresAsAnother()
    {
        Override = context =>
        {
            context.Response.Headers.Add("Docker-Content-Digest", $"sha256:{new string('0', 64)}");
            context.Response.StatusCode = 201;
            return true;
        };

        Assert.StartsWith($"The registry stored 1.2.3 as sha256:{new string('0', 64)}, not sha256:", Assert.Throws<ReleaseException>(() => Client(null).PutManifest("1.2.3", ContainerContent.Of("a/b", [1]))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tags": "9.0.0"}""")]
    [InlineData("""{"tags": [1]}""")]
    public void DoesNotReadAMalformedTagListingAsEmpty(string body)
    {
        Override = context =>
        {
            Reply(context, 200, body);
            return true;
        };

        Assert.Equal("The registry returned a tag listing without a list of tags.", Assert.Throws<ReleaseException>(() => Client(null).Tags()).Message);
    }

    [Fact]
    public void ReadsNullTagsAsNone()
    {
        Override = context =>
        {
            Reply(context, 200, """{"tags": null}""");
            return true;
        };

        Assert.Empty(Client(null).Tags());
    }

    [Theory]
    [InlineData("not json", "The registry tag listing did not return JSON.")]
    [InlineData("""{"tags": ["\ud800"]}""", "The registry tag listing did not return JSON.")]
    [InlineData(null, "The registry tag listing response could not be read, or is over 4194304 bytes.")]
    public void RejectsABodyThatCannotBeRead(string? body, string message)
    {
        Override = context =>
        {
            Reply(context, 200, body ?? new string(' ', 5 * 1024 * 1024));
            return true;
        };

        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Client(null).Tags()).Message);
    }

    [Fact]
    public void LooksUpABlobOfAnyLength()
    {
        Override = context =>
        {
            context.Response.ContentLength64 = 100 * 1024 * 1024;
            return true;
        };

        Assert.True(Client(null).HasBlob("sha256:large"));
    }

    [Fact]
    public void RejectsAManifestThatIsTooLarge()
    {
        Override = context =>
        {
            Reply(context, 200, new string(' ', (4 * 1024 * 1024) + 1));
            return true;
        };

        Assert.Equal("The registry manifest download response could not be read, or is over 4194304 bytes.", Assert.Throws<ReleaseException>(() => Client(Credentials).Manifest("1.2.3")).Message);
    }

    [Fact]
    public void RejectsADigestThatIsNotOne()
    {
        Override = context =>
        {
            context.Response.Headers.Add("Docker-Content-Digest", Basic);
            return true;
        };

        Assert.Equal("The registry reports a digest that is not a SHA-256 digest.", Assert.Throws<ReleaseException>(() => Client(Credentials).ManifestDigest("1.2.3")).Message);
    }

    [Fact]
    public void ReportsAFailedRequestWithoutItsUrl()
    {
        listener.Stop();

        Assert.Equal("The container registry request failed. Read the registry's state before retrying.", Assert.Throws<ReleaseException>(() => Client(Credentials).Tags()).Message);
    }

    public void Dispose()
    {
        listener.Close();
        http.Dispose();
    }

    private static void Reply(HttpListenerContext context, int status, string body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        try
        {
            context.Response.OutputStream.Write(bytes);
        }
        catch (Exception exception) when (exception is HttpListenerException or IOException)
        {
            // The client stops reading a body that is too large.
        }
    }

    private async Task Serve()
    {
        try
        {
            while (true)
            {
                var context = await listener.GetContextAsync();
                Answer(context);
                context.Response.Close();
            }
        }
        catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private void Answer(HttpListenerContext context)
    {
        var request = context.Request;
        using var body = new MemoryStream();
        request.InputStream.CopyTo(body);
        requests.Add($"{request.HttpMethod} {request.RawUrl} {request.Headers["Authorization"]}");
        if (Override(context))
        {
            return;
        }

        var path = request.Url!.AbsolutePath;
        if (path == "/token")
        {
            logins++;
            Reply(context, 200, $$"""{"access_token":"{{token}}"}""");
            return;
        }

        var authorization = request.Headers["Authorization"];
        if (Challenge is not null && (token.Length > 0 ? authorization != $"Bearer {token}" : authorization != Basic))
        {
            context.Response.Headers.Add("WWW-Authenticate", Challenge);
            context.Response.StatusCode = 401;
            return;
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        if (request.HttpMethod == "POST")
        {
            context.Response.RedirectLocation = "/v2/owner/widget/blobs/uploads/1?state=a%2Fb";
            context.Response.StatusCode = 202;
        }
        else if (path.Contains("/blobs/uploads/", StringComparison.Ordinal))
        {
            blobs[request.QueryString["digest"]!] = body.ToArray();
            context.Response.StatusCode = 201;
        }
        else if (path.Contains("/blobs/", StringComparison.Ordinal))
        {
            context.Response.StatusCode = blobs.ContainsKey(Uri.UnescapeDataString(name)) ? 200 : 404;
        }
        else if (request.HttpMethod == "PUT")
        {
            manifests[name] = body.ToArray();
            context.Response.Headers.Add("Docker-Content-Digest", ImageArchive.Digest(body.ToArray()));
            context.Response.StatusCode = 201;
        }
        else if (manifests.TryGetValue(name, out var manifest))
        {
            context.Response.Headers.Add("Docker-Content-Digest", ImageArchive.Digest(manifest));
            if (request.HttpMethod == "GET")
            {
                context.Response.OutputStream.Write(manifest);
            }
        }
        else
        {
            context.Response.StatusCode = 404;
        }
    }
}
