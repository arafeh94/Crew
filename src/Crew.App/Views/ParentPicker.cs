using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Picks the issue a task belongs to (Jira's parent): a dropdown with search of the projects' open issues, grouped by
/// type, with "No epic" first (Crew calls the parent the epic). The most alike issue (ParentSuggest, from the task's title and description) sits on
/// top under Suggested, and a Suggested button beside the picker sets it in one click. The New issue panel and the
/// issue page both use this one picker.
/// </summary>
internal sealed class ParentPicker
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly SearchPicker _picker = new("\uE8B9", "Search issues: key or words of the title") { Placeholder = "No epic" };
    private readonly Button _suggest;
    private readonly Button _clear;
    private readonly TextBlock _suggestKey = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _suggestText = new() { FontSize = 13, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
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

    /// <summary>Where the Suggested button is now: Root's row, or the holder a page last gave it.</summary>
    private FrameworkElement? _suggestHome;

    /// <summary>
    /// Shows the Suggested button alone in <paramref name="holder"/>, for a page that opens <see cref="Picker"/> from
    /// its own control (the issue page's parent tile, drawn again with each read). It leaves where it was first:
    /// WinUI doesn't report the parent of an element whose panel isn't on screen, so the picker keeps track itself.
    /// </summary>
    public void ShowSuggestionIn(Border holder)
    {
        if (_suggestHome is Panel row) row.Children.Remove(_suggest);
        else if (_suggestHome is Border old) old.Child = null;
        holder.Child = _suggest;
        _suggestHome = holder;
    }

    /// <summary>The chosen parent's key, "" for none.</summary>
    public string Selected => _selected;

    /// <summary>The user picked a parent ("" = none), from the dropdown or the Suggested button.</summary>
    public event Action<string>? Changed;

    public ParentPicker()
    {
        var p = Theme.Current;
        // The suggestion: a dashed chip in the accent ("SUGGESTED KEY title +"); a click sets it and it goes away.
        var accent = Theme.B(p.AccentText);
        _suggestKey.Foreground = accent;
        _suggestText.Foreground = accent;
        var chip = new Grid { Height = PickerHeight };
        chip.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = 7,
            RadiusY = 7,
            Stroke = Theme.B(p.Accent, 0x99),
            StrokeThickness = 1,
            StrokeDashArray = [4, 3],
            Fill = Theme.Soft(p.Accent),
        });
        chip.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Padding = new Thickness(11, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "SUGGESTED", FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold, CharacterSpacing = 40, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
                _suggestKey,
                _suggestText,
                new FontIcon { Glyph = "\uE710", FontSize = 11, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
            },
        });
        _suggest = new Button
        {
            Content = chip,
            Padding = new Thickness(0),
            MinHeight = 0,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Style(_suggest, ButtonKind.Text);
        _clear = IconButton("\uE711", "Remove the epic");
        _clear.Width = _clear.Height = 28;
        ((FontIcon)_clear.Content).FontSize = 10;
        _clear.VerticalAlignment = VerticalAlignment.Center;
        _clear.Visibility = Visibility.Collapsed;
        _clear.Click += (_, _) =>
        {
            Pick("");
            Changed?.Invoke(_selected);
        };
        _suggest.Click += (_, _) =>
        {
            if (_best is null) return;
            Pick(_best.Key);
            Changed?.Invoke(_selected);
        };
        _picker.Opening += () => { if (_all) { _all = false; Fill(); } }; // epics first each time
        _picker.Changed += tag =>
        {
            Pick(tag);
            Changed?.Invoke(_selected);
        };
        var rootRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _picker.Root, _clear } }, _suggest } };
        Root = rootRow;
        _suggestHome = rootRow;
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

    /// <summary>Every open issue shown (Show more), not just the epics; back to epics each time the list opens.</summary>
    private bool _all;

    private static bool IsEpic(string? type) => string.Equals(type, "Epic", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The choices: No epic, the suggestion, the current one, then the epics. Show more adds every other open issue,
    /// grouped by type (Story, then Bug, Task… by name).
    /// </summary>
    private void Fill()
    {
        _best = ParentSuggest.Best(_text, _issues, _self);
        var choices = new List<SearchPicker.Choice> { new("", "No epic") };
        if (_best is { } best) choices.Add(new(best.Key, Label(best.Key, best.Summary), "Suggested", best.Type));
        if (_current is { } cur && _issues.All(i => i.Key != cur.Key) && cur.Key != _best?.Key)
            choices.Add(new(cur.Key, Label(cur.Key, cur.Summary), "Now", cur.Type));
        var rest = _issues.Where(i => i.Key != _best?.Key && !i.Key.Equals(_self, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var i in rest.Where(i => _all || IsEpic(i.Type))
                     .OrderBy(i => TypeOrder(i.Type)).ThenBy(i => i.Type ?? "~", StringComparer.OrdinalIgnoreCase))
            choices.Add(new(i.Key, Label(i.Key, i.Summary), i.Type ?? "Issues", i.Status));
        _picker.Set(choices, _selected);
        _picker.More = !_all && rest.Any(i => !IsEpic(i.Type)) ? ("Show more", () => { _all = true; Fill(); }) : null;
        ShowSuggestion();
    }

    private void ShowSuggestion()
    {
        _clear.Visibility = _selected.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Once a parent is chosen the suggestion has done its job.
        _suggest.Visibility = _best is not null && _selected.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_best is null) return;
        _suggestKey.Text = _best.Key;
        _suggestText.Text = _best.Summary;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_suggest, $"Set the epic to the suggested {_best.Key}, {_best.Summary}");
    }

    private static string Label(string key, string summary) => $"{key}  {summary}";

    /// <summary>Epics, then stories, then the rest: what a task usually belongs to comes first.</summary>
    private static int TypeOrder(string? type) => type?.ToLowerInvariant() switch { "epic" => 0, "story" => 1, _ => 2 };
}
