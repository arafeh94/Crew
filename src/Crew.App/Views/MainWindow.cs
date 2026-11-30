using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Polling;
using Crew.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Board (left), Team brief and activity feed (right).</summary>
public sealed class MainWindow : Window
{
    private const string Everyone = "";
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _members = new() { Spacing = 12 };
    private readonly StackPanel _feed = new() { Spacing = 4 };
    private readonly ComboBox _filter = new() { MinWidth = 180 };
    private readonly TextBlock _status = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly StackPanel _brief = new() { Spacing = 8 };
    private readonly Button _generate = new() { Content = "Generate brief" };
    private readonly ProgressRing _briefBusy = new() { IsActive = false, Width = 20, Height = 20 };
    private readonly Button _refresh = new() { Content = "Refresh now" };
    private bool _allowClose;

    public MainWindow()
    {
        Setup(this, "Crew", 1180, 780);
        AppWindow.Closing += (w, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            w.Hide();
        };
        Content = Layout();
        _host.Polled += OnPolled;
        _host.BriefChanged += OnBriefChanged;
        Closed += (_, _) => { _host.Polled -= OnPolled; _host.BriefChanged -= OnBriefChanged; };
        Render();
        ShowStoredBrief();
    }

    public void BringToFront()
    {
        Render();
        WindowHelpers.BringToFront(this);
    }

    public void CloseForQuit()
    {
        _allowClose = true;
        Close();
    }

    private void OnPolled(PollResult _) => App.RunOnUi(Render);
    private void OnBriefChanged(BriefOutcome o) => App.RunOnUi(() => ShowBrief(o));

    private UIElement Layout()
    {
        var settings = new Button { Content = "Settings" };
        settings.Click += (_, _) => App.ShowSettings();
        _refresh.Click += async (_, _) =>
        {
            _refresh.IsEnabled = false;
            try { await App.RefreshNowAsync(); }
            finally { _refresh.IsEnabled = true; Render(); }
        };
        _generate.Click += async (_, _) => await GenerateBriefAsync();
        _filter.SelectionChanged += (_, _) => RenderFeed();

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Text("Crew", "TitleTextBlockStyle");
        var statusBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _status } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _refresh, settings } };
        Grid.SetColumn(statusBox, 1);
        Grid.SetColumn(buttons, 2);
        header.Children.Add(title);
        header.Children.Add(statusBox);
        header.Children.Add(buttons);

        var left = new ScrollViewer { Content = _members, Padding = new Thickness(24, 8, 12, 24) };

        var briefHeader = new Grid { ColumnSpacing = 8 };
        briefHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        briefHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        briefHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        briefHeader.Children.Add(Text("Team brief", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_briefBusy, 1);
        Grid.SetColumn(_generate, 2);
        briefHeader.Children.Add(_briefBusy);
        briefHeader.Children.Add(_generate);
        var briefCard = Card(new StackPanel { Spacing = 12, Children = { briefHeader, _brief } });

        var feedHeader = new Grid { ColumnSpacing = 8 };
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        feedHeader.Children.Add(Text("Activity", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_filter, 1);
        feedHeader.Children.Add(_filter);

        var right = new ScrollViewer
        {
            Padding = new Thickness(12, 8, 24, 24),
            Content = new StackPanel { Spacing = 16, Children = { briefCard, feedHeader, _feed } },
        };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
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

    private void Render()
    {
        RenderStatus();
        RenderBoard();
        RenderFilter();
        RenderFeed();
    }

    private void RenderStatus()
    {
        var last = _host.Last;
        if (!_host.IsConfigured) { _status.Text = "Not connected to Jira — open Settings"; return; }
        if (last is null) { _status.Text = "Waiting for the first poll…"; return; }
        _status.Text = last.Ok ? $"Last poll {last.At.ToLocalTime():HH:mm:ss}" : $"Last poll failed at {last.At.ToLocalTime():HH:mm}: {last.Error}";
        _status.Foreground = Brush(last.Ok ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
    }

    private void RenderBoard()
    {
        _members.Children.Clear();
        var s = _host.Settings;
        if (s.Team.Count == 0)
        {
            _members.Children.Add(Card(Text("No team yet. Open Settings → Team → Load team from Jira.")));
            return;
        }
        foreach (var row in BoardView.Build(_host.State.LoadBoard(), s, DateTimeOffset.UtcNow))
        {
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(Text(row.Member.DisplayName, "BodyStrongTextBlockStyle"));
            if (row.Tasks.Count == 0)
                panel.Children.Add(Text("Nothing in progress", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            foreach (var t in row.Tasks) panel.Children.Add(TaskView(t));
            _members.Children.Add(Card(panel));
        }
    }

    private static UIElement TaskView(TaskRow t)
    {
        var line1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var (glyph, brush) = PriorityGlyph(t.Priority);
        if (glyph != null)
            line1.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Brush(brush), VerticalAlignment = VerticalAlignment.Center });
        line1.Children.Add(new TextBlock { Text = t.Key, FontWeight = FontWeights.SemiBold });
        line1.Children.Add(new TextBlock { Text = t.Summary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 });

        var meta = new List<string> { t.Status, BoardView.FormatDuration(t.InStatus) + " in status" };
        if (t.SubtasksTotal > 0) meta.Add($"subtasks {t.SubtasksDone}/{t.SubtasksTotal}");
        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line2.Children.Add(Text(string.Join(" · ", meta), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
        if (t.Stale)
            line2.Children.Add(new Border
            {
                Background = Brush("SystemFillColorCautionBackgroundBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 0, 6, 1),
                Child = Text("stale", "CaptionTextBlockStyle", "SystemFillColorCautionBrush"),
            });

        var link = new HyperlinkButton
        {
            NavigateUri = new Uri(t.Url),
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            Content = new StackPanel { Spacing = 2, Children = { line1, line2 } },
        };
        ToolTipService.SetToolTip(link, $"Open {t.Key} in Jira");
        return link;
    }

    private static (string? Glyph, string Brush) PriorityGlyph(string? p) => p?.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => ("", "SystemFillColorCriticalBrush"), // up
        "high" or "major" => ("", "SystemFillColorCautionBrush"),
        "low" or "minor" => ("", "SystemFillColorAttentionBrush"), // down
        "lowest" or "trivial" => ("", "TextFillColorTertiaryBrush"),
        "medium" => ("", "TextFillColorSecondaryBrush"), // dash
        _ => (null, ""),
    };

    private void RenderFilter()
    {
        var selected = (_filter.SelectedItem as ComboBoxItem)?.Tag as string ?? Everyone;
        _filter.Items.Clear();
        _filter.Items.Add(new ComboBoxItem { Content = "Everyone", Tag = Everyone });
        foreach (var m in _host.Settings.Team)
            _filter.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.AccountId });
        _filter.SelectedItem = _filter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected) ?? _filter.Items[0];
    }

    private void RenderFeed()
    {
        _feed.Children.Clear();
        var who = (_filter.SelectedItem as ComboBoxItem)?.Tag as string ?? Everyone;
        var now = DateTimeOffset.UtcNow;
        var events = _host.State.RecentEvents(StateStore.FeedLimit)
            .Where(e => who == Everyone || e.Member.AccountId == who || e.Kind == EventKind.Notice)
            .ToList();
        if (events.Count == 0)
        {
            _feed.Children.Add(Text("No activity yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            return;
        }
        foreach (var e in events)
        {
            var (title, body) = EventText.For(e);
            var item = new StackPanel { Spacing = 2, Padding = new Thickness(0, 6, 0, 6) };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(Text(title, "BodyStrongTextBlockStyle"));
            var ago = Text(BoardView.Ago(e.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            ToolTipService.SetToolTip(ago, e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            Grid.SetColumn(ago, 1);
            top.Children.Add(ago);
            item.Children.Add(top);
            item.Children.Add(Text(e.ByMe ? body + " · you" : body, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
            if (e.Kind != EventKind.Notice)
            {
                var url = _host.Settings.IssueUrl(e.IssueKey);
                _feed.Children.Add(new HyperlinkButton
                {
                    NavigateUri = new Uri(url),
                    Padding = new Thickness(6, 0, 6, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    Content = item,
                });
            }
            else _feed.Children.Add(item);
        }
    }

    private async Task GenerateBriefAsync()
    {
        _generate.IsEnabled = false;
        _briefBusy.IsActive = true;
        try { await _host.GenerateBriefAsync(CancellationToken.None); }
        catch (Exception ex) { ShowBrief(new BriefOutcome(null, null, null, "Brief unavailable: " + ex.Message)); }
        finally
        {
            _generate.IsEnabled = true;
            _briefBusy.IsActive = false;
        }
    }

    private void ShowStoredBrief()
    {
        if (_host.LastBrief() is { } b) RenderBrief(b.Brief, $"{b.Provider}/{b.Model} · {b.At.ToLocalTime():ddd HH:mm}");
        else
        {
            _brief.Children.Clear();
            _brief.Children.Add(Text("No brief yet. Generate one, or wait for the daily brief.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
    }

    private void ShowBrief(BriefOutcome o)
    {
        if (o.Brief is { } b) RenderBrief(b, $"{o.Provider}/{o.Model} · {DateTime.Now:ddd HH:mm}");
        else
        {
            _brief.Children.Clear();
            _brief.Children.Add(Text(o.Unavailable ?? "Brief unavailable", "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            if (_host.LastBrief() is { } last)
                _brief.Children.Add(Text($"Last brief: {last.At.ToLocalTime():ddd HH:mm} — {last.Brief.Headline}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
        }
    }

    private void RenderBrief(TeamBrief b, string meta)
    {
        _brief.Children.Clear();
        _brief.Children.Add(Text(b.Headline, "BodyStrongTextBlockStyle"));
        foreach (var m in b.Members)
        {
            var p = new StackPanel { Spacing = 1 };
            p.Children.Add(Text(m.Name, "BodyStrongTextBlockStyle"));
            p.Children.Add(Text($"Now: {m.Now}", "BodyTextBlockStyle"));
            p.Children.Add(Text($"Moved: {m.Moved}", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            if (!string.IsNullOrWhiteSpace(m.Risk)) p.Children.Add(Text($"Risk: {m.Risk}", "BodyStrongTextBlockStyle", "SystemFillColorCautionBrush"));
            _brief.Children.Add(p);
        }
        if (b.Risks.Count > 0)
        {
            _brief.Children.Add(Text("Risks", "BodyStrongTextBlockStyle"));
            foreach (var r in b.Risks) _brief.Children.Add(Text("• " + r, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
        }
        _brief.Children.Add(Text(meta, "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }
}
