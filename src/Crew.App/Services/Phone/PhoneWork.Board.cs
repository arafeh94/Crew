using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Phone;

namespace Crew.App.Services;

/// <summary>The board's views for the phone, and the issues its own filters need: searched only when a phone asks.</summary>
internal sealed partial class PhoneWork
{
    /// <summary>What the board can be filtered by. Jira is asked once for each list while Crew runs; one it doesn't give is left out this time.</summary>
    private async Task PublishBoardAsync(PhonePublisher to, CancellationToken ct)
    {
        static async Task<IReadOnlyList<T>> Read<T>(Func<Task<IReadOnlyList<T>>> read)
        {
            try { return await read(); }
            catch (Exception ex) when (ex is JiraException or HttpRequestException) { return []; }
        }
        var statuses = await Read(() => Host.StatusesAsync(ct));
        if (statuses.Count == 0 && to.Has("board", "board")) return; // not reached: what the phone has stays
        to.Sync("board", [PhoneBoard.Record(S, statuses, await Read(() => Host.BoardTypesAsync(ct)), await Read(() => Host.PrioritiesAsync(ct)), [.. Held()])]);
    }

    /// <summary>The issues that are on the phone without asking.</summary>
    private IEnumerable<JiraIssue> Held() => Host.State.LoadBoard().Concat(Volatile.Read(ref _mine) ?? []).DistinctBy(i => i.Key, StringComparer.OrdinalIgnoreCase);

    private async Task<PhoneOutcome> OpenBoardAsync(PhoneCommand.Open c, PhonePublisher to, CancellationToken ct)
    {
        if (!Host.IsConfigured) return PhoneOutcome.Failed("Connect Jira in Crew on your PC first.");
        var with = PhoneBoard.With(S, c.View!);
        var read = await Host.Jira.SearchAsync(BoardFilter.Jql(with), ct, max: PhoneBoard.Most);
        var (issues, found) = PhoneBoard.Found(c.Key, read, with, DateTimeOffset.Now);
        foreach (var i in issues) to.Open(PhoneMap.Issue(i));
        to.Open(found);
        return PhoneOutcome.Done();
    }
}
