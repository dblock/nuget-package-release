using System.Text.Json;

namespace NuGetPackageRelease;

/// <summary>
/// A rule of a ruleset that applies to a branch.
/// </summary>
/// <param name="Type">The rule type, such as <c>pull_request</c>.</param>
/// <param name="RulesetId">The ruleset that has the rule.</param>
/// <param name="OnCreation">Whether the rule also applies when the branch is created.</param>
internal sealed record GitHubRule(string Type, long RulesetId, bool OnCreation = true);

/// <summary>
/// A ruleset of a repository or of its organization.
/// </summary>
/// <param name="Id">The ruleset ID.</param>
/// <param name="Name">The name.</param>
/// <param name="Enforcement">The enforcement, <c>active</c> when GitHub enforces it.</param>
/// <param name="CurrentUserCanBypass">Whether the token can bypass it, <c>always</c>, <c>exempt</c>, <c>pull_requests_only</c>, or <c>never</c>.</param>
/// <param name="Include">The ref patterns it applies to.</param>
/// <param name="Exclude">The ref patterns it does not apply to.</param>
/// <param name="RuleTypes">The types of its rules.</param>
internal sealed record GitHubRuleset(long Id, string Name, string Enforcement, string? CurrentUserCanBypass, IReadOnlyList<string> Include, IReadOnlyList<string> Exclude, IReadOnlyList<string> RuleTypes);

/// <summary>
/// Reads the rulesets and branch protection that would stop the release push.
/// </summary>
internal static class GitHubRules
{
    // The branch rules that a push of the release commit by the workflow cannot satisfy.
    private static readonly string[] BranchBlockers = ["pull_request", "required_status_checks", "required_signatures", "update", "required_deployments", "merge_queue"];

    // The branch rules that ask only for a pull request, or for what one goes through before it merges.
    private static readonly string[] PullRequestSatisfies = ["pull_request", "required_status_checks", "required_deployments", "merge_queue"];

    // Everything that a release through a pull request needs.
    private const string PullRequestSetup = "set \"branch-updates\" to \"pull-request\", grant pull-requests: write to the release job, and turn on \"Allow GitHub Actions to create and approve pull requests\" in Settings > Actions > General";

    private const string TagOnlyAdvice = "A release with \"branch-updates\" set to \"none\" pushes only its tag, so the rules of the branch do not apply to it.";

    // The branch rules that stop creating a branch.
    private static readonly string[] NewBranchBlockers = ["creation", "required_signatures", "required_status_checks", "required_deployments"];

    // The tag rules that stop creating the release tag.
    private static readonly string[] TagBlockers = ["creation", "required_signatures"];

    // The tag rules that stop creating or moving a floating tag.
    private static readonly string[] FloatingTagBlockers = ["creation", "update", "non_fast_forward", "required_signatures"];

    private static readonly string[] Bypass = ["always", "exempt"];

    /// <summary>
    /// Finds the rules that would reject pushing the branch, creating the tag, or moving the floating tags, and warns about branch protection that the token cannot read.
    /// </summary>
    /// <param name="github">The GitHub client.</param>
    /// <param name="branch">The release branch, or null when the release pushes only its tag.</param>
    /// <param name="tag">The release tag.</param>
    /// <param name="deletesTags">Whether the release also deletes older tags, like the tag, which the retention of a channel does.</param>
    /// <param name="floatingTags">The floating tags that the release creates or moves.</param>
    /// <returns>The blocking rules, and warnings.</returns>
    /// <exception cref="ReleaseException">GitHub failed.</exception>
    public static (IReadOnlyList<string> Blockers, IReadOnlyList<string> Warnings) Check(GitHubClient github, string? branch, string tag, bool deletesTags = false, IReadOnlyList<string>? floatingTags = null)
    {
        var rulesets = new Dictionary<long, GitHubRuleset>();
        GitHubRuleset Ruleset(long id) => rulesets.TryGetValue(id, out var found) ? found : rulesets[id] = github.Ruleset(id);

        var blockers = new List<string>();
        var refusing = new List<string>();
        foreach (var group in (branch is null ? [] : github.BranchRules(branch)).Where(rule => BranchBlockers.Contains(rule.Type)).GroupBy(rule => rule.RulesetId))
        {
            var ruleset = Ruleset(group.Key);
            if (!Bypass.Contains(ruleset.CurrentUserCanBypass))
            {
                var types = group.Select(rule => rule.Type).Distinct().ToList();
                refusing.AddRange(types);
                blockers.Add($"The ruleset \"{ruleset.Name}\" of the branch {branch} requires {string.Join(", ", types)}.");
            }
        }

        // One advice covers all rulesets of the branch.
        if (blockers.Count > 0)
        {
            blockers[^1] += $" {PullRequestAdvice(github, refusing, branch!, tag)} {TagOnlyAdvice}";
        }

        foreach (var id in github.TagRulesets())
        {
            var ruleset = Ruleset(id);
            var types = ruleset.RuleTypes.Intersect(deletesTags ? [.. TagBlockers, "deletion"] : TagBlockers).ToList();
            if (ruleset.Enforcement == "active" && types.Count > 0 && Matches(ruleset, $"refs/tags/{tag}") && !Bypass.Contains(ruleset.CurrentUserCanBypass))
            {
                blockers.Add($"The ruleset \"{ruleset.Name}\" of the tag {tag} restricts {string.Join(", ", types)}.");
            }

            foreach (var name in floatingTags ?? [])
            {
                var restricted = ruleset.RuleTypes.Intersect(FloatingTagBlockers).ToList();
                if (ruleset.Enforcement == "active" && restricted.Count > 0 && Matches(ruleset, $"refs/tags/{name}") && !Bypass.Contains(ruleset.CurrentUserCanBypass))
                {
                    blockers.Add($"The ruleset \"{ruleset.Name}\" of the floating tag {name} restricts {string.Join(", ", restricted)}.");
                }
            }
        }

        IReadOnlyList<string> warnings = branch is not null && github.IsProtected(branch)
            ? [$"The branch {branch} has branch protection. Reading it needs admin access, so make sure that the workflow may push to it. A dry run cannot confirm it, and a refused push fails after publication. If the protection requires pull requests or status checks, {PullRequestSetup}. {TagOnlyAdvice}"]
            : [];
        return (blockers, warnings);
    }

    // Whether a release through a pull request gets past the rules that refuse a push to its branch.
    private static string PullRequestAdvice(GitHubClient github, IReadOnlyList<string> refusing, string branch, string tag)
    {
        var refused = refusing.Except(PullRequestSatisfies).ToList();
        if (refused.Count > 0)
        {
            return $"A release pull request does not satisfy {string.Join(", ", refused)} either.";
        }

        var setup = $"A pull request satisfies the rules of {branch}: {PullRequestSetup}.";
        try
        {
            var blockers = CheckNewBranch(github, $"release/{tag}");
            return blockers.Count > 0
                ? $"A release pull request does not help until the rules allow its branch. {string.Join(" ", blockers)}"
                : setup;
        }
        catch (ReleaseException)
        {
            // This only words the advice, so a failed lookup must not hide the refusal.
            return $"{setup} The rules of the branch release/{tag} could not be read, so make sure that they allow it.";
        }
    }

    // The rules that stop creating the branch of a release pull request.
    public static IReadOnlyList<string> CheckNewBranch(GitHubClient github, string branch) =>
        [.. github.BranchRules(branch).Where(rule => rule.OnCreation && NewBranchBlockers.Contains(rule.Type)).GroupBy(rule => rule.RulesetId)
            .Select(group => (Ruleset: github.Ruleset(group.Key), Types: group.Select(rule => rule.Type).Distinct().ToList()))
            .Where(blocker => !Bypass.Contains(blocker.Ruleset.CurrentUserCanBypass))
            .Select(blocker => $"The ruleset \"{blocker.Ruleset.Name}\" stops creating the branch {branch} of the release pull request. It requires {string.Join(", ", blocker.Types)}.{(blocker.Types.Contains("required_status_checks") ? " Turn on \"Do not require status checks on creation\" in it." : "")}")];

    // npr reads ref patterns as globs, in which * stays within a segment, and ~ALL matches every ref. A rare pattern may match differently than on GitHub, and the push still decides.
    internal static bool Matches(GitHubRuleset ruleset, string reference) =>
        ruleset.Include.Any(pattern => pattern == "~ALL" || Glob(pattern, reference)) && !ruleset.Exclude.Any(pattern => pattern == "~ALL" || Glob(pattern, reference));

    private static bool Glob(string pattern, string reference)
    {
        try
        {
            return NuGetPackageRelease.Glob.Parse(pattern, "ruleset").IsMatch(reference);
        }
        catch (ReleaseException)
        {
            // A pattern that npr cannot read never matches, and the push itself still decides.
            return false;
        }
    }
}

/// <summary>
/// Reads rulesets and branch protection.
/// </summary>
public sealed partial class GitHubClient
{
    internal IReadOnlyList<GitHubRule> BranchRules(string branch) =>
        Pages($"repos/{Repository}/rules/branches/{EscapeRef(branch)}", document => document, rule => new GitHubRule(
            rule.GetProperty("type").GetString()!,
            rule.GetProperty("ruleset_id").GetInt64(),
            !(rule.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("do_not_enforce_on_create", out var skipped) && skipped.ValueKind == JsonValueKind.True)));

    internal IReadOnlyList<long> TagRulesets() =>
        Pages($"repos/{Repository}/rulesets?targets=tag&includes_parents=true", document => document, ruleset => ruleset.GetProperty("id").GetInt64());

    internal GitHubRuleset Ruleset(long id) => Get($"repos/{Repository}/rulesets/{id}?includes_parents=true", ruleset =>
    {
        var names = ruleset.TryGetProperty("conditions", out var conditions) && conditions.ValueKind == JsonValueKind.Object && conditions.TryGetProperty("ref_name", out var refName) ? refName : default;
        IReadOnlyList<string> Patterns(string name) => names.ValueKind == JsonValueKind.Object && names.TryGetProperty(name, out var list) ? [.. list.EnumerateArray().Select(pattern => pattern.GetString()!)] : [];
        return new GitHubRuleset(
            id,
            ruleset.GetProperty("name").GetString()!,
            ruleset.GetProperty("enforcement").GetString()!,
            ruleset.TryGetProperty("current_user_can_bypass", out var bypass) ? bypass.GetString() : null,
            Patterns("include"),
            Patterns("exclude"),
            ruleset.TryGetProperty("rules", out var rules) ? [.. rules.EnumerateArray().Select(rule => rule.GetProperty("type").GetString()!)] : []);
    });

    internal bool IsProtected(string branch) =>
        Get($"repos/{Repository}/branches/{EscapeRef(branch)}", document => document.TryGetProperty("protected", out var value) && value.ValueKind == JsonValueKind.True);

    // A branch name may have slashes, which stay path separators.
    private static string EscapeRef(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));

    private T Get<T>(string path, Func<JsonElement, T> read)
    {
        var url = new Uri(Api, path);
        using var response = Send(HttpMethod.Get, url);
        Check(response, HttpMethod.Get, url);
        try
        {
            using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return read(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new ReleaseException($"{url} did not return the expected JSON.", exception);
        }
    }
}
