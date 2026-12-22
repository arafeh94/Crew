using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Runs;

namespace Crew.Core.Git;

/// <summary>A pull request's check on its head commit: a GitHub Actions job or a status from another CI.</summary>
/// <param name="State">pass, fail, pending or skip.</param>
/// <param name="Link">Its page (an Actions job's: …/actions/runs/123/job/456).</param>
public sealed record PrCheck(string Name, string? Workflow, string State, string? Link)
{
    public const string Pass = "pass", Fail = "fail", Pending = "pending", Skip = "skip";

    public bool Failed => State == Fail;

    /// <summary>"CI / test", or the name alone.</summary>
    public string Label => Workflow is { Length: > 0 } w && w != Name ? $"{w} / {Name}" : Name;
}

/// <summary>
/// A pull request's checks (spec 5's Fix CI), through gh in the repo's folder: the head commit's check runs and
/// statuses over GraphQL (gh pr checks exits non-zero while one fails), and a failed Actions job's log.
/// </summary>
public static partial class PrChecks
{
    private const string Query =
        "query($owner:String!,$name:String!,$n:Int!){repository(owner:$owner,name:$name){pullRequest(number:$n){commits(last:1){nodes{commit{" +
        "statusCheckRollup{contexts(first:100){nodes{__typename " +
        "... on CheckRun{name conclusion status detailsUrl checkSuite{workflowRun{workflow{name}}}} " +
        "... on StatusContext{context state targetUrl}}}}}}}}}}";

    public static IReadOnlyList<string> ChecksArgs(int number) =>
        ["api", "graphql", "-F", "owner={owner}", "-F", "name={repo}", "-F", "n=" + number, "-f", "query=" + Query];

    public static async Task<IReadOnlyList<PrCheck>> ChecksAsync(IGitRunner gh, string repo, int number, CancellationToken ct) =>
        Parse(await gh.RunAsync(repo, ChecksArgs(number), ct));

    /// <summary>The checks of the answer to <see cref="Query"/>, each once (a job run again keeps its latest).</summary>
    public static IReadOnlyList<PrCheck> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return [];
        if (data.GetProperty("repository").GetProperty("pullRequest") is not { ValueKind: JsonValueKind.Object } pr) return [];
        var commits = pr.GetProperty("commits").GetProperty("nodes");
        if (commits.GetArrayLength() == 0) return [];
        if (commits[0].GetProperty("commit").GetProperty("statusCheckRollup") is not { ValueKind: JsonValueKind.Object } rollup) return [];
        var checks = new Dictionary<string, PrCheck>();
        foreach (var n in rollup.GetProperty("contexts").GetProperty("nodes").EnumerateArray())
        {
            PrCheck check;
            if (Str(n, "__typename") == "CheckRun")
            {
                var workflow = n.TryGetProperty("checkSuite", out var suite) && suite.ValueKind == JsonValueKind.Object
                    && suite.TryGetProperty("workflowRun", out var run) && run.ValueKind == JsonValueKind.Object
                    && run.TryGetProperty("workflow", out var wf) && wf.ValueKind == JsonValueKind.Object ? Str(wf, "name") : null;
                var state = Str(n, "status") != "COMPLETED" ? PrCheck.Pending : Str(n, "conclusion") switch
                {
                    "SUCCESS" or "NEUTRAL" => PrCheck.Pass,
                    "SKIPPED" or "STALE" => PrCheck.Skip,
                    "CANCELLED" => PrCheck.Skip,
                    _ => PrCheck.Fail, // FAILURE, TIMED_OUT, STARTUP_FAILURE, ACTION_REQUIRED
                };
                check = new PrCheck(Str(n, "name") ?? "check", workflow, state, Str(n, "detailsUrl"));
            }
            else
            {
                var state = Str(n, "state") switch
                {
                    "SUCCESS" => PrCheck.Pass,
                    "PENDING" or "EXPECTED" => PrCheck.Pending,
                    _ => PrCheck.Fail, // FAILURE, ERROR
                };
                check = new PrCheck(Str(n, "context") ?? "status", null, state, Str(n, "targetUrl"));
            }
            checks[check.Label] = check;
        }
        return [.. checks.Values];
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"/actions/runs/(?<run>\d+)(?:/job/(?<job>\d+))?")]
    private static partial Regex ActionsLink();

    /// <summary>gh's arguments for a failed Actions check's failed steps' log; null when it isn't an Actions job (another CI).</summary>
    public static IReadOnlyList<string>? LogArgs(PrCheck check)
    {
        if (check.Link is not { } link || ActionsLink().Match(link) is not { Success: true } m) return null;
        return m.Groups["job"].Success ? ["run", "view", "--job", m.Groups["job"].Value, "--log-failed"] : ["run", "view", m.Groups["run"].Value, "--log-failed"];
    }

    /// <summary>The failed steps' log, cleaned and cut to its end; null when gh can't read one (another CI).</summary>
    public static async Task<string?> FailedLogAsync(IGitRunner gh, string repo, PrCheck check, CancellationToken ct) =>
        LogArgs(check) is { } args ? RunFailure.Tail(CleanLog(await gh.RunAsync(repo, args, ct))) : null;

    // "build\tRun tests\t2026-12-01T10:00:00.1234567Z message": the job, the step and the time before each line.
    [GeneratedRegex(@"^[^\t\n]*\t[^\t\n]*\t(?:\uFEFF)?(?:\d{4}-\d\d-\d\dT[\d:.]+Z ?)?", RegexOptions.Multiline)]
    private static partial Regex LogPrefix();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex Ansi();

    // Actions' folding marks: "##[group]Run npm test" keeps its words, "##[endgroup]" goes.
    [GeneratedRegex(@"^##\[endgroup\]\n|##\[group\]", RegexOptions.Multiline)]
    private static partial Regex Groups();

    /// <summary>gh's --log-failed output as plain lines: without each line's job, step, time, colours and folding marks.</summary>
    public static string CleanLog(string log) => Groups().Replace(Ansi().Replace(LogPrefix().Replace(log.Replace("\r\n", "\n"), ""), ""), "");

    /// <summary>Fix CI's request: the check, its page and the end of its log.</summary>
    public static string Request(int number, PrCheck check, string? log)
    {
        var b = new StringBuilder();
        b.AppendLine($"The CI check {check.Label} fails on pull request #{number}. Fix it.");
        b.AppendLine("Fix the code, not the check, unless the check itself is wrong; say which. Run what it runs locally to check, if you can.");
        if (check.Link is { Length: > 0 } link) b.AppendLine($"Its page: {link}");
        if (log is { Length: > 0 })
        {
            b.AppendLine("The end of its failed steps' log:");
            b.AppendLine("```");
            b.AppendLine(log);
            b.Append("```");
        }
        else b.Append("Its log isn't readable here (not a GitHub Actions job): read what you can from the repository's CI configuration.");
        return b.ToString();
    }
}
