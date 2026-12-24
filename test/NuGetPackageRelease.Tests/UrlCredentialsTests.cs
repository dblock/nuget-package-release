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
    public void KeepsEverythingElse(string text) => Assert.Equal(text, UrlCredentials.Remove(text));
}
