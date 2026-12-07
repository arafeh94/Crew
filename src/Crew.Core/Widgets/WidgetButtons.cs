using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>
/// A button a widget puts on one of Crew's components (crew.buttons): an id the page gets back on click, where it
/// goes, a Segoe Fluent Icons glyph and its name (shown on Inbox buttons, read out by screen readers elsewhere).
/// </summary>
/// <param name="Kinds">Inbox buttons only: the notification kinds it shows on (<see cref="NotificationKinds"/>); null = all.</param>
/// <param name="Path">
/// An icon of its own instead of the glyph: SVG path data in a 16×16 box, filled even-odd in the button's colour.
/// </param>
public record WidgetButton(string Id, string Place, string Icon, string Label, IReadOnlyList<string>? Kinds = null, string? Path = null)
{
    public bool ShowsOn(string kind) => Kinds is null || Kinds.Contains(kind);

    public virtual bool Equals(WidgetButton? other) =>
        other is not null && Id == other.Id && Place == other.Place && Icon == other.Icon && Label == other.Label && Path == other.Path
        && (Kinds ?? []).SequenceEqual(other.Kinds ?? []);

    public override int GetHashCode() => HashCode.Combine(Id, Place, Icon, Label);
}

/// <summary>
/// Where widget buttons go, and the payload each place sends with a click. WIDGET.md
/// (<see cref="WidgetPrompt.Reference"/>) documents every place for agents; keep the two in step.
/// </summary>
public static class ButtonPlaces
{
    /// <summary>The widget's own tab, before Crew's Refresh, Edit and Uninstall. Payload: <c>{}</c>.</summary>
    public const string Tab = "tab";

    /// <summary>The window's title bar, left of Settings. Payload: <see cref="TitlebarClick"/>.</summary>
    public const string Titlebar = "titlebar";

    /// <summary>An issue's header, in its tab and in Home's side panel. Payload: <see cref="IssueClick"/>.</summary>
    public const string Issue = "issue";

    /// <summary>Each issue row on Home's board, left of "Move to the next status". Payload: <see cref="CardClick"/>.</summary>
    public const string Card = "card";

    /// <summary>The Comments card of an issue, left of its "write a comment" button. Payload: <see cref="IssueClick"/>.</summary>
    public const string Comments = "comments";

    /// <summary>Each notification in the Inbox, next to READ, with its label shown. Payload: <see cref="InboxClick"/>.</summary>
    public const string Inbox = "inbox";

    /// <summary>
    /// The clock panel's chevron menus: Clock in's (under Office / Remote) while clocked out, Clock out's while in.
    /// Payload: <see cref="ClockClick"/>.
    /// </summary>
    public const string Clock = "clock";

    public static readonly IReadOnlyList<string> All = [Tab, Titlebar, Issue, Card, Comments, Inbox, Clock];
}

/// <summary>What a notification is about, read from its title (the Inbox keeps the text Windows showed).</summary>
public static class NotificationKinds
{
    public const string Comment = "comment", Status = "status", Assigned = "assigned", Unassigned = "unassigned", Started = "started", Other = "other";

    public static readonly IReadOnlyList<string> All = [Comment, Status, Assigned, Unassigned, Started, Other];

    private static readonly System.Text.RegularExpressions.Regex Key = new(@"[A-Z][A-Z0-9]+-\d+");

    /// <summary>The kind of an Inbox notification, from the titles <c>EventText</c> writes.</summary>
    public static string Of(string title)
    {
        bool Has(string pattern) => System.Text.RegularExpressions.Regex.IsMatch(title, pattern.Replace("KEY", Key.ToString()));
        return Has(@" (commented|replied) on KEY$") ? Comment
            : Has(@" moved .*KEY: .+ → .+$") ? Status
            : Has(@"^KEY assigned to ") ? Assigned
            : Has(@" unassigned from KEY$") ? Unassigned
            : Has(@" started KEY$") ? Started
            : Other;
    }
}

/// <param name="Kind">One of <see cref="NotificationKinds.All"/>.</param>
public record InboxNotification(long Id, string Title, string Text, string? IssueKey, DateTimeOffset At, string Kind);

/// <param name="Issue">The issue the notification is about, or null.</param>
public record InboxClick(InboxNotification Notification, ContextIssue? Issue);

/// <param name="Tab">The selected tab: home, issue, widget or other.</param>
/// <param name="Issue">The issue on screen: the issue tab's, or Home's side-panel issue; null when there is none.</param>
public record TitlebarClick(string Tab, ContextIssue? Issue);

/// <summary>The payload of issue and comments buttons.</summary>
/// <param name="View">tab (the issue's own tab) or panel (Home's side panel).</param>
public record IssueClick(ContextIssue Issue, string View);

public record ContextSubtasks(int Done, int Total);

/// <param name="HoursInStatus">How long the issue has been in its status, as the card shows it.</param>
/// <param name="Stale">The card is marked stale.</param>
/// <param name="Subtasks">Null when the issue has none.</param>
public record CardClick(ContextIssue Issue, double HoursInStatus, bool Stale, ContextSubtasks? Subtasks);

/// <summary>A click on a <c>clock</c> button: the user's clock now.</summary>
/// <param name="State">"out", "in" or "break".</param>
/// <param name="Place">
/// "office" or "remote": where they clocked in (null when that clock-in has no place, e.g. from the Teams app); when
/// out, where Clock in would put them.
/// </param>
/// <param name="Since">Since when they're in, or on the break; null when out.</param>
public record ClockClick(string State, string? Place, DateTimeOffset? Since);

/// <summary>Reads the list a widget passes to crew.buttons([...]) (or the older crew.tabButtons).</summary>
public static class WidgetButtons
{
    /// <summary>At most this many buttons per widget in each place.</summary>
    public const int Max = 3;

    /// <summary>The longest icon path taken, in characters.</summary>
    public const int MaxPath = 4000;

    private static readonly System.Text.RegularExpressions.Regex PathData = new(@"^[MmLlHhVvCcSsQqTtAaZz0-9eE.,+\-\s]+$");

    /// <param name="place">Set for crew.tabButtons: every button goes there, whatever place it names.</param>
    public static IReadOnlyList<WidgetButton> Read(JsonElement list, string? place = null)
    {
        if (list.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        if (list.ValueKind != JsonValueKind.Array) throw new ArgumentException("buttons takes a list of {id, place, icon, label}");
        var buttons = new List<WidgetButton>();
        foreach (var b in list.EnumerateArray())
        {
            string Str(string n) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            var (id, icon, label, at) = (Str("id"), Str("icon"), Str("label"), place ?? Str("place"));
            var kinds = Kinds(b, id, at);
            var path = Str("path");
            if (id.Length == 0) throw new ArgumentException("each button needs an id");
            if (!ButtonPlaces.All.Contains(at))
                throw new ArgumentException($"button {id}: place is one of {string.Join(", ", ButtonPlaces.All)}");
            if (path.Length > 0 && (path.Length > MaxPath || !PathData.IsMatch(path)))
                throw new ArgumentException($"button {id}: path is SVG path data (M, L, C, A, Z … and numbers) in a 16×16 box, at most {MaxPath} characters");
            if (path.Length == 0 && icon.Length == 0 || icon.Length > 2) throw new ArgumentException($"button {id}: icon is one Segoe Fluent Icons glyph, e.g. \"\uE768\" (or give a path)");
            if (buttons.Any(x => x.Id == id && x.Place == at)) throw new ArgumentException($"two {at} buttons with the id {id}");
            buttons.Add(new WidgetButton(id, at, icon, label.Length > 40 ? label[..40] : label.Length == 0 ? id : label, kinds, path.Length > 0 ? path : null));
        }
        foreach (var crowded in buttons.GroupBy(x => x.Place).Where(g => g.Count() > Max))
            throw new ArgumentException($"at most {Max} {crowded.Key} buttons");
        return buttons;
    }

    private static IReadOnlyList<string>? Kinds(JsonElement b, string id, string place)
    {
        if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("kinds", out var k) || k.ValueKind is JsonValueKind.Null) return null;
        if (place != ButtonPlaces.Inbox) throw new ArgumentException($"button {id}: kinds is only for inbox buttons");
        if (k.ValueKind != JsonValueKind.Array) throw new ArgumentException($"button {id}: kinds is a list, e.g. [\"comment\"]");
        var kinds = k.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "").ToList();
        if (kinds.FirstOrDefault(x => !NotificationKinds.All.Contains(x)) is { } bad)
            throw new ArgumentException($"button {id}: \"{bad}\" isn't a notification kind ({string.Join(", ", NotificationKinds.All)})");
        return kinds;
    }
}
