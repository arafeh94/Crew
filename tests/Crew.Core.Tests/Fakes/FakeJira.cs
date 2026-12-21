using Crew.Core.Jira;

namespace Crew.Core.Tests.Fakes;

public class FakeJira : IJiraClient
{
    public List<JiraIssue> Changed { get; } = [];
    public List<JiraIssue> Board { get; } = [];
    public Dictionary<string, List<ChangeHistory>> Histories { get; } = [];
    public List<string> Jqls { get; } = [];
    public Exception? Throw { get; set; }

    public void AddHistory(JiraIssue issue, ChangeHistory h)
    {
        if (!Changed.Any(i => i.Key == issue.Key)) Changed.Add(issue);
        if (!Histories.TryGetValue(issue.Key, out var list)) Histories[issue.Key] = list = [];
        list.Add(h);
    }

    public Exception? ThrowOnMyself { get; set; }

    public List<(string Method, string Path, string? Body)> RawCalls { get; } = [];
    public (int Status, string Body) RawAnswer { get; set; } = (200, "{}");
    /// <summary>An answer by method and path; null falls back to <see cref="RawAnswer"/>.</summary>
    public Func<string, string, (int Status, string Body)?>? RawRoute { get; set; }

    public Task<(int Status, string Body)> RawAsync(string method, string path, string? jsonBody, CancellationToken ct)
    {
        RawCalls.Add((method, path, jsonBody));
        return Task.FromResult(RawRoute?.Invoke(method, path) ?? RawAnswer);
    }

    public Task<JiraUser> MyselfAsync(CancellationToken ct)
    {
        if (ThrowOnMyself != null) throw ThrowOnMyself;
        if (Throw != null) throw Throw;
        return Task.FromResult(new JiraUser("me", "Me"));
    }

    public async Task<int> CountAsync(string jql, CancellationToken ct) => (await SearchAsync(jql, ct)).Count;

    /// <summary>A search's failure by its query (Jira refusing a key it doesn't know); null: answered as usual.</summary>
    public Func<string, Exception?>? SearchThrows { get; set; }

    public Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, CancellationToken ct, int max = int.MaxValue)
    {
        if (Throw != null) throw Throw;
        Jqls.Add(jql);
        if (SearchThrows?.Invoke(jql) is { } refused) throw refused;
        IReadOnlyList<JiraIssue> r = jql.Contains("updated >=") ? Changed.ToList() : Board.ToList();
        // A query narrowed to one issue (BoardPatch.OneIssue) returns only that issue.
        if (System.Text.RegularExpressions.Regex.Match(jql, "key = \"([^\"]+)\"") is { Success: true } one)
            r = r.Where(i => i.Key == one.Groups[1].Value).ToList();
        // Narrowed to some issues (BoardPatch.Keys): only those.
        if (System.Text.RegularExpressions.Regex.Match(jql, @"key in \(([^)]*)\)") is { Success: true } some)
        {
            var keys = some.Groups[1].Value.Split(',').Select(k => k.Trim().Trim('"')).ToHashSet();
            r = r.Where(i => keys.Contains(i.Key)).ToList();
        }
        return Task.FromResult(r);
    }

    public Task<IReadOnlyList<ChangeHistory>> ChangelogAsync(string issueKey, CancellationToken ct)
    {
        if (Throw != null) throw Throw;
        IReadOnlyList<ChangeHistory> r = Histories.TryGetValue(issueKey, out var l) ? l.ToList() : [];
        return Task.FromResult(r);
    }

    public Task<IReadOnlyList<JiraUser>> AssignableUsersAsync(string projectKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JiraUser>>([]);

    public List<IssueTypeInfo> IssueTypes { get; } = [];
    public List<NewIssue> Created { get; } = [];

    public Task<IReadOnlyList<IssueTypeInfo>> IssueTypesAsync(string projectKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IssueTypeInfo>>(IssueTypes.ToList());

    public List<JiraStatus> Statuses { get; } = [];

    public List<DetailedIssue> Detailed { get; } = [];

    public Task<IReadOnlyList<DetailedIssue>> SearchDetailedAsync(string jql, CancellationToken ct, int descriptionChars = 600, int max = 1000) =>
        Task.FromResult<IReadOnlyList<DetailedIssue>>(Detailed.ToList());

    public Task<IReadOnlyList<JiraStatus>> StatusesAsync(string projectKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JiraStatus>>(Statuses.ToList());

    public List<(string Key, string? AccountId)> Assigned { get; } = [];
    public Dictionary<string, IssueDetail> Details { get; } = [];
    public List<Transition> AvailableTransitions { get; } = [];
    public List<(string Key, string TransitionId)> Transitioned { get; } = [];

    public Task<IssueDetail> GetIssueAsync(string issueKey, CancellationToken ct) => Task.FromResult(Details[issueKey]);

    public Task<IReadOnlyDictionary<string, (IReadOnlyList<IssueComment> Comments, int Total)>> CommentsOfAsync(IReadOnlyList<string> issueKeys, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, (IReadOnlyList<IssueComment>, int)>>(issueKeys.Where(Details.ContainsKey)
            .ToDictionary(k => k, k => ((IReadOnlyList<IssueComment>)Details[k].Comments, Details[k].Comments.Count)));

    public Task<IReadOnlyList<Transition>> TransitionsAsync(string issueKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Transition>>(AvailableTransitions.ToList());

    public Task TransitionAsync(string issueKey, string transitionId, CancellationToken ct)
    {
        Transitioned.Add((issueKey, transitionId));
        return Task.CompletedTask;
    }

    public Task AssignAsync(string issueKey, string? accountId, CancellationToken ct)
    {
        Assigned.Add((issueKey, accountId));
        return Task.CompletedTask;
    }

    public List<(string Key, object Body)> Comments { get; } = [];

    public Task<PostedComment> AddCommentAsync(string issueKey, object adfBody, CancellationToken ct)
    {
        Comments.Add((issueKey, adfBody));
        return Task.FromResult(new PostedComment(issueKey, "c" + Comments.Count, $"https://x/browse/{issueKey}?focusedCommentId=c{Comments.Count}"));
    }

    public List<(string Key, string Body)> WikiComments { get; } = [];

    public Task<PostedComment> AddWikiCommentAsync(string issueKey, string wikiBody, CancellationToken ct)
    {
        WikiComments.Add((issueKey, wikiBody));
        return Task.FromResult(new PostedComment(issueKey, "w" + WikiComments.Count, $"https://x/browse/{issueKey}?focusedCommentId=w{WikiComments.Count}"));
    }

    public List<(string Key, string Body)> WikiDescriptions { get; } = [];

    public Task SetWikiDescriptionAsync(string issueKey, string wikiBody, CancellationToken ct)
    {
        WikiDescriptions.Add((issueKey, wikiBody));
        return Task.CompletedTask;
    }

    public List<(string Key, UploadFile File)> Uploaded { get; } = [];

    public Task<IReadOnlyList<JiraAttachment>> AddAttachmentsAsync(string issueKey, IReadOnlyList<UploadFile> files, CancellationToken ct)
    {
        var result = new List<JiraAttachment>();
        foreach (var f in files)
        {
            Uploaded.Add((issueKey, f));
            result.Add(new JiraAttachment("a" + Uploaded.Count, f.FileName, f.ContentType, f.Data.Length));
        }
        return Task.FromResult<IReadOnlyList<JiraAttachment>>(result);
    }

    public Task<byte[]> DownloadAttachmentAsync(string attachmentId, CancellationToken ct) =>
        Task.FromResult(Uploaded.Where((_, i) => "a" + (i + 1) == attachmentId).Select(u => u.File.Data).FirstOrDefault() ?? []);

    public async Task DownloadAttachmentToAsync(string attachmentId, Stream dest, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
    {
        var data = await DownloadAttachmentAsync(attachmentId, ct);
        await dest.WriteAsync(data, ct);
        progress?.Report((data.Length, data.Length));
    }

    public Dictionary<string, List<JiraComment>> IssueComments { get; } = [];

    public Task<IReadOnlyList<JiraComment>> CommentsAsync(string issueKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JiraComment>>(IssueComments.TryGetValue(issueKey, out var l) ? l.ToList() : []);

    public Dictionary<string, string> Editable { get; } = new() { ["customfield_10016"] = "Story point estimate", ["duedate"] = "Due date" };
    public List<(string Key, IReadOnlyDictionary<string, object?> Fields)> Updated { get; } = [];

    public Task<IReadOnlyDictionary<string, string>> EditableFieldsAsync(string issueKey, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Editable));

    public Task<IReadOnlyList<string>> PrioritiesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["Highest", "High", "Medium", "Low", "Lowest"]);

    public Task UpdateFieldsAsync(string issueKey, IReadOnlyDictionary<string, object?> fields, CancellationToken ct)
    {
        Updated.Add((issueKey, fields));
        return Task.CompletedTask;
    }

    /// <summary>Thrown by CreateIssueAsync for the issues it returns an exception for (the issue isn't created).</summary>
    public Func<NewIssue, Exception?>? CreateFails { get; set; }

    public Task<CreatedIssue> CreateIssueAsync(NewIssue issue, CancellationToken ct)
    {
        if (CreateFails?.Invoke(issue) is { } fail) throw fail;
        Created.Add(issue);
        var key = $"{issue.ProjectKey}-{2000 + Created.Count - 1}";
        return Task.FromResult(new CreatedIssue(key, $"https://x/browse/{key}"));
    }
}
