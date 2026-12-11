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
public sealed partial class ReportsPage
{
    private const int Months = 12;
    private readonly AppHost _host = AppHost.Instance;
    // The theme's text colour: text without a style of its own inherits it (in a tab it came out grey, as if disabled).
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, Foreground = Theme.B(Theme.Current.Text1) };
    private readonly ScrollViewer _scroll;
    private (int Year, int Month)? _open; // the month shown, or null for the month cards
    private string? _error;

    public ReportsPage()
    {
        _scroll = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(24, 16, 24, 24), Children = { _body } } };
        Root = _scroll;
        // Subscribed only while on screen (a closed tab's page is let go). A change made while off screen is caught
        // on the way back by the shared change count.
        void OnChanged(string _) => App.RunOnUi(() => { if (_scroll.IsLoaded) Render(); });
        int? seen = null;
        _scroll.Loaded += (_, _) =>
        {
            _host.ReportChanged -= OnChanged;
            _host.ReportChanged += OnChanged;
            if (seen is { } s && s != Volatile.Read(ref s_changes)) Render();
            seen = null;
        };
        _scroll.Unloaded += (_, _) => { _host.ReportChanged -= OnChanged; seen = Volatile.Read(ref s_changes); };
        Render();
    }

    /// <summary>How many reports changed since start: one app-wide subscription, so pages off screen can tell.</summary>
    private static int s_changes;
    static ReportsPage() => AppHost.Instance.ReportChanged += _ => Interlocked.Increment(ref s_changes);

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
                : "Each month scores the team's finished work with your report prompt (Settings → Performance report) and the scores you set yourself. Reports are kept once made.",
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
        title.VerticalAlignment = VerticalAlignment.Center;
        // Previous / next month, within the months the list shows (this month back to Months-1 ago).
        var at = new DateTime(year, month, 1);
        var newest = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var oldest = newest.AddMonths(-(Months - 1));
        var prev = IconButton("", "Previous month");
        var next = IconButton("", "Next month");
        prev.IsEnabled = at > oldest;
        next.IsEnabled = at < newest;
        prev.Click += (_, _) => { var m = at.AddMonths(-1); ShowMonth(m.Year, m.Month); };
        next.Click += (_, _) => { var m = at.AddMonths(1); ShowMonth(m.Year, m.Month); };
        prev.VerticalAlignment = next.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { title, prev, next } };
        title.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(titleRow, 1);
        head.Children.Add(back);
        head.Children.Add(titleRow);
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
        var make = CrewButton("", report is null ? "Make report" : "Regenerate", primary: true);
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

        // Beside the title: the days counted, when it was made and by which model.
        var caption = new TextBlock
        {
            Text = $"{Range(report)} · made {report.GeneratedAt.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture)}{(report.Model is { } m ? " · " + m.Split('/')[^1] : "")}",
            Foreground = Brush("TextFillColorTertiaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 6, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleRow.Children.Add(caption);
        RenderReport(panel, report);
        _body.Content = panel;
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
                        var line = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                        ShowStatusLine(line, (issue.Type ?? "Issue") + " · ", issue.Status, " · " + PeopleNames.Of(issue.Assignee, "unassigned"));
                        block.Children.Add(line);
                        // Rendered like the issue page: bold, code, lists, code blocks, links and images.
                        block.Children.Add(issue.Description.Trim().Length == 0
                            ? Text("No description.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush")
                            : RichText.Render(issue.Description, issue.Attachments ?? [], [], issueKey: key));
                    }
                    list.Children.Add(block);
                }
                if (item.Keys.Count > keys.Count)
                    list.Children.Add(Text($"…and {item.Keys.Count - keys.Count} more in this group.", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
            });
        });
    }

    /// <summary>0-10 to pick from; the pick is saved and becomes an anchor for later months.</summary>
    private void PickScore(FrameworkElement anchor, MonthReport report, string accountId, int index, int? current)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop };
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 40, ItemHeight = 36, MaximumRowsOrColumns = 6 };
        for (var s = 0; s <= 10; s++)
        {
            var score = s;
            // The same five-step colours as the score chips; the current score is ringed.
            var b = ScoreChip(s, 36, 32);
            if (s == current) { b.BorderThickness = new Thickness(2); b.BorderBrush = Theme.B(Theme.Current.Text1); }
            Pressable(b, () =>
            {
                flyout.Hide();
                _host.SetReportScore(report, accountId, index, score);
                ShowMonth(report.Year, report.Month);
            });
            grid.Children.Add(b);
        }
        flyout.Content = new StackPanel { Spacing = 6, Children = { Text("Your score: later reports learn from it", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), grid } };
        flyout.ShowAt(anchor);
    }
}
