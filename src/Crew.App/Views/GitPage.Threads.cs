using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ask Claude's conversations at the side: the repo's threads, newest first under Today / Yesterday / Earlier, each agent
/// under the thread that started it. Three sizes, the header's list button going from one to the next: hidden, a strip of
/// small boxes, the whole list (beside the conversation when the panel has the room, over it when it's narrow). A row is built once a thread and changed in place; the search
/// only re-arranges the kept rows.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The panel is wide enough for both from here; the list's own width.</summary>
    private const double SideFrom = 660, SideWidth = 250, BoxesWidth = 60, BoxSize = 36;
    /// <summary>The size chosen, as <see cref="SideSize"/>'s number (kept between runs; at first the list).</summary>
    private static readonly SavedWidth SideFolded = new("git-chats-folded.txt");
    private readonly Grid _listView = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _boxView = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _boxesPanel = new() { Spacing = 10, Padding = new Thickness(0, 12, 0, 12) };
    private readonly Dictionary<string, (Grid Root, Action<GitThread> Show)> _threadBoxes = [];
    /// <summary>Behind the list when it's over the conversation: a click there closes it.</summary>
    private readonly Border _sideShade = new() { Visibility = Visibility.Collapsed };
    private readonly ColumnDefinition _sideColumn = new() { Width = new GridLength(0) };
    /// <summary>The header's list button again, on the list where it covers it.</summary>
    private readonly Button _sideClose = IconButton("\uE700", "Hide the list");
    private bool _sideRoom, _sideOver;
    /// <summary>Where the list and the conversation are on their way to their places (0: there).</summary>
    private readonly Microsoft.UI.Xaml.Media.TranslateTransform _sideAt = new(), _boxAt = new(), _chatAt = new();
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _sideMove;
    private readonly StackPanel _rowsPanel = new() { Spacing = 2, Padding = new Thickness(8, 0, 8, 12) };
    private readonly TextBox _threadSearch = new() { PlaceholderText = "Search" };
    private readonly TextBlock _noThreads = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(12, 32, 12, 0) };
    private readonly Dictionary<string, (Border Root, Action<GitThread> Show)> _threadRows = [];
    private readonly Dictionary<string, TextBlock> _groupHeads = [];

    private Grid ThreadsList()
    {
        var p = P;
        _noThreads.Foreground = Theme.B(p.Text3);
        _threadSearch.TextChanged += (_, _) => Arrange();
        var add = IconButton(new FontIcon { Glyph = "\uE710", FontSize = 14 }, "New thread");
        add.Width = add.Height = 32;
        add.Click += (_, _) => NewThread();
        _sideClose.Click += (_, _) => NextSide();
        _sideClose.Height = 32;
        var top = new Grid { ColumnSpacing = 6, Padding = new Thickness(12, 13, 10, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var search = SearchField(_threadSearch);
        Grid.SetColumn(search, 1);
        Grid.SetColumn(add, 2);
        top.Children.Add(_sideClose);
        top.Children.Add(search);
        top.Children.Add(add);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _noThreads, _rowsPanel } } };
        _listView.Background = Theme.B(p.Card);
        _listView.BorderBrush = Theme.B(p.Border);
        _listView.BorderThickness = new Thickness(0, 0, 1, 0);
        _listView.Width = SideWidth;
        _listView.RenderTransform = _sideAt;
        Grid.SetColumnSpan(_listView, 2);
        _listView.HorizontalAlignment = HorizontalAlignment.Left;
        _sideShade.Background = Theme.B(p.Page, 0x99);
        _sideShade.Tapped += (_, _) => CloseOver();
        _listView.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || _sideRoom) return;
            e.Handled = true;
            CloseOver();
            _ask.Focus();
        };
        _listView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(scroll, 1);
        _listView.Children.Add(top);
        _listView.Children.Add(scroll);
        return _listView;
    }

    /// <summary>How much of the conversations shows: the list, nothing, or a strip of small boxes. The numbers are what's kept.</summary>
    private enum SideSize { List = 0, Hidden = 1, Boxes = 2 }

    private static SideSize Side => SideFolded.Value switch { 1 => SideSize.Hidden, 2 => SideSize.Boxes, _ => SideSize.List };

    /// <summary>The whole list shows. A narrow panel hasn't the room for it beside the conversation: there it's over it, until one is picked.</summary>
    private bool ListShown => _sideRoom ? Side == SideSize.List : _sideOver;

    /// <summary>The strip of boxes stands beside the conversation: chosen, or all a narrow panel has room for.</summary>
    private bool BoxesShown => Side != SideSize.Hidden && !(_sideRoom && Side == SideSize.List);

    /// <summary>The header's list button: hidden, boxes, the list, and hidden again.</summary>
    private void NextSide()
    {
        var next = ListShown ? SideSize.Hidden : Side == SideSize.Hidden ? SideSize.Boxes : SideSize.List;
        SideFolded.Save((int)next);
        _sideOver = !_sideRoom && next == SideSize.List;
        PlaceSide(slide: true);
        if (_sideOver) _threadSearch.Focus(FocusState.Programmatic);
    }

    /// <summary>The list goes from over the conversation; the boxes stay.</summary>
    private void CloseOver()
    {
        if (!_sideOver) return;
        _sideOver = false;
        PlaceSide(slide: true);
    }

    /// <summary>The panel's width changed: past the point where both fit, the list goes beside the conversation or off it.</summary>
    private void SideFits(double width)
    {
        var room = width >= SideFrom;
        if (room == _sideRoom) return;
        (_sideRoom, _sideOver) = (room, false);
        PlaceSide();
    }

    /// <param name="slide">The list or the boxes slide in or out, and the conversation beside them moves along.</param>
    private void PlaceSide(bool slide = false)
    {
        var (listWas, boxesWas) = (_listView.Visibility == Visibility.Visible, _boxView.Visibility == Visibility.Visible);
        var (list, boxes) = (ListShown, BoxesShown);
        var column = list && _sideRoom ? SideWidth : boxes ? BoxesWidth : 0;
        // Laid out for its new place at once, so its text wraps once; what's animated is only where it's drawn.
        var edge = _chatAt.X + _sideColumn.Width.Value; // where the conversation starts now
        var listFrom = listWas ? _sideAt.X : _sideRoom ? edge - SideWidth : -SideWidth;
        var listTo = list ? 0 : _sideRoom ? column - SideWidth : -SideWidth;
        // The boxes wait under the list while it covers or uncovers them.
        var boxesFrom = boxesWas ? _boxAt.X : listWas ? 0 : -BoxesWidth;
        var boxesTo = boxes || list ? 0 : -BoxesWidth;
        var shade = _sideShade.Visibility == Visibility.Visible ? _sideShade.Opacity : 0;
        _sideMove?.Stop();
        _sideMove = null;
        _sideColumn.Width = new GridLength(column);
        _sideClose.Visibility = _sideRoom ? Visibility.Collapsed : Visibility.Visible;
        _listView.IsHitTestVisible = _sideShade.IsHitTestVisible = list;
        _boxView.IsHitTestVisible = boxes;
        if (list && !listWas) Arrange(refresh: true);
        if (boxes && !boxesWas) ArrangeBoxes(refresh: true);
        void Rest()
        {
            _listView.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
            _boxView.Visibility = boxes ? Visibility.Visible : Visibility.Collapsed;
            _sideShade.Visibility = list && !_sideRoom ? Visibility.Visible : Visibility.Collapsed;
            (_sideAt.X, _boxAt.X, _chatAt.X, _sideShade.Opacity, _listView.Opacity) = (0, 0, 0, 1, 1);
        }
        if (!slide || list == listWas && boxes == boxesWas && _sideAt.X == 0 && _boxAt.X == 0 || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) Rest();
        else
        {
            var move = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            void To(DependencyObject what, string property, double from, double to)
            {
                var a = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                {
                    From = from,
                    To = to,
                    Duration = TimeSpan.FromMilliseconds(list || boxes && !listWas ? 220 : 170),
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
                };
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, what);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, property);
                move.Children.Add(a);
            }
            if (list || listWas)
            {
                _listView.Visibility = Visibility.Visible;
                To(_sideAt, "X", listFrom, listTo);
                // Beside the conversation the list opens out of the boxes: it fades in over them as it widens.
                if (_sideRoom && (boxes || boxesWas)) To(_listView, "Opacity", listWas ? _listView.Opacity : 0, list ? 1 : 0);
            }
            if (boxes || boxesWas)
            {
                _boxView.Visibility = Visibility.Visible;
                To(_boxAt, "X", boxesFrom, boxesTo);
            }
            if (!_sideRoom && (list || listWas))
            {
                _sideShade.Visibility = Visibility.Visible;
                To(_sideShade, "Opacity", shade, list ? 1 : 0);
            }
            if (edge != column) To(_chatAt, "X", edge - column, 0);
            move.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_sideMove, move)) return; // pressed again meanwhile
                move.Stop();
                _sideMove = null;
                Rest();
            };
            _sideMove = move;
            move.Begin();
        }
        var says = list ? "Hide conversations" : boxes ? "Show all conversations" : "Show conversations";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_listButton, says);
    }

    /// <summary>The strip: a new conversation, then one box each, the newest first.</summary>
    private Grid ThreadBoxes()
    {
        var p = P;
        var add = IconButton(new FontIcon { Glyph = "\uE710", FontSize = 14 }, "New thread");
        add.Width = add.Height = BoxSize;
        add.CornerRadius = new CornerRadius(8);
        add.BorderThickness = new Thickness(1);
        add.BorderBrush = Theme.B(p.Border);
        add.Margin = new Thickness(0, 11, 0, 10);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        add.Click += (_, _) => NewThread();
        var line = new Border { Height = 1, Width = 28, Background = Theme.B(p.Border), HorizontalAlignment = HorizontalAlignment.Center };
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = _boxesPanel };
        _boxView.Background = Theme.B(p.Card);
        _boxView.BorderBrush = Theme.B(p.Border);
        _boxView.BorderThickness = new Thickness(0, 0, 1, 0);
        _boxView.Width = BoxesWidth;
        _boxView.HorizontalAlignment = HorizontalAlignment.Left;
        _boxView.RenderTransform = _boxAt;
        Grid.SetColumnSpan(_boxView, 2);
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) _boxView.RowDefinitions.Add(new RowDefinition { Height = h });
        Grid.SetRow(line, 1);
        Grid.SetRow(scroll, 2);
        _boxView.Children.Add(add);
        _boxView.Children.Add(line);
        _boxView.Children.Add(scroll);
        return _boxView;
    }

    /// <summary>Puts the conversations' boxes in their order, building only new ones. An agent has none: the one that started it stands for it.</summary>
    private void ArrangeBoxes(bool refresh = false)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: thread boxes");
        var threads = _repo.Length == 0 ? [] : ChatThreads().Where(t => !t.IsAgent).ToList();
        foreach (var gone in _threadBoxes.Keys.Where(id => threads.All(t => t.Id != id)).ToList()) _threadBoxes.Remove(gone);
        Place(_boxesPanel, threads.Select(t => (UIElement)Box(t, refresh)).ToList());
    }

    /// <summary>A conversation's box, in the repository squares' look: its letters in its colour, outlined when it's the one
    /// on screen, a ring while it works, a dot when it waits for you.</summary>
    private Grid Box(GitThread thread, bool refresh)
    {
        if (_threadBoxes.TryGetValue(thread.Id, out var kept))
        {
            if (refresh) kept.Show(thread);
            return kept.Root;
        }
        var p = P;
        var id = thread.Id;
        var tint = Theme.Project(id);
        var ink = Theme.B(Theme.TextOn(tint));
        var letters = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var edge = new Microsoft.UI.Xaml.Media.SolidColorBrush();
        var button = new Button { Width = BoxSize, Height = BoxSize, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Content = letters, HorizontalAlignment = HorizontalAlignment.Center };
        var over = Theme.B(tint, p.Dark ? (byte)0x48 : (byte)0x36); // a step stronger than Soft on hover
        Paint(button, Theme.Soft(tint), over, over, ink, ink, edge, ink);
        button.Click += (_, _) => OpenThread(id);
        // At the box's corner, on a round of the panel's own colour so it reads over any box.
        var ring = new ProgressRing { Width = 11, Height = 11, MinWidth = 0, MinHeight = 0, IsActive = true };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.B(p.AccentText) };
        var state = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Theme.B(p.Card), Child = new Grid { Children = { ring, dot } }, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -5, 7, 0), IsHitTestVisible = false };
        var bar = new Border { Width = 3, Height = 22, CornerRadius = new CornerRadius(1.5), Background = Theme.B(p.AccentText), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var root = new Grid { Children = { button, bar, state } };
        button.ContextFlyout = ThreadMenu(id, root);
        void Show(GitThread t)
        {
            var on = t.Id == _threadId || Thread(_threadId)?.ParentId == t.Id;
            letters.Text = QuickSwitch.TitleInitials(t.Title);
            edge.Color = on ? ink.Color : Theme.B(p.Card, 0).Color;
            bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ring.Visibility = t.IsWorking ? Visibility.Visible : Visibility.Collapsed;
            dot.Visibility = !t.IsWorking && t.State == GitThreadState.Waiting ? Visibility.Visible : Visibility.Collapsed;
            state.Visibility = t.IsWorking || t.State == GitThreadState.Waiting ? Visibility.Visible : Visibility.Collapsed;
            Hint(button, t.Title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, t.Title);
        }
        Show(thread);
        _threadBoxes[id] = (root, Show);
        return root;
    }

    /// <summary>What a conversation's row and box offer on a right-click.</summary>
    private MenuFlyout ThreadMenu(string id, FrameworkElement at)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var working = Thread(id) is not null && Busy(ChatRepo, id);
            if (working) menu.Items.Add(MenuItem("Stop", "\uE71A", () => StopThread(ChatRepo, id)));
            menu.Items.Add(MenuItem("Delete", "\uE74D", async () => await DeleteThreadAsync(id, at), enabled: !working));
        };
        return menu;
    }

    /// <summary>The panel holds these, in this order; the ones already in place aren't touched.</summary>
    private static void Place(StackPanel panel, List<UIElement> wanted)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < panel.Children.Count && ReferenceEquals(panel.Children[i], wanted[i])) continue;
            panel.Children.Remove(wanted[i]);
            panel.Children.Insert(i, wanted[i]);
        }
        while (panel.Children.Count > wanted.Count) panel.Children.RemoveAt(panel.Children.Count - 1);
    }

    /// <summary>The thread on screen changed: the row left and the one now on show it.</summary>
    private void MarkShown(string before)
    {
        foreach (var id in new[] { before, _threadId })
        {
            if (Thread(id) is not { } t) continue;
            if (_threadRows.TryGetValue(id, out var row)) row.Show(t);
            if (_threadBoxes.TryGetValue(t.ParentId ?? id, out var box) && Thread(t.ParentId ?? id) is { } first) box.Show(first);
        }
    }

    /// <summary>Another repo: its rows are its own.</summary>
    private void ForgetThreadRows()
    {
        _rowsPanel.Children.Clear();
        _threadRows.Clear();
        _groupHeads.Clear();
        _boxesPanel.Children.Clear();
        _threadBoxes.Clear();
    }

    /// <summary>A thread changed: its row and its agent card change in place; the list re-arranges if it's on screen.</summary>
    private void ThreadChanged(GitThread thread)
    {
        if (_threadRows.TryGetValue(thread.Id, out var row)) row.Show(thread);
        if (_agentCards.TryGetValue(ChatRepo + "|" + thread.Id, out var card)) card.Show(thread);
        if (_threadBoxes.TryGetValue(thread.Id, out var box)) box.Show(thread);
        ArrangeShown();
    }

    /// <summary>The list and the boxes, whichever is on screen, in order again.</summary>
    private void ArrangeShown()
    {
        if (_listView.Visibility == Visibility.Visible) Arrange();
        if (_boxView.Visibility == Visibility.Visible) ArrangeBoxes();
    }

    /// <summary>
    /// Puts the rows the search and filter keep in their order (building only new ones), and takes the others out.
    /// <paramref name="refresh"/>: every row shows its thread again (the times since).
    /// </summary>
    private void Arrange(bool refresh = false)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: threads list");
        if (_repo.Length == 0) { ForgetThreadRows(); _noThreads.Text = "Open a repo to see its threads."; return; }
        var all = ChatThreads();
        var children = all.Where(t => t.IsAgent).GroupBy(t => t.ParentId!).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Created).ToList());
        var words = _threadSearch.Text.Trim();
        bool Matches(GitThread t) => words.Length == 0
            || t.Title.Contains(words, StringComparison.OrdinalIgnoreCase)
            || t.Turns.Any(x => x.Text.Contains(words, StringComparison.OrdinalIgnoreCase));
        var wanted = new List<UIElement>();
        var now = DateTimeOffset.Now;
        string? group = null;
        foreach (var t in all.Where(t => !t.IsAgent))
        {
            var agents = children.GetValueOrDefault(t.Id) ?? [];
            if (!Matches(t) && !agents.Any(Matches)) continue;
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
        Place(_rowsPanel, wanted);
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
            Margin = new Thickness(10, 10, 0, 2),
        };
    }

    /// <summary>A thread's row, built the first time it shows: its title and branch, then a ring while it works, a dot when it waits for you, or Delete on hover.</summary>
    private Border Row(GitThread thread, bool refresh)
    {
        if (_threadRows.TryGetValue(thread.Id, out var kept))
        {
            if (refresh) kept.Show(thread);
            return kept.Root;
        }
        var p = P;
        var id = thread.Id;
        var ring = new ProgressRing { Width = 13, Height = 13, MinWidth = 0, MinHeight = 0, IsActive = true };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.B(p.AccentText) };
        var state = new Grid { Width = 28, Children = { ring, dot }, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), IsHitTestVisible = false };
        var title = new TextBlock { FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var status = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var fill = new Border { CornerRadius = new CornerRadius(8) };
        var bar = new Border { Width = 3, Height = 22, CornerRadius = new CornerRadius(1.5), Background = Theme.B(p.AccentText), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var open = Pressable(new Border
        {
            Background = Theme.B(p.Card2, 0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 38, 7),
            Child = new StackPanel { Spacing = 1, Children = { title, status } },
        }, () => OpenThread(id));
        var drop = IconButton(new FontIcon { Glyph = "\uE74D", FontSize = 13 }, "Delete");
        drop.Width = drop.Height = 28;
        drop.HorizontalAlignment = HorizontalAlignment.Right;
        drop.VerticalAlignment = VerticalAlignment.Center;
        drop.Margin = new Thickness(0, 0, 6, 0);
        drop.Opacity = 0;
        var row = new Border { Margin = new Thickness(thread.IsAgent ? 14 : 0, 0, 0, 0), Child = new Grid { Children = { fill, open, bar, state, drop } } };
        drop.Click += async (_, _) => await DeleteThreadAsync(id, row);
        void Reach(bool over)
        {
            var can = over && !Busy(ChatRepo, id);
            drop.Opacity = can ? 1 : 0;
            state.Opacity = can ? 0 : 1;
        }
        Hover(row, () => Reach(true), () => Reach(false));
        drop.GotFocus += (_, _) => Reach(true);
        drop.LostFocus += (_, _) => Reach(false);
        row.ContextFlyout = ThreadMenu(id, row);
        void Show(GitThread t)
        {
            var on = t.Id == _threadId; // the one on screen
            fill.Background = Theme.B(p.Card2, on ? (byte)255 : (byte)0);
            bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            title.Text = t.Title;
            title.FontWeight = on || t.IsWorking || t.State == GitThreadState.Waiting ? FontWeights.SemiBold : FontWeights.Normal;
            var failed = t.State == GitThreadState.Failed;
            status.Text = failed ? t.Status ?? "Failed" : t.IsAgent ? "Agent" : t.Branch;
            status.Foreground = Theme.B(failed ? p.CriticalText : p.Text3);
            status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible;
            ring.Visibility = t.IsWorking ? Visibility.Visible : Visibility.Collapsed;
            dot.Visibility = t.State == GitThreadState.Waiting ? Visibility.Visible : Visibility.Collapsed;
            drop.IsEnabled = !t.IsWorking;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, t.Title);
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
        if (Thread(id) is not { } thread || Busy(ChatRepo, id)) return;
        var agents = _host.GitThreads.All(ChatRepo).Count(t => t.ParentId == id);
        var also = agents == 0 ? "" : agents == 1 ? " and the agent it started" : $" and the {agents} agents it started";
        if (!await InlineConfirm.AtAsync(row, "Delete this thread?", "Delete", $"\"{thread.Title}\"{also} will be gone from Crew. Commits stay.")) return;
        var repo = ChatRepo;
        foreach (var gone in _host.GitThreads.All(repo).Where(t => t.Id == id || t.ParentId == id).Select(t => t.Id).ToList())
        {
            _convs.Remove(repo + "|" + gone);
            _agentCards.Remove(repo + "|" + gone);
            _doIts.Remove((repo, gone));
        }
        _host.GitThreads.Delete(repo, id);
        if (_threadId == id || Thread(_threadId) is null)
        {
            _draft = (GitThread.New(ChatBranch, DateTimeOffset.Now) with { Link = ChatLink?.Id });
            OpenThread(_draft.Id);
        }
        ArrangeShown();
    }
}
