using System.Text;
using System.Text.RegularExpressions;

namespace NuGetPackageRelease;

/// <summary>
/// Edits one section of a Markdown file, from a heading to the next heading of the same or a higher level.
/// </summary>
/// <remarks>
/// Exactly one heading must match the given line, ignoring lines in code blocks, block quotes, and HTML.
/// The rest of the file, its line endings, and its byte order mark stay as they are.
/// </remarks>
public sealed partial class MarkdownSection
{
    private readonly string path;
    private readonly string heading;

    /// <summary>
    /// Selects a section.
    /// </summary>
    /// <param name="path">The Markdown file, absolute or relative to the current directory.</param>
    /// <param name="heading">The complete heading line, such as <c>## Usage</c>.</param>
    public MarkdownSection(string path, string heading)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(heading);
        if (!CompleteHeading().IsMatch(heading))
        {
            throw new ReleaseException("Expected a complete single-line ATX Markdown heading.");
        }

        this.path = path;
        this.heading = heading;
    }

    /// <summary>
    /// Checks that the file has the section, without changing it.
    /// </summary>
    /// <returns>This section.</returns>
    public MarkdownSection Validate()
    {
        Read();
        return this;
    }

    /// <summary>
    /// Replaces the whole body of the section, including its subsections.
    /// </summary>
    /// <param name="body">The new body. Empty leaves a blank section.</param>
    public void Replace(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        DetectNewLine(body);
        var document = Read();
        var newLine = document.NewLine;
        var text = WithNewLines(body, newLine).Trim('\r', '\n');
        var tail = document.End < document.Source.Length ? newLine + newLine
            : document.Source.EndsWith(newLine, StringComparison.Ordinal) ? newLine
            : string.Empty;
        Write(document, text.Length == 0 ? newLine + newLine : newLine + newLine + text + tail);
    }

    /// <summary>
    /// Replaces the first occurrence of a text in the body of the section.
    /// </summary>
    /// <param name="search">The text to find.</param>
    /// <param name="replacement">The text to put in its place, taken as it is.</param>
    public void Replace(string search, string replacement)
    {
        ArgumentException.ThrowIfNullOrEmpty(search);
        ArgumentNullException.ThrowIfNull(replacement);
        DetectNewLine(replacement);
        var document = Read();
        var found = WithNewLines(search, document.NewLine);
        Edit(document, text => text.IndexOf(found, StringComparison.Ordinal) is var index and >= 0
            ? string.Concat(text.AsSpan(0, index), WithNewLines(replacement, document.NewLine), text.AsSpan(index + found.Length))
            : text);
    }

    /// <summary>
    /// Replaces every match of a regular expression in the body of the section.
    /// </summary>
    /// <param name="search">The expression.</param>
    /// <param name="replacement">The replacement, with substitutions such as <c>$1</c>.</param>
    public void Replace(Regex search, string replacement)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(replacement);
        DetectNewLine(replacement);
        var document = Read();
        Edit(document, text => search.Replace(text, WithNewLines(replacement, document.NewLine)));
    }

    // The line breaks around the text of the body are not searched, so a replacement never joins it to a heading.
    private void Edit(Document document, Func<string, string> change)
    {
        var body = document.Body;
        var text = body.Trim('\r', '\n');
        if (text.Length > 0)
        {
            var before = body.Length - body.TrimStart('\r', '\n').Length;
            Write(document, string.Concat(body.AsSpan(0, before), change(text), body.AsSpan(before + text.Length)));
        }
    }

    private static string WithNewLines(string text, string newLine) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newLine, StringComparison.Ordinal);

    private static string DetectNewLine(string source)
    {
        var crlf = source.Split("\r\n").Length - 1;
        var lf = source.Split('\n').Length - 1;
        if (source.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\r', StringComparison.Ordinal) || (crlf > 0 && crlf != lf))
        {
            throw new ReleaseException("Mixed or unsupported Markdown line endings.");
        }

        return crlf > 0 ? "\r\n" : "\n";
    }

    private Document Read()
    {
        var bytes = File.ReadAllBytes(path);
        var marked = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var skipped = marked ? Encoding.UTF8.Preamble.Length : 0;
        string source;
        try
        {
            source = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes, skipped, bytes.Length - skipped);
        }
        catch (DecoderFallbackException exception)
        {
            throw new ReleaseException($"{path} is not UTF-8.", exception);
        }

        var newLine = DetectNewLine(source);
        var headings = Headings(source);
        var matches = headings.Where(found => found.Line.TrimEnd(' ', '\t') == heading.TrimEnd(' ', '\t')).ToList();
        if (matches.Count != 1)
        {
            throw new ReleaseException("Expected exactly one matching Markdown heading.");
        }

        var match = matches[0];
        var end = headings.Where(other => other.Start > match.Start && other.Level <= match.Level).Select(other => other.Start).DefaultIfEmpty(source.Length).First();
        return new Document(source, newLine, marked, match.Level, match.Start + match.Line.Length, end);
    }

    private void Write(Document document, string body)
    {
        DetectNewLine(body);
        if (Headings(body).Any(added => added.Level <= document.Level))
        {
            throw new ReleaseException("The new body has a heading that would end the section. Use headings of a lower level.");
        }

        if (body != document.Body)
        {
            var updated = string.Concat(document.Source.AsSpan(0, document.Start), body, document.Source.AsSpan(document.End));
            File.WriteAllText(path, updated, new UTF8Encoding(document.Marked));
        }
    }

    // The top-level headings. Lines in code blocks, block quotes, list items, and HTML blocks are not headings.
    private static List<Heading> Headings(string source)
    {
        var headings = new List<Heading>();
        string? fence = null;
        var fenceIndent = 0;
        string? htmlEnd = null;
        int? listIndent = null;
        (int Start, string Line)? paragraph = null;
        // Set in a list, quote, or table, whose lines a setext underline cannot turn into a heading.
        var container = false;
        var start = 0;
        foreach (var raw in source.Split('\n'))
        {
            var offset = start;
            start += raw.Length + 1;
            var line = raw.TrimEnd('\r');
            var trimmed = line.TrimStart(' ', '\t');
            var indent = line[..^trimmed.Length].Aggregate(0, (column, c) => c == '\t' ? column + 4 - (column % 4) : column + 1);

            // A code block in a list item also ends with the item.
            if (fence is not null && trimmed.Length > 0 && indent < fenceIndent)
            {
                (fence, listIndent) = (null, null);
            }

            if (fence is not null)
            {
                var closing = trimmed.TrimEnd();
                if (indent <= fenceIndent + 3 && closing.Length >= fence.Length && closing.All(c => c == fence[0]))
                {
                    fence = null;
                }

                continue;
            }

            if (htmlEnd is not null)
            {
                if (htmlEnd.Length == 0 ? trimmed.Length == 0 : line.Contains(htmlEnd, StringComparison.OrdinalIgnoreCase))
                {
                    htmlEnd = null;
                }

                continue;
            }

            if (trimmed.Length == 0)
            {
                (paragraph, container) = (null, false);
                continue;
            }

            var listItem = ListItem().Match(line);
            if (listIndent is { } content && indent < content && !listItem.Success)
            {
                listIndent = null;
            }

            if (indent > 3 || (listIndent is { } inside && indent >= inside))
            {
                // Indented code, or the content of a list item. A paragraph may continue on an indented line.
                var nested = Fence().Match(trimmed);
                if (listIndent is { } column && indent - column <= 3 && nested.Success)
                {
                    (fence, fenceIndent) = (nested.Value, column);
                }
                continue;
            }

            var opening = Fence().Match(trimmed);
            if (opening.Success)
            {
                (fence, fenceIndent, paragraph, container) = (opening.Value, 0, null, false);
            }
            else if (Html(trimmed, interrupts: paragraph is not null) is { } until)
            {
                (htmlEnd, paragraph, container) = (until.Length > 0 && line.Contains(until, StringComparison.OrdinalIgnoreCase) ? null : until, null, false);
            }
            else if (AtxHeading().Match(trimmed) is { Success: true } atx)
            {
                headings.Add(new Heading(offset, line, atx.Groups[1].Length));
                (paragraph, container) = (null, false);
            }
            else if (paragraph is { } above && SetextUnderline().IsMatch(trimmed))
            {
                headings.Add(new Heading(above.Start, above.Line, trimmed[0] == '=' ? 1 : 2));
                paragraph = null;
            }
            else if (listItem.Success)
            {
                (listIndent, paragraph, container) = (listItem.Length, null, true);
            }
            else if (ThematicBreak().IsMatch(trimmed))
            {
                (paragraph, container) = (null, false);
            }
            else if (trimmed.StartsWith('>') || trimmed.StartsWith('|') || TableDelimiter().IsMatch(trimmed))
            {
                (paragraph, container) = (null, true);
            }
            else if (!container)
            {
                paragraph ??= (offset, line);
            }
        }

        return headings;
    }

    // The text that ends the HTML block that a line starts, empty when a blank line ends it, or null when the line starts none.
    // Any other tag alone on its line starts a block only outside a paragraph.
    private static string? Html(string line, bool interrupts) =>
        line.StartsWith("<!--", StringComparison.Ordinal) ? "-->"
        : RawHtml().Match(line) is { Success: true } raw ? $"</{raw.Groups[1].Value}>"
        : BlockTag().IsMatch(line) || (!interrupts && LoneTag().IsMatch(line)) ? string.Empty
        : null;

    [GeneratedRegex(@"\A#{1,6}[ \t]+\S[^\r\n]*\z")]
    private static partial Regex CompleteHeading();

    [GeneratedRegex(@"\A(#{1,6})(?:[ \t]|\z)")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"\A(?:`{3,}(?=[^`]*\z)|~{3,})")]
    private static partial Regex Fence();

    [GeneratedRegex(@"\A {0,3}(?:[-+*]|[0-9]{1,9}[.)])(?:[ \t]+|\z)")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"\A(?:=+|-+)[ \t]*\z")]
    private static partial Regex SetextUnderline();

    [GeneratedRegex(@"\A(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})\z")]
    private static partial Regex ThematicBreak();

    [GeneratedRegex(@"\A<(script|pre|style|textarea)(?=[\s>]|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex RawHtml();

    [GeneratedRegex(@"\A</?(?:address|article|aside|blockquote|body|caption|center|col|colgroup|dd|details|dialog|div|dl|dt|fieldset|figcaption|figure|footer|form|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|nav|ol|p|section|source|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?=[\s/>]|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTag();

    [GeneratedRegex(@"\A</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>[ \t]*\z")]
    private static partial Regex LoneTag();

    [GeneratedRegex(@"\A(?=[^|]*\|)[|: \t-]+\z")]
    private static partial Regex TableDelimiter();

    private sealed record Heading(int Start, string Line, int Level);

    private sealed record Document(string Source, string NewLine, bool Marked, int Level, int Start, int End)
    {
        public string Body => Source[Start..End];
    }
}
