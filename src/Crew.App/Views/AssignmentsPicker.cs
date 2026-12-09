using Crew.App.Services;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Who does what on an issue: a dropdown with a row per people field the site has (Assignee, QA, Dev, Lead,
/// Reviewer…: whatever Jira's screen lists, <see cref="AssignmentFields"/>), each its name and the shared people picker
/// with Jeff's Auto for that field. New issue's assignee pill and the issue page's Assignee tile open it; both keep
/// their look. A row is built once per field and kept: opening again only sets who is chosen.
/// </summary>
internal sealed class AssignmentsPicker
{
    /// <summary>A field's row: who is chosen ("" for nobody) and the choices before the team.</summary>
    public sealed record Row(AssignmentField Field, string Selected, IReadOnlyList<(string Tag, string Label)> Fixed);

    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly FrameworkElement _loading = SkeletonLines(3);
    private readonly Dictionary<string, (Grid Row, PeoplePicker Picker)> _byField = [];
    private readonly Func<AssignmentField, Func<Holders>, Func<CancellationToken, Task<AutoAnswer>>> _auto;

    /// <summary>Who holds the other rows: field name → name (what Jeff reads), field id → account id (the team's history).</summary>
    public sealed record Holders(IReadOnlyDictionary<string, string> Names, IReadOnlyDictionary<string, string> Held);

    /// <summary>
    /// Auto for every empty role: chooses the people together from each role's chances (field id → account id →
    /// chance), so one person doesn't end up in every role. Null: each role takes its own best.
    /// </summary>
    public Func<IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>, CancellationToken, Task<IReadOnlyDictionary<string, string>>>? Joint { get; set; }
    private readonly Dictionary<string, IReadOnlyList<(string Tag, string Label)>> _fixed = [];
    private IReadOnlyList<TeamMember> _team = [];

    /// <summary>A person picked in a row ("" for nobody).</summary>
    public event Action<AssignmentField, string>? Changed;

    /// <summary>
    /// Saves one of Auto's picks and finishes when it's saved (the issue page writes it to Jira), so the next role is
    /// asked after it. Null: Auto's picks go through <see cref="Changed"/> like a click (New issue keeps them).
    /// </summary>
    public Func<AssignmentField, string, Task>? SaveAsync { get; set; }

    /// <summary>
    /// Each person's open tasks in a field, shown in that field's list beside their name (<see cref="PeoplePicker.Counts"/>).
    /// Set before the rows are built.
    /// </summary>
    public Func<AssignmentField, Task<IReadOnlyDictionary<string, int>>>? Counts { get; init; }

    private readonly Button _autoAll;
    private readonly Dictionary<string, AssignmentField> _fields = [];
    private bool _autoRunning;

    /// <summary>
    /// ⚡ Auto: Jeff is asked for every empty role at once (one ask each, side by side; a role someone holds is left
    /// alone), each told who holds the other roles at the click. Then the people are chosen together, with the team's
    /// history (<see cref="Joint"/>), and saved in the rows' order (one save at a time: the issue page makes one Jira
    /// change at a time). The rows being asked are dimmed; a toast
    /// names the picks at the end, or why one couldn't be made.
    /// </summary>
    private async Task AutoAllAsync()
    {
        if (_autoRunning) return;
        var targets = _rows.Children.Select(r => _byField.First(kv => kv.Value.Row == r))
            .Where(kv => kv.Value.Picker.Selected.Length == 0).ToList();
        if (targets.Count == 0) { CrewToast.Show(_autoAll, "Every role is filled."); return; }
        _autoRunning = true;
        var label = _autoAll.Content;
        _autoAll.Content = Bone(40, 10, 5);
        _autoAll.IsEnabled = false;
        var picked = new List<string>();
        try
        {
            var asks = targets.ToDictionary(t =>
            {
                var field = _fields[t.Key];
                var others = Others(field); // who holds the other roles now, before any answer comes
                t.Value.Row.Opacity = 0.5;
                return _auto(field, () => others)(CancellationToken.None);
            }, t => t);
            var notSetUp = false;
            var answers = new Dictionary<string, AutoAnswer>();
            while (asks.Count > 0)
            {
                var done = await Task.WhenAny(asks.Keys);
                var (id, (row, picker)) = asks[done];
                asks.Remove(done);
                var field = _fields[id];
                AutoAnswer answer;
                try { answer = await done; }
                catch (Exception ex) { row.Opacity = 1; CrewToast.Show(_autoAll, $"{field.Name}: Jeff couldn't pick: {ex.Message}", error: true); continue; }
                if (answer.Tag is null)
                {
                    row.Opacity = 1;
                    var setup = answer.Buttons.Any(b => b.Label == "Settings"); // Jeff isn't set up: say it once
                    if (setup && notSetUp) continue;
                    notSetUp |= setup;
                    CrewToast.Show(_autoAll, setup ? answer.Problem ?? "Jeff needs setting up." : $"{field.Name}: {answer.Problem ?? "Jeff didn't name anyone."}",
                        answer.Buttons.Count == 0, [.. answer.Buttons.Select(b => new CrewToast.Button(b.Label, () => { _flyout.Hide(); b.Run(); }))]);
                    continue;
                }
                answers[id] = answer;
            }
            // The roles chosen together: each one's best alone could be the same person every time.
            var picks = answers.ToDictionary(a => a.Key, a => a.Value.Tag!);
            if (Joint is { } joint && answers.Count > 1 && answers.Values.All(a => a.Scores is { Count: > 0 }))
            {
                try
                {
                    var together = await joint(answers.ToDictionary(a => a.Key, a => (IReadOnlyDictionary<string, double>)a.Value.Scores!), CancellationToken.None);
                    foreach (var (id, who) in together) picks[id] = who;
                }
                catch (Exception ex) { Log.Write("auto assign: couldn't choose the roles together: " + ex.Message); }
            }
            foreach (var t in targets)
            {
                var (id, (row, picker)) = t;
                row.Opacity = 1;
                if (!picks.TryGetValue(id, out var who)) continue;
                if (picker.Selected.Length > 0) continue; // someone filled it by hand meanwhile
                var field = _fields[id];
                picker.Set(_fixed.GetValueOrDefault(id) ?? [], _team, who);
                if (SaveAsync is { } save) await save(field, who);
                else Changed?.Invoke(field, who);
                var name = _team.FirstOrDefault(m => m.AccountId == who) is { } member ? PeopleNames.Of(member) : who;
                picked.Add($"{field.Name} {name}");
            }
            if (picked.Count > 0) CrewToast.Show(_autoAll, "Jeff picked " + string.Join(", ", picked) + ".");
        }
        catch (Exception ex) { CrewToast.Show(_autoAll, "Auto stopped: " + ex.Message, error: true); }
        finally
        {
            foreach (var t in targets) t.Value.Row.Opacity = 1;
            _autoAll.Content = label;
            _autoAll.IsEnabled = true;
            _autoRunning = false;
        }
    }

    /// <summary>The dropdown closed (the page can redraw what it held back while it was open).</summary>
    public event Action? Closed;

    /// <param name="auto">
    /// Jeff's Auto for a field: told the field's name, so it picks the QA for QA, not the owner, and given who is in the
    /// other rows at the click (<see cref="Others"/>) to predict from.
    /// </param>
    public AssignmentsPicker(Func<AssignmentField, Func<Holders>, Func<CancellationToken, Task<AutoAnswer>>> auto)
    {
        _auto = auto;
        var done = CrewButton("\uE73E", "Done", primary: true);
        done.Click += (_, _) => _flyout.Hide();
        // ⚡ Auto: Jeff fills the roles one after another, each pick saved (AutoAllAsync).
        _autoAll = CrewButton(new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Theme.B(Theme.Current.AccentText) }, "Auto");
        _autoAll.Click += async (_, _) => await AutoAllAsync();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _autoAll, done } };
        _flyout.Content = new StackPanel { MinWidth = 340, Spacing = 12, Children = { _loading, _rows, footer } };
        _flyout.Closed += (_, _) => Closed?.Invoke();
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = FlyoutBase(),
            Setters = { new Setter(Control.PaddingProperty, new Thickness(12)) },
        };
    }

    public void ShowAt(FrameworkElement anchor) => _flyout.ShowAt(anchor);
    public void Hide() => _flyout.Hide();
    public bool IsOpen => _flyout.IsOpen;

    /// <summary>A skeleton until <see cref="Set"/> brings the fields.</summary>
    public void Loading()
    {
        _rows.Visibility = Visibility.Collapsed;
        _loading.Visibility = Visibility.Visible;
    }

    /// <summary>The fields in Jira's order and who is in each: kept rows re-arranged, a new field's row built.</summary>
    public void Set(IReadOnlyList<Row> rows, IReadOnlyList<TeamMember> team)
    {
        _rows.Children.Clear();
        foreach (var r in rows)
        {
            if (!_byField.TryGetValue(r.Field.Id, out var kept))
            {
                var field = r.Field;
                var picker = new PeoplePicker(pickGroups: false)
                {
                    Auto = _auto(field, () => Others(field)),
                    Counts = Counts is { } counts ? () => counts(field) : null,
                    CountsTitle = $"Open tasks as {field.Name}",
                };
                picker.Changed += id => Changed?.Invoke(field, id);
                var name = new TextBlock
                {
                    Text = field.Name,
                    FontSize = 13,
                    Foreground = Theme.B(Theme.Current.Text2),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var button = (FrameworkElement)picker.Root;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(button, 1);
                var row = new Grid { ColumnSpacing = 12, Children = { name, button } };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                kept = _byField[field.Id] = (row, picker);
            }
            _fixed[r.Field.Id] = r.Fixed;
            _fields[r.Field.Id] = r.Field;
            kept.Picker.Set(r.Fixed, team, r.Selected);
            _rows.Children.Add(kept.Row);
        }
        _team = team;
        _loading.Visibility = Visibility.Collapsed;
        _rows.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Who is in the other rows now (field name → name), in Jira's order: what Jeff's Auto for <paramref name="field"/>
    /// predicts from. Rows set to nobody are left out.
    /// </summary>
    public Holders Others(AssignmentField field)
    {
        var people = new Dictionary<string, string>();
        var held = new Dictionary<string, string>();
        foreach (var shown in _rows.Children)
        {
            var (id, (row, picker)) = _byField.First(kv => kv.Value.Row == shown);
            if (id == field.Id || picker.Selected.Length == 0) continue;
            if (id != AssignmentFields.Assignee) held[id] = picker.Selected;
            var name = _team.FirstOrDefault(m => m.AccountId == picker.Selected)?.DisplayName
                ?? _fixed.GetValueOrDefault(id)?.FirstOrDefault(c => c.Tag == picker.Selected).Label;
            if (name is { Length: > 0 } && row.Children[0] is TextBlock label) people[label.Text] = name.Replace(" (me)", "");
        }
        return new Holders(people, held);
    }

    /// <summary>Puts a row back to who was chosen (Jira refused the change).</summary>
    public void Revert(Row row, IReadOnlyList<TeamMember> team)
    {
        if (_byField.TryGetValue(row.Field.Id, out var kept)) kept.Picker.Set(row.Fixed, team, row.Selected);
    }

    /// <summary>
    /// A field's choices before the team: nobody, then the people already in it who aren't in the team (so they show),
    /// or for the assignee the pill's own (<paramref name="assignee"/>: Unassigned, you).
    /// </summary>
    public static IReadOnlyList<(string Tag, string Label)> Fixed(AssignmentField field, IEnumerable<JiraUser> current, IReadOnlyList<TeamMember> team,
        IReadOnlyList<(string Tag, string Label)>? assignee = null)
    {
        var list = new List<(string Tag, string Label)>(field.Id == AssignmentFields.Assignee && assignee is not null ? assignee : [("", "Nobody")]);
        foreach (var u in current)
            if (team.All(m => m.AccountId != u.AccountId) && list.All(c => c.Tag != u.AccountId)) list.Add((u.AccountId, u.DisplayName));
        return list;
    }
}
