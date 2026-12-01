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
    private readonly Button _generate = IconButton("\uE82F", "Suggest actions");

    private readonly TextBlock _hint = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    public ActionsPanel()
    {
        _generate.Click += async (_, _) => await GenerateAsync();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Actions", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_generate, 2);
        header.Children.Add(_generate);
        Root = Card(new StackPanel { Spacing = 12, Children = { header, _hint, _cards } });

        _host.BriefChanged += o => App.RunOnUi(() => Show(o));
        _host.ActionTaken += () => App.RunOnUi(ShowStored);
        _host.AiCacheCleared += () => App.RunOnUi(ShowStored);
        SetHint("");
        ShowStored();
    }

    public UIElement Root { get; }

    /// <summary>The hint line takes no space when empty (no gap under the title).</summary>
    private void SetHint(string text)
    {
        _hint.Text = text;
        _hint.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Fills the New issue box (set by the window).</summary>
    public Action<string>? NewTaskFor { get; set; }

    private async Task GenerateAsync(bool force = false)
    {
        _generate.IsEnabled = false;
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brush("CrewDivider"), Padding = new Thickness(12, 10, 12, 10), Child = new StackPanel { Spacing = 6, Children = { Bone(60, 10), SkeletonLines(2, 12, 0.7) } } });
        _cards.Children.Add(SkeletonCards(3));
        try { await _host.GenerateBriefAsync(CancellationToken.None, force); }
        catch (Exception ex) { Show(new BriefOutcome(null, null, null, "Actions unavailable: " + ex.Message)); }
        finally
        {
            _generate.IsEnabled = true;

        }
    }

    private void ShowStored()
    {
        if (_host.LastBrief() is { } b) Render(b.Brief, $"{b.Provider}/{b.Model} · {b.At.ToLocalTime():ddd HH:mm}");
        else
        {
            _cards.Children.Clear();
            SetHint("");
            _cards.Children.Add(Text("No actions yet. Click Suggest actions, or wait for the daily run.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
    }

    private void Show(BriefOutcome o)
    {
        if (o.Brief is { } b)
        {
            var when = (o.At ?? DateTimeOffset.Now).ToLocalTime().ToString("ddd HH:mm");
            Render(b, $"{o.Provider}/{o.Model} · {when}", o.Cached);
            return;
        }
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(Text(o.Unavailable ?? "Actions unavailable", "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
    }

    private void Render(ActionBrief b, string meta, bool cached = false)
    {
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(SummaryCallout(b.Headline));
        if (b.Cards.Count == 0)
            _cards.Children.Add(Text("Nothing needs you right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        foreach (var c in b.Cards) _cards.Children.Add(CardView(c));
        if (cached)
        {
            var again = new HyperlinkButton { Content = "Ask AI again", Padding = new Thickness(0), FontSize = 12 };
            again.Click += async (_, _) => await GenerateAsync(force: true);
            _cards.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { Text($"Nothing changed since {meta}: showing the saved suggestions.", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"), again },
            });
        }
        else _cards.Children.Add(Text($"Suggested by {meta} · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    // Fixed colours so the ranking reads the same in light and dark themes (theme "critical" is pale pink in dark).
    private static readonly Windows.UI.Color High = Windows.UI.Color.FromArgb(255, 0xEF, 0x5A, 0x5A);
    private static readonly Windows.UI.Color Medium = Windows.UI.Color.FromArgb(255, 0xE0, 0xA5, 0x26);
    private static readonly Windows.UI.Color Low = Windows.UI.Color.FromArgb(255, 0x7B, 0x84, 0x94);

    /// <summary>The AI's one-line summary of all cards, as a tinted callout.</summary>
    private static UIElement SummaryCallout(string text)
    {
        var a = Theme.Parse(Theme.Current.Accent);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = "\uE82F", FontSize = 16, Foreground = Brush("AccentTextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var body = new StackPanel { Spacing = 2 };
        body.Children.Add(new TextBlock { Text = "SUMMARY", FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
        body.Children.Add(Text(text, "BodyTextBlockStyle", "TextFillColorPrimaryBrush"));
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(Theme.Current.Dark ? (byte)0x1F : (byte)0x14, a.R, a.G, a.B)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, a.R, a.G, a.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Child = row,
        };
    }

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
        if ((c.Comment ?? c.Actions?.FirstOrDefault(a => a.Comment is not null)?.Comment) is { } comment)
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

        button.Flyout = ActionFlyout(c);
        if (taken is not null) button.Opacity = 0.6;
        return button;
    }

    private static readonly Windows.UI.Color Done = Windows.UI.Color.FromArgb(255, 0x2E, 0xA6, 0x6B);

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
                    "moved" => $"✓ Moved to {t.Note} · ",
                    "unassigned" => "✓ Unassigned · ",
                    _ => "✓ Done · ",
                } + ago,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            },
        };
        return pill;
    }

    /// <summary>Click on a card: only the actions the AI chose for it (validated), plus a link to the issue tab.</summary>
    private Flyout ActionFlyout(ActionCard c)
    {
        var flyout = new Flyout { FlyoutPresenterStyle = ActionControls.WideFlyout() };
        var panel = new StackPanel { Spacing = 14, Width = 460 };

        // Header: KEY · person · priority
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (c.IssueKey is { } k) meta.Children.Add(new TextBlock { Text = k, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var who = Text(c.Person, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        who.VerticalAlignment = VerticalAlignment.Center;
        meta.Children.Add(who);
        var (color, _) = c.Priority switch { "high" => (High, 0.0), "low" => (Low, 0.0), _ => (Medium, 0.0) };
        meta.Children.Add(new Border
        {
            Background = new SolidColorBrush(color),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 0, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = c.Priority.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        });
        var title = Text(c.Action, "SubtitleTextBlockStyle");
        title.FontSize = 18;
        panel.Children.Add(new StackPanel { Spacing = 4, Children = { meta, title, Text(c.Issue, "BodyTextBlockStyle", "TextFillColorSecondaryBrush") } });

        var person = ActionControls.Member(c.Person);
        var first = true;
        foreach (var a in c.Actions ?? [])
        {
            var spec = new ActionSpec(a.Type, a.Label, null, a.Comment, a.Transition, ActionControls.Member(a.Assignee));
            panel.Children.Add(ActionControls.Build(spec, c.IssueKey, person, msg =>
            {
                flyout.Hide();
                SetHint(msg);
            }, NewTaskFor, primary: first));
            first = false;
        }
        if (first) panel.Children.Add(Text("No action available for this card.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));

        if (c.IssueKey is { } key)
        {
            panel.Children.Add(new Border { Height = 1, Background = Brush("CrewDivider"), Margin = new Thickness(0, 2, 0, 0) });
            var details = new HyperlinkButton
            {
                Padding = new Thickness(0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { new FontIcon { Glyph = "\uE8A7", FontSize = 13 }, new TextBlock { Text = $"Open {key} in a tab: AI summary and more actions" } },
                },
            };
            details.Click += (_, _) => { flyout.Hide(); App.OpenIssue(key); };
            panel.Children.Add(details);
        }
        flyout.Content = panel;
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