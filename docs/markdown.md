# Updating Markdown Sections

Use `MarkdownSection` in a [hook](hooks.md) to replace one section of a Markdown file without rewriting the rest.

```csharp
using NuGetPackageRelease;

return NprCli.Run(args, Console.Out, Console.Error, new NprHost
{
    Hooks = new ReleaseHooks().Before(ReleaseStep.Prepare, context =>
    {
        var section = new MarkdownSection(Path.Combine(context.Root, "README.md"), "## Release Status");
        section.Replace($"Documentation for version {context.Version}.");
    }),
});
```

Edit files only before or after `Prepare`, or before `Next`, so that the release commits the change. Use `context.NextVersion` before `Next`.

## Selecting a Section

- The heading is a complete, exact ATX heading line, from `#` to `######`.
- Exactly one heading must match, ignoring lines in code blocks, block quotes, list items, and HTML. A missing or repeated heading fails before anything is written.
- The section runs to the next heading of the same or a higher level, so it includes its subsections.
- The file must be UTF-8. A relative path is relative to the current directory. Combine it with `context.Root` in a hook.
- `section.Validate()` runs the same checks without changing the file.

## Replacing the Body

`Replace(body)` replaces the whole body of the section. The rest of the file stays as it is, with its byte order mark, and line endings follow the file's LF or CRLF style. A file or a replacement that mixes line endings is refused. The same replacement a second time changes nothing. A new body with a heading of the same or a higher level than the section is refused, since it would end the section. At the end of a file, a nonempty body keeps the final line break, or the lack of one. An empty body leaves a blank section.

## Replacing Text in the Body

Pass what to find and what to put in its place to edit text inside the body.

```csharp
using System.Text.RegularExpressions;
using NuGetPackageRelease;

var section = new MarkdownSection("README.md", "## Release Status");
section.Replace("Old wording", "New wording");
section.Replace(new Regex(@"version \d+\.\d+\.\d+"), "version 1.2.3");
```

The search covers the body without the blank lines around it, so a replacement never joins the text to a heading. A text replaces its first occurrence, as it is. A `Regex` replaces every match, with substitutions such as `$1`. An empty replacement removes the match, and no match leaves the file untouched. The heading and other sections never change.
