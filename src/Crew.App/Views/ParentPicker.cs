using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Picks the issue a task belongs to (Jira's parent): a dropdown with search of the projects' open issues, grouped by
/// type, with "No parent" first. The most alike issue (ParentSuggest, from the task's title and description) sits on
/// top under Suggested, and a Suggested button beside the picker sets it in one click. The New issue panel and the
/// issue page both use this one picker.
/// </summary>
internal sealed class ParentPicker
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly SearchPicker _picker = new("\uE8B9", "Search issues: key or words of the title") { Placeholder = "No parent" };
    private readonly Button _suggest;
    private readonly TextBlock _suggestText = new() { FontSize = 12.5, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<JiraIssue> _issues = [];
    private Task? _loading;
    private string _text = "";
    private string? _self;
    private JiraIssue? _best;
    private string _selected = "";
    private IssueParent? _current;

    /// <summary>The picker and the Suggested button beside it.</summary>
    public FrameworkElement Root { get; }

    /// <summary>The dropdown alone (the issue page opens it from its own chip).</summary>
    public SearchPicker Picker => _picker;

    /// <summary>The chosen parent's key, "" for none.</summary>
    public string Selected => _selected;

    /// <summary>The user picked a parent ("" = none), from the dropdown or the Suggested button.</summary>
    public event Action<string>? Changed;

    public ParentPicker()
    {
        var p = Theme.Current;
        _suggest = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new FontIcon { Glyph = "\uE945", FontSize = 12, Foreground = Theme.B(p.AccentText) }, _suggestText },
            },
            Padding = new Thickness(10, 5, 10, 6),
            MinHeight = 0,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Style(_suggest, ButtonKind.Text);
        _suggest.Click += (_, _) =>
        {
            if (_best is null) return;
            Pick(_best.Key);
            Changed?.Invoke(_selected);
        };
        _picker.Changed += tag =>
        {
            Pick(tag);
            Changed?.Invoke(_selected);
        };
        Root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _picker.Root, _suggest } };
        Fill();
    }

    /// <summary>Reads the open issues once (again after a while), then suggests for the text given so far.</summary>
    public Task LoadAsync()
    {
        if (_loading is { IsCompleted: false } running) return running;
        return _loading = Load();
        async Task Load()
        {
            try
            {
                _issues = await _host.ParentChoicesAsync(CancellationToken.None);
                Fill();
            }
            catch (Exception ex) { Log.Write("parent: couldn't read the issues: " + ex.Message); }
        }
    }

    /// <summary>
    /// The task's own text (title, description) to suggest from, and its key when it exists (it can't be its own
    /// parent). <paramref name="current"/> is its parent now, shown even when it isn't among the open issues.
    /// </summary>
    public void For(string text, string? self = null, IssueParent? current = null)
    {
        _text = text;
        _self = self;
        if (current is not null || self is not null)
        {
            _current = current;
            _selected = current?.Key ?? "";
        }
        Fill();
    }

    /// <summary>Back to no parent and no suggestion (a new draft).</summary>
    public void Reset()
    {
        _selected = "";
        _current = null;
        _self = null;
        _text = "";
        Fill();
    }

    private void Pick(string key)
    {
        _selected = key;
        if (key.Length > 0 && _issues.FirstOrDefault(i => i.Key == key) is { } chosen)
            _current = new IssueParent(chosen.Key, chosen.Summary, chosen.Type);
        else if (key.Length == 0) _current = null;
        Fill();
    }

    /// <summary>The choices: No parent, the suggestion, then every open issue under its type.</summary>
    private void Fill()
    {
        _best = ParentSuggest.Best(_text, _issues, _self);
        var choices = new List<SearchPicker.Choice> { new("", "No parent") };
        if (_best is { } best) choices.Add(new(best.Key, Label(best.Key, best.Summary), "Suggested", best.Type));
        if (_current is { } cur && _issues.All(i => i.Key != cur.Key) && cur.Key != _best?.Key)
            choices.Add(new(cur.Key, Label(cur.Key, cur.Summary), "Now", cur.Type));
        foreach (var i in _issues.Where(i => i.Key != _best?.Key && !i.Key.Equals(_self, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(i => TypeOrder(i.Type)))
            choices.Add(new(i.Key, Label(i.Key, i.Summary), i.Type ?? "Issues", i.Status));
        _picker.Set(choices, _selected);
        ShowSuggestion();
    }

    private void ShowSuggestion()
    {
        _suggest.Visibility = _best is not null && _best.Key != _selected ? Visibility.Visible : Visibility.Collapsed;
        if (_best is null) return;
        _suggestText.Text = $"Suggested: {_best.Key} {_best.Summary}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_suggest, $"Set the parent to the suggested {_best.Key}, {_best.Summary}");
    }

    private static string Label(string key, string summary) => $"{key}  {summary}";

    /// <summary>Epics, then stories, then the rest: what a task usually belongs to comes first.</summary>
    private static int TypeOrder(string? type) => type?.ToLowerInvariant() switch { "epic" => 0, "story" => 1, _ => 2 };
}
