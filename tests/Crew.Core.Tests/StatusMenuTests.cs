using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

/// <summary>
/// The status menu: moves picked by ID, the default order by move kind (never by status or move names), each user's
/// own order, and "Back to where it was" from the issue's history. Two workflows prove nothing depends on names:
/// INSTRUCT's (with pause/resume and cancel) and a plain To Do → In Progress → Done.
/// </summary>
public class StatusMenuTests
{
    // ------------------------------------------------------------ the workflow search answer

    private static object Workflow(string id, string projectId, IEnumerable<string> statuses, (string Id, string Name, string Type, string[] From, string To)[] moves) => new
    {
        id,
        scope = new { type = "PROJECT", project = new { id = projectId } },
        statuses = statuses.Select(s => new { statusReference = Ref(s) }),
        transitions = moves.Select(m => new
        {
            id = m.Id, name = m.Name, type = m.Type, toStatusReference = Ref(m.To),
            links = m.From.Select(f => new { fromStatusReference = Ref(f) }),
        }),
    };

    private static string Ref(string name) => "ref-" + name.Replace(' ', '-');

    private static string Reply((string Name, string Cat)[] statuses, params object[] workflows) => JsonSerializer.Serialize(new
    {
        statuses = statuses.Select(s => new { name = s.Name, statusCategory = s.Cat, statusReference = Ref(s.Name) }),
        workflows,
    });

    private static readonly (string, string)[] InstructStatuses =
    [
        ("New", "TODO"), ("Planning", "IN_PROGRESS"), ("In Progress", "IN_PROGRESS"), ("In Review", "IN_PROGRESS"),
        ("In DEV QA", "IN_PROGRESS"), ("In QA", "IN_PROGRESS"), ("Ready for Release", "IN_PROGRESS"), ("Done", "DONE"),
        ("Paused", "IN_PROGRESS"), ("Canceled", "DONE"),
    ];

    private static readonly (string, string, string, string[], string)[] InstructMoves =
    [
        ("1", "Create", "INITIAL", [], "New"),
        ("2", "Start Planning", "DIRECTED", ["New"], "Planning"),
        ("3", "Start working", "DIRECTED", ["Planning"], "In Progress"),
        ("8", "RePlan", "DIRECTED", ["In Progress"], "Planning"),
        ("4", "Reviewing", "DIRECTED", ["In Progress"], "In Review"),
        ("9", "Reviewer Fixes", "DIRECTED", ["In Review"], "In Progress"),
        ("5", "Test on DEV", "DIRECTED", ["In Review"], "In DEV QA"),
        ("6", "To QA", "DIRECTED", ["In DEV QA"], "In QA"),
        ("11", "Bug Found on DEV", "DIRECTED", ["In DEV QA"], "In Progress"),
        ("7", "Merging with APP", "DIRECTED", ["In QA"], "Ready for Release"),
        ("10", "Bug Found", "DIRECTED", ["In QA"], "In Progress"),
        ("12", "Task Completed", "DIRECTED", ["Ready for Release"], "Done"),
        ("15", "Paused", "GLOBAL", [], "Paused"),
        ("13", "Canceled", "GLOBAL", [], "Canceled"),
        ("14", "Resume", "DIRECTED", ["Paused"], "Planning"),
        ("16", "Resume", "DIRECTED", ["Paused"], "In Progress"),
        ("17", "Resume", "DIRECTED", ["Paused"], "In QA"),
        ("18", "Resume", "DIRECTED", ["Paused"], "In Review"),
        ("19", "Resume", "DIRECTED", ["Paused"], "Ready for Release"),
        ("20", "Resume", "DIRECTED", ["Paused"], "In DEV QA"),
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ProjectWorkflow Instruct()
    {
        // The project also keeps an old workflow for one work type, and another project has its own.
        var old = Workflow("wf-old", "10001", ["New"], []);
        var other = Workflow("wf-other", "20002", ["Done"], []);
        using var doc = JsonDocument.Parse(Reply(InstructStatuses, old, other, Workflow("wf-main", "10001", InstructStatuses.Select(s => s.Item1), InstructMoves)));
        return ProjectWorkflow.Parse(doc.RootElement, "10001", "wf-main", Now)!;
    }

    private static ProjectWorkflow Plain()
    {
        // A simple team-managed workflow: every move is "from any status".
        (string, string)[] statuses = [("To Do", "TODO"), ("In Progress", "IN_PROGRESS"), ("Done", "DONE")];
        using var doc = JsonDocument.Parse(Reply(statuses, Workflow("wf-plain", "30003", statuses.Select(s => s.Item1),
            [("1", "Create", "INITIAL", [], "To Do"), ("11", "To Do", "GLOBAL", [], "To Do"),
             ("21", "In Progress", "GLOBAL", [], "In Progress"), ("31", "Done", "GLOBAL", [], "Done")])));
        return ProjectWorkflow.Parse(doc.RootElement, "30003", null, Now)!; // no ID: the project's first
    }

    [Fact]
    public void The_workflow_reply_gives_the_project_workflow_and_its_main_path()
    {
        var w = Instruct();
        Assert.Equal(10, w.Statuses.Count);
        Assert.Equal(20, w.Moves.Count);
        Assert.Equal(["New", "Planning", "In Progress", "In Review", "In DEV QA", "In QA", "Ready for Release", "Done"], w.MainPath());
        Assert.Equal("done", w.CategoryOf("Canceled"));
        Assert.Equal(["Paused", "Canceled"], w.StatusNames().Skip(8));
        Assert.Equal(["To Do", "In Progress", "Done"], Plain().MainPath());

        using var none = JsonDocument.Parse("""{"statuses":[],"values":[]}""");
        Assert.Null(ProjectWorkflow.Parse(none.RootElement, "10001", null, Now));
    }

    [Fact]
    public void Each_work_type_asks_for_its_own_workflow_and_the_answer_names_it()
    {
        Assert.Equal("""{"projectAndIssueTypes":[{"projectId":"10001","issueTypeId":"10008"}]}""", ProjectWorkflow.ForTypeBody("10001", "10008"));
        using var doc = JsonDocument.Parse(Reply(InstructStatuses, Workflow("wf-main", "10001", ["New"], [])));
        Assert.Equal("wf-main", ProjectWorkflow.FirstId(doc.RootElement));
        // The old workflow, asked for by its ID, is read as itself, not the first.
        using var both = JsonDocument.Parse(Reply(InstructStatuses, Workflow("wf-main", "10001", ["New", "Done"], []), Workflow("wf-old", "10001", ["New"], [])));
        Assert.Single(ProjectWorkflow.Parse(both.RootElement, "10001", "wf-old", Now)!.Statuses);
    }

    [Fact]
    public void Moves_from_a_status_are_its_own_and_the_global_ones()
    {
        var w = Instruct();
        Assert.Equal(["3", "15", "13"], w.MovesFrom("Planning").Select(m => m.Id));
        Assert.Equal(["13", "14", "16", "17", "18", "19", "20"], w.MovesFrom("Paused").Select(m => m.Id)); // not to itself
        Assert.True(w.MovesFrom("Planning").Single(m => m.Id == "13").IsGlobal);
    }

    // ------------------------------------------------------------ default order

    public static TheoryData<string, string[]> InstructOrders => new()
    {
        { "Planning", ["In Progress", "Paused", "Canceled"] },
        { "In Review", ["In DEV QA", "In Progress", "Paused", "Canceled"] },
        { "Ready for Release", ["Done", "Paused", "Canceled"] },
    };

    [Theory]
    [MemberData(nameof(InstructOrders))]
    public void The_next_step_comes_first_then_back_then_side_moves_then_finishing_ones(string from, string[] expected)
    {
        var w = Instruct();
        Assert.Equal(expected, MoveOrder.Default(from, w.MovesFrom(from), w).Select(m => m.ToStatus));
        // Without the workflow (not a Jira admin): Jira's flags give the same order.
        Assert.Equal(expected, MoveOrder.Default(from, w.MovesFrom(from)).Select(m => m.ToStatus));
    }

    [Fact]
    public void A_plain_workflow_goes_to_do_in_progress_done()
    {
        var w = Plain();
        Assert.Equal(["In Progress", "Done"], MoveOrder.Default("To Do", w.MovesFrom("To Do"), w).Select(m => m.ToStatus));
        Assert.Equal(["In Progress", "Done"], MoveOrder.Default("To Do", w.MovesFrom("To Do")).Select(m => m.ToStatus));
        Assert.Equal(["Done", "To Do"], MoveOrder.Default("In Progress", w.MovesFrom("In Progress"), w).Select(m => m.ToStatus));
    }

    [Fact]
    public void From_a_status_off_the_main_path_every_step_goes_in_path_order_finishing_last()
    {
        var w = Instruct();
        Assert.Equal(["Planning", "In Progress", "In Review", "In DEV QA", "In QA", "Ready for Release", "Canceled"],
            MoveOrder.Default("Paused", w.MovesFrom("Paused"), w).Select(m => m.ToStatus));
    }

    // ------------------------------------------------------------ picked by ID

    [Fact]
    public void Moves_sharing_a_name_each_go_to_their_own_status()
    {
        var fromPaused = Instruct().MovesFrom("Paused");
        foreach (var t in fromPaused)
            Assert.Equal(t.ToStatus, InsightService.FindTransition(t.Id, fromPaused)?.ToStatus);
        // By name alone, the first move with it wins: why the menu picks by ID.
        Assert.Equal("Planning", InsightService.FindTransition("Resume", fromPaused)?.ToStatus);
    }

    [Fact]
    public void Id_before_name_and_name_or_status_still_work()
    {
        var moves = new Transition[] { new("31", "Start", "In Progress", null), new("40", "31", "In Review", null) };
        Assert.Equal("In Progress", InsightService.FindTransition("31", moves)?.ToStatus); // the ID, not the move named "31"
        Assert.Equal("In Progress", InsightService.FindTransition("start", moves)?.ToStatus);
        Assert.Equal("In Review", InsightService.FindTransition("in review", moves)?.ToStatus);
        Assert.Null(InsightService.FindTransition("Done", moves));
    }

    // ------------------------------------------------------------ the user's own order

    [Fact]
    public void A_saved_order_wins_new_moves_follow_and_gone_ones_are_dropped()
    {
        var w = Instruct();
        var defaults = MoveOrder.Default("In Review", w.MovesFrom("In Review"), w); // 5 9 15 13
        Assert.Equal(["13", "5", "9", "15"], MoveOrder.Apply(defaults, ["13", "5"]).Select(m => m.Id));
        Assert.Equal(["9", "5", "15", "13"], MoveOrder.Apply(defaults, ["99", "9"]).Select(m => m.Id)); // 99 no longer exists
        Assert.Equal(defaults, MoveOrder.Apply(defaults, [])); // reset
        Assert.Equal(defaults, MoveOrder.Apply(defaults, null));
    }

    // ------------------------------------------------------------ back to where it was

    private static ChangeHistory Moved(int minute, string from, string to) =>
        new(minute.ToString(), null, Now.AddMinutes(minute), [new ChangeItem("status", "id-" + from, from, "id-" + to, to)]);

    private static readonly ChangeHistory[] History =
    [
        Moved(1, "New", "Planning"), Moved(2, "In Progress", "Paused"), Moved(3, "Paused", "In Progress"),
        new("4", null, Now.AddMinutes(4), [new ChangeItem("assignee", null, null, "a", "Aya")]),
        Moved(5, "In QA", "Paused"),
    ];

    [Fact]
    public void The_status_before_is_the_newest_change_into_the_current_one()
    {
        Assert.Equal("In QA", MoveOrder.PreviousStatus("Paused", History));
        Assert.Equal("In QA", MoveOrder.PreviousStatus("Paused", History.Reverse().ToList())); // whatever the order
        Assert.Null(MoveOrder.PreviousStatus("Paused", []));
        Assert.Null(MoveOrder.PreviousStatus("Done", History));
    }

    [Fact]
    public void Back_to_where_it_was_comes_first_when_switched_on()
    {
        var w = Instruct();
        var moves = w.MovesFrom("Paused");
        var on = new StatusMenuPrefs { BackFirst = true };
        var previous = MoveOrder.PreviousStatus("Paused", History);
        var (back, rest) = MoveOrder.Menu("Paused", moves, w, on, previous);
        Assert.Equal(("17", "In QA"), (back?.Id, back?.ToStatus));
        Assert.DoesNotContain(rest, m => m.Id == "17");
        Assert.Equal(6, rest.Count);

        Assert.Null(MoveOrder.Menu("Paused", moves, w, new StatusMenuPrefs(), previous).Back); // switched off
        Assert.Null(MoveOrder.Menu("Paused", moves, w, on, null).Back);                       // no history
        Assert.Null(MoveOrder.Menu("Paused", moves, w, on, "Backlog").Back);                  // no move goes there
        Assert.Equal(7, MoveOrder.Menu("Paused", moves, w, on, "Backlog").Others.Count);
    }

    [Fact]
    public void Back_to_stays_first_whatever_the_saved_order()
    {
        var w = Instruct();
        var prefs = new StatusMenuPrefs { BackFirst = true, Order = ["13", "17", "14"] };
        var (back, rest) = MoveOrder.Menu("Paused", w.MovesFrom("Paused"), w, prefs, "In QA");
        Assert.Equal("17", back?.Id);
        Assert.Equal(["13", "14"], rest.Take(2).Select(m => m.Id));
    }

    // ------------------------------------------------------------ sections and icons

    [Fact]
    public void Sections_are_per_status_unsectioned_first_then_in_the_order_of_their_first_move()
    {
        var w = Instruct();
        var s = new CrewSettings();
        s.SetStatusSection("In Progress", "Send back");
        s.SetStatusSection("Paused", " Stop ");
        s.SetStatusSection("Canceled", "stop");
        var ordered = MoveOrder.Default("In Review", w.MovesFrom("In Review"), w); // 5 9 15 13
        var groups = MoveOrder.Grouped(ordered, x => s.MyStatusSection(x));
        Assert.Equal(["", "Send back", "Stop"], groups.Select(g => g.Section));
        Assert.Equal([["5"], ["9"], ["15", "13"]], groups.Select(g => g.Moves.Select(m => m.Id).ToArray()));
        Assert.Equal([""], MoveOrder.Grouped(ordered, null).Select(g => g.Section)); // no sections: one untitled group
        // A status is in its section from any status: from Planning too, In Progress is "Send back" and Paused "Stop".
        Assert.Equal(["Send back", "Stop"], MoveOrder.Grouped(MoveOrder.Default("Planning", w.MovesFrom("Planning"), w), x => s.MyStatusSection(x)).Select(g => g.Section));
        s.SetStatusSection("paused", "  ");
        Assert.Null(s.MyStatusSection("Paused"));
    }

    [Fact]
    public void A_status_icon_picked_by_the_user_is_kept_and_cleared()
    {
        var s = new CrewSettings();
        Assert.Null(s.MyStatusIcon("Paused"));
        s.SetStatusIcon("Paused", "waiting");
        Assert.Equal("waiting", s.MyStatusIcon("paused"));
        s.SetStatusIcon("PAUSED", "not-an-icon");
        Assert.Null(s.MyStatusIcon("Paused")); // only Crew's icons
        s.SetStatusIcon("Paused", null);
        Assert.Empty(s.StatusIconPicks);
    }

    [Fact]
    public void Statuses_take_the_names_jira_shows_by_id_and_choices_follow()
    {
        var w = new ProjectWorkflow(
            [new("In Review", "indeterminate", "10006"), new("Canceled", "done", "10016")],
            [new("13", "Canceled", "GLOBAL", [], "Canceled"), new("9", "Back", "DIRECTED", ["Canceled"], "In Review")], Now, "wf-main");
        // The moves answer and the project's statuses say "Cancelled" (the user's language); the workflow says "Canceled".
        var (local, renamed) = w.Localized([new("In Review", "indeterminate", "10006"), new("Cancelled", "done", "10016")]);
        Assert.Equal([("Canceled", "Cancelled")], renamed);
        Assert.Equal(["In Review", "Cancelled"], local.Statuses.Select(s => s.Name));
        Assert.Equal("Cancelled", local.MovesFrom("In Review").Single().ToStatus);
        Assert.Equal(["Cancelled"], local.Moves[1].From);
        Assert.Equal(ProjectWorkflow.CurrentVersion, local.Version);
        Assert.Empty(w.Localized([]).Renamed); // no names to go by: as it was

        var s = new CrewSettings();
        s.SetStatusSection("Canceled", "Stop");
        s.SetStatusIcon("Canceled", "cancelled");
        s.SetStatusSection("Cancelled", "Mine"); // already set under the new name: it stays
        s.SetPrefs("INSTRUCT", "Canceled", new StatusMenuPrefs { BackFirst = true });
        s.RenameStatus("Canceled", "Cancelled");
        Assert.Equal("Mine", s.MyStatusSection("Cancelled"));
        Assert.Equal("cancelled", s.MyStatusIcon("Cancelled"));
        Assert.True(s.For("INSTRUCT")!.Prefs("Cancelled")!.BackFirst);
        Assert.Single(s.StatusSections);
    }

    // ------------------------------------------------------------ kept in settings

    [Fact]
    public void Choices_and_the_workflow_copy_survive_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"crew-status-menu-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            var s = new CrewSettings();
            s.SetPrefs("instruct", "In Review", new StatusMenuPrefs { Order = ["9", "5"], BackFirst = true });
            s.SetStatusSection("In Progress", "Send back");
            s.SetStatusIcon("In DEV QA", "testing");
            s.Make("INSTRUCT").Workflow = Instruct();
            Assert.True(s.See("INSTRUCT", "Paused", Instruct().MovesFrom("Paused")));
            Assert.False(s.See("INSTRUCT", "paused", Instruct().MovesFrom("Paused"))); // nothing new
            store.Save(s);

            var back = store.Load().For("instruct")!;
            Assert.Equal(["9", "5"], back.Prefs("in review")!.Order);
            Assert.True(back.Prefs("In Review")!.BackFirst);
            Assert.Equal("Send back", store.Load().MyStatusSection("in progress"));
            Assert.Equal("testing", store.Load().MyStatusIcon("in dev qa"));
            Assert.Equal(Instruct().MainPath(), back.Workflow!.MainPath());
            Assert.True(back.MovesFrom("Planning").Single(m => m.Id == "13").IsGlobal);
            Assert.Equal(7, back.Seen["Paused"].Count);

            // Back at the default: nothing is kept for that status.
            var again = store.Load();
            again.SetPrefs("INSTRUCT", "in review", new StatusMenuPrefs());
            Assert.Empty(again.For("INSTRUCT")!.Statuses);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Without_a_workflow_copy_settings_list_the_statuses_and_moves_crew_saw()
    {
        var s = new CrewSettings();
        Assert.Null(s.For("INSTRUCT"));
        s.See("INSTRUCT", "In Review", [new("5", "Test on DEV", "In DEV QA", "indeterminate"), new("13", "Canceled", "Canceled", "done", true)]);
        var menu = s.For("instruct")!;
        Assert.Equal(["In Review"], menu.StatusNames());
        Assert.Equal(["5", "13"], menu.MovesFrom("in review").Select(m => m.Id));
        Assert.Empty(menu.MovesFrom("Planning"));
    }
}
