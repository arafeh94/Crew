using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The row that adds a linked work item, shared by the issue page and the New issue panel: how it's linked (the site's
/// link types both ways, in a tile dropdown, the last used first), which issue (the projects' open issues, searched
/// by key or words), and a button that hands both over. It doesn't talk to Jira itself: the page links at once, the
/// New issue panel keeps the link for after the issue is created.
/// </summary>
internal sealed class LinkAdder
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly GridPicker _relation = new(columns: 2) { Placeholder = "How" };
    private readonly SearchPicker _issue = new("\uE71B", "Search issues: key or words of the title") { Placeholder = "Find an issue", GroupInLabel = false };
    private readonly Button _go;
    private IReadOnlyList<LinkRelation> _relations = [];
    private IReadOnlyList<JiraIssue> _issues = [];
    private bool _busy;

    /// <summary>The issue being linked from (left out of the list); null for one being created.</summary>
    public string? Self { get; set; }

    /// <summary>Keys already linked (left out of the list).</summary>
    public Func<IReadOnlyCollection<string>> Taken { get; set; } = () => [];

    /// <summary>Links the chosen issue; the row clears when it finishes without an error.</summary>
    public Func<LinkRelation, JiraIssue, Task>? Add { get; set; }

    public FrameworkElement Root { get; }

    /// <param name="verb">The button's word: "Link" on the issue page, "Add" where links wait for the issue.</param>
    public LinkAdder(string verb)
    {
        _go = CrewButton(verb == "Link" ? "\uE73E" : "\uE710", verb, primary: verb == "Link");
        _go.IsEnabled = false;
        _go.Click += async (_, _) => await GoAsync();
        _issue.Opening += () => _ = FillIssuesAsync();
        _issue.Changed += _ => _go.IsEnabled = _issue.Selected.Length > 0 && _relation.Selected.Length > 0;
        _relation.Changed += _ => _go.IsEnabled = _issue.Selected.Length > 0 && _relation.Selected.Length > 0;
        var issueBox = (FrameworkElement)_issue.Root;
        issueBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(issueBox, 1);
        Grid.SetColumn(_go, 2);
        row.Children.Add(_relation.Root);
        row.Children.Add(issueBox);
        row.Children.Add(_go);
        Root = row;
    }

    /// <summary>Reads the link types (once) and the open issues for the dropdowns; call it when the row is shown.</summary>
    public async Task LoadAsync()
    {
        try
        {
            var types = await _host.LinkTypesAsync(CancellationToken.None);
            _relations = WorkLinks.Relations(types, _host.LastLinkRelation);
            var keep = _relation.Selected;
            _relation.Set([.. _relations.Select(r => (r.Tag, r.Label, Glyph(r)))],
                _relations.Any(r => r.Tag == keep) ? keep : _relations.FirstOrDefault()?.Tag ?? "");
        }
        catch (Exception ex) { Toast(Root, "Couldn't read Jira's link types: " + ex.Message, error: true); }
        await FillIssuesAsync(check: false); // opening the search checks
    }

    /// <summary>Back to empty (the relation stays).</summary>
    public void Clear()
    {
        _issue.Set(Choices(), "");
        _go.IsEnabled = false;
    }

    /// <summary>Opens the issue search (after + Add shows the row).</summary>
    public void OpenSearch() => _issue.Open();

    private async Task FillIssuesAsync(bool check = true)
    {
        // What Crew keeps at once, then what changed in Jira (made, renamed, closed, deleted) in place.
        try
        {
            Take(await _host.OpenIssues.ListAsync());
            if (check) Take(await _host.OpenIssues.CheckAsync());
        }
        catch (Exception ex) { Log.Write("links: open issues: " + ex.Message); }
    }

    private void Take(IReadOnlyList<JiraIssue> issues)
    {
        _issues = issues;
        _issue.Set(Choices(), _issue.Selected);
        if (_issue.Selected.Length == 0) _go.IsEnabled = false; // the chosen one is gone
    }

    /// <summary>The open issues, grouped by type, without this one and those already linked; the status on the right.</summary>
    private IReadOnlyList<SearchPicker.Choice> Choices()
    {
        var taken = Taken().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _issues
            .Where(i => !i.Key.Equals(Self, StringComparison.OrdinalIgnoreCase) && !taken.Contains(i.Key))
            .OrderBy(i => i.Type ?? "~", StringComparer.OrdinalIgnoreCase)
            .Select(i => new SearchPicker.Choice(i.Key, $"{i.Key}  {i.Summary}", i.Type ?? "Issues", i.Status))
            .ToList();
    }

    /// <summary>Arrows for a direction ("blocks" →, "is blocked by" ←), a link for a type that reads the same both ways.</summary>
    private static string Glyph(LinkRelation r) =>
        r.Type.Inward.Equals(r.Type.Outward, StringComparison.OrdinalIgnoreCase) ? "\uE71B" : r.Outward ? "\uE72A" : "\uE72B";

    private async Task GoAsync()
    {
        if (_busy || Add is not { } add) return;
        if (_relations.FirstOrDefault(r => r.Tag == _relation.Selected) is not { } relation
            || _issues.FirstOrDefault(i => i.Key == _issue.Selected) is not { } other) return;
        _busy = true;
        var label = _go.Content;
        _go.Content = Bone(40, 10, 5);
        _go.IsEnabled = false;
        try
        {
            await add(relation, other);
            Clear();
        }
        catch (Exception ex) { Toast(Root, $"Couldn't link {other.Key}: " + (ex is JiraException je ? je.Message : ex.Message), error: true); }
        finally
        {
            _go.Content = label;
            _go.IsEnabled = _issue.Selected.Length > 0;
            _busy = false;
        }
    }
}
