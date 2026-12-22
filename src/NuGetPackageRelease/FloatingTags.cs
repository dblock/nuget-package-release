using System.Text.Json;

namespace NuGetPackageRelease;

/// <summary>
/// The floating tags of a release, which move to each new release commit of their line.
/// </summary>
public enum FloatingTag
{
    /// <summary>
    /// <c>vX</c>, which follows the releases of a major version.
    /// </summary>
    Major,

    /// <summary>
    /// <c>vX.Y</c>, which follows the releases of a minor version.
    /// </summary>
    Minor,
}

internal static class FloatingTags
{
    internal static IReadOnlyList<FloatingTag> Kinds(JsonElement value, string setting)
    {
        var message = $"{setting} must be a nonempty list of distinct \"major\" and \"minor\".";
        var kinds = new List<FloatingTag>();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var kind = item.ValueKind != JsonValueKind.String ? throw new ReleaseException(message) : item.GetString() switch
                {
                    "major" => FloatingTag.Major,
                    "minor" => FloatingTag.Minor,
                    _ => throw new ReleaseException(message),
                };
                kinds.Add(kinds.Contains(kind) ? throw new ReleaseException(message) : kind);
            }
        }

        return kinds.Count > 0 ? kinds : throw new ReleaseException(message);
    }

    // Reads only floating-tags from the npr.json of an older release, whose other settings this npr may no longer accept.
    internal static IReadOnlyList<FloatingTag> RecordedKinds(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("floating-tags", out var value)
                ? Kinds(value, $"{name} setting \"floating-tags\"")
                : [];
        }
        catch (JsonException exception)
        {
            throw new ReleaseException($"{name} is not valid JSON: {exception.Message}", exception);
        }
    }

    internal static IReadOnlyList<string> Names(ReleaseVersion version, IReadOnlyList<FloatingTag> kinds) =>
        [.. kinds.Select(kind => Name(version, kind))];

    // Moves the floating tags of a stable release to its commit, never back from a later release, and returns those that point at it.
    internal static IReadOnlyList<string> Move(Git git, string remote, ReleaseVersion version, string commit, IReadOnlyList<FloatingTag> kinds, Action<string> progress)
    {
        if (git.RemoteTag(remote, $"v{version}") != commit)
        {
            throw new ReleaseException($"{remote} does not have the tag v{version} at {commit}, so no floating tag moves.");
        }

        var tags = git.RemoteTagObjects(remote, "v*");
        var names = new List<string>();
        var moves = new List<(string Name, string? Object)>();
        foreach (var kind in kinds)
        {
            var name = Name(version, kind);
            var exists = tags.TryGetValue(name, out var current);
            if (exists && current.Commit != commit)
            {
                var pointed = Release(tags, current.Commit, version, kind)
                    ?? throw new ReleaseException($"The floating tag {name} of {remote} points at {current.Commit}, which has no {name} release tag. Check it, then delete or move it, and run the release again.");
                if (pointed.CompareTo(version) >= 0)
                {
                    progress($"{name} stays at the later release {pointed}.");
                    continue;
                }
            }

            names.Add(name);
            if (!exists || current.Commit != commit)
            {
                moves.Add((name, exists ? current.Object : null));
            }
        }

        if (moves.Count > 0)
        {
            git.PushFloatingTags(remote, commit, moves);
            progress($"Moved {string.Join(" and ", moves.Select(tag => tag.Name))} to v{version}.");
        }

        return names;
    }

    // Fails unless each floating tag points at this release, or at a later release of its line.
    internal static void Verify(Git git, string remote, ReleaseVersion version, IReadOnlyList<FloatingTag> kinds)
    {
        var tags = git.RemoteTagObjects(remote, "v*");
        foreach (var kind in kinds)
        {
            var name = Name(version, kind);
            var pointed = tags.TryGetValue(name, out var current) ? Release(tags, current.Commit, version, kind) : null;
            if (pointed is null || pointed.CompareTo(version) < 0)
            {
                throw new ReleaseException($"The floating tag {name} of {remote} does not point at {version} or a later {name} release.");
            }
        }
    }

    private static string Name(ReleaseVersion version, FloatingTag kind) =>
        kind == FloatingTag.Major ? $"v{version.Major}" : $"v{version.Major}.{version.Minor}";

    // The highest stable release of the floating tag's line that is tagged at a commit, or null.
    private static ReleaseVersion? Release(IReadOnlyDictionary<string, (string Commit, string Object)> tags, string commit, ReleaseVersion version, FloatingTag kind) =>
        tags.Where(tag => tag.Value.Commit == commit)
            .Select(tag => ReleaseVersion.TryParse(tag.Key[1..]))
            .Where(release => release is { IsPrerelease: false } && release.Major == version.Major && (kind == FloatingTag.Major || release.Minor == version.Minor))
            .Max();
}
