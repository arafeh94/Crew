using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One issue, shown in a tab of the main window: AI summary + health + suggested actions (from the supported list),
/// manual actions, and the facts (description, comments, history).
/// </summary>
public sealed class IssuePage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly TextBlock _title = Text("", "SubtitleTextBlockStyle");
    private readonly TextBlock _meta = Text("", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly TextBlock _hint = Text("", "BodyTextBlockStyle", "SystemFillColorSuccessBrush");
    private readonly StackPanel _ai = new() { Spacing = 10 };
    private readonly StackPanel _suggested = new() { Spacing = 14 };
    private readonly StackPanel _manual = new() { Spacing = 14 };
    private readonly StackPanel _facts = new() { Spacing = 16 };
    private IssueContext? _ctx;

    private readonly Action _back;

    public IssuePage(string key, Action back)
    {
        _key = key.ToUpperInvariant();
        _back = back;
        Root = Layout();
        // Skeleton for the facts until the issue is read.
        foreach (var lines in new[] { 5, 4, 3 })
            _facts.Children.Add(Card(new StackPanel { Spacing = 12, Children = { Bone(120, 20, 5), SkeletonLines(lines) } }));
        _ = LoadAsync(analyze: true);
    }

    public string Key => _key;
    public UIElement Root { get; }

    /// <summary>Raised when the issue's summary is known (for the tab header).</summary>
    public event Action<string>? TitleChanged;

    private UIElement Layout()
    {
        var open = IconButton("\uE8A7", "Open in Jira");
        open.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri(_host.Settings.IssueUrl(_key)));
        var reanalyze = IconButton("\uE895", "Ask AI again");
        reanalyze.Click += async (_, _) => { _forceExtended = true; await LoadAsync(analyze: true, force: true); };

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = IconButton("\uE72B", "Back to the board");
        back.VerticalAlignment = VerticalAlignment.Center;
        back.Click += (_, _) => _back();
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { back, Text(_key, "TitleTextBlockStyle") } };
        var titles = new StackPanel { Spacing = 4, Children = { keyRow, _title, _meta, _hint } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Children = { reanalyze, open } };
        Grid.SetColumn(buttons, 1);
        header.Children.Add(titles);
        header.Children.Add(buttons);

        var left = new ScrollViewer
        {
            Padding = new Thickness(24, 8, 12, 24),
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    Card(new StackPanel { Spacing = 10, Children = { Text("AI summary", "SubtitleTextBlockStyle"), _ai } }),
                    Card(new StackPanel { Spacing = 10, Children = { Text("Suggested actions", "SubtitleTextBlockStyle"), _suggested } }),
                    Card(new StackPanel { Spacing = 10, Children = { Text("Other actions", "SubtitleTextBlockStyle"), _manual } }),
                },
            },
        };
        var right = new ScrollViewer { Padding = new Thickness(12, 8, 24, 24), Content = _facts };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        return root;
    }

    /// <param name="force">Ask the AI even if the issue is unchanged since the saved answer ("Ask AI again").</param>
    private async Task LoadAsync(bool analyze, bool force = false)
    {
        if (analyze) ShowAiBusy("Reading the issue…");
        try
        {
            _ctx = await _host.LoadIssueAsync(_key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _ai.Children.Clear();
            _ai.Children.Add(Text(ex is JiraException je ? je.Message : "Couldn't load the issue: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCriticalBrush"));
            return;
        }
        RenderFacts(_ctx);
        RenderManual(_ctx);
        if (!analyze) return;

        ShowAiBusy("Asking the AI…");
        try { RenderInsight(await _host.AnalyzeIssueAsync(_ctx, CancellationToken.None, force)); }
        catch (Exception ex) { RenderInsight(new IssueInsight(null, "ok", [], null, "AI unavailable: " + ex.Message)); }
    }

    private void ShowAiBusy(string text)
    {
        _ai.Children.Clear();
        _suggested.Children.Clear();
        _ai.Children.Add(Bone(70, 18, 4));
        _ai.Children.Add(SkeletonLines(3));
        _suggested.Children.Add(SkeletonCards(2));
    }

    private void RenderInsight(IssueInsight ins)
    {
        _ai.Children.Clear();
        _suggested.Children.Clear();
        if (ins.Unavailable is { } u)
        {
            _ai.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            _suggested.Children.Add(Text("Use the actions below.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            return;
        }
        _ai.Children.Add(HealthPill(ins.Health));
        _ai.Children.Add(Text(ins.Summary ?? "No summary.", "BodyTextBlockStyle"));
        _ai.Children.Add(MoreDetail());
        var when = ins.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        _ai.Children.Add(Text(ins.Cached
            ? $"Saved answer from {when} ({ins.DraftedBy}): the issue hasn't changed since. Use ⇄ (top right) to ask again."
            : $"Written by {ins.DraftedBy} from the description, history and comments · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));

        if (ins.Actions.Count == 0)
            _suggested.Children.Add(Text("Nothing to do right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        var first = true;
        foreach (var a in ins.Actions)
        {
            var spec = new ActionSpec(a.Type, a.Label, a.Reason, a.Comment, a.Transition?.Name, a.Assignee);
            _suggested.Children.Add(ActionControls.Build(spec, _key, null, Done, null, primary: first));
            first = false;
        }
    }

    private bool _forceExtended;

    /// <summary>"More detail": the longer AI write-up in sections, loaded on demand and cached.</summary>
    private UIElement MoreDetail()
    {
        var holder = new StackPanel { Spacing = 10 };
        var link = new HyperlinkButton { Padding = new Thickness(0) };
        void SetLink(bool open) => link.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 11 }, new TextBlock { Text = open ? "Less" : "More detail" } },
        };
        SetLink(false);
        var body = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        var loaded = false;
        link.Click += async (_, _) =>
        {
            var open = body.Visibility == Visibility.Collapsed;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SetLink(open);
            if (!open || loaded || _ctx is null) return;
            body.Children.Clear();
            foreach (var n in new[] { 2, 2, 3 }) body.Children.Add(new StackPanel { Spacing = 6, Children = { Bone(90, 11), SkeletonLines(n) } });
            try
            {
                var x = await _host.ExplainIssueAsync(_ctx, CancellationToken.None, _forceExtended);
                _forceExtended = false;
                RenderExtended(body, x);
                loaded = x.Unavailable is null;
            }
            catch (Exception ex)
            {
                body.Children.Clear();
                body.Children.Add(Text("More detail unavailable: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            }
        };
        holder.Children.Add(link);
        holder.Children.Add(body);
        return holder;
    }

    private static void RenderExtended(StackPanel body, ExtendedInsight x)
    {
        body.Children.Clear();
        if (x.Unavailable is { } u)
        {
            body.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            return;
        }
        static UIElement Label(string t) => new TextBlock { Text = t.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Brush("TextFillColorTertiaryBrush") };
        void Section(string title, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            body.Children.Add(new StackPanel { Spacing = 3, Children = { Label(title), Text(text, "BodyTextBlockStyle") } });
        }
        void List(string title, IReadOnlyList<string> items)
        {
            if (items.Count == 0) return;
            var p = new StackPanel { Spacing = 3 };
            p.Children.Add(Label(title));
            foreach (var i in items) p.Children.Add(Text("•  " + i, "BodyTextBlockStyle"));
            body.Children.Add(p);
        }
        Section("About", x.About);
        Section("Where it stands", x.State);
        Section("History", x.History);
        List("Open questions", x.OpenQuestions);
        List("Next steps", x.NextSteps);
        var when = x.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        body.Children.Add(Text(x.Cached ? $"Saved answer from {when} ({x.DraftedBy}); the issue hasn't changed since." : $"Written by {x.DraftedBy}", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    private static Border HealthPill(string health)
    {
        var (text, color) = health switch
        {
            "critical" => ("CRITICAL", Windows.UI.Color.FromArgb(255, 0xEF, 0x5A, 0x5A)),
            "at-risk" => ("AT RISK", Windows.UI.Color.FromArgb(255, 0xE0, 0xA5, 0x26)),
            _ => ("OK", Windows.UI.Color.FromArgb(255, 0x2E, 0xA6, 0x6B)),
        };
        return new Border
        {
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        };
    }

    private void Done(string message)
    {
        _hint.Text = "✓ " + message;
        _ = LoadAsync(analyze: false); // refresh facts and the manual pickers
    }

    private void RenderManual(IssueContext ctx)
    {
        _manual.Children.Clear();
        var i = ctx.Issue;

        _manual.Children.Add(Text("Comment", "BodyStrongTextBlockStyle"));
        _manual.Children.Add(ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Post comment", null, "", null, null), _key, null, Done, null, primary: false));

        if (ctx.Transitions.Count > 0)
        {
            var move = new ComboBox { PlaceholderText = $"Move from {i.Status} to…", MinWidth = 240 };
            foreach (var t in ctx.Transitions)
                move.Items.Add(new ComboBoxItem { Content = t.Name.Equals(t.ToStatus, StringComparison.OrdinalIgnoreCase) ? t.ToStatus : $"{t.Name} → {t.ToStatus}", Tag = t.Name });
            _manual.Children.Add(Text("Status", "BodyStrongTextBlockStyle"));
            _manual.Children.Add(PickAndRun(move, "Move", name => new ActionSpec(SupportedActions.Transition, "Move", null, null, name, null)));
        }

        var assign = new ComboBox { PlaceholderText = i.Assignee is null ? "Unassigned · assign to…" : $"{i.Assignee.DisplayName} · reassign to…", MinWidth = 240 };
        foreach (var m in _host.Settings.Team.Where(m => m.AccountId != i.Assignee?.AccountId))
            assign.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.AccountId });
        _manual.Children.Add(Text("Assignee", "BodyStrongTextBlockStyle"));
        _manual.Children.Add(PickAndRun(assign, "Assign", id =>
            new ActionSpec(SupportedActions.Assign, "Assign", null, null, null, _host.Settings.Team.First(m => m.AccountId == id))));
        if (i.Assignee is not null)
            _manual.Children.Add(ActionControls.Build(new ActionSpec(SupportedActions.Unassign, $"Unassign {i.Assignee.DisplayName}", null, null, null, null), _key, null, Done, null, primary: false));
    }

    /// <summary>A picker and a button; the button runs the action built from the picked value.</summary>
    private UIElement PickAndRun(ComboBox pick, string label, Func<string, ActionSpec> spec)
    {
        var holder = new StackPanel { Spacing = 6 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick } };
        var slot = new ContentControl();
        row.Children.Add(slot);
        holder.Children.Add(row);
        var placeholder = CrewButton("\uE8FB", label, primary: true);
        placeholder.IsEnabled = false;
        slot.Content = placeholder;
        pick.SelectionChanged += (_, _) =>
        {
            if ((pick.SelectedItem as ComboBoxItem)?.Tag is not string value) return;
            // Rebuild the button for the picked value; ActionControls runs it and reports errors under it.
            var control = (StackPanel)ActionControls.Build(spec(value) with { Label = label }, _key, null, Done, null, primary: true);
            slot.Content = control;
        };
        return holder;
    }

    /// <summary>History as a table: When | Who | Field | From → To.</summary>
    private static UIElement HistoryTable(IReadOnlyList<(Crew.Core.Jira.ChangeHistory h, Crew.Core.Jira.ChangeItem x)> items, DateTimeOffset now)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 0 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

        void Add(UIElement e, int row, int col)
        {
            Grid.SetRow((FrameworkElement)e, row);
            Grid.SetColumn((FrameworkElement)e, col);
            g.Children.Add(e);
        }
        TextBlock Cell(string t, string? brush = null, bool bold = false) => new()
        {
            Text = t,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(brush ?? "TextFillColorPrimaryBrush"),
            Margin = new Thickness(0, 6, 0, 6),
        };

        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["When", "Who", "Field", "Change"];
        for (var c = 0; c < heads.Length; c++) Add(Cell(heads[c], "TextFillColorTertiaryBrush"), 0, c);

        for (var i = 0; i < items.Count; i++)
        {
            var (h, x) = items[i];
            var row = i + 1;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row divider
            var line = new Border { Height = 1, Background = Brush("CrewDivider"), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumnSpan(line, 4);
            Add(line, row, 0);
            Add(Cell(BoardView.Ago(h.Created, now), "TextFillColorSecondaryBrush"), row, 0);
            Add(Cell(h.Author?.DisplayName ?? "Jira"), row, 1);
            Add(Cell(char.ToUpperInvariant(x.Field[0]) + x.Field[1..], "TextFillColorSecondaryBrush"), row, 2);
            var change = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            change.Children.Add(Cell(x.FromText ?? "none", "TextFillColorSecondaryBrush"));
            change.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 11, Foreground = Brush("TextFillColorTertiaryBrush") });
            change.Children.Add(Cell(x.ToText ?? "none", null, bold: true));
            Add(change, row, 3);
        }
        return g;
    }

    private void RenderFacts(IssueContext ctx)
    {
        var i = ctx.Issue;
        var now = DateTimeOffset.UtcNow;
        _title.Text = i.Summary;
        TitleChanged?.Invoke(i.Summary);
        var parts = new List<string> { i.Type ?? "Issue", i.Status + " for " + BoardView.FormatDuration(now - (i.StatusCategoryChanged ?? i.Updated)) };
        if (i.Priority is { } p) parts.Add(p + " priority");
        parts.Add(i.Assignee is null ? "unassigned" : "assigned to " + i.Assignee.DisplayName);
        parts.Add("updated " + BoardView.Ago(i.Updated, now));
        _meta.Text = string.Join(" · ", parts);

        _facts.Children.Clear();
        var desc = Text(i.Description.Length == 0 ? "No description." : i.Description, "BodyTextBlockStyle", i.Description.Length == 0 ? "TextFillColorTertiaryBrush" : null);
        desc.IsTextSelectionEnabled = true;
        _facts.Children.Add(Card(new StackPanel { Spacing = 8, Children = { Text("Description", "SubtitleTextBlockStyle"), desc } }));

        var comments = new StackPanel { Spacing = 12 };
        comments.Children.Add(Text(i.CommentTotal > i.Comments.Count ? $"Comments (latest {i.Comments.Count} of {i.CommentTotal})" : "Comments", "SubtitleTextBlockStyle"));
        if (i.Comments.Count == 0) comments.Children.Add(Text("No comments.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        foreach (var c in i.Comments.OrderByDescending(c => c.Created).Take(15))
        {
            var body = Text(c.Text, "BodyTextBlockStyle");
            body.IsTextSelectionEnabled = true;
            comments.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children = { Text($"{c.Author?.DisplayName ?? "Someone"} · {BoardView.Ago(c.Created, now)}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), body },
            });
        }
        _facts.Children.Add(Card(comments));

        var history = new StackPanel { Spacing = 6 };
        history.Children.Add(Text("History", "SubtitleTextBlockStyle"));
        var items = ctx.History
            .SelectMany(h => h.Items.Where(x => x.Field.ToLowerInvariant() is "status" or "assignee" or "priority" or "resolution").Select(x => (h, x)))
            .OrderByDescending(p => p.h.Created).Take(25).ToList();
        if (items.Count == 0) history.Children.Add(Text("No status or assignee changes.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        else history.Children.Add(HistoryTable(items.Select(p => (p.h, p.x)).ToList(), now));
        _facts.Children.Add(Card(history));
    }
}
