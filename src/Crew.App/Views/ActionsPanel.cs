using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>AI action cards: what to follow up on, with a ready comment. Click = copy comment + open Jira.</summary>
public sealed class ActionsPanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _cards = new() { Spacing = 8 };
    private readonly Button _generate = new() { Content = "Suggest actions" };
    private readonly ProgressRing _busy = new() { IsActive = false, Width = 20, Height = 20 };
    private readonly TextBlock _hint = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    public ActionsPanel()
    {
        _generate.Click += async (_, _) => await GenerateAsync();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Actions", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_busy, 1);
        Grid.SetColumn(_generate, 2);
        header.Children.Add(_busy);
        header.Children.Add(_generate);
        Root = Card(new StackPanel { Spacing = 12, Children = { header, _hint, _cards } });

        _host.BriefChanged += o => App.RunOnUi(() => Show(o));
        _host.ActionTaken += () => App.RunOnUi(ShowStored);
        ShowStored();
    }

    public UIElement Root { get; }

    /// <summary>Fills the New issue box (set by the window).</summary>
    public Action<string>? NewTaskFor { get; set; }

    private async Task GenerateAsync()
    {
        _generate.IsEnabled = false;
        _busy.IsActive = true;
        try { await _host.GenerateBriefAsync(CancellationToken.None); }
        catch (Exception ex) { Show(new BriefOutcome(null, null, null, "Actions unavailable: " + ex.Message)); }
        finally
        {
            _generate.IsEnabled = true;
            _busy.IsActive = false;
        }
    }

    private void ShowStored()
    {
        if (_host.LastBrief() is { } b) Render(b.Brief, $"{b.Provider}/{b.Model} · {b.At.ToLocalTime():ddd HH:mm}");
        else
        {
            _cards.Children.Clear();
            _hint.Text = "";
            _cards.Children.Add(Text("No actions yet. Click Suggest actions, or wait for the daily run.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
    }

    private void Show(BriefOutcome o)
    {
        if (o.Brief is { } b) { Render(b, $"{o.Provider}/{o.Model} · {DateTime.Now:ddd HH:mm}"); return; }
        _cards.Children.Clear();
        _hint.Text = "";
        _cards.Children.Add(Text(o.Unavailable ?? "Actions unavailable", "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
    }

    private void Render(ActionBrief b, string meta)
    {
        _cards.Children.Clear();
        _hint.Text = "";
        _cards.Children.Add(Text(b.Headline, "BodyStrongTextBlockStyle"));
        if (b.Cards.Count == 0)
            _cards.Children.Add(Text("Nothing needs you right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        foreach (var c in b.Cards) _cards.Children.Add(CardView(c));
        _cards.Children.Add(Text($"Suggested by {meta} · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    // Fixed colours so the ranking reads the same in light and dark themes (theme "critical" is pale pink in dark).
    private static readonly Windows.UI.Color High = Windows.UI.Color.FromArgb(255, 0xE5, 0x48, 0x4D);
    private static readonly Windows.UI.Color Medium = Windows.UI.Color.FromArgb(255, 0xB8, 0x8A, 0x1E);
    private static readonly Windows.UI.Color Low = Windows.UI.Color.FromArgb(255, 0x8A, 0x8A, 0x8A);

    private UIElement CardView(ActionCard c)
    {
        var (color, barWidth) = c.Priority switch
        {
            "high" => (High, 6.0),
            "low" => (Low, 3.0),
            _ => (Medium, 3.0),
        };
        var brush = new SolidColorBrush(color);

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (c.IssueKey is { } key) top.Children.Add(new TextBlock { Text = key, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var person = Text(c.Person, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        person.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(person);
        top.Children.Add(c.Priority == "high"
            ? new Border
            {
                Background = brush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 1, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "HIGH", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            }
            : new TextBlock { Text = c.Priority, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });

        var taken = _host.State.LastAction(Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person), DateTimeOffset.UtcNow.AddDays(-Crew.Core.State.ActionTaken.ShowForDays));
        if (taken is not null) top.Children.Add(TakenPill(taken));

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(top);
        body.Children.Add(Text(c.Issue, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        var action = Text("→ " + c.Action, "BodyStrongTextBlockStyle");
        if (c.Priority == "low") action.Foreground = Brush("TextFillColorSecondaryBrush");
        body.Children.Add(action);
        if (c.Comment is { } comment)
        {
            var quote = Text($"“{comment}”", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            quote.FontStyle = Windows.UI.Text.FontStyle.Italic;
            body.Children.Add(quote);
        }

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(barWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(2) });
        Grid.SetColumn(body, 1);
        row.Children.Add(body);

        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10),
            Background = Brush("CardBackgroundFillColorSecondaryBrush"),
        };
        if (c.Priority == "high")
        {
            button.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(110, color.R, color.G, color.B));
            button.BorderThickness = new Thickness(1);
        }

        ToolTipService.SetToolTip(button, c.Comment is not null && c.IssueKey is not null
            ? "Post this comment on the issue (you can edit it first), or mark the card done"
            : "Mark the card done, or open it in Jira");
        button.Flyout = ActionFlyout(c);
        if (taken is not null) button.Opacity = 0.6;
        return button;
    }

    private static readonly Windows.UI.Color Done = Windows.UI.Color.FromArgb(255, 0x2E, 0x9E, 0x5B);

    private static Border TakenPill(Crew.Core.State.ActionTaken t)
    {
        var ago = Crew.Core.Board.BoardView.Ago(t.At, DateTimeOffset.UtcNow);
        var pill = new Border
        {
            Background = new SolidColorBrush(Done),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 1, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = t.Kind switch
                {
                    "comment" => "✓ Comment sent · ",
                    "assigned" when t.Target.StartsWith("PERSON:") => $"✓ Assigned {t.Note} · ",
                    "assigned" => $"✓ Assigned to {t.Note} · ",
                    _ => "✓ Done · ",
                } + ago,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            },
        };
        ToolTipService.SetToolTip(pill, $"{t.At.ToLocalTime():ddd HH:mm}: {t.Note}");
        return pill;
    }

    /// <summary>
    /// Click on a card: edit and post the comment (tags people for real; stays in Crew), mark the card done,
    /// or open the issue in Jira.
    /// </summary>
    private Flyout ActionFlyout(ActionCard c)
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 10, Width = 400 };
        var status = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        var busy = new ProgressRing { IsActive = false, Width = 18, Height = 18 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        if (c.Comment is not null && c.IssueKey is not null)
        {
            var text = new TextBox
            {
                Text = c.Comment,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
                Header = $"Comment on {c.IssueKey}",
            };
            var tags = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            void UpdateTags()
            {
                var who = Crew.Core.Issues.CommentService.Mentioned(text.Text, _host.Settings.Team);
                tags.Text = who.Count == 0 ? "No one will be tagged." : "Tags and notifies: " + string.Join(", ", who.Select(m => m.DisplayName));
            }
            text.TextChanged += (_, _) => UpdateTags();
            UpdateTags();
            panel.Children.Add(text);
            panel.Children.Add(tags);

            var post = new Button { Content = "Post comment", Style = Style("AccentButtonStyle") };
            post.Click += async (_, _) =>
            {
                post.IsEnabled = false;
                busy.IsActive = true;
                status.Text = "";
                try
                {
                    var posted = await _host.PostCommentAsync(c.IssueKey, text.Text, CancellationToken.None);
                    flyout.Hide();
                    _hint.Text = $"Comment posted on {posted.IssueKey}.";
                }
                catch (Crew.Core.Jira.JiraException ex) { status.Text = ex.Message; }
                catch (HttpRequestException ex) { status.Text = "Can't reach Jira: " + ex.Message; }
                finally
                {
                    post.IsEnabled = true;
                    busy.IsActive = false;
                }
            };
            buttons.Children.Add(post);
        }
        else if (c.IssueKey is null && Member(c.Person) is { } member)
        {
            AddAssignSection(panel, buttons, flyout, c, member, status, busy);
        }
        else
        {
            panel.Children.Add(Text(c.Action, "BodyStrongTextBlockStyle"));
        }

        var done = new Button { Content = "Mark done" };
        done.Click += (_, _) =>
        {
            flyout.Hide();
            _host.MarkActionDone(Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person), c.Action);
            _hint.Text = $"Marked done: {c.IssueKey ?? c.Person}.";
        };
        var open = new Button { Content = "Open in Jira" };
        open.Click += async (_, _) =>
        {
            flyout.Hide();
            await Windows.System.Launcher.LaunchUriAsync(new Uri(Url(c, _host.Settings)));
        };
        buttons.Children.Add(done);
        buttons.Children.Add(open);
        buttons.Children.Add(busy);
        panel.Children.Add(buttons);
        panel.Children.Add(status);
        flyout.Content = panel;
        return flyout;
    }
    private TeamMember? Member(string person) =>
        _host.Settings.Team.FirstOrDefault(m => m.DisplayName.Equals(person, StringComparison.OrdinalIgnoreCase))
        ?? Crew.Core.Issues.Handles.Resolve(person.Split(' ', '.')[0], _host.Settings.Team).Member;

    /// <summary>Person with nothing in progress: assign an unassigned To Do issue, or start a new task for them.</summary>
    private void AddAssignSection(StackPanel panel, StackPanel buttons, Flyout flyout, ActionCard c, TeamMember member, TextBlock status, ProgressRing busy)
    {
        var first = member.DisplayName.Split(' ', '.', '_')[0];
        var pick = new ComboBox
        {
            Header = $"Assign an unassigned To Do issue to {member.DisplayName}",
            PlaceholderText = "Loading…",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = false,
        };
        panel.Children.Add(pick);

        var loaded = false;
        flyout.Opened += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            try
            {
                var list = await _host.UnassignedAsync(CancellationToken.None);
                pick.Items.Clear();
                foreach (var i in list)
                {
                    var label = $"{i.Key}  {i.Summary}";
                    if (i.Priority is { } p) label += $"  ·  {p}";
                    pick.Items.Add(new ComboBoxItem { Content = label, Tag = i.Key });
                }
                pick.PlaceholderText = list.Count == 0 ? "No unassigned To Do issues. Create a new task instead." : "Pick an issue";
                pick.IsEnabled = list.Count > 0;
            }
            catch (Exception ex) { pick.PlaceholderText = "Couldn't load issues"; status.Text = ex.Message; }
        };

        var assign = new Button { Content = "Assign", Style = Style("AccentButtonStyle") };
        assign.Click += async (_, _) =>
        {
            if ((pick.SelectedItem as ComboBoxItem)?.Tag is not string key) { status.Text = "Pick an issue first."; return; }
            assign.IsEnabled = false;
            busy.IsActive = true;
            status.Text = "";
            try
            {
                await _host.AssignAsync(key, member, CancellationToken.None);
                flyout.Hide();
                _hint.Text = $"{key} assigned to {member.DisplayName}.";
            }
            catch (Crew.Core.Jira.JiraException ex) { status.Text = ex.Message; }
            catch (HttpRequestException ex) { status.Text = "Can't reach Jira: " + ex.Message; }
            finally
            {
                assign.IsEnabled = true;
                busy.IsActive = false;
            }
        };
        var handle = Crew.Core.Issues.Handles.For(_host.Settings.Team).FirstOrDefault(kv => kv.Value.AccountId == member.AccountId).Key ?? first.ToLowerInvariant();
        var newTask = new Button { Content = $"New task for {first}" };
        newTask.Click += (_, _) =>
        {
            flyout.Hide();
            NewTaskFor?.Invoke($"@task @{handle} \"");
        };
        buttons.Children.Add(assign);
        buttons.Children.Add(newTask);
    }

    private static string Url(ActionCard c, CrewSettings s)
    {
        if (c.IssueKey is { } key) return s.IssueUrl(key);
        var member = s.Team.FirstOrDefault(m => m.DisplayName.Equals(c.Person, StringComparison.OrdinalIgnoreCase));
        var jql = member is null
            ? $"project in ({string.Join(",", s.ProjectKeys)}) ORDER BY updated DESC"
            : $"assignee = \"{member.AccountId}\" AND statusCategory != Done ORDER BY updated DESC";
        return $"{s.JiraBaseUrl.TrimEnd('/')}/issues/?jql={Uri.EscapeDataString(jql)}";
    }
}