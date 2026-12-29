namespace NuGetPackageRelease.Tests;

public sealed class UrlCredentialsTests
{
    [Theory]
    [InlineData("https://user:secret@example.com/a", "https://example.com/a")]
    [InlineData("https://token@example.com", "https://example.com")]
    [InlineData("https://user:p@ss@example.com/a", "https://example.com/a")]
    [InlineData("git+ssh://git@example.com/a.git", "git+ssh://example.com/a.git")]
    [InlineData("https://example.com/a?token=secret", "https://example.com/a")]
    [InlineData("https://example.com/a?page=1&access_token=secret&tab=2#top", "https://example.com/a?page=1&tab=2#top")]
    [InlineData("https://example.com/a?page&token=secret", "https://example.com/a?page")]
    [InlineData("https://example.com/a?X-Amz-Signature=secret&sig=secret&apiKey=secret&PASSWORD=secret&user=secret", "https://example.com/a")]
    [InlineData("https://example.com/a#access%5Ftoken=secret", "https://example.com/a")]
    [InlineData("pkg:nuget/A@1.0.0?repository_url=https%3A%2F%2Fuser%3Asecret%40example.com%2Fa%3Ftoken%3Dsecret", "pkg:nuget/A@1.0.0?repository_url=https%3A%2F%2Fexample.com%2Fa")]
    [InlineData("Failed for https://user:secret@example.com/a?token=secret and \"https://b:secret@example.com\".", "Failed for https://example.com/a and \"https://example.com\".")]
    [InlineData("https://user:secret%2Fss@example.com/a", "https://example.com/a")]
    [InlineData("https://sec'ret@example.com/a", "https://example.com/a")]
    [InlineData("https://us'er:secret@example.com/x", "https://example.com/x")]
    [InlineData("pkg:npm/x@1?vcs_url=https%3A%2F%2Fsec'ret%40example.com%2Fr", "pkg:npm/x@1?vcs_url=https%3A%2F%2Fexample.com%2Fr")]
    [InlineData("https://example.com/x?token=ab'secret", "https://example.com/x")]
    [InlineData("https://example.com/x?q='a'&token=secret", "https://example.com/x?q='a'")]
    [InlineData("Open 'https://example.com/x?token=secret', then wait.", "Open 'https://example.com/x', then wait.")]
    [InlineData("https://user:secret%23b@example.com/x", "https://example.com/x")]
    [InlineData("https://user:secret%3Fb@example.com/x", "https://example.com/x")]
    [InlineData("https://user:p%40secret%2Fb@example.com/x", "https://example.com/x")]
    [InlineData("https://secret%3Fq=a@example.com/c", "https://example.com/c")]
    [InlineData("https://user:secret@example.com:8080/@scope/a", "https://example.com:8080/@scope/a")]
    [InlineData("//user:secret@example.com/a", "//example.com/a")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fuser%3Asecret%252Fw%40example.com%2Fa", "pkg:npm/a@1?download_url=https%3A%2F%2Fexample.com%2Fa")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fuser%3Asecret%2540%252Fw%40example.com%2Fa&b=1", "pkg:npm/a@1?download_url=https%3A%2F%2Fexample.com%2Fa&b=1")]
    [InlineData("pkg:npm/a@1?download_url=https://user:secret%40example.com/a", "pkg:npm/a@1?download_url=https%3A%2F%2Fexample.com%2Fa")]
    [InlineData("pkg:npm/a@1?download_url=https://user:secret@example.com/x%20y.zip", "pkg:npm/a@1?download_url=https://example.com/x%20y.zip")]
    [InlineData("pkg:npm/a@1?download_url=https://user:se&secret@example.com/a", "pkg:npm/a@1?download_url=https://example.com/a")]
    [InlineData("pkg:npm/a@https%3A%2F%2Fuser%3Asecret%40example.com%2Fa.tgz", "pkg:npm/a@https%3A%2F%2Fexample.com%2Fa.tgz")]
    public void RemovesCredentials(string text, string expected)
    {
        var clean = UrlCredentials.Remove(text);

        Assert.DoesNotContain("secret", clean, StringComparison.Ordinal);
        Assert.Equal(expected, clean);
    }

    [Theory]
    [InlineData("https://example.com/@scope/a?page=1&author=me&keyword=x#part")]
    [InlineData("pkg:nuget/A@1.0.0?repository_url=https%3a%2f%2fexample.com")]
    [InlineData("Write to someone@example.com. Is a = b?")]
    [InlineData("https://example.com:8080/@scope/a")]
    [InlineData("http://localhost:4873/ms@2.1.3")]
    [InlineData("http://[::1]:80/@scope/a")]
    [InlineData("Use 'https://example.com', 'me@example.com', or {'https://example.com','me@example.com'}.")]
    [InlineData("https://example.com:8080/a%40main")]
    [InlineData("https://example.com:8080/a?email=me%40example.com&amp;b=1")]
    [InlineData("https://example.com/a,mailto:me@example.com")]
    [InlineData("See https://example.com/a: write to me@example.com.")]
    [InlineData("{\"url\":\"https://example.com/a\",\"id\":5,\"email\":\"me@example.com\"}")]
    [InlineData("pkg:deb/debian/a@1%3A2.3-1?arch=amd64&distro=debian-12")]
    [InlineData("http://localhost:4873/@scope/a@1.0.0-rc.1/index.js")]
    [InlineData("git+https://example.com:8443/a.git@main")]
    [InlineData("git+https://example.com:8443/owner/a@0123456789abcdef0123456789abcdef01234567")]
    [InlineData("https://example.com:8443/owner/a@v1.2.3")]
    [InlineData("docker://example.com:5000/a@sha256:abcdef")]
    [InlineData("pkg:generic/a@1?download_url=https://example.com:8080&vcs_url=git+https://example.com/a.git@abc")]
    [InlineData("pkg:oci/a@sha256%3Aabc?repository_url=example.com:5000/a@1&tag=1")]
    [InlineData("pkg:oci/a@sha256%3Aabc?repository_url=example.com/a:1@sha256:abc")]
    [InlineData("pkg:github/a/b@1?vcs_url=git@example.com:a/b.git@abc")]
    [InlineData("https://example.com/a%2Fb%40c%3Fd")]
    [InlineData("See https://example.com:8080, or write to me@example.com.")]
    [InlineData("pkg:npm/%40example/a@1?download_url=https://example.com/a&by=me@example.com")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fexample.com%3Fx=@evil.example")]
    [InlineData("pkg:generic/a@1?image=docker://alpine:3.18")]
    [InlineData("docker://alpine:3.18@sha256:abcdef")]
    [InlineData("See https://example.com/?u=https://example.com:8080, or write to me@example.com.")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fexample.com%3Fpkg%3Dleft%40pad.example")]
    [InlineData("pkg:npm/a@1?vcs_url=git%2Bhttps%3A%2F%2Fexample.com%2Fa.git%40abc")]
    public void KeepsEverythingElse(string text)
    {
        Assert.Equal(text, UrlCredentials.Remove(text));
        Assert.False(UrlCredentials.IsAmbiguous(text));
    }

    [Theory]
    [InlineData("https://user:secret/ss@example.com/x")]
    [InlineData("https://user:secret?ss@example.com/x")]
    [InlineData("https://user:secret#ss@example.com/x")]
    [InlineData("https://user:secret#token=ss@example.com/x")]
    [InlineData("https://user:1secret/ss@example.com/x")]
    [InlineData("https://user:secret'ss@example.com/x")]
    [InlineData("https://me@example.com:secret/ss@example.com/x")]
    [InlineData("https://user:p@secret/ss@example.com/x")]
    [InlineData("https://user:p@secret/ss@10.0.0.1/x")]
    [InlineData("https://user:12/secret@host/x")]
    [InlineData("https://user:12/secret@10.0.0.1/x")]
    [InlineData("https://user:12/secret@1host.example.com/x")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3Asec'ret%2Fx%40example.com%2Fr&z=1")]
    [InlineData("https://example.com/?https://user:secret@example.com/r?a=b")]
    [InlineData("https://example.com/#https://user:secret@example.com/r?a=b")]
    [InlineData("https://example.com/?https%3A%2F%2Fuser%3Asecret%40example.com=1")]
    [InlineData("https://example.com/https%253A%252F%252Fuser%253Asecret%2540example.com%252Fx")]
    [InlineData("pkg:npm/x@1?vcs_url=git+https://me@example.org:SEC&a=RET@host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git+https://me%40example.org:SEC&token=RET@host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3ASEC%2FC&token=RET@host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3ASEC%2FC&a=RET@host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3A12&a=SEC/RET%40host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3ASEC#RET%40host/r")]
    [InlineData("https:\\/\\/user:secret@example.com/x")]
    [InlineData("https:///user:secret@example.com/x")]
    [InlineData("https:/user:secret@example.com/x")]
    [InlineData("https:\\\\user:secret@example.com/x")]
    [InlineData("see //user:secret@example.com/x")]
    [InlineData("https://user&#58;secret&#64;example.com/x")]
    [InlineData("https://user:secret%40example.com/x")]
    [InlineData("https://example.org/me:secret@example.com/x")]
    [InlineData("https://us[er:sec/ret@example.com/x")]
    [InlineData("https://git@example.org:sec/ret@example.com/x")]
    [InlineData("https://user:my secret@example.com/x")]
    [InlineData("https://user:12/secret@1-a.example.com/x")]
    [InlineData("https://example.com/x?a=1&amp;sig=secret")]
    [InlineData("https://example.com/x?a=1;token=secret")]
    [InlineData("https://example.com/x;token=secret")]
    [InlineData("https://example.com/x?auth[token]=secret")]
    [InlineData("https://example.com/x?token%5B%5D=secret")]
    [InlineData("https://example.com/x%3Ftoken=secret")]
    [InlineData("jdbc:sqlserver://example.com:1433;user=sa;password=secret")]
    [InlineData("pkg:npm/x@1?vcs_url=git%2Bhttps%3A%2F%2Fuser%3A12%40secret'%40example.com%2Fr")]
    [InlineData("pkg:npm/x@1?download_url=https%3A%2F%2Fuser%3Ape'secret%40example.com%2Fa.tgz")]
    [InlineData("https://example.org/?u=https%3A%2F%2Fuser%3Ape'secret%40example.com%2Fa&b=1")]
    [InlineData("https://user:12&a/secret@example.com/x")]
    [InlineData("https://user:12?secret@example.com/x")]
    [InlineData("https://user:12#secret@example.com/x")]
    [InlineData("https://user:/secret@example.com/x")]
    [InlineData("https://:12/secret@example.com/x")]
    [InlineData("https://me@example.com:12/secret@example.com/x")]
    [InlineData("https://user:12/@se/cret@example.com/x")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fuser%3A12%2Fsecret%40example.com%2Fx")]
    [InlineData("pkg:npm/x@1?vcs_url=git+https://u:SEC&a=RET@host/r")]
    [InlineData("pkg:npm/x@1?vcs_url=git+https://u:12&a=RET@host/r")]
    [InlineData("pkg:npm/a@1?download_url=https://user:my%20secret@example.com/a")]
    [InlineData("pkg:npm/a@1?download_url=https://secret%2Fss@example.com/a")]
    [InlineData("pkg:npm/a@https%3A%2F%2Fuser%3Ape'secret%40example.com%2Fa.tgz")]
    [InlineData("https%3A%2F%2Fuser%3Asecret/ss%40example.com")]
    [InlineData("From https://user:secret/ss@example.com/x.")]
    [InlineData("pkg:npm/a@1?download_url=https%3A%2F%2Fuser%3Asecret%2Fss%40example.com%2Fx")]
    [InlineData("pkg:npm/a@1?download_url=https://user:secret%2Fss@example.com/x")]
    [InlineData("pkg:npm/a@1?download_url=https://user:secret&secret=1@example.com/x")]
    [InlineData("pkg:npm/a@https%3A%2F%2Fuser%3Asecret%2Fss%40example.com%2Fx")]
    [InlineData("pkg:nuget/A@1.0.0?repository_url=user:secret%40example.com/a")]
    [InlineData("pkg:nuget/A@1.0.0?b=1&repository_url=user%3Asecret%40example.com%2Fa")]
    public void FindsAPasswordWithoutAClearEnd(string text) => Assert.True(UrlCredentials.IsAmbiguous(text));

    [Theory]
    [InlineData("From https://user:secret/ss@example.com/x to y", "From https:// to y")]
    [InlineData("pkg:npm/a@1?download_url=https://user:my%20secret@example.com/a&b=1", "pkg:npm/a@1?b=1")]
    [InlineData("pkg:npm/a@1?download_url=https://example.com%3Fx=@evil.example/a", "pkg:npm/a@1")]
    [InlineData("pkg:nuget/A@1.0.0?repository_url=user:secret%40example.com/a", "pkg:nuget/A@1.0.0")]
    public void RemovesAUrlWithAPasswordWithoutAClearEnd(string text, string expected) => Assert.Equal(expected, UrlCredentials.Remove(text));

    [Fact]
    public void KeepsTheAddressOfAGitRepository()
    {
        Assert.False(UrlCredentials.IsAmbiguous("git+ssh://git@example.com:owner/a.git@v1.2"));
        Assert.Equal("git+ssh://example.com:owner/a.git@v1.2", UrlCredentials.Remove("git+ssh://git@example.com:owner/a.git@v1.2"));
    }

    [Fact]
    public void StopsAtManyNestedUrls()
    {
        var text = string.Concat(Enumerable.Repeat("?a=", 20000));

        Assert.True(UrlCredentials.IsAmbiguous(text));
        Assert.True(UrlCredentials.Remove(text).Length < text.Length);
    }

    [Fact]
    public void StopsAtManyParameters()
    {
        var text = "https://example.com/?" + string.Concat(Enumerable.Repeat("u=//a:b&", 100000));

        Assert.True(UrlCredentials.IsAmbiguous(text));
        Assert.Equal("https://example.com/", UrlCredentials.Remove(text));
    }

    [Theory]
    [InlineData("word ", " ")]
    [InlineData("a", " ")]
    [InlineData("https://example.com/a ", "")]
    [InlineData("&a=b", " ")]
    public void SearchesALongText(string part, string end)
    {
        var text = string.Concat(Enumerable.Repeat(part, 1000000 / part.Length)) + end;

        Assert.Equal(text + "https://example.com/x", UrlCredentials.Remove(text + "https://user:secret@example.com/x"));
        Assert.True(UrlCredentials.IsAmbiguous(text + "https://user:sec/ret@example.com/x"));
        Assert.False(UrlCredentials.IsAmbiguous(text));
    }

    [Fact]
    public void StopsForATextThatTakesTooLong() =>
        Assert.Equal(
            "A text of 1000003 characters takes too long to search for passwords in URLs.",
            Assert.Throws<ReleaseException>(() => UrlCredentials.IsAmbiguous("://" + new string(':', 1000000))).Message);
}
