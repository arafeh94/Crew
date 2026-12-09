using Crew.Core.Issues;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>Whether an AI action card has been carried out, from the actions the lead took in Crew.</summary>
public static class CardDone
{
    /// <summary>
    /// The action that carried out <paramref name="card"/>, or null while it still needs doing. Only actions taken after
    /// the AI wrote the card count (<paramref name="suggestedAt"/>): an older reply or move was there when the AI looked,
    /// and it asked anyway. "Marked done" always counts; otherwise the action has to be what the card asked for: a
    /// comment for a comment, a move to the status it named, an assign to the person it named.
    /// </summary>
    public static ActionTaken? For(ActionCard card, IEnumerable<ActionTaken> taken, DateTimeOffset suggestedAt)
    {
        var after = taken.Where(t => t.At >= suggestedAt).OrderByDescending(t => t.At).ToList();
        if (after.FirstOrDefault(t => t.Kind == "done") is { } marked) return marked;
        IReadOnlyList<CardAction> actions = card.Actions is { Count: > 0 } list ? list
            : card.Comment is not null ? [new CardAction(SupportedActions.Comment, "", card.Comment, null, null)]
            : [];
        if (actions.Count == 0) return after.FirstOrDefault(); // nothing runnable on the card: any action on it counts
        return after.FirstOrDefault(t => actions.Any(a => Carries(a, t)));
    }

    /// <summary>True when <paramref name="t"/> is the action <paramref name="a"/> asked for.</summary>
    public static bool Carries(CardAction a, ActionTaken t) => a.Type switch
    {
        SupportedActions.Comment => t.Kind == "comment",
        // The AI names a status ("In Review") or a transition ("Move to In Review"); the action records the status reached.
        SupportedActions.Transition => t.Kind == "moved" && a.Transition is { } s && t.Note.Length > 0
            && (s.Equals(t.Note, StringComparison.OrdinalIgnoreCase) || s.Contains(t.Note, StringComparison.OrdinalIgnoreCase)),
        SupportedActions.Assign => t.Kind == "assigned" && a.Assignee is { } p && p.Equals(t.Note, StringComparison.OrdinalIgnoreCase),
        SupportedActions.Unassign => t.Kind == "unassigned",
        SupportedActions.AssignWork or SupportedActions.NewTask => t.Kind == "assigned",
        _ => false,
    };
}
