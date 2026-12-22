using System.Text;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease.Tests;

public sealed class MarkdownSectionTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("npr-markdown-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string Markdown(string text)
    {
        var path = Path.Combine(directory, "README.md");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ReplacesTheBodyUpToTheNextHeadingOfTheSameLevel()
    {
        var path = Markdown("# Widget\n\n## Status\n\nold\n\n### Child\n\nnested\n\n## History\n\nkept\n");

        new MarkdownSection(path, "## Status").Replace("\nVersion 1.2.3.\n\n");

        Assert.Equal("# Widget\n\n## Status\n\nVersion 1.2.3.\n\n## History\n\nkept\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("## Status\n\nold\n", "new", "## Status\n\nnew\n")]
    [InlineData("## Status\n\nold", "new", "## Status\n\nnew")]
    [InlineData("## Status\nold\n", "", "## Status\n\n")]
    [InlineData("## Status\n\nold\n\nNext\n----\n", "new", "## Status\n\nnew\n\nNext\n----\n")]
    [InlineData("## Status\r\n\r\nold\r\n\r\n## Other\r\n", "one\ntwo", "## Status\r\n\r\none\r\ntwo\r\n\r\n## Other\r\n")]
    public void KeepsTheShapeOfTheFile(string source, string body, string expected)
    {
        var path = Markdown(source);

        new MarkdownSection(path, "## Status").Replace(body);

        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("```\n## Status\n```")]
    [InlineData("~~~~\n~~~\n## Status\n~~~~")]
    [InlineData("    ## Status")]
    [InlineData("> ## Status")]
    [InlineData("- ## Status")]
    [InlineData("- item\n\n  ## Status")]
    [InlineData("- item\n\n  ```\n  ## Status\n  ```")]
    [InlineData("- item\n\n  ```\n## Elsewhere")]
    [InlineData("<!--\n## Status\n-->")]
    [InlineData("<div>\n## Status\n</div>")]
    [InlineData("<pre>\n\n## Status\n</pre>")]
    public void IgnoresHeadingsInCodeQuotesListsAndHtml(string example)
    {
        var path = Markdown($"{example}\n\n## Status\n\nold\n");

        new MarkdownSection(path, "## Status").Replace("new");

        Assert.Equal($"{example}\n\n## Status\n\nnew\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("# Status\n")]
    [InlineData("## Status ##\n")]
    [InlineData("## Status\n\n## Status\n")]
    public void NeedsExactlyOneMatchingHeading(string source)
    {
        var path = Markdown(source);

        var error = Assert.Throws<ReleaseException>(() => new MarkdownSection(path, "## Status").Replace("new"));

        Assert.Equal("Expected exactly one matching Markdown heading.", error.Message);
        Assert.Throws<ReleaseException>(() => new MarkdownSection(path, "## Status").Validate());
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("Status")]
    [InlineData("## ")]
    [InlineData("## Status\n")]
    [InlineData("####### Status")]
    public void NeedsACompleteHeadingLine(string heading)
    {
        var error = Assert.Throws<ReleaseException>(() => new MarkdownSection("README.md", heading));

        Assert.Equal("Expected a complete single-line ATX Markdown heading.", error.Message);
    }

    [Theory]
    [InlineData("## Status\r\n\n", "new")]
    [InlineData("## Status\rold", "new")]
    [InlineData("## Status\n\nold\n", "new\r\nmixed\n")]
    public void RejectsMixedLineEndings(string source, string body)
    {
        var path = Markdown(source);

        var error = Assert.Throws<ReleaseException>(() => new MarkdownSection(path, "## Status").Replace(body));

        Assert.Equal("Mixed or unsupported Markdown line endings.", error.Message);
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Fact]
    public void ReplacesTextInTheBodyOnly()
    {
        var path = Markdown("## Old\n\n## Status\r\n".ReplaceLineEndings("\r\n") + "\r\nOld Old 1.0.0 2.0.0\r\n\r\n## History\r\nOld 1.0.0\r\n");
        var section = new MarkdownSection(path, "## Status");

        section.Replace("Old", "$1\nnew");
        section.Replace(new Regex(@"(\d+)\.0\.0"), "$1.1.0");

        Assert.Equal("## Old\r\n\r\n## Status\r\n\r\n$1\r\nnew Old 1.1.0 2.1.0\r\n\r\n## History\r\nOld 1.0.0\r\n", File.ReadAllText(path));
    }

    [Fact]
    public void LeavesAFileWithoutAMatchUntouched()
    {
        var path = Markdown("## Status\n\ntext\n");
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        var section = new MarkdownSection(path, "## Status").Validate();

        section.Replace("missing", "new");
        section.Replace(new Regex("missing"), "new");
        section.Replace("text");

        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void KeepsAByteOrderMark()
    {
        var path = Path.Combine(directory, "README.md");
        File.WriteAllText(path, "## Status\n\nold\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        new MarkdownSection(path, "## Status").Replace("new");

        Assert.Equal([.. Encoding.UTF8.Preamble, .. "## Status\n\nnew\n"u8], File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("## Status\n\nGreen.\n<br/>\n## License\nMIT\n", "## Status\n\nnew\n\n## License\nMIT\n")]
    [InlineData("## Status\n\n```md\n    ```\n```\n\n## License\n", "## Status\n\nnew\n\n## License\n")]
    [InlineData("## Status\n\n- one\nwrapped\n---\n\nold\n", "## Status\n\nnew\n")]
    [InlineData("## Status\n\n> one\nwrapped\n---\n\nold\n", "## Status\n\nnew\n")]
    [InlineData("## Status\n\n| a |\n|---|\n| 1 |\n---\n\nold\n", "## Status\n\nnew\n")]
    [InlineData("## Status\n\na | b\n--|--\n1 | 2\n---\n\nold\n", "## Status\n\nnew\n")]
    [InlineData("## Status\n\n\t# build\n\tmake\n", "## Status\n\nnew\n")]
    [InlineData("## Status \n\nold\n", "## Status \n\nnew\n")]
    public void FindsTheEndOfTheSection(string source, string expected)
    {
        var path = Markdown(source);

        new MarkdownSection(path, "## Status").Replace("new");

        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Fact]
    public void NeverJoinsAHeadingToTheBody()
    {
        var path = Markdown("## Status\n\nBeta\n\n## History\n");

        new MarkdownSection(path, "## Status").Replace(new Regex(@"\s*Beta\s*"), string.Empty);

        Assert.Equal("## Status\n\n\n\n## History\n", File.ReadAllText(path));
    }

    [Fact]
    public void RefusesABodyThatWouldEndTheSection()
    {
        var path = Markdown("## Status\n\nold\n");
        var section = new MarkdownSection(path, "## Status");

        Assert.Throws<ReleaseException>(() => section.Replace("a\n\n## b"));
        Assert.Throws<ReleaseException>(() => section.Replace("old", "# b"));
        section.Replace("### c");

        Assert.Equal("## Status\n\n### c\n", File.ReadAllText(path));
    }

    [Fact]
    public void RefusesAFileThatIsNotUtf8()
    {
        var path = Path.Combine(directory, "README.md");
        byte[] bytes = [.. "## Status\n\ncaf"u8, 0xE9, (byte)'\n'];
        File.WriteAllBytes(path, bytes);

        var error = Assert.Throws<ReleaseException>(() => new MarkdownSection(path, "## Status").Replace("new"));

        Assert.EndsWith("is not UTF-8.", error.Message, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
