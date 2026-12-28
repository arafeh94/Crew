using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Runs;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A linked project's runs in one tab of the bottom panel, side by side: a column per repository with its state, its
/// address, reload and stop (Fix when it failed) over its terminal. A repository waiting for another has its column too.
/// The line between two is dragged to size them; a double-click on it makes all the same width.
/// </summary>
internal sealed class RunsView
{
    /// <summary>The runs shown this way: terminal → its linked project and repository. Kept across windows, as the sessions.</summary>
    private static readonly Dictionary<string, (string Link, string Repo)> Slots = [];

    public static void Take(string terminal, string link, string repo) => Slots[terminal] = (link, repo);

    public static (string Link, string Repo)? SlotOf(string terminal) => Slots.TryGetValue(terminal, out var at) ? at : null;

    private sealed class Column
    {
        public required string Repo;
        public required Grid Root;
        public required Border Body;
        public required Microsoft.UI.Xaml.Shapes.Ellipse Dot;
        public required TextBlock State, Detail;
        public required HyperlinkButton Address;
        public required Button Reload, Stop, Fix;
        public required ResizeGrip Grip;
        public TerminalSession? Session;
        public TerminalView? View;
    }

    private readonly string _link;
    private readonly Func<GitPage?> _git;
    private readonly Grid _root = new();
    private readonly Dictionary<string, Column> _columns = new(StringComparer.OrdinalIgnoreCase);
    private string _shape = "";

    public UIElement Root => _root;

    /// <summary>The terminals in its columns.</summary>
    public IEnumerable<TerminalSession> Sessions => _columns.Values.Select(c => c.Session).OfType<TerminalSession>();

    /// <summary>The tab's title: the project, and how many of its runs are ready.</summary>
    public string Title { get; private set; } = "";

    public event Action? TitleChanged;

    public RunsView(string link, Func<GitPage?> git)
    {
        (_link, _git) = (link, git);
        _root.Background = Theme.B(Theme.Current.Card);
        GitPage.ProjectRunsChanged += Changed;
        Show();
    }

    private void Changed() => App.RunOnUi(Show);

    /// <summary>Shows the session in its repository's column, in place of its last run there.</summary>
    public void Add(TerminalSession session, string repo)
    {
        if (!_columns.TryGetValue(repo, out var c)) _columns[repo] = c = Build(repo);
        if (c.Session != session)
        {
            if (c.Session is { } old) Drop(c, old);
            c.Session = session;
            c.View = new TerminalView(session, bare: true);
            c.Body.Child = c.View.Root;
        }
        Show();
    }

    private static void Drop(Column c, TerminalSession old)
    {
        c.View?.Shut();
        c.Body.Child = null;
        Slots.Remove(old.Id);
        Terminals.Remove(old);
    }

    /// <summary>The tab closed: its programs end, and what waits for them doesn't start.</summary>
    public void Close()
    {
        Detach();
        _git()?.StopWaiting();
        foreach (var c in _columns.Values) if (c.Session is { } s) { Slots.Remove(s.Id); Terminals.Remove(s); }
    }

    /// <summary>The window goes: the views stop, the sessions keep running for the next one.</summary>
    public void Detach()
    {
        GitPage.ProjectRunsChanged -= Changed;
        foreach (var c in _columns.Values) c.View?.Shut();
    }

    private void Show()
    {
        var link = _git()?.LinkOf(_link);
        foreach (var repo in link?.Repos ?? [])
            if (!_columns.ContainsKey(repo) && GitPage.StateOf(repo).State == RunState.Waiting) _columns[repo] = Build(repo);
        var order = (link?.Repos ?? []).Where(_columns.ContainsKey).Concat(_columns.Keys.Where(r => link?.Has(r) != true)).ToList();
        var states = order.ToDictionary(r => r, GitPage.StateOf);
        // One that waited and never started leaves; the ones that ran stay with what they printed.
        order.RemoveAll(r => _columns[r].Session is null && states[r].State != RunState.Waiting);
        var shape = string.Join("\n", order);
        if (shape != _shape)
        {
            _shape = shape;
            foreach (var gone in _columns.Keys.Except(order).ToList())
            {
                _root.Children.Remove(_columns[gone].Root);
                _root.Children.Remove(_columns[gone].Grip);
                _columns.Remove(gone);
            }
            _root.ColumnDefinitions.Clear();
            for (var i = 0; i < order.Count; i++)
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Widths.GetValueOrDefault(order[i], 1), GridUnitType.Star) });
                var c = _columns[order[i]];
                Grid.SetColumn(c.Root, i);
                Grid.SetColumn(c.Grip, i);
                c.Grip.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
                c.Root.BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0);
                if (!_root.Children.Contains(c.Root)) _root.Children.Add(c.Root); // a column never moves: its terminal would start over
                if (!_root.Children.Contains(c.Grip)) _root.Children.Add(c.Grip);
            }
        }
        foreach (var repo in order) Fill(_columns[repo], states[repo]);
        var ready = states.Count(s => order.Contains(s.Key) && s.Value.State == RunState.Ready);
        var title = $"{link?.Name ?? "Runs"}  \u00B7  {ready} of {order.Count} ready";
        if (title == Title) return;
        Title = title;
        TitleChanged?.Invoke();
    }

    private static void Fill(Column c, (RunState State, string Detail) at)
    {
        var p = Theme.Current;
        var color = at.State switch
        {
            RunState.Ready => p.SuccessText,
            RunState.Starting => p.WarningText,
            RunState.Failed => p.CriticalText,
            _ => p.Text3,
        };
        c.Dot.Fill = Theme.B(color);
        c.State.Text = at.State == RunState.None ? "Stopped" : at.State.ToString();
        c.State.Foreground = Theme.B(color);
        var url = at.State == RunState.Ready && Uri.TryCreate(at.Detail, UriKind.Absolute, out var u) ? u : null;
        c.Reload.Visibility = at.State == RunState.Waiting ? Visibility.Collapsed : Visibility.Visible;
        Show(c, c.Address, url is not null);
        c.Address.Tag = url;
        if (c.Address.Content is TextBlock t) t.Text = url?.Authority ?? "";
        c.Detail.Text = url is null ? at.Detail : "";
        var runs = c.Session?.Running == true;
        if (c.Reload.Content is FontIcon icon) icon.Glyph = runs ? "\uE72C" : "\uE768";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(c.Reload, (runs ? "Reload " : "Run ") + Name(c.Repo));
        Show(c, c.Stop, runs);
        Show(c, c.Fix, c.Session?.ShowsFix == true);
    }

    /// <summary>
    /// Shows or hides one of the header's buttons. One with the focus hands it to Reload first: Windows gave it to the
    /// window's first tab instead, which selected it, so Crew jumped from Git to its home page.
    /// </summary>
    private static void Show(Column c, Control at, bool show)
    {
        if (!show && at.Visibility == Visibility.Visible && at.FocusState != FocusState.Unfocused) c.Reload.Focus(FocusState.Programmatic);
        at.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Widths ---------------------------------------------------------------------------------------------------

    private const double Least = 220;
    private static readonly string WidthsFile = Path.Combine(Paths.LocalState, "run-widths.json");
    /// <summary>Each repository's share of the width, 1 when never dragged.</summary>
    private static readonly Dictionary<string, double> Widths = ReadWidths();

    private static Dictionary<string, double> ReadWidths()
    {
        try
        {
            if (File.Exists(WidthsFile) && System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(WidthsFile)) is { } kept)
                return new(kept.Where(w => w.Value is > 0 and < 100), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { Log.Write("git runs: widths: " + ex.Message); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveWidths()
    {
        try { File.WriteAllText(WidthsFile, System.Text.Json.JsonSerializer.Serialize(Widths)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("git runs: widths: " + ex.Message); }
    }

    /// <summary>The line before the repository's column: a drag sizes it and the one on its left, the others stay.</summary>
    private ResizeGrip GripOf(string repo)
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 0, 0, 0) };
        Canvas.SetZIndex(grip, 2); // over both terminals' edges
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Resize " + Name(repo));
        string[] Order() => _shape.Split('\n');
        grip.Drag(_root, () => _root.ColumnDefinitions[Math.Max(0, Array.IndexOf(Order(), repo) - 1)].ActualWidth, (start, moved) =>
        {
            var order = Order();
            var at = Array.IndexOf(order, repo);
            if (at < 1) return;
            var (left, right) = (_root.ColumnDefinitions[at - 1], _root.ColumnDefinitions[at]);
            var both = left.ActualWidth + right.ActualWidth;
            if (both <= 0) return;
            var least = Math.Min(Least, both / 2);
            var shares = left.Width.Value + right.Width.Value;
            var share = shares * Math.Clamp(start + moved, least, both - least) / both;
            left.Width = new GridLength(share, GridUnitType.Star);
            right.Width = new GridLength(shares - share, GridUnitType.Star);
            (Widths[order[at - 1]], Widths[repo]) = (share, shares - share);
        }, SaveWidths);
        grip.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            foreach (var r in Order()) Widths.Remove(r);
            foreach (var c in _root.ColumnDefinitions) c.Width = new GridLength(1, GridUnitType.Star);
            SaveWidths();
        };
        return grip;
    }

    private static string Name(string repo) => Path.GetFileName(repo.TrimEnd('\\', '/'));

    private Column Build(string repo)
    {
        var p = Theme.Current;
        var name = new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var state = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var detail = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var address = new HyperlinkButton
        {
            Padding = new Thickness(0),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { FontSize = 12, Foreground = Theme.B(p.InfoText) },
        };
        address.Click += (_, _) => { if (address.Tag is Uri u) _ = OpenLinkAsync(u); };
        var line = new Grid { ColumnSpacing = 6 };
        for (var i = 0; i < 3; i++) line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(state, 1);
        Grid.SetColumn(address, 2);
        Grid.SetColumn(detail, 3);
        foreach (var e in new UIElement[] { dot, state, address, detail }) line.Children.Add(e);

        var reload = ToolButton("\uE72C", "Reload " + Name(repo), glyphSize: 12, size: 28);
        reload.Click += (_, _) => _ = _git()?.RunRepoAsync(reload, repo);
        var stop = ToolButton("\uE71A", "Stop " + Name(repo), glyphSize: 12, size: 28);
        stop.Click += (_, _) => _ = _git()?.StopRunAsync(repo);
        var fix = CrewButton(ClaudeIcon(), "Fix", primary: true);
        fix.Click += (_, _) => { if (_columns.GetValueOrDefault(repo)?.Session is { } s) s.Fix?.Invoke(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { fix, reload, stop } };

        var chip = BranchDropdown.Chip(GitPage.MarkOf(repo));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { name, line } };
        var head = new Grid { Background = Theme.B(p.Card2), Padding = new Thickness(12, 7, 8, 7), ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(actions, 2);
        foreach (var e in new UIElement[] { chip, words, actions }) head.Children.Add(e);

        var body = new Border { Padding = new Thickness(6, 4, 0, 0) };
        var root = new Grid { BorderBrush = Theme.B(p.Border) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(head);
        root.Children.Add(body);
        return new Column { Repo = repo, Root = root, Body = body, Dot = dot, State = state, Detail = detail, Address = address, Reload = reload, Stop = stop, Fix = fix, Grip = GripOf(repo) };
    }
}

/// <summary>Where a repository's run is.</summary>
internal enum RunState { None, Waiting, Starting, Ready, Failed, Finished, Stopped }
