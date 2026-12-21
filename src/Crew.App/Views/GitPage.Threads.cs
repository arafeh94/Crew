using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ask Claude's threads list: the repo's conversations, newest first under Today / Yesterday / Earlier, each agent under
/// the thread that started it. A row is built once a thread and changed in place; the search and the All / This branch /
/// Working filter only re-arrange the kept rows.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>Made with the page: the box and header ask whether it's on screen before the column is built.</summary>
    private readonly Grid _listView = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _rowsPanel = new() { Spacing = 4, Padding = new Thickness(10, 0, 10, 12) };
    private readonly TextBox _threadSearch = new() { PlaceholderText = "Search threads" };
    private Segments _threadFilter = null!;
    private int _threadsShown;
    private readonly TextBlock _noThreads = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(12, 32, 12, 0) };
    private readonly Dictionary<string, (Border Root, Action<GitThread> Show)> _threadRows = [];
    private readonly Dictionary<string, TextBlock> _groupHeads = [];

    private Grid ThreadsList()
    {
        var p = P;
        _noThreads.Foreground = Theme.B(p.Text3);
        _threadSearch.TextChanged += (_, _) => Arrange();
        _threadFilter = new Segments([("", "All"), ("", "This branch"), ("", "Working")], new Thickness(0));
        _threadFilter.Picked += i => { _threadsShown = i; Arrange(); };
        var top = new StackPanel { Spacing = 8, Padding = new Thickness(10, 10, 10, 8), Children = { SearchField(_threadSearch), _threadFilter.Root } };
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _noThreads, _rowsPanel } } };
        _listView.Background = Theme.B(p.Card);
        _listView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroll, 1);
        _listView.Children.Add(top);
        _listView.Children.Add(scroll);
        return _listView;
    }

    /// <summary>The threads list, or the thread on screen.</summary>
    private void ShowList(bool list)
    {
        _listView.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        _convHolder.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        if (list)
        {
            _next.Visibility = Visibility.Collapsed;
            _starters.Visibility = Visibility.Collapsed;
            Arrange(refresh: true);
        }
        ShowHeader();
        ShowWorking();
        ShowQueue(); // the list has no queue over its box
    }

    /// <summary>Another repo: its rows are its own.</summary>
    private void ForgetThreadRows()
    {
        _rowsPanel.Children.Clear();
        _threadRows.Clear();
        _groupHeads.Clear();
    }

    /// <summary>A thread changed: its row and its agent card change in place; the list re-arranges if it's on screen.</summary>
    private void ThreadChanged(GitThread thread)
    {
        if (_threadRows.TryGetValue(thread.Id, out var row)) row.Show(thread);
        if (_agentCards.TryGetValue(_repo + "|" + thread.Id, out var card)) card.Show(thread);
        if (_listView.Visibility == Visibility.Visible) Arrange();
    }

    /// <summary>
    /// Puts the rows the search and filter keep in their order (building only new ones), and takes the others out.
    /// <paramref name="refresh"/>: every row shows its thread again (the times since).
    /// </summary>
    private void Arrange(bool refresh = false)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: threads list");
        if (_repo.Length == 0) { ForgetThreadRows(); _noThreads.Text = "Open a repo to see its threads."; return; }
        var all = _host.GitThreads.All(_repo);
        var children = all.Where(t => t.IsAgent).GroupBy(t => t.ParentId!).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Created).ToList());
        var words = _threadSearch.Text.Trim();
        var branch = _selBranch ?? _current;
        bool Matches(GitThread t) => words.Length == 0
            || t.Title.Contains(words, StringComparison.OrdinalIgnoreCase)
            || t.Turns.Any(x => x.Text.Contains(words, StringComparison.OrdinalIgnoreCase));
        var wanted = new List<UIElement>();
        var now = DateTimeOffset.Now;
        string? group = null;
        foreach (var t in all.Where(t => !t.IsAgent))
        {
            var agents = children.GetValueOrDefault(t.Id) ?? [];
            var keep = _threadsShown switch
            {
                1 => t.Branch == branch,
                2 => t.IsWorking || agents.Any(a => a.IsWorking),
                _ => true,
            } && (Matches(t) || agents.Any(Matches));
            if (!keep) continue;
            var day = t.Updated.LocalDateTime.Date;
            var name = day == now.LocalDateTime.Date ? "Today" : day == now.LocalDateTime.Date.AddDays(-1) ? "Yesterday" : "Earlier";
            if (name != group)
            {
                group = name;
                wanted.Add(GroupHead(name));
            }
            wanted.Add(Row(t, refresh));
            foreach (var a in agents) wanted.Add(Row(a, refresh));
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < _rowsPanel.Children.Count && ReferenceEquals(_rowsPanel.Children[i], wanted[i])) continue;
            _rowsPanel.Children.Remove(wanted[i]);
            _rowsPanel.Children.Insert(i, wanted[i]);
        }
        while (_rowsPanel.Children.Count > wanted.Count) _rowsPanel.Children.RemoveAt(_rowsPanel.Children.Count - 1);
        // Rows of threads that are gone (deleted, trimmed) aren't kept.
        foreach (var gone in _threadRows.Keys.Where(id => all.All(t => t.Id != id)).ToList()) _threadRows.Remove(gone);
        _noThreads.Text = all.Count == 0 ? "No threads yet: ask Claude something, and it's kept here." : "No threads match.";
        _noThreads.Visibility = wanted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private TextBlock GroupHead(string name)
    {
        if (_groupHeads.TryGetValue(name, out var head)) return head;
        return _groupHeads[name] = new TextBlock
        {
            Text = name,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(P.Text3),
            Margin = new Thickness(4, 10, 0, 2),
        };
    }

    /// <summary>A thread's row, built the first time it shows: its state, title, what it's on (or how it ended) and when.</summary>
    private Border Row(GitThread thread, bool refresh)
    {
        if (_threadRows.TryGetValue(thread.Id, out var kept))
        {
            if (refresh) kept.Show(thread);
            return kept.Root;
        }
        var p = P;
        var id = thread.Id;
        var ring = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var mark = new FontIcon { FontSize = 13, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis };
        var when = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icons = new Grid { Width = 16, Children = { ring, mark } };
        var words = new StackPanel { Spacing = 2, Children = { title, status } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(when, 2);
        grid.Children.Add(icons);
        grid.Children.Add(words);
        grid.Children.Add(when);
        var box = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 9),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(thread.IsAgent ? 22 : 0, 0, 0, 0),
            Child = grid,
        };
        var row = Pressable(box, () => OpenThread(id));
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var now = Thread(id);
            var working = now is not null && Busy(_repo, id);
            if (working)
            {
                var stop = new MenuFlyoutItem { Text = "Stop", Icon = new FontIcon { Glyph = "\uE71A" } };
                stop.Click += (_, _) => StopThread(_repo, id);
                menu.Items.Add(stop);
            }
            var delete = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" }, IsEnabled = !working };
            delete.Click += async (_, _) => await DeleteThreadAsync(id, row);
            menu.Items.Add(delete);
        };
        row.ContextFlyout = menu;
        void Show(GitThread t)
        {
            var on = t.Id == _threadId; // the one last open
            box.Background = Theme.B(on ? p.Card2 : p.Card);
            box.BorderBrush = Theme.B(on ? p.Border : p.Card);
            title.Text = t.Title;
            title.FontWeight = t.IsAgent ? FontWeights.Normal : FontWeights.SemiBold;
            status.Text = string.Join(" · ", new[] { t.IsAgent ? "Agent" : t.Branch, t.Status }.Where(s => !string.IsNullOrEmpty(s)));
            when.Text = t.IsWorking ? "" : Crew.Core.Board.BoardView.Ago(t.Updated, DateTimeOffset.Now);
            var working = t.IsWorking;
            ring.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            mark.Visibility = working ? Visibility.Collapsed : Visibility.Visible;
            (mark.Glyph, mark.Foreground) = t.State switch
            {
                GitThreadState.Failed => ("\uE783", Theme.B(p.CriticalText)),
                GitThreadState.Stopped => ("\uE71A", Theme.B(p.Text3)),
                GitThreadState.Waiting => ("\uE8BD", Theme.B(p.AccentText)),
                _ => (t.IsAgent ? "\uE99A" : "\uE8F2", Theme.B(p.Text3)),
            };
        }
        Show(thread);
        _threadRows[id] = (row, Show);
        return row;
    }

    /// <summary>
    /// Delete: the thread and the agents it started go (asked first, at its row). The one on screen gives way to a new
    /// thread.
    /// </summary>
    private async Task DeleteThreadAsync(string id, FrameworkElement row)
    {
        if (Thread(id) is not { } thread || Busy(_repo, id)) return;
        var agents = _host.GitThreads.All(_repo).Count(t => t.ParentId == id);
        var also = agents == 0 ? "" : agents == 1 ? " and the agent it started" : $" and the {agents} agents it started";
        if (!await InlineConfirm.AtAsync(row, "Delete this thread?", "Delete", $"\"{thread.Title}\"{also} will be gone from Crew. Commits stay.")) return;
        var repo = _repo;
        foreach (var gone in _host.GitThreads.All(repo).Where(t => t.Id == id || t.ParentId == id).Select(t => t.Id).ToList())
        {
            _convs.Remove(repo + "|" + gone);
            _agentCards.Remove(repo + "|" + gone);
            _doIts.Remove((repo, gone));
        }
        _host.GitThreads.Delete(repo, id);
        if (_threadId == id || Thread(_threadId) is null)
        {
            _draft = GitThread.New(_selBranch ?? _current, DateTimeOffset.Now);
            _threadId = _draft.Id;
        }
        Arrange();
    }
}
