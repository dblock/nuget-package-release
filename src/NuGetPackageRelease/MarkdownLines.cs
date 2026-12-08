namespace NuGetPackageRelease;

/// <summary>
/// The lines of a Markdown document, with their line endings and whether each is inside a fenced code block.
/// </summary>
internal sealed class MarkdownLines
{
    private readonly List<string> lines;
    private readonly List<bool> fenced;

    public MarkdownLines(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        NewLine = DetectNewLine(source);
        lines = [.. source.Split('\n').Select(line => line.TrimEnd('\r'))];
        EndsWithNewLine = source.EndsWith('\n');
        if (EndsWithNewLine)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        fenced = Fences(lines);
    }

    public string NewLine { get; }

    public bool EndsWithNewLine { get; }

    public IReadOnlyList<string> Lines => lines;

    public bool IsFenced(int index) => fenced[index];

    /// <summary>
    /// The indexes of level-two ATX headings outside fenced code.
    /// </summary>
    public IEnumerable<int> SectionHeadings() =>
        Enumerable.Range(0, lines.Count).Where(index => !fenced[index] && lines[index].StartsWith("## ", StringComparison.Ordinal));

    /// <summary>
    /// The index after the last line of the section that starts at a heading.
    /// </summary>
    public int SectionEnd(int heading) =>
        SectionHeadings().Where(index => index > heading).DefaultIfEmpty(lines.Count).First();

    public string Body(int heading) => string.Join("\n", lines.Skip(heading + 1).Take(SectionEnd(heading) - heading - 1)).Trim();

    public void Replace(int index, string line) => lines[index] = line;

    public void Insert(int index, IEnumerable<string> inserted)
    {
        var added = inserted.ToList();
        lines.InsertRange(index, added);
        fenced.InsertRange(index, added.Select(_ => false));
    }

    public void RemoveAt(int index)
    {
        lines.RemoveAt(index);
        fenced.RemoveAt(index);
    }

    public override string ToString() => string.Join(NewLine, lines) + (EndsWithNewLine ? NewLine : string.Empty);

    private static string DetectNewLine(string source)
    {
        var crlf = source.Split("\r\n").Length - 1;
        var lf = source.Split('\n').Length - 1;
        if (source.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\r', StringComparison.Ordinal) || (crlf > 0 && crlf != lf))
        {
            throw new ReleaseException("The changelog mixes line endings. Use only LF or only CRLF.");
        }

        return crlf > 0 ? "\r\n" : "\n";
    }

    private static List<bool> Fences(List<string> lines)
    {
        var result = new List<bool>(lines.Count);
        string? fence = null;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart(' ');
            var marker = line.Length - trimmed.Length <= 3 && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
                ? new string(trimmed[0], trimmed.TakeWhile(c => c == trimmed[0]).Count())
                : null;
            if (fence is null && marker is not null)
            {
                fence = marker;
                result.Add(true);
            }
            else if (fence is not null)
            {
                result.Add(true);
                if (marker is not null && marker[0] == fence[0] && marker.Length >= fence.Length && trimmed.Trim() == marker)
                {
                    fence = null;
                }
            }
            else
            {
                result.Add(false);
            }
        }

        return result;
    }
}
