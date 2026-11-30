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

    public Task<JiraUser> MyselfAsync(CancellationToken ct)
    {
        if (ThrowOnMyself != null) throw ThrowOnMyself;
        if (Throw != null) throw Throw;
        return Task.FromResult(new JiraUser("me", "Me"));
    }

    public Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, CancellationToken ct)
    {
        if (Throw != null) throw Throw;
        Jqls.Add(jql);
        IReadOnlyList<JiraIssue> r = jql.Contains("updated >=") ? Changed.ToList() : Board.ToList();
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
}
