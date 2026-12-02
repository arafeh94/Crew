using System.Globalization;
using Crew.App.Services;
using Crew.Core.Reports;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Reports tab: the last 12 months as cards. A month opens its cached report, or makes one (Jira's finished
/// work for the team, scored 1-10 per task by the AI). In a report, clicking a score lets the lead change it.
/// </summary>
public sealed class ReportsPage
{
    private const int Months = 12;
    private readonly AppHost _host = AppHost.Instance;
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer _scroll;
    private (int Year, int Month)? _open; // the month shown, or null for the month cards
    private string? _error;

    public ReportsPage()
    {
        _scroll = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(24, 16, 24, 24), Children = { _body } } };
        Root = _scroll;
        _host.ReportChanged += _ => App.RunOnUi(Render);
        Render();
    }

    public UIElement Root { get; }

    private void Render()
    {
        if (_open is { } m) ShowMonth(m.Year, m.Month);
        else ShowMonths();
    }

    // ---- The month cards ----

    private void ShowMonths()
    {
        _open = null;
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(Text("Reports", "TitleTextBlockStyle"));
        var intro = Text(Crew.Core.Reports.MonthReports.Problem(_host.Settings.ReportPrompt) is { } missing
                ? missing
                : "Each month scores the team's finished work with your report prompt (Settings → AI analysis → Report prompt) and the scores you set yourself. Reports are kept once made.",
            "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        intro.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(intro);
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 236, ItemHeight = 132 };
        var now = DateTime.Now;
        for (var i = 0; i < Months; i++)
        {
            var d = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
            grid.Children.Add(MonthCard(d.Year, d.Month, i == 0));
        }
        panel.Children.Add(grid);
        _body.Content = panel;
    }

    private UIElement MonthCard(int year, int month, bool current)
    {
        var id = MonthReport.Key(year, month);
        var cached = _host.Reports.Load(year, month);
        string? progress;
        lock (_host.ReportProgress) progress = _host.ReportProgress.GetValueOrDefault(id);
        var lines = new StackPanel { Spacing = 4 };
        lines.Children.Add(Text(new DateTime(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture), "SubtitleTextBlockStyle"));
        if (progress is not null)
            lines.Children.Add(Text("Making the report…", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        else if (cached is not null)
        {
            var top = cached.Ranked.FirstOrDefault(m => m.Sum > 0);
            lines.Children.Add(Text($"{cached.TaskCount} tasks · {cached.Members.Sum(m => m.Sum)} points", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            if (top is not null) lines.Children.Add(Text($"Top: {top.Name} ({top.Sum})", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
            lines.Children.Add(Text((cached.Partial ? "Partial · " : "") + "made " + cached.GeneratedAt.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
        else lines.Children.Add(Text(current ? "In progress · not made yet" : "Not made yet", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));

        var card = new Button
        {
            Content = lines,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(16, 12, 16, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        };
        card.Click += (_, _) =>
        {
            _error = null;
            if (cached is null && progress is null) Start(year, month);
            ShowMonth(year, month);
            _scroll.ChangeView(null, 0, null, true);
        };
        return card;
    }

    private void Start(int year, int month) =>
        _host.StartReport(year, month, ex => App.RunOnUi(() => { _error = ex is Crew.Core.Jira.JiraException je ? je.Message : ex.Message; Render(); }));

    // ---- One month ----

    private void ShowMonth(int year, int month)
    {
        _open = (year, month);
        var id = MonthReport.Key(year, month);
        var panel = new StackPanel { Spacing = 16 };
        var back = IconButton("", "Back to the months");
        back.Click += (_, _) => ShowMonths();
        var title = Text(new DateTime(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture), "TitleTextBlockStyle");
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 1);
        head.Children.Add(back);
        head.Children.Add(title);
        title.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(head);

        string? progress;
        lock (_host.ReportProgress) progress = _host.ReportProgress.GetValueOrDefault(id);
        var report = _host.Reports.Load(year, month);
        if (progress is not null)
        {
            var stop = CrewButton("", "Stop");
            stop.Click += (_, _) => _host.StopReport(year, month);
            stop.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(stop, 2);
            head.Children.Add(stop);
            panel.Children.Add(Text(progress, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            panel.Children.Add(Card(SkeletonLines(5)));
            panel.Children.Add(Card(SkeletonLines(4)));
            _body.Content = panel;
            return;
        }
        if (_error is { } error)
        {
            var t = Text("Couldn't make the report: " + error, "BodyTextBlockStyle", "SystemFillColorCriticalBrush");
            t.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(Card(t));
        }
        var make = CrewButton("", report is null ? "Make report" : "Regenerate", primary: report is null);
        make.Click += (_, _) => { _error = null; Start(year, month); ShowMonth(year, month); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { make } };
        if (report is not null)
        {
            var clear = CrewButton("", "Clear", text: true);
            clear.Click += (_, _) => { _error = null; _host.ClearReport(year, month); ShowMonth(year, month); };
            actions.Children.Add(clear);
        }
        Grid.SetColumn(actions, 2);
        head.Children.Add(actions);
        if (report is null)
        {
            if (_error is null) panel.Children.Add(Text("No report for this month yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            _body.Content = panel;
            return;
        }

        panel.Children.Add(Text($"{report.TaskCount} finished tasks · made {report.GeneratedAt.ToLocalTime():MMM d, HH:mm}{(report.Model is { } m ? " · scored by " + m : "")} · AI-scored, check before using",
            "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        foreach (var note in report.Notes)
        {
            var n = Text("• " + note, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            n.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(n);
        }
        panel.Children.Add(Card(Totals(report)));
        foreach (var member in report.Ranked.Where(x => x.Items.Count > 0))
            panel.Children.Add(Card(MemberView(report, member)));
        _body.Content = panel;
    }

    /// <summary>Member · scored items · sum · average · in review now, best first.</summary>
    private static UIElement Totals(MonthReport report)
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
        foreach (var w in new[] { 1.0, 0, 0, 0, 0 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w, GridUnitType.Star) : GridLength.Auto });
        var row = 0;
        void Cell(string text, int col, bool head = false, bool strong = false)
        {
            var t = head ? Text(text.ToUpperInvariant(), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush")
                : Text(text, "BodyTextBlockStyle", strong ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            if (strong) t.FontWeight = FontWeights.SemiBold;
            if (col > 0) t.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell("Member", 0, head: true); Cell("Items", 1, head: true); Cell("Sum", 2, head: true); Cell("Avg", 3, head: true); Cell("In review now", 4, head: true);
        foreach (var m in report.Ranked)
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(m.Name, 0, strong: true);
            Cell(m.Count.ToString(), 1);
            Cell(m.Sum.ToString(), 2, strong: true);
            Cell(m.Average.ToString("0.0", CultureInfo.InvariantCulture), 3);
            Cell(m.InReview == 0 ? "—" : m.InReview.ToString(), 4);
        }
        return new StackPanel { Spacing = 12, Children = { Text("Totals", "SubtitleTextBlockStyle"), grid } };
    }

    /// <summary>A member's scored items, highest first: the score (click to change), then the task or group.</summary>
    private UIElement MemberView(MonthReport report, MemberReport member)
    {
        var panel = new StackPanel { Spacing = 8 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text(member.Name, "SubtitleTextBlockStyle"));
        var sum = Text($"{member.Sum} points · {member.Tasks} task{(member.Tasks == 1 ? "" : "s")}", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        sum.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(sum, 1);
        head.Children.Add(sum);
        panel.Children.Add(head);
        if (member.Note is { } note)
        {
            var n = Text(note, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            n.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(n);
        }
        for (var i = 0; i < member.Items.Count; i++)
        {
            var item = member.Items[i];
            var index = i;
            var chip = new Button
            {
                Content = new TextBlock { Text = item.Score?.ToString() ?? "–", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                Width = 40,
                MinWidth = 0,
                Padding = new Thickness(0, 4, 0, 4),
                VerticalAlignment = VerticalAlignment.Top,
            };
            chip.Click += (_, _) => PickScore(chip, report, member.AccountId, index, item.Score);
            var text = new StackPanel { Spacing = 1 };
            var line = item.Title + (item.Estimated ? "  ⚠" : "") + (item.Lead ? "  (you)" : "");
            var titleText = Text(line, "BodyTextBlockStyle");
            titleText.TextWrapping = TextWrapping.Wrap;
            // The title opens a small overview of the task(s): Jira title, status and description.
            var title = new HyperlinkButton
            {
                Content = titleText,
                Padding = new Thickness(0),
                Foreground = Brush("TextFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            title.Click += (_, _) => ShowOverview(title, item);
            text.Children.Add(title);
            var keys = Text(item.IsGroup ? $"{item.Keys.Count} tasks: {string.Join(", ", item.Keys)}" : item.Keys[0], "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            keys.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(keys);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            row.Children.Add(chip);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        panel.Children.Add(Text("⚠ scored from the title (no description) · (you) your own score · click a score to change it", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        return panel;
    }

    /// <summary>
    /// A small overview of the item's task(s), read from Jira: key, title, type · status · assignee and the
    /// description, each with Open (the full issue tab). Groups list up to 8 of their tasks.
    /// </summary>
    private void ShowOverview(FrameworkElement anchor, ScoredItem item)
    {
        var list = new StackPanel { Spacing = 16, Width = 480 };
        list.Children.Add(SkeletonLines(4));
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = new ScrollViewer { MaxHeight = 480, Content = list, Padding = new Thickness(0, 0, 12, 0) },
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = WindowHelpers.FlyoutBase(),
                Setters = { new Setter(FrameworkElement.MaxWidthProperty, 560), new Setter(Control.PaddingProperty, new Thickness(16, 14, 8, 14)) },
            },
        };
        flyout.ShowAt(anchor);
        _ = Task.Run(async () =>
        {
            var keys = item.Keys.Take(8).ToList();
            var issues = await Task.WhenAll(keys.Select(async k =>
            {
                try { return (k, Issue: await _host.Jira.GetIssueAsync(k, CancellationToken.None), Error: (string?)null); }
                catch (Exception ex) { return (k, Issue: (Crew.Core.Jira.IssueDetail?)null, Error: (string?)ex.Message); }
            }));
            App.RunOnUi(() =>
            {
                list.Children.Clear();
                foreach (var (key, issue, error) in issues)
                {
                    var block = new StackPanel { Spacing = 4 };
                    var open = CrewButton("", "Open", text: true);
                    open.Click += (_, _) => { flyout.Hide(); App.OpenIssue(key); };
                    var head = new Grid { ColumnSpacing = 8 };
                    head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var title = Text(issue is null ? key : $"{key} · {issue.Summary}", "BodyStrongTextBlockStyle");
                    title.TextWrapping = TextWrapping.Wrap;
                    title.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(open, 1);
                    head.Children.Add(title);
                    head.Children.Add(open);
                    block.Children.Add(head);
                    if (issue is null)
                    {
                        block.Children.Add(Text("Couldn't read it from Jira: " + error, "CaptionTextBlockStyle", "SystemFillColorCriticalBrush"));
                    }
                    else
                    {
                        block.Children.Add(Text($"{issue.Type ?? "Issue"} · {issue.Status} · {issue.Assignee?.DisplayName ?? "unassigned"}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
                        // Rendered like the issue page: bold, code, lists, code blocks, links and images.
                        block.Children.Add(issue.Description.Trim().Length == 0
                            ? Text("No description.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush")
                            : RichText.Render(issue.Description, issue.Attachments ?? [], []));
                    }
                    list.Children.Add(block);
                }
                if (item.Keys.Count > keys.Count)
                    list.Children.Add(Text($"…and {item.Keys.Count - keys.Count} more in this group.", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
            });
        });
    }

    /// <summary>0-10 to pick from; the pick is saved and becomes an anchor for later months.</summary>
    private void PickScore(Button anchor, MonthReport report, string accountId, int index, int? current)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop };
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 40, ItemHeight = 36, MaximumRowsOrColumns = 6 };
        for (var s = 0; s <= 10; s++)
        {
            var score = s;
            var b = new Button
            {
                Content = s.ToString(),
                Width = 36,
                Height = 32,
                MinWidth = 0,
                Padding = new Thickness(0),
                Style = s == current ? (Style)Application.Current.Resources["AccentButtonStyle"] : null,
            };
            b.Click += (_, _) =>
            {
                flyout.Hide();
                _host.SetReportScore(report, accountId, index, score);
                ShowMonth(report.Year, report.Month);
            };
            grid.Children.Add(b);
        }
        flyout.Content = new StackPanel { Spacing = 6, Children = { Text("Your score", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), grid } };
        flyout.ShowAt(anchor);
    }
}
