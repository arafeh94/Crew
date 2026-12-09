using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.State;

namespace Crew.Core.Tests;

public class CardDoneTests
{
    private static readonly DateTimeOffset Suggested = new(2026, 12, 8, 21, 12, 0, TimeSpan.Zero);

    private static ActionCard MoveCard(string key, string status) => new(key, "Layla Hammoud", "Merged, still In Progress", $"Move {key} to {status}",
        "@layla Can we move it?", "high",
        [new CardAction(SupportedActions.Transition, "Move", null, status, null), new CardAction(SupportedActions.Comment, "Ask", "@layla Can we move it?", null, null)]);

    private static ActionCard AskCard(string key) => new(key, "said.asfour", "In Progress 41 days", "Ask Said to confirm", "@said Is it ready?", "high",
        [new CardAction(SupportedActions.Comment, "Ask", "@said Is it ready?", null, null)]);

    private static ActionTaken Did(string key, string kind, string note, double hoursAfter) => new(key, kind, note, null, Suggested.AddHours(hoursAfter));

    [Fact]
    public void A_reply_from_before_the_card_was_written_does_not_make_it_done()
    {
        // INSTRUCT-710: replied 3 days ago, the AI still asked on Tuesday: the card stays open.
        Assert.Null(CardDone.For(AskCard("INSTRUCT-710"), [Did("INSTRUCT-710", "comment", "@said Ready?", -72)], Suggested));
    }

    [Fact]
    public void A_reply_after_the_card_was_written_makes_it_done()
    {
        var reply = Did("INSTRUCT-710", "comment", "@said Is it ready?", 1);
        Assert.Same(reply, CardDone.For(AskCard("INSTRUCT-710"), [reply], Suggested));
    }

    [Fact]
    public void A_move_to_another_status_does_not_carry_out_a_move_card()
    {
        // INSTRUCT-1098: asked to go to In Review; moved to In Progress instead.
        var card = MoveCard("INSTRUCT-1098", "In Review");
        Assert.Null(CardDone.For(card, [Did("INSTRUCT-1098", "moved", "In Progress", 2)], Suggested));
        var moved = Did("INSTRUCT-1098", "moved", "In Review", 3);
        Assert.Same(moved, CardDone.For(card, [moved, Did("INSTRUCT-1098", "moved", "In Progress", 2)], Suggested));
    }

    [Fact]
    public void A_transition_named_after_the_status_matches_the_status_reached()
    {
        var card = MoveCard("PROJ-1", "Move to In Review");
        Assert.NotNull(CardDone.For(card, [Did("PROJ-1", "moved", "in review", 1)], Suggested));
    }

    [Fact]
    public void Marked_done_always_counts_and_an_unrelated_action_does_not()
    {
        var card = AskCard("PROJ-2");
        Assert.Null(CardDone.For(card, [Did("PROJ-2", "priority", "High", 1)], Suggested));
        Assert.NotNull(CardDone.For(card, [Did("PROJ-2", "done", "Marked done", 1)], Suggested));
    }

    [Fact]
    public void A_card_without_runnable_actions_is_done_by_any_later_action()
    {
        var card = new ActionCard("PROJ-3", "Sara", "Stale", "Check in with Sara", null, "low");
        Assert.Null(CardDone.For(card, [Did("PROJ-3", "priority", "High", -1)], Suggested));
        Assert.NotNull(CardDone.For(card, [Did("PROJ-3", "priority", "High", 1)], Suggested));
    }

    [Fact]
    public void An_assign_card_needs_the_named_person()
    {
        var card = new ActionCard("PROJ-4", "Sara", "Unowned", "Give it to Omar", null, "medium",
            [new CardAction(SupportedActions.Assign, "Assign", null, null, "Omar Khalil")]);
        Assert.Null(CardDone.For(card, [Did("PROJ-4", "assigned", "Sara Haddad", 1)], Suggested));
        Assert.NotNull(CardDone.For(card, [Did("PROJ-4", "assigned", "Omar Khalil", 1)], Suggested));
    }
}
