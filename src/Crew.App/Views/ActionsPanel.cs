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
        ShowStored();
    }

    public UIElement Root { get; }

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

        if (c.Comment is not null && c.IssueKey is not null)
        {
            ToolTipService.SetToolTip(button, "Post this comment on the issue (you can edit it first)");
            button.Flyout = CommentFlyout(c);
        }
        else
        {
            ToolTipService.SetToolTip(button, "Open in Jira");
            button.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri(Url(c, _host.Settings)));
        }
        return button;
    }

    /// <summary>Confirm box: edit the comment, then Post (tags people for real) or just open the issue.</summary>
    private Flyout CommentFlyout(ActionCard c)
    {
        var flyout = new Flyout();
        var text = new TextBox
        {
            Text = c.Comment!,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 80,
            Width = 460,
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

        var status = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        var post = new Button { Content = "Post comment", Style = Style("AccentButtonStyle") };
        var open = new Button { Content = "Just open in Jira" };
        var busy = new ProgressRing { IsActive = false, Width = 18, Height = 18 };

        post.Click += async (_, _) =>
        {
            post.IsEnabled = false;
            busy.IsActive = true;
            status.Text = "";
            try
            {
                var posted = await _host.PostCommentAsync(c.IssueKey!, text.Text, CancellationToken.None);
                flyout.Hide();
                _hint.Text = $"Comment posted on {posted.IssueKey}.";
                await Windows.System.Launcher.LaunchUriAsync(new Uri(posted.Url));
            }
            catch (Crew.Core.Jira.JiraException ex) { status.Text = ex.Message; }
            catch (HttpRequestException ex) { status.Text = "Can't reach Jira: " + ex.Message; }
            finally
            {
                post.IsEnabled = true;
                busy.IsActive = false;
            }
        };
        open.Click += async (_, _) =>
        {
            flyout.Hide();
            await Windows.System.Launcher.LaunchUriAsync(new Uri(Url(c, _host.Settings)));
        };

        flyout.Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                text,
                tags,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { post, open, busy } },
                status,
            },
        };
        return flyout;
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