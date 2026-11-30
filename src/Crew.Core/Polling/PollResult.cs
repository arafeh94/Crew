using Crew.Core.Jira;
using Crew.Core.State;

namespace Crew.Core.Polling;

public record PollResult(
    bool Ok,
    string? Error,
    bool AuthError,
    IReadOnlyList<CrewEvent> NewEvents,
    IReadOnlyList<CrewEvent> ToToast,
    bool Batch,
    IReadOnlyList<JiraIssue> Board,
    DateTimeOffset At)
{
    public const int BatchThreshold = 5;

    public static PollResult Failed(string error, bool auth, IReadOnlyList<JiraIssue> lastBoard, DateTimeOffset at) =>
        new(false, error, auth, [], [], false, lastBoard, at);
}
