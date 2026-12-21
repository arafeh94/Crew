namespace Crew.App.Views;

/// <summary>Icons shared by every status and issue-type choice, so the same thing always has the same icon.</summary>
public static class Glyphs
{
    /// <summary>
    /// A Jira status's icon: the one this user picked for it (Settings → Jira → Status menu order), else from what its
    /// name means (<see cref="Crew.Core.Board.StatusIcons"/>): the AI's pick for the name, else the name's words, else
    /// Jira's category. Cancelled isn't Done's check; Paused isn't In Progress.
    /// </summary>
    public static string Status(string name, string? category = null) => Icon(StatusIconId(name, category));

    /// <summary>The icon id a status shows (<see cref="Status"/>), for the icon picker.</summary>
    public static string StatusIconId(string name, string? category = null) =>
        Crew.Core.Settings.StatusMenus.MyStatusIcon(Crew.App.Services.AppHost.Instance.Settings, name)
        ?? Crew.Core.Board.StatusIcons.For(name, category, Crew.App.Services.StatusIconStore.Pick(name));

    /// <summary>The icons a user can pick for a status: id, a short name, the glyph.</summary>
    public static List<(string Id, string Label, string Glyph)> StatusIconChoices() =>
        Crew.Core.Board.StatusIcons.All.Select(i => (i.Id, char.ToUpperInvariant(i.Id[0]) + i.Id[1..].Replace('-', ' '), Icon(i.Id))).ToList();

    /// <summary>
    /// A move picker's tiles (the board's ⏩, the Status tile): tagged by the move's ID (several moves can share a
    /// name: every move out of Paused is "Resume"), labelled with the status, or the move's name when two go there.
    /// </summary>
    public static List<(string Tag, string Label, string Glyph)> Moves(IReadOnlyList<Crew.Core.Jira.Transition> moves) =>
        moves.Select(t => (t.Id, moves.Count(x => x.ToStatus.Equals(t.ToStatus, StringComparison.OrdinalIgnoreCase)) > 1 ? t.Name : t.ToStatus,
            Status(t.ToStatus, t.ToCategory))).ToList();

    /// <summary>The icons a user can pick for a view (Settings → Jira → Views): some of its own, then the statuses' ones.</summary>
    public static List<(string Id, string Label, string Glyph)> ViewIconChoices() =>
    [
        ("funnel", "Filter", "\uE71C"), ("person", "Person", "\uE77B"), ("people", "People", "\uE716"), ("flag", "Flag", "\uE7C1"),
        ("calendar", "Calendar", "\uE787"), ("star", "Star", "\uE734"), ("bug", "Bug", Type("Bug")), ("epic", "Epic", Type("Epic")),
        .. StatusIconChoices(),
    ];

    /// <summary>A view's icon.</summary>
    public static string View(string id) => ViewIconChoices().FirstOrDefault(i => i.Id == id).Glyph ?? "\uE71C";

    private static string Icon(string id) => id switch
    {
        "cancelled" => "\uE711",   // x
        "duplicate" => "\uE8C8",   // copy
        "paused" => "\uE769",      // pause
        "blocked" => "\uE733",     // no entry
        "reopened" => "\uE72C",    // refresh
        "done" => "\uE930",        // check in a circle
        "released" => "\uE898",    // upload
        "approved" => "\uE8E1",    // thumbs up
        "review" => "\uE7B3",      // eye
        "testing" => "\uE9D5",     // checklist
        "waiting" => "\uE823",     // clock
        "design" => "\uE70F",      // pencil
        "in-progress" => "\uE768", // play
        "backlog" => "\uE8FD",     // list
        "to-do" => "\uE739",       // empty box
        _ => "\uE72A",             // forward
    };

    /// <summary>A Teams Shifts time off reason, by its Teams icon name (timeOffReason.iconType).</summary>
    public static string TimeOff(string iconType) => iconType.ToLowerInvariant() switch
    {
        "plane" => "",                          // airplane
        "car" => "",                            // car
        "doctor" or "firstaid" => "",           // health
        "clock" => "",                          // clock
        "globe" => "",                          // globe
        "phone" => "",                          // phone
        "pin" => "",                            // pin
        "sunny" or "weather" => "",             // sun
        "cup" => "",                            // cafe
        _ => "",                                // calendar
    };

    /// <summary>
    /// Opens something outside Crew, in its own app (a chat in Teams): a bare arrow out (↗). Neutral on purpose: no
    /// app's logo or a lookalike. Not U+E8A7 (a box with that arrow), which is Crew's "open in a tab": the chat
    /// dropdown's header shows both side by side.
    /// </summary>
    public const string OpenOutside = "\uE8AD";

    /// <summary>Where someone clocked in (ClockPlace): a house for Remote, a briefcase for Office.</summary>
    public static string ClockPlace(string? place) =>
        string.Equals(place, Crew.Core.Teams.ClockPlace.Remote, StringComparison.OrdinalIgnoreCase) ? "\uE80F" : "\uE821";

    /// <summary>A Jira issue type.</summary>
    public static string Type(string type) => type.ToLowerInvariant() switch
    {
        "" => "",                       // all types
        "bug" => "",
        "epic" => "",                   // layers (lightning is the AI icon)
        "story" => "",                  // book
        "task" => "",                   // checklist
        "subtask" or "sub-task" => "",  // check mark
        _ => "",                        // page
    };
}
